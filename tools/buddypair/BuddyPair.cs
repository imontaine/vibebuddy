using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

sealed class View
{
    internal DeviceLook Look;
    public string serial, state, port, firmware, lastHook;
    public int memoryMB;
    public bool ready, connected;
    public bool? muted;
}

sealed partial class Box
{
    public readonly string Agent, Serial;
    readonly string root;
    readonly int port;
    Process child;
    volatile View current;
    public View Status { get { return current; } }
    public readonly ToolStripMenuItem Menu = new ToolStripMenuItem();
    public readonly ToolStripMenuItem Appearance = new ToolStripMenuItem("Appearance…");
    readonly ToolStripMenuItem detail, last, identify, volume, mute;
    readonly object muteSync = new object();
    int muteGeneration;
    public bool ChangingMute { get; private set; }
    public bool CanMute { get { return current.ready && current.muted.HasValue && !ChangingMute; } }
    public bool Muted { get { return current.muted == true; } }
    int polling;
    DateTime retry;
    public Box(string name, string serial, int portNumber)
    {
        Agent = name;
        Serial = serial;
        port = portNumber;
        root = Path.Combine(Program.Home, name + "-" + serial);
        current = new View { serial = serial, state = "Starting" };
        detail = new ToolStripMenuItem(serial) { Enabled = false };
        last = new ToolStripMenuItem("No hooks yet") { Enabled = false };
        identify = new ToolStripMenuItem("Blink this box", null, delegate { Command("identify", "{}"); });
        volume = new ToolStripMenuItem("Volume");
        foreach (int level in new[]{20, 35, 50, 65, 80, 100})
            volume.DropDownItems.Add(level + "%", null, delegate { Command("volume", "{\"level\":" + level + "}"); });
        mute = new ToolStripMenuItem("Mute alerts", null, async delegate { await SetMuted(!Muted); });
        Menu.DropDownItems.AddRange(new ToolStripItem[]{detail, last, new ToolStripSeparator(), Appearance, identify, mute, volume});
        UpdateMenu();
    }

    public void UpdateMenu()
    {
        var s = current;
        Menu.Text = Agent + "     " + s.state;
        detail.Text = Serial + (s.firmware == null ? "" : "    Firmware " + s.firmware);
        mute.Enabled = CanMute;
        mute.Checked = Muted;
        if (Muted) Menu.Text += " · Muted";
        DateTime time;
        last.Text = DateTime.TryParse(s.lastHook, out time) ? "Last event    " + time.ToLocalTime().ToString("g") :
            (Agent == "Codex" ? "No events yet. Check Codex hook trust." : "No events yet");
        identify.Enabled = s.connected;
        volume.Enabled = s.connected && !Writing && s.Look != null && !s.Look.Busy;
    }

    // The service changes the outgoing announcement flag. Never write the speaker volume.
    public async Task SetMuted(bool value)
    {
        if (!CanMute || value == Muted) return;
        ChangingMute = true;
        try {
            await Task.Run(delegate {
                if (child == null || child.HasExited) throw new IOException("Service offline");
                var json = new JavaScriptSerializer();
                var bytes = Encoding.UTF8.GetBytes(json.Serialize(new { muted = value }));
                using (var response = Request("/v1/alerts/mute", bytes, 4000))
                using (var reader = new StreamReader(response.GetResponseStream())) {
                    var reply = json.Deserialize<Map>(reader.ReadToEnd());
                    if ((bool)reply["muted"] != value) throw new IOException("Mute was not confirmed");
                }
                lock (muteSync) {
                    ++muteGeneration;
                    current.muted = value;
                }
            });
        } catch (Exception ex) {
            Program.Log(Agent + " alert mute failed: " + ex.GetType().Name);
            MessageBox.Show("Could not confirm the " + Agent + " mute setting. Check its connection and try again.", "BuddyPair");
        } finally {
            ChangingMute = false;
            UpdateMenu();
            Refresh();
        }
    }

