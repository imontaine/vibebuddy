using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Keep each source pixel intact. A 150% desktop scales the controls, not the captured frame.
sealed class PixelView : PictureBox
{
    public PixelView() { ResizeRedraw = true; }

    internal static Rectangle Destination(Size available, Size source)
    {
        int scale = Math.Max(1, Math.Min(available.Width / source.Width, available.Height / source.Height));
        int w = source.Width * scale, h = source.Height * scale;
        return new Rectangle((available.Width - w) / 2, (available.Height - h) / 2, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image == null) return;
        var dest = Destination(ClientSize, Image.Size);
        // Specify both rectangles even at 1x. DrawImageUnscaled can honor the bitmap's
        // physical DPI and enlarge a 96 DPI source on a 144 DPI display.
        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(Image, dest, 0, 0, Image.Width, Image.Height, GraphicsUnit.Pixel);
    }
}

sealed class AppearanceWindow : Form
{
    internal readonly DeviceCard LeftCard, RightCard;
    readonly Timer clock = new Timer { Interval = 600 };
    readonly CheckBox live;
    public AppearanceWindow(Box claude, Box codex, Library library = null)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Appearance  ·  BuddyPair";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScroll = true;
        BackColor = Color.FromArgb(242, 244, 249);
        ClientSize = new Size(814, 672);
        Font = new Font("Segoe UI", 9.5f);
        ForeColor = DeviceCard.Ink;
        string ico = Path.Combine(Path.GetDirectoryName(Program.Daemon), "vibebuddy.ico");
        if (File.Exists(ico)) Icon = new Icon(ico);
        Controls.Add(new Label { Text = "Appearance", Font = new Font("Segoe UI", 17, FontStyle.Bold),
            Bounds = new Rectangle(17, 11, 370, 40), TextAlign = ContentAlignment.MiddleLeft });
        live = new CheckBox { Text = "Auto-refresh previews", AutoSize = true, Location = new Point(615, 24) };
        Controls.Add(live);
        library = library ?? new Library();
        Controls.Add(LeftCard = new DeviceCard(claude, library, Color.FromArgb(185, 70, 39)) { Location = new Point(20, 60) });
        Controls.Add(RightCard = new DeviceCard(codex, library, Color.FromArgb(54, 76, 185)) { Location = new Point(415, 60) });
        var both = new Button { Text = "Mute both", FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = Color.White, Bounds = new Rectangle(462,14,129,34), Enabled = false,
            Font = new Font("Segoe UI", 9, FontStyle.Bold) };
        both.FlatAppearance.BorderColor = Color.FromArgb(200,207,222);
        Controls.Add(both);
        Action syncMute = delegate {
            both.Enabled = claude.CanMute && codex.CanMute;
            both.Text = claude.Muted && codex.Muted ? "Unmute both" : "Mute both";
            LeftCard.UpdateMute();
            RightCard.UpdateMute();
        };
        both.Click += async delegate {
            bool target = !(claude.Muted && codex.Muted);
            both.Enabled = false;
            await Task.WhenAll(claude.SetMuted(target), codex.SetMuted(target));
            if (!IsDisposed) syncMute();
        };
        clock.Tick += delegate {
            syncMute();
            bool update = WindowState != FormWindowState.Minimized && live.Checked;
            LeftCard.TickStatus(update);
            RightCard.TickStatus(update);
        };
        Shown += delegate {
            syncMute();
            LeftCard.TickStatus(true);
            RightCard.TickStatus(true);
            clock.Start();
        };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (e.CloseReason == CloseReason.UserClosing && (claude.Writing || codex.Writing)) {
                e.Cancel = true;
                WindowState = FormWindowState.Minimized;
            }
        };
        ResumeLayout(true);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitPreviews();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(FitPreviews));
    }

    void FitPreviews()
    {
        if (IsDisposed) return;
        // At lower DPI, make space for the full 320 x 240 framebuffer. At 200% it fits at 2x.
        int scale = Math.Max(1, DeviceDpi / 96);
        int height = Math.Max(240 * scale, (int)Math.Round(186 * DeviceDpi / 96.0));
        int delta = height - LeftCard.Preview.Height;
        if (delta == 0) return;
        SuspendLayout();
        LeftCard.SetPreviewHeight(height);
        RightCard.SetPreviewHeight(height);
        ClientSize = new Size(ClientSize.Width, ClientSize.Height + delta);
        ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) clock.Dispose();
        base.Dispose(disposing);
    }

    public void OpenFor(Box selected)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (!Visible) Show();
        Activate();
        if (selected != null) {
            var card = selected == LeftCard.Box ? LeftCard : RightCard;
            ScrollControlIntoView(card);
            card.Style.Focus();
        }
    }
}

