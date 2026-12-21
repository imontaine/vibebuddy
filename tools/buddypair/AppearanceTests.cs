using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

sealed partial class Box
{
    public void UseFixture(DeviceLook settings)
    {
        child = Process.GetCurrentProcess();
        Publish(new View { ready = true, connected = true, Look = settings, muted = false,
            state = "USB" + (Agent == "Claude" ? " A" : " B") + " · Online" });
    }
}

sealed class Fixture : IDisposable
{
    public string Serial, Style = "robot", Decoration = "off", Voice, Operation;
    public int Volume, Writes;
    public volatile bool Muted;
    public string LastQuery;
    readonly HttpListener listener = new HttpListener();
    public Fixture(int port, string serial, string voice, int volume)
    {
        Serial = serial; Volume = volume; Voice = voice;
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        new Thread(Serve) { IsBackground = true }.Start();
    }
    void Serve()
    {
        while (listener.IsListening) {
            HttpListenerContext c;
            try { c = listener.GetContext(); } catch (Exception) { return; }
            var req = c.Request;
            var json = new JavaScriptSerializer();
            string url = req.Url.AbsolutePath;
            using (var r = c.Response) {
                byte[] body;
                if (url == "/v1/status") {
                    body = Encoding.UTF8.GetBytes(json.Serialize(new {
                        config = new { mute_alerts = Muted },
                        hooks = new { claude = "", codex = "" },
                        device = new { usb_serial = Serial, connected = true, network = false, relay = false, foreign_firmware = false,
                            port = Serial.EndsWith("1") ? "USB A" : "USB B", firmware_version = "0.6.5", firmware_build = "0.6.5",
                            pin = new {variable = "VIBEBUDDY_USB_SERIAL", value = Serial}, screens = Style,
                            decoration = Decoration, voice = Voice, volume = Volume },
                        operation = new {state = Operation, progress = 1, message = ""}
                    }));
                } else if (url == "/v1/alerts/mute") {
                    using (var reader = new StreamReader(req.InputStream))
                        Muted = (bool)json.Deserialize<Map>(reader.ReadToEnd())["muted"];
                    body = Encoding.UTF8.GetBytes(json.Serialize(new { muted = Muted }));
                } else if (url == "/v1/device/screenshot") {
                    using (var img = new Bitmap(320,240))
                    using (var stream = new MemoryStream()) {
                        using (var g = Graphics.FromImage(img)) {
                            g.Clear(Color.FromArgb(20,23,43));
                            g.DrawString("Preview", SystemFonts.DefaultFont, Brushes.White, 125,110);
                        }
                        img.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                        body = stream.ToArray();
                    }
                } else {
                    Writes++;
                    r.StatusCode = 202;
                    if (url == "/v1/device/voice-pack") {
                        using (var buffer = new MemoryStream()) {
                            req.InputStream.CopyTo(buffer);
                            Voice = new CharacterPack(buffer.ToArray()).Id;
                        }
                        Operation = "done";
                        LastQuery = req.Url.Query;
                    } else using (var reader = new StreamReader(req.InputStream)) {
                        var fields = json.Deserialize<Map>(reader.ReadToEnd());
                        if (url == "/v1/device/screens") Style = (string)fields["style"];
                        else if (url == "/v1/device/decoration") Decoration = (string)fields["name"];
                        else if (url == "/v1/device/volume") Volume = (int)fields["level"];
                        else r.StatusCode = 404;
                    }
                    body = Encoding.ASCII.GetBytes("{}");
                }
                r.ContentLength64 = body.Length;
                r.OutputStream.Write(body, 0, body.Length);
            }
        }
    }
    public void Dispose() { listener.Close(); }
}