    void Start()
    {
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == port))
            throw new IOException("Port " + port + " is busy");
        string dir = Path.Combine(root, "VibeBuddy");
        Directory.CreateDirectory(dir);
        string config = Path.Combine(dir, "config.json");
        if (!File.Exists(config)) File.WriteAllText(config, "{\"notify_link\":false,\"check_updates\":false,\"relay\":false}");
        var info = new ProcessStartInfo(Program.Service) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root
        };
        var env = info.EnvironmentVariables;
        foreach (string key in env.Keys.Cast<string>().Where(k => k.StartsWith("VIBEBUDDY_", StringComparison.OrdinalIgnoreCase)).ToArray())
            env.Remove(key);
        env["APPDATA"] = env["LOCALAPPDATA"] = root;
        env["VIBEBUDDY_BIND"] = "127.0.0.1:" + port;
        env["VIBEBUDDY_USB_SERIAL"] = Serial;
        env["VIBEBUDDY_CI_REPOS"] = " ";
        env["VIBEBUDDY_PARENT_PID"] = Process.GetCurrentProcess().Id.ToString();
        env["RUST_LOG"] = "off";
        child = Process.Start(info);
        child.Exited += delegate { Publish(new View { serial = Serial, state = "Restarting" }); };
        child.EnableRaisingEvents = true;
        Program.Log(Agent + " started on " + port);
    }

    // No network calls on the tray thread. Keep one outstanding status read per box.
    public void Refresh()
    {
        if (Interlocked.Exchange(ref polling, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(delegate {
            try {
                if (child == null || child.HasExited) {
                    if (current.ready) Publish(new View { serial = Serial, state = "Restarting" });
                    if (child != null) { child.Dispose(); child = null; }
                    if (DateTime.UtcNow < retry) return;
                    retry = DateTime.UtcNow.AddSeconds(6);
                    Start();
                    Thread.Sleep(300);
                }
                var s = new View { serial = Serial };
                int generation;
                lock (muteSync) generation = muteGeneration;
                using (var response = Request("/v1/status", null))
                using (var reader = new StreamReader(response.GetResponseStream())) {
                    var data = new JavaScriptSerializer().Deserialize<Map>(reader.ReadToEnd());
                    var config = (Map)data["config"];
                    if (config.ContainsKey("mute_alerts")) s.muted = (bool)config["mute_alerts"];
                    var dev = (Map)data["device"];
                    var pin = dev["pin"] as Map;
                    if (pin == null || (string)pin["variable"] != "VIBEBUDDY_USB_SERIAL" || (string)pin["value"] != Serial)
                        throw new InvalidDataException("Unexpected pin");
                    s.connected = (bool)dev["connected"];
                    if (s.connected && !((bool)dev["network"] || (bool)dev["relay"]) && Program.Normalize(dev["usb_serial"] as string) != Serial)
                        throw new InvalidDataException("USB serial mismatch");
                    s.port = (string)dev["port"];
                    if (s.connected) s.Look = DeviceLook.Read(data);
                    s.firmware = dev["firmware_version"] as string;
                    s.lastHook = ((Map)data["hooks"])[Agent.ToLowerInvariant()] as string;
                    s.ready = true;
                    s.state = s.connected ? (s.port ?? "Network") + " · Online" : "Offline";
                    if ((bool)dev["foreign_firmware"]) { s.ready = s.connected = false; s.state = "Check firmware"; }
                }
                child.Refresh();
                s.memoryMB = (int)(child.WorkingSet64 / 1048576);
                lock (muteSync) {
                    // An older status poll must not undo a confirmed click.
                    if (generation != muteGeneration) s.muted = current.muted;
                    Publish(s);
                }
            }
            catch (Exception ex) {
                Publish(new View { serial = Serial, state = ex is InvalidDataException ? "Check serial" : "Service unavailable" });
                if (ex is InvalidDataException || ex is IOException) Program.Log(Agent + " " + ex.Message);
            }
            finally { Interlocked.Exchange(ref polling, 0); }
        });
    }

    void Publish(View next)
    {
        if (current.state != next.state) Program.Log(Agent + " " + next.state);
        current = next;
    }

    HttpWebResponse Request(string path, byte[] body, int timeout = 1200, bool binary = false)
    {
        var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
        req.Proxy = null;
        req.AllowAutoRedirect = false;
        req.Timeout = req.ReadWriteTimeout = timeout;
        if (body != null) {
            req.Method = "POST";
            req.ContentType = binary ? "application/octet-stream" : "application/json";
            req.ContentLength = body.Length;
            using (var stream = req.GetRequestStream()) stream.Write(body, 0, body.Length);
        }
        return (HttpWebResponse)req.GetResponse();
    }

    public int Forward(byte[] body)
    {
        if (!current.ready || child == null || child.HasExited) return 503;
        try {
            using (var r = Request("/v1/" + Agent.ToLowerInvariant() + "-hooks", body)) {
                return (int)r.StatusCode;
            }
        }
        catch (WebException e) {
            using (var r = e.Response as HttpWebResponse) return r == null ? 503 : (int)r.StatusCode;
        }
    }

    void Command(string action, string json)
    {
        ThreadPool.QueueUserWorkItem(delegate {
            try {
                if (!current.connected || Writing || child == null || child.HasExited) return;
                using (Request("/v1/device/" + action, Encoding.ASCII.GetBytes(json))) { }
            }
            catch (Exception ex) { Program.Log(Agent + " " + action + " failed: " + ex.GetType().Name); }
        });
    }
}

static class Program
{
    public static string Service;
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    internal static void InitializeDisplay()
    {
        // Establish PerMonitorV2 before even the tray icon can initialize fonts at 96 DPI.
        // The WinForms config also enables per-monitor layout and dynamic DPI handling.
        if (Environment.OSVersion.Version >= new Version(10, 0, 15063))
            SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
    }

    public static string Home, Daemon;
    static readonly object logLock = new object();
    public static void Log(string msg)
    {
        lock (logLock) {
            try {
                string file = Path.Combine(Home, "status.log");
                if (File.Exists(file) && new FileInfo(file).Length > 131072) File.WriteAllText(file, "");
                File.AppendAllText(file, DateTime.Now.ToString("s") + " " + msg + Environment.NewLine);
            } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static string Normalize(string id)
    {
        var text = (id ?? "").Replace(":", "").Replace("-", "").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(text, @"\A[A-F0-9]{6,32}\z")) throw new InvalidDataException("Invalid USB serial");
        return text;
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool test = args.Contains("--test");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Home = test ? Path.GetFullPath("test-state") : Path.Combine(local, "BuddyPair");
        Daemon = Path.Combine(local, @"Programs\VibeBuddy\vibebuddyd.exe");
        Service = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BuddyPair.Service.exe");

        string key = @"Local\BuddyPair-" + Environment.UserName + (test ? "-test" : "");
        try {
            Directory.CreateDirectory(Home);
            if (args.Contains("--quit")) {
                EventWaitHandle existing;
                if (EventWaitHandle.TryOpenExisting(key, out existing)) using (existing) existing.Set();
                return 0;
            }
            bool created;
            using (var quit = new EventWaitHandle(false, EventResetMode.ManualReset, key, out created))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-appearance")) {
                if (!created) {
                    if (!test) show.Set();
                    return 0;
                }
                if (!File.Exists(Service)) throw new FileNotFoundException("BuddyPair.Service.exe is missing. Reinstall BuddyPair.");
                if (!File.Exists(Daemon)) throw new FileNotFoundException("Install VibeBuddy for Windows first. Connect both agents in VibeBuddy, quit it from the tray, then reopen BuddyPair.");
                string settings = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "serials.txt");
                InitializeDisplay();
                var ids = test ? new[]{"F00000000001","F00000000002"} :
                    File.Exists(settings) ? File.ReadAllLines(settings) : new string[0];
                bool configure = ids.Length != 2 || args.Contains("--assign");
                if (!configure) {
                    try { configure = Normalize(ids[0]) == Normalize(ids[1]); }
                    catch (InvalidDataException) { configure = true; }
                }
                if (!test && configure) {
                    using (var setup = new PairSetup(settings, ids))
                        if (setup.ShowDialog() != DialogResult.OK) return 0;
                    ids = File.ReadAllLines(settings);
                }
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DefaultConnectionLimit = 16;
                ThreadPool.SetMinThreads(8, 8);
                int port = test ? 17331 : 7331;
                var a = new Box("Claude", Normalize(ids[0]), port+1);
                var b = new Box("Codex", Normalize(ids[1]), port+2);
                while (!test && Process.GetProcessesByName("vibebuddy-desktop").Any(p => p.SessionId == Process.GetCurrentProcess().SessionId)) {
                    if (MessageBox.Show("VibeBuddy is still running. Right-click its tray icon, choose Quit, then click Retry.\n\nBuddyPair needs the same hook port.", "BuddyPair", MessageBoxButtons.RetryCancel, MessageBoxIcon.Information) != DialogResult.Retry) return 0;
                    Thread.Sleep(500);
                }
                using (var router = new Router(port, a, b))
                using (var timer = new System.Windows.Forms.Timer { Interval = 500 })
                using (var menu = new ContextMenuStrip())
                using (var tray = new NotifyIcon()) {
                    var memory = new ToolStripMenuItem("BuddyPair") { Enabled = false };
                    AppearanceWindow window = null;
                    Action<Box> open = delegate(Box selected) {
                        if (window == null || window.IsDisposed) window = new AppearanceWindow(a, b);
                        window.OpenFor(selected);
                    };
                    menu.Items.Add("Appearance…", null, delegate { open(null); });
                    var both = menu.Items.Add("Mute both", null, async delegate {
                        bool target = !(a.Muted && b.Muted);
                        await Task.WhenAll(a.SetMuted(target), b.SetMuted(target));
                    });
                    menu.Opening += delegate {
                        a.UpdateMenu(); b.UpdateMenu();
                        both.Enabled = a.CanMute && b.CanMute;
                        both.Text = a.Muted && b.Muted ? "Unmute both" : "Mute both";
                    };
                    a.Appearance.Click += delegate { open(a); };
                    b.Appearance.Click += delegate { open(b); };
                    menu.Items.AddRange(new ToolStripItem[]{memory, new ToolStripSeparator(), a.Menu, b.Menu, new ToolStripSeparator()});
                    menu.Items.Add("Open status log", null, delegate { Process.Start("notepad.exe", "\"" + Path.Combine(Home, "status.log") + "\""); });
                    menu.Items.Add("Reassign boxes…", null, delegate {
                        using (var setup = new PairSetup(settings, ids, true))
                            if (setup.ShowDialog() == DialogResult.OK)
                                MessageBox.Show("Quit BuddyPair and reopen it to use the new assignments.", "BuddyPair");
                    });
                    menu.Items.Add("Quit BuddyPair", null, delegate {
                        if (a.Writing || b.Writing) {
                            MessageBox.Show("Wait for the box to finish saving before quitting.", "BuddyPair");
                            return;
                        }
                        Application.Exit();
                    });
                    string iconFile = Path.Combine(Path.GetDirectoryName(Daemon), "vibebuddy.ico");
                    tray.Icon = File.Exists(iconFile) ? new Icon(iconFile, 32, 32) : SystemIcons.Application;
                    tray.ContextMenuStrip = menu;
                    tray.Text = "BuddyPair";
                    tray.Visible = !test;
                    tray.MouseClick += delegate(object sender, MouseEventArgs e) {
                        if (e.Button == MouseButtons.Left) open(null);
                    };
                    int tick = 0;
                    if (args.Contains("--appearance")) show.Set();
                    timer.Tick += delegate {
                        if (quit.WaitOne(0) && !a.Writing && !b.Writing) { Application.Exit(); return; }
                        if (show.WaitOne(0)) open(null);
                        if (++tick % 4 != 0) return;
                        a.UpdateMenu(); b.UpdateMenu();
                        using (var p = Process.GetCurrentProcess())
                            memory.Text = "BuddyPair    " + (p.WorkingSet64 / 1048576 + a.Status.memoryMB + b.Status.memoryMB) + " MB total";
                        tray.Text = "Claude " + a.Status.state + "\nCodex " + b.Status.state;
                        a.Refresh(); b.Refresh();
                    };
                    a.Refresh(); b.Refresh();
                    timer.Start();
                    Application.Run();
                    tray.Visible = false;
                }
            }
            return 0;
        }
        catch (Exception ex) {
            Log(ex.ToString());
            if (!test) MessageBox.Show(ex is System.Net.Sockets.SocketException ? "Quit the original VibeBuddy app before starting BuddyPair." : ex.Message, "BuddyPair");
            return 1;
        }
    }
}