sealed class DeviceCard : Panel
{
    internal static readonly Color Ink = Color.FromArgb(26, 32, 54);
    static readonly Color Muted = Color.FromArgb(83, 95, 119);
    static readonly string[] Styles = { "robot", "korekore" }, Decorations = { "off", "thanksgiving", "christmas" };
    readonly Color accent;
    internal readonly Box Box;
    readonly Library library;
    readonly Label link, previewLabel, note, volumeValue, loading;
    internal readonly ComboBox Style, Decor, Face, Voice;
    internal readonly TrackBar Volume;
    internal readonly CheckBox Mute;
    readonly PixelView shot, avatar;
    internal readonly Panel Preview;
    readonly Button apply, reset, refresh;
    DeviceLook initial;
    Character originalFace, originalVoice;
    bool populating, fetching, online, changed, waiting, firstFrame = true;
    DateTime nextFrame, savedUntil;

    Label Caption(string text, int x, int y, int w, int h, float size, bool bold)
    {
        var label = new Label { Text = text, ForeColor = bold ? Ink : Muted,
            Bounds = new Rectangle(x, y, w, h), Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
            AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        Controls.Add(label);
        return label;
    }
    Button ActionButton(string text, int x, int y, int w, int h, bool primary)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Bounds = new Rectangle(x, y, w, h), BackColor = primary ? accent : Color.FromArgb(239, 242, 248),
            ForeColor = primary ? Color.White : Ink, Font = new Font("Segoe UI", 9, FontStyle.Bold) };
        b.FlatAppearance.BorderSize = 0;
        Controls.Add(b);
        return b;
    }
    ComboBox Picker(string title, int x, int y, int w)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9.5f),
            Bounds = new Rectangle(x,y,w,28),
            AccessibleName = Box.Agent + " " + title, IntegralHeight = false, DropDownHeight = 260 };
        Controls.Add(c);
        return c;
    }

    public DeviceCard(Box box, Library lib, Color color)
    {
        SuspendLayout();
        DoubleBuffered = true;
        Box = box;
        library = lib;
        accent = color;
        Size = new Size(379,592);
        BackColor = Color.White;
        Controls.Add(new Panel { BackColor = accent, Bounds = new Rectangle(0,0,379,4) });
        Caption(box.Agent, 17, 9, 150, 34, 14, true).ForeColor = accent;
        link = Caption("Connecting…", 177, 12, 184, 26, 9, true);
        link.TextAlign = ContentAlignment.MiddleRight;
        Preview = new Panel { Bounds = new Rectangle(18, 49, 343, 186), BackColor = Color.FromArgb(22,23,39) };
        Controls.Add(Preview);
        shot = new PixelView { Dock = DockStyle.Fill, BackColor = Preview.BackColor,
            AccessibleName = box.Agent + " screen preview" };
        Preview.Controls.Add(shot);
        loading = new Label { Dock = DockStyle.Fill, ForeColor = Color.White, BackColor = Preview.BackColor,
            TextAlign = ContentAlignment.MiddleCenter, Text = "Connecting…" };
        Preview.Controls.Add(loading);
        loading.BringToFront();
        previewLabel = Caption("Screen preview",18,240,230,30,9,false);
        refresh = ActionButton("Refresh",269,241,92,28,false);
        refresh.Click += delegate { CaptureScreen(); };

        Caption("Screen style",18,278,160,22,9,true);
        Caption("Decoration",197,278,164,22,9,true);
        Style = Picker("screen style",18,303,164);
        Style.Items.AddRange(new object[]{"Robot","korekore"});
        Decor = Picker("decoration",197,303,164);
        Decor.Items.AddRange(new object[]{"Off","Thanksgiving","Christmas"});
        Style.SelectedIndexChanged += delegate { Edited(); };
        Decor.SelectedIndexChanged += delegate { Edited(); };

        // Leave a gap between each label and the drop-down, even after DPI rounding.
        Caption("Character",18,344,82,25,9,true);
        Caption("Voice",18,382,82,25,9,true);
        Face = Picker("character",107,344,192);
        Voice = Picker("voice",107,382,192);
        Face.DropDownWidth = 240;
        Voice.DropDownWidth = 240;
        foreach (var c in library.Items) Face.Items.Add(c);
        Face.SelectedIndexChanged += delegate {
            if (populating) return;
            var face = Face.SelectedItem as Character;
            PopulateVoices(face, face == originalFace ? originalVoice : null);
            Edited();
        };
        Voice.SelectedIndexChanged += delegate { Edited(); };
        avatar = new PixelView { Bounds = new Rectangle(313,342,48,64),
            BackColor = Color.FromArgb(242,244,249), AccessibleName = "Selected character" };
        Controls.Add(avatar);
        Caption("Volume",18,427,57,28,9,true);
        Volume = new TrackBar { Minimum = 20, Maximum = 100, TickStyle = TickStyle.None, SmallChange = 1,
            LargeChange = 5, AutoSize = false, Bounds = new Rectangle(77,428,119,30), AccessibleName = box.Agent + " volume" };
        Controls.Add(Volume);
        volumeValue = Caption("",198,425,49,30,10,true);
        volumeValue.TextAlign = ContentAlignment.MiddleRight;
        Volume.ValueChanged += delegate { volumeValue.Text = Volume.Value + "%"; Edited(); };
        Mute = new CheckBox { Text = "Mute alerts", AutoCheck = false, Enabled = false, Cursor = Cursors.Hand,
            AccessibleName = box.Agent + " mute alerts", Bounds = new Rectangle(261,426,102,29),
            AccessibleDescription = "Silence agent alerts immediately. The focus timer still sounds." };
        Mute.Click += async delegate {
            Mute.Enabled = false;
            await Box.SetMuted(!Box.Muted);
            if (!IsDisposed) UpdateMute();
        };
        Controls.Add(Mute);
        Controls.Add(new Panel { Bounds = new Rectangle(18,468,343,1), BackColor = Color.FromArgb(222,225,236) });
        note = Caption("",18,476,343,46,9,false);
        reset = ActionButton("Reset",18,532,94,40,false);
        reset.Click += delegate { if (Box.Status.Look != null) LoadLook(Box.Status.Look); };
        apply = ActionButton("Apply to " + box.Agent,123,532,238,40,true);
        apply.Click += delegate { Save(); };
        UpdateControls();
        ResumeLayout();
    }

    internal void SetPreviewHeight(int height)
    {
        int delta = height - Preview.Height;
        SuspendLayout();
        foreach (Control item in Controls)
            if (item.Top >= Preview.Bottom) item.Top += delta;
        Preview.Height = height;
        Height += delta;
        ResumeLayout(true);
    }

    static void ReplaceImage(PictureBox view, Bitmap image)
    {
        var old = view.Image;
        view.Image = image;
        if (old != null) old.Dispose();
    }

    async void Avatar(Character face)
    {
        ReplaceImage(avatar, null);
        if (face == null) { avatar.Visible = false; return; }
        try {
            var bitmap = await Task.Run(() => {
                var look = library.Look(face);
                if (look == null) return null;
                var image = new Bitmap(48,64);
                for (int p = 0; p < 48 * 64; ++p) {
                    int index = (look[40 + p / 2] >> (p % 2 * 4)) & 15;
                    if (index == 0) continue;
                    int rgb = BitConverter.ToUInt16(look, 8 + 2 * index);
                    image.SetPixel(p % 48, p / 48, Color.FromArgb((rgb >> 11) * 255 / 31,
                        ((rgb >> 5) & 63) * 255 / 63, (rgb & 31) * 255 / 31));
                }
                return image;
            });
            if (IsDisposed || Face.SelectedItem != face) { if (bitmap != null) bitmap.Dispose(); return; }
            ReplaceImage(avatar, bitmap);
            avatar.Visible = bitmap != null;
        } catch (Exception) { if (!IsDisposed) avatar.Visible = false; }
    }

    void PopulateVoices(Character face, Character preferred)
    {
        bool previous = populating;
        populating = true;
        Voice.Items.Clear();
        if (face != null) {
            if (!face.StockVoice && face.Pack != null) Voice.Items.Add(face);
            if (face.Id != "robot") foreach (var c in library.Items.Where(x => x.StockVoice)) Voice.Items.Add(c);
            var choice = preferred ?? (face.Id == "custom" ? library.Find(library.CustomVoice) : face);
            if (choice != null && Voice.Items.Contains(choice)) Voice.SelectedItem = choice;
            else if (Voice.Items.Count != 0) Voice.SelectedIndex = 0;
        }
        Avatar(face);
        populating = previous;
    }

    internal void LoadLook(DeviceLook look)
    {
        populating = true;
        initial = look;
        Style.SelectedIndex = Array.IndexOf(Styles, look.Style);
        Decor.SelectedIndex = Array.IndexOf(Decorations, look.Decoration);
        Volume.Value = Math.Min(100, Math.Max(20, look.Volume));
        volumeValue.Text = look.Volume + "%";
        originalFace = library.Find(look.Voice == "builtin" ? "robot" : look.Voice);
        originalVoice = null;
        if (look.Voice == "custom") {
            var record = Library.Metadata(Box.SelectionFile);
            if (record.ContainsKey("id") && (string)record["id"] == "custom" &&
                record.ContainsKey("face") && record.ContainsKey("voice")) {
                originalFace = library.Find(record["face"] as string) ?? originalFace;
                originalVoice = library.Find(record["voice"] as string);
            }
        }
        Face.SelectedItem = originalFace;
        if (originalFace == null) Face.SelectedIndex = -1;
        PopulateVoices(originalFace, originalVoice);
        originalVoice = Voice.SelectedItem as Character;
        populating = changed = false;
        note.ForeColor = Muted;
        note.Text = originalFace == null ? "Current character is on the box only." : "USB  " + Box.Serial;
        UpdateControls();
    }

    internal Changes Pending()
    {
        var edit = new Changes();
        if (initial == null) return edit;
        if (Style.SelectedIndex >= 0 && Styles[Style.SelectedIndex] != initial.Style) edit.Style = Styles[Style.SelectedIndex];
        if (Decor.SelectedIndex >= 0 && Decorations[Decor.SelectedIndex] != initial.Decoration)
            edit.Decoration = Decorations[Decor.SelectedIndex];
        if (initial.Volume >= 20 && Volume.Value != initial.Volume) edit.Volume = Volume.Value;
        if (Face.SelectedItem != originalFace || Voice.SelectedItem != originalVoice) {
            edit.Face = Face.SelectedItem as Character;
            edit.Voice = Voice.SelectedItem as Character;
        }
        return edit;
    }

    void Edited()
    {
        if (populating || initial == null) return;
        var edit = Pending();
        changed = edit.HasChanges;
        savedUntil = DateTime.MinValue;
        note.ForeColor = changed ? accent : Muted;
        note.Text = !changed ? "USB  " + Box.Serial : edit.Face == null ? "Unsaved changes" :
            "Applying will replace the character and voice on " + Box.Agent + ".";
        UpdateControls();
    }

    internal void UpdateMute()
    {
        Mute.Enabled = Box.CanMute;
        Mute.Checked = Box.Muted;
        Mute.ForeColor = Box.Muted ? accent : Ink;
    }

    void UpdateControls()
    {
        bool available = online && !Box.Writing && !waiting;
        Style.Enabled = available && initial != null && initial.Style != null;
        Decor.Enabled = available && initial != null && initial.Decoration != null;
        Face.Enabled = available && Face.Items.Count > 0 && initial != null && initial.Voice != null;
        Voice.Enabled = Face.Enabled && Voice.Items.Count > 1;
        Volume.Enabled = available && initial != null && initial.Volume >= 20;
        reset.Enabled = available && changed;
        apply.Enabled = available && changed && (Face.SelectedItem == originalFace || Voice.SelectedItem != null);
        apply.BackColor = apply.Enabled ? accent : Color.FromArgb(227,231,241);
        apply.Text = Box.Writing ? "Saving…" : "Apply to " + Box.Agent;
        refresh.Enabled = available && !fetching;
    }

    internal void TickStatus(bool live)
    {
        var view = Box.Status;
        var look = view.Look;
        bool wasOnline = online;
        online = view.connected && look != null;
        link.Text = view.state;
        link.ForeColor = online ? Color.FromArgb(23,116,88) : Muted;
        waiting = online && look.Busy;
        if (!online) {
            loading.Text = view.state + "\nConnect " + Box.Agent + " by USB";
            loading.Visible = true;
            if (wasOnline) {
                ReplaceImage(shot, null);
                previewLabel.Text = "Screen preview";
                firstFrame = true;
                initial = null;
                changed = false;
            }
            note.Text = "USB  " + Box.Serial;
        } else if (Box.Writing || waiting) {
            note.Text = waiting ? "Writing to " + Box.Agent + "   " + look.Progress + "%   ·   Keep USB connected" :
                fetching ? "Waiting for the preview to finish…" : "Saving to " + Box.Agent + "…";
        } else {
            if (DateTime.UtcNow > savedUntil && (!wasOnline || initial == null || (!changed &&
                (initial.Style != look.Style || initial.Decoration != look.Decoration ||
                 initial.Volume != look.Volume || initial.Voice != look.Voice)))) LoadLook(look);
            if (!fetching && (firstFrame || (live && DateTime.UtcNow >= nextFrame))) CaptureScreen();
        }
        UpdateControls();
    }

    async void CaptureScreen()
    {
        if (!online || fetching || Box.Writing || waiting || IsDisposed) return;
        firstFrame = false;
        fetching = true;
        UpdateControls();
        loading.Text = "Reading screen…";
        previewLabel.Text = "Reading screen…";
        try {
            var image = await Task.Run(() => Box.Screenshot());
            if (image != null) {
                if (IsDisposed || !online) { image.Dispose(); return; }
                ReplaceImage(shot, image);
                loading.Visible = false;
                previewLabel.Text = "Captured  " + DateTime.Now.ToString("T");
            }
        } catch (Exception) {
            if (!IsDisposed) {
                previewLabel.Text = "Preview unavailable";
                loading.Text = "Click Refresh to try again";
            }
        } finally {
            fetching = false;
            nextFrame = DateTime.UtcNow.AddSeconds(12);
            if (!IsDisposed) UpdateControls();
        }
    }

    async void Save()
    {
        if (!apply.Enabled) return;
        Changes edit = Pending();
        if (!edit.HasChanges) return;
        if (edit.Face != null && MessageBox.Show(FindForm(),
            "Write " + edit.Face.Name + " with " + edit.Voice.Name + " voice to " + Box.Agent + " (" + Box.Serial +
            ")?\n\nThis replaces the pack on this box. Keep USB connected until the transfer finishes. Files on this PC stay unchanged.",
            "Replace character on " + Box.Agent + "?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Box.Writing = true;
        UpdateControls();
        note.Text = "Saving…";
        try {
            var result = await Task.Run(() => Box.Apply(edit, library));
            if (IsDisposed) return;
            LoadLook(result);
            savedUntil = DateTime.UtcNow.AddSeconds(4);
            note.ForeColor = Color.FromArgb(23,116,88);
            note.Text = "Saved to " + Box.Agent;
            firstFrame = true;
        } catch (Exception ex) {
            if (!IsDisposed) {
                note.ForeColor = Color.Firebrick;
                note.Text = ex is IOException || ex is InvalidDataException ? ex.Message :
                    "Could not save. Check the USB connection and retry.";
                Program.Log(Box.Agent + " appearance: " + ex.GetType().Name);
            }
        } finally {
            Box.Writing = false;
            Box.Refresh();
            if (!IsDisposed) UpdateControls();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) {
            if (shot != null) ReplaceImage(shot, null);
            if (avatar != null) ReplaceImage(avatar, null);
        }
        base.Dispose(disposing);
    }
}