static class AppearanceTests
{
    static void MuteAndWait(DeviceCard card, bool muted)
    {
        var pending = card.Box.SetMuted(muted);
        for (int i = 0; i < 200 && !pending.IsCompleted; i++) { Application.DoEvents(); Thread.Sleep(15); }
        card.UpdateMute();
        Check(pending.IsCompleted && !pending.IsFaulted && card.Mute.Checked == muted, "Mute UI confirmation failed");
    }
    static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
    static void CheckLayout(DeviceCard panel)
    {
        foreach (var control in panel.Controls.OfType<Control>()) {
            Check(panel.ClientRectangle.Contains(control.Bounds), "Out of bounds: " + control.Text);
            foreach (var other in panel.Controls.OfType<Control>())
                if (other != control) Check(!control.Bounds.IntersectsWith(other.Bounds),
                    "Overlapping controls: " + control.Text + " / " + other.Text);
        }
        var screen = panel.Preview.Controls.OfType<PixelView>().Single();
        foreach (var combo in panel.Controls.OfType<ComboBox>()) {
            Console.WriteLine("{0} height={1}, font={2}pt", combo.AccessibleName, combo.Height, combo.Font.SizeInPoints);
            Check(combo.Height >= 20 * panel.DeviceDpi / 96, "Small dropdown: " + combo.AccessibleName);
        }
        Check(screen.Image != null && screen.Image.Size == new Size(320,240), "Framebuffer resolution");
        var rect = PixelView.Destination(screen.ClientSize, screen.Image.Size);
        Check(screen.ClientRectangle.Contains(rect), "Clipped preview");
        Check(rect.Width % 320 == 0 && rect.Height % 240 == 0, "Fractional scaling");
        Console.WriteLine("{0} dpi={1}, preview={2}x{3}, controls clear", panel.Box.Agent,
            panel.DeviceDpi, rect.Width, rect.Height);
    }

