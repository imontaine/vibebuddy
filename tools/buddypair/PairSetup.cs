using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class PairSetup : Form
{
    readonly ComboBox claude = new ComboBox();
    readonly ComboBox codex = new ComboBox();
    readonly Label status = new Label();
    readonly string path;

    internal static IEnumerable<string> Devices()
    {
        var ports = SerialPort.GetPortNames();
        foreach (var id in new[] { "VID_1A86&PID_55D3", "VID_303A&PID_1001" }) {
            using (var devices = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\" + id)) {
                if (devices == null) continue;
                foreach (var name in devices.GetSubKeyNames()) {
                    using (var parameters = devices.OpenSubKey(name + @"\Device Parameters")) {
                        if (parameters == null) continue;
                        string port = parameters.GetValue("PortName") as string;
                        if (!ports.Contains(port, StringComparer.OrdinalIgnoreCase)) continue;
                        string serial;
                        try { serial = Program.Normalize(name); }
                        catch (InvalidDataException) { continue; }
                        yield return serial + "  (" + port + ")";
                    }
                }
            }
        }
    }

    internal static string[] Assignments(string first, string second)
    {
        var a = Program.Normalize(first.Split('(')[0]);
        var b = Program.Normalize(second.Split('(')[0]);
        if (a == b) throw new InvalidDataException("Choose two different boxes.");
        return new[] { a, b };
    }

    internal PairSetup(string settings, string[] previous, bool running = false)
    {
        path = settings;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        Text = "BuddyPair";
        BackColor = Color.White;
        ClientSize = new Size(490, 330);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        Controls.Add(new Label { Text = "Assign your boxes", Font = new Font(Font, FontStyle.Bold),
            Left = 24, Top = 22, Width = 440, Height = 28 });
        Controls.Add(new Label { Text = "Connect the Claude box first, then plug in the Codex box and click Refresh. You can also enter USB serials manually.",
            Left = 24, Top = 55, Width = 440, Height = 62 });
        int y = 122;
        foreach (var combo in new[] { claude, codex }) {
            combo.AccessibleName = combo == claude ? "Claude" : "Codex";
            Controls.Add(new Label { Text = combo.AccessibleName, Left = 24, Top = y + 3, Width = 86 });
            combo.SetBounds(116, y, 350, 30);
            combo.MaxLength = 64;
            Controls.Add(combo);
            y += 46;
        }
        status.SetBounds(24, 216, 442, 46);
        Controls.Add(status);
        var refresh = new Button { Text = "Refresh", Left = 24, Top = 272, Width = 105, Height = 34 };
        var start = new Button { Text = running ? "Save" : "Save and start", Left = 322, Top = 272, Width = 144, Height = 34 };
        Controls.AddRange(new Control[] { refresh, start });
        AcceptButton = start;
        refresh.Click += delegate { Scan(); };
        start.Click += delegate {
            try {
                var ids = Assignments(claude.Text, codex.Text);
                File.WriteAllLines(path, ids);
                DialogResult = DialogResult.OK;
            } catch (InvalidDataException ex) { status.Text = ex.Message; }
              catch (IOException) { status.Text = "Could not save the USB assignments. Check the installation folder."; }
              catch (UnauthorizedAccessException) { status.Text = "The installation folder is read-only."; }
        };
        if (previous.Length == 2) { claude.Text = previous[0]; codex.Text = previous[1]; }
        Shown += delegate { Scan(); };
        ResumeLayout();
    }

    void Scan()
    {
        try {
            var devices = Devices().Distinct().OrderBy(x => x).ToArray();
            foreach (var combo in new[] { claude, codex }) {
                string value = combo.Text;
                combo.Items.Clear();
                combo.Items.AddRange(devices);
                combo.Text = value;
            }
            if (devices.Length == 1 && claude.Text == "" && codex.Text == "") claude.SelectedIndex = 0;
            status.Text = devices.Length == 0 ? "No boxes found. Check the USB data cables and try Refresh." :
                devices.Length == 1 ? "One box found. Connect the second box and click Refresh." :
                "Select a different USB serial for each agent.";
        } catch (Exception) { status.Text = "USB detection unavailable. Enter the two serials manually."; }
    }
}
