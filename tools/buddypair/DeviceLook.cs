using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

sealed class DeviceLook
{
    public string Style, Decoration, Voice, Operation, Message;
    public int Volume, Progress;
    public bool Busy { get { return Operation == "running"; } }
    public static DeviceLook Read(Map status)
    {
        var dev = (Map)status["device"];
        var op = status["operation"] as Map;
        return new DeviceLook {
            Style = dev["screens"] as string, Decoration = dev["decoration"] as string,
            Voice = dev["voice"] as string, Volume = Convert.ToInt32(dev["volume"]),
            Operation = op == null ? null : op["state"] as string,
            Message = op == null ? null : op["message"] as string,
            Progress = op == null ? 0 : (int)Math.Round(100 * Convert.ToDouble(op["progress"]))
        };
    }
}

sealed class Changes
{
    public string Style, Decoration;
    public int? Volume;
    public Character Face, Voice;
    public bool HasChanges { get { return Style != null || Decoration != null || Volume != null || Face != null; } }
    public bool Matches(DeviceLook settings)
    {
        return (Style == null || Style == settings.Style) &&
            (Decoration == null || Decoration == settings.Decoration) &&
            (!Volume.HasValue || Volume == settings.Volume);
    }
}

sealed partial class Box
{
    // A screenshot can occupy a bridge for several seconds. Only serialize device operations,
    // never the hook path. A queued save takes priority over the next preview.
    readonly object deviceLock = new object();
    public volatile bool Writing;
    public string SelectionFile { get { return Path.Combine(root, "appearance.json"); } }

    DeviceLook CheckBox(bool allowBusy)
    {
        if (child == null || child.HasExited) throw new IOException("Waiting for " + Agent + " to connect.");
        using (var response = Request("/v1/status", null, 3000))
        using (var reader = new StreamReader(response.GetResponseStream())) {
            var data = new JavaScriptSerializer().Deserialize<Map>(reader.ReadToEnd());
            var dev = (Map)data["device"];
            var pin = dev["pin"] as Map;
            if (!(bool)dev["connected"] || (bool)dev["foreign_firmware"] || pin == null ||
                (string)pin["variable"] != "VIBEBUDDY_USB_SERIAL" || (string)pin["value"] != Serial ||
                (bool)dev["network"] || (bool)dev["relay"] || Program.Normalize(dev["usb_serial"] as string) != Serial)
                throw new IOException("Connect the assigned " + Agent + " box by USB.");
            var look = DeviceLook.Read(data);
            if (look.Busy && !allowBusy) throw new IOException("Another device operation is in progress.");
            return look;
        }
    }

    public Bitmap Screenshot()
    {
        lock (deviceLock) {
            if (Writing) return null;
            CheckBox(false);
            using (var response = Request("/v1/device/screenshot", new byte[0], 65000))
            using (var stream = response.GetResponseStream())
            using (var frame = new Bitmap(stream)) {
                if (frame.Width != 320 || frame.Height != 240) throw new IOException("Unexpected screen size.");
                return new Bitmap(frame);
            }
        }
    }

    void SendSetting(string name, object body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
        using (var response = Request("/v1/device/" + name, bytes, 4000)) {
            if (response.StatusCode != HttpStatusCode.Accepted) throw new IOException("Setting was not accepted.");
        }
    }

    public DeviceLook Apply(Changes change, Library library)
    {
        lock (deviceLock) {
            string query = "", expected = null;
            byte[] pack = change.Face == null ? null : library.Build(change.Face, change.Voice, out query, out expected);
            var settings = CheckBox(false);
            if (change.Style != null) SendSetting("screens", new { style = change.Style });
            if (change.Decoration != null) SendSetting("decoration", new { name = change.Decoration });
            if (change.Volume.HasValue) SendSetting("volume", new { level = change.Volume.Value, preview = false });
            for (int i = 0; !change.Matches(settings) && i < 24; ++i) {
                Thread.Sleep(250);
                settings = CheckBox(false);
            }
            if (!change.Matches(settings)) throw new IOException("The box did not confirm every setting. Reload and check.");
            if (pack != null) {
                using (var response = Request("/v1/device/voice-pack" + query, pack, 15000, true)) {
                    if (response.StatusCode != HttpStatusCode.Accepted) throw new IOException("Character was not accepted.");
                }
                // A transfer can take minutes. The daemon reports completion independently of HTTP acceptance.
                var start = System.Diagnostics.Stopwatch.StartNew();
                do {
                    Thread.Sleep(750);
                    settings = CheckBox(true);
                    if (settings.Operation == "failed") throw new IOException("Character write failed. Check USB and try again.");
                    if (settings.Operation == "done") {
                        if (settings.Voice == expected) break;
                        if (settings.Message == "wrote " + expected) {
                            settings.Voice = expected;
                            break;
                        }
                        throw new IOException("The box reported a different character. Check the connection.");
                    }
                    if (start.Elapsed.TotalMinutes > 10) throw new IOException("Still waiting for character confirmation.");
                } while (true);
                File.WriteAllText(SelectionFile, new JavaScriptSerializer().Serialize(new {
                    id = expected, face = change.Face.Id, voice = change.Voice.Id
                }));
            }
            return settings;
        }
    }
}