    static void CheckPixels()
    {
        using (var source = new Bitmap(4, 3))
        using (var view = new PixelView { Image = source }) {
            for (int i = 0; i < 12; ++i)
                source.SetPixel(i % 4, i / 4, Color.FromArgb(20 * i, 255 - 20 * i, i % 2 == 0 ? 255 : 0));
            foreach (int scale in new[]{1,2,3}) {
                view.Size = new Size(4 * scale + 3, 3 * scale + 2);
                using (var rendered = new Bitmap(view.Width, view.Height)) {
                    view.DrawToBitmap(rendered, view.ClientRectangle);
                    for (int y = 0; y < 3 * scale; ++y)
                        for (int x = 0; x < 4 * scale; ++x)
                            Check(rendered.GetPixel(x + 1, y + 1).ToArgb() == source.GetPixel(x / scale, y / scale).ToArgb(),
                                String.Format("Pixel at {0}x ({1},{2}) expected {3:X8}, found {4:X8} in {5}",
                                    scale, x, y, source.GetPixel(x / scale, y / scale).ToArgb(),
                                    rendered.GetPixel(x + 1, y + 1).ToArgb(), view.Size));
                }
            }
        }
        Console.WriteLine("Pixel checks passed at 1x, 2x and 3x");
    }
    [STAThread]
    public static int Main()
    {
        try {
            Program.Home = Path.GetFullPath("test-state/appearance");
            Program.Daemon = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\VibeBuddy\vibebuddyd.exe");
            Program.InitializeDisplay();
            CheckPixels();
            var lib = new Library(includePersonal: false);
            string query, written;
            foreach (var face in lib.Items) {
                var voice = face.Id == "custom" ? lib.Items.First(x => x.StockVoice) : face;
                if (voice.Id != "robot") {
                    byte[] source = Library.Read(voice.Pack);
                    var pack = new CharacterPack(source);
                    Check(pack.Build(pack.Id, pack.Look).SequenceEqual(source), voice.Id + " pack round-trip");
                    var result = new CharacterPack(lib.Build(face, voice, out query, out written));
                    Check(result.Look != null && result.Id == written, "look and voice " + face.Id);
                    source[1024] ^= 1;
                    try { new CharacterPack(source); throw new Exception("Accepted damaged pack"); }
                    catch (InvalidDataException) {}
                } else Check(lib.Build(face,voice,out query,out written).Length > 1024, "robot");
            }
            string idA = "F00000000001", idB = "F00000000002";
            Check(PairSetup.Assignments(idA + "  (USB A)", idB.ToLowerInvariant()).SequenceEqual(new[] {idA,idB}), "USB order");
            try { PairSetup.Assignments(idA, idA.ToLowerInvariant()); throw new Exception("Duplicate serial accepted"); }
            catch (InvalidDataException) {}
            try { PairSetup.Assignments("", idB); throw new Exception("Empty serial accepted"); }
            catch (InvalidDataException) {}
            var a = new Box("Claude", idA, 18332);
            var b = new Box("Codex", idB, 18333);
            var saved = lib.Items.FirstOrDefault(x => x.Made) ?? lib.Items.First(x => x.StockVoice);
            string second = lib.Find("custom") == null ? "robot" : "custom";
            Directory.CreateDirectory(Path.GetDirectoryName(a.SelectionFile));
            Directory.CreateDirectory(Path.GetDirectoryName(b.SelectionFile));
            using (var serverA = new Fixture(18332,idA,saved.Id,65))
            using (var serverB = new Fixture(18333,idB,second,80))
            using (var form = new AppearanceWindow(a,b,lib)) {
                a.UseFixture(new DeviceLook { Style="robot", Decoration="off", Volume=65, Voice=saved.Id });
                b.UseFixture(new DeviceLook { Style="robot", Decoration="off", Volume=80, Voice=second });
                var l = form.LeftCard;
                var r = form.RightCard;
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                l.TickStatus(true); r.TickStatus(true);
                for(int i = 0; i < 30; i++){ Application.DoEvents(); Thread.Sleep(30); }
                Check(!l.Pending().HasChanges && !r.Pending().HasChanges, "read-only open");
                CheckLayout(l);
                CheckLayout(r);
                l.Style.SelectedIndex = 1;
                l.Decor.SelectedIndex = 2;
                l.Volume.Value = 45;
                Check(!r.Pending().HasChanges && l.Pending().Face == null, "independent edits");
                MuteAndWait(l, true);
                Check(serverA.Muted && !serverB.Muted && serverA.Volume == 65 && serverB.Volume == 80,
                    "mute must be isolated and preserve volume");
                Check(l.Pending().Volume == 45 && serverA.Writes == 0, "Mute changed staged edits");
                using (var image = new Bitmap(form.Width,form.Height)) {
                    form.DrawToBitmap(image, new Rectangle(Point.Empty,image.Size));
                }
                MuteAndWait(l, false);
                Check(!serverA.Muted && serverA.Volume == 65, "unmute failed");
                a.Apply(l.Pending(),lib);
                Check(serverA.Style == "korekore" && serverA.Decoration == "christmas" &&
                    serverA.Volume == 45 && serverA.Voice == saved.Id && serverB.Writes == 0, "wrong settings");
                var model = lib.Items.First(x => x.StockVoice && x.Id != saved.Id);
                var mix = new Changes {Face = saved, Voice = model};
                var result = b.Apply(mix,lib);
                Check(result.Voice == "custom" && serverB.LastQuery.Contains("lender=" + model.Id) &&
                    serverB.Writes == 1 && serverA.Writes == 3, "pack routing");
                serverB.Serial = idA;
                try { b.Apply(l.Pending(),lib); throw new Exception("pin mismatch permitted"); }
                catch (IOException) {}
                serverA.Operation = "running";
                try { a.Apply(mix,lib); throw new Exception("concurrent transfer permitted"); }
                catch (IOException) {}
                Check(serverB.Writes == 1 && serverA.Writes == 3, "unexpected writes");
                Console.WriteLine("Appearance isolation, voice transfer, pin and busy checks passed.");
            }
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
