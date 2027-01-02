// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

class OverlayItem { public string Key, Group, Name, Short, Tiny; } // on the page, in the list style, and in the narrow styles
class OverlayCell { public OverlayItem Is; public string Value; public bool Hot; }

// Draws the overlay, for the window over the game and for the picture on the page.
static class OverlayArt
{
    public const int List = 0, Compact = 1, Line = 2;
    public static readonly Color Back = Color.FromArgb(16, 14, 28);
    static readonly Color Name = Color.FromArgb(180, 185, 210), Hot = Color.FromArgb(255, 120, 120), Trace = Color.FromArgb(255, 150, 90);
    const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

    static Color Ink(string group)
    {
        return group == "FPS" ? Color.FromArgb(255, 150, 90) : group == "GPU" ? Color.FromArgb(186, 156, 255) : group == "CPU" ? Color.FromArgb(246, 190, 74) : Color.FromArgb(96, 200, 232);
    }

    static Font Face(bool bold, float zoom) { return Ui.F(bold ? "Segoe UI Semibold" : "Segoe UI", (float)Math.Round(11 * zoom, 1)); }
    static int Wide(string s, Font f) { return s == "" ? 0 : TextRenderer.MeasureText(s, f, Size.Empty, Flags).Width; }

    // Without a Graphics it only measures. One line goes on in a second one when it gets wider than the room there is.
    public static Size Draw(Graphics g, Rectangle at, List<OverlayCell> cells, float[] trace, int style, float zoom, int room)
    {
        Func<int, int> S = v => Math.Max(1, (int)Math.Round(Ui.S(v) * zoom));
        Font plain = Face(false, zoom), bold = Face(true, zoom);
        int line = TextRenderer.MeasureText("0", bold, Size.Empty, Flags).Height, pad = S(8), x0 = at.X + pad + S(5), y = at.Y + S(6), wide = 0;
        Action<string, Font, int, int, Color> put = delegate(string s, Font f, int x, int top, Color c) { if (g != null && s != "") TextRenderer.DrawText(g, s, f, new Point(x, top), c, Flags); };
        Func<OverlayCell, string> value = c => c.Value + (c.Hot ? " !" : ""); // never by color alone
        var groups = cells.GroupBy(c => c.Is.Group).ToArray();
        bool graph = trace != null && trace.Length > 1;

        if (style == List)
        {
            int name = cells.Count == 0 ? 0 : cells.Max(c => Wide(c.Is.Short, plain)), number = cells.Count == 0 ? 0 : cells.Max(c => Wide(value(c), bold));
            wide = Math.Max(name + S(18) + number, graph ? S(150) : 0);
            int right = g == null ? 0 : at.Right - pad;
            foreach (var p in groups)
            {
                int top = y;
                foreach (OverlayCell c in p)
                {
                    put(c.Is.Short, plain, x0, y, Name);
                    string v = value(c);
                    put(v, bold, right - Wide(v, bold), y, c.Hot ? Hot : Color.White);
                    y += line;
                }
                if (g != null) using (var b = new SolidBrush(Ink(p.Key))) g.FillRectangle(b, at.X, top + S(2), S(3), y - top - S(4));
                y += S(4);
            }
        }
        else
        {
            int label = groups.Length == 0 ? 0 : groups.Max(p => Wide(p.Key, bold)), x = x0;
            foreach (var p in groups)
            {
                if (style == Compact) x = x0;
                else if (x > x0 && x - at.X + Wide(p.Key, bold) + S(9) + p.Sum(c => (c.Is.Tiny == "" ? 0 : Wide(c.Is.Tiny, plain) + S(4)) + Wide(value(c), bold) + S(11)) > room - pad) { x = x0; y += line; }
                put(p.Key, bold, x, y, Ink(p.Key));
                x += (style == Compact ? label : Wide(p.Key, bold)) + S(9);
                foreach (OverlayCell c in p)
                {
                    if (c.Is.Tiny != "") { put(c.Is.Tiny, plain, x, y, Name); x += Wide(c.Is.Tiny, plain) + S(4); }
                    string v = value(c);
                    put(v, bold, x, y, c.Hot ? Hot : Color.White);
                    x += Wide(v, bold) + S(11);
                }
                wide = Math.Max(wide, x - S(11) - x0);
                if (style == Compact) y += line; else x += S(8);
            }
            if (style == Line && groups.Length > 0) y += line;
            if (style == Line && graph)
            {
                if (groups.Length == 0) y += line;
                else if (x - at.X + S(120) > room - pad) { x = x0; y += line; }
                Chart(g, new Rectangle(x, y - line, S(120), line), trace, S(1), null);
                wide = Math.Max(wide, x + S(120) - x0);
                graph = false;
            }
            y += S(2);
        }
        if (graph)
        {
            wide = Math.Max(wide, S(150));
            Chart(g, new Rectangle(x0, y + S(2), (g == null ? wide : at.Right - pad - x0), S(34)), trace, S(1), Face(false, zoom * 0.72f));
            y += S(38);
        }
        return new Size(wide + 2 * pad + S(5), y + S(4) - at.Y);
    }

    // Time per frame. Flat is smooth, a spike is a stutter.
    static void Chart(Graphics g, Rectangle r, float[] ms, int pen, Font small)
    {
        if (g == null || r.Width < 10) return;
        float top = Math.Max(20, ms.Max() * 1.1f);
        using (var b = new SolidBrush(Color.FromArgb(34, 31, 52))) g.FillRectangle(b, r);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = new Pen(Trace, pen * 1.4f) { LineJoin = LineJoin.Round })
            g.DrawLines(p, ms.Select((v, i) => new PointF(r.X + (float)i * (r.Width - 1) / (ms.Length - 1), r.Bottom - 1 - v * (r.Height - 2) / top)).ToArray());
        g.SmoothingMode = SmoothingMode.Default;
        if (small != null) TextRenderer.DrawText(g, "up to " + ms.Max().ToString("0") + " ms", small, new Point(r.X + pen * 3, r.Y + pen), Name, Flags);
    }
}

// A small see-through window on top of the game. It is an ordinary window: nothing goes inside the game.
// Clicks go through it, and it never takes the keyboard.
class OverlayWindow : Form
{
    public List<OverlayCell> Cells = new List<OverlayCell>();
    public float[] Trace;
    public int Style_;
    public float Zoom = 1;
    public int Room = 4000;
    string shown = "";

    public OverlayWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = OverlayArt.Back;
        Opacity = 0.82;
        DoubleBuffered = true;
        Text = App.Name + " overlay";
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    // On top, see-through for the mouse, not in Alt+Tab, never active.
    protected override CreateParams CreateParams { get { CreateParams c = base.CreateParams; c.ExStyle |= 0x8 | 0x20 | 0x80 | 0x80000 | 0x08000000; return c; } }

    public Size Wanted() { return OverlayArt.Draw(null, Rectangle.Empty, Cells, Trace, Style_, Zoom, Room); }

    // Only draws again when a number is different.
    public bool Renew()
    {
        string now = Style_ + " " + Zoom + " " + string.Join("|", Cells.Select(c => c.Is.Key + c.Value + c.Hot)) + (Trace == null ? "" : " " + string.Join(" ", Trace.Select(v => (int)(v * 10))));
        if (now == shown) return false;
        shown = now;
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e) { OverlayArt.Draw(e.Graphics, ClientRectangle, Cells, Trace, Style_, Zoom, Room); }
}

// What the overlay looks like, with example numbers.
class OverlayPreview : Card
{
    public List<OverlayCell> Cells = new List<OverlayCell>();
    public float[] Trace;
    public int Style_, Solid = 82;

    public OverlayPreview() { Height = Ui.S(178); AccessibleName = "What the overlay looks like"; }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Frame(g);
        var r = new Rectangle(Ui.S(8), Ui.S(8), Width - Ui.S(16), Height - Ui.S(16));
        if (r.Width < 20 || r.Height < 20) return;
        using (var b = new LinearGradientBrush(r, Color.FromArgb(58, 92, 122), Color.FromArgb(112, 74, 62), 20f)) g.FillRectangle(b, r); // stands in for a game
        TextRenderer.DrawText(g, "Example numbers", Ui.F("Segoe UI", 9f), new Rectangle(r.X, r.Bottom - Ui.S(24), r.Width - Ui.S(8), Ui.S(20)), Color.White, Plain | TextFormatFlags.Right);
        float zoom = 1;
        int room = r.Width - Ui.S(20);
        Size z = OverlayArt.Draw(null, Rectangle.Empty, Cells, Trace, Style_, zoom, room);
        while (zoom > 0.45f && (z.Width > room || z.Height > r.Height - Ui.S(16))) z = OverlayArt.Draw(null, Rectangle.Empty, Cells, Trace, Style_, zoom -= 0.1f, room);
        var at = new Rectangle(r.X + Ui.S(10), r.Y + Ui.S(8), z.Width, z.Height);
        g.SetClip(r);
        // Text on a half see-through ground needs a picture of its own.
        using (var b = new Bitmap(Math.Max(1, z.Width), Math.Max(1, z.Height), g))
        {
            using (Graphics p = Graphics.FromImage(b)) { p.Clear(OverlayArt.Back); OverlayArt.Draw(p, new Rectangle(Point.Empty, z), Cells, Trace, Style_, zoom, room); }
            using (var a = new System.Drawing.Imaging.ImageAttributes())
            {
                a.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = Solid / 100f });
                g.DrawImage(b, at, 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, a);
            }
        }
        g.ResetClip();
    }
}

// One key for the whole PC, asked from Windows itself. No keyboard is listened to.
class HotKey : NativeWindow, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr w, int id, uint with, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr w, int id);
    readonly Action pressed;
    uint now;
    public HotKey(Action pressed) { this.pressed = pressed; CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); } // a window only for messages

    // 0 is none. False when another program has the key.
    public bool Set(uint key)
    {
        if (key == now) return true;
        if (now != 0) UnregisterHotKey(Handle, 1);
        now = key != 0 && RegisterHotKey(Handle, 1, 0x4006, key) ? key : 0; // Ctrl+Shift, once per press
        return now == key;
    }

    protected override void WndProc(ref Message m) { if (m.Msg == 0x312) pressed(); base.WndProc(ref m); }
    public void Dispose() { Set(0); DestroyHandle(); }
}

partial class MainForm
{
    const int OverlayIndex = 20;
    static OverlayItem Show_(string key, string group, string name, string brief, string tiny) { return new OverlayItem { Key = key, Group = group, Name = name, Short = brief, Tiny = tiny }; }
    static readonly OverlayItem[] OverlayAll =
    {
        Show_("fps", "FPS", "FPS", "FPS", ""), Show_("low", "FPS", "Slowest 1%", "Slowest 1%", "1%"), Show_("ms", "FPS", "Time per frame", "Frame time", ""), Show_("graph", "FPS", "Frame graph", "", ""),
        Show_("gpu", "GPU", "Temperature", "GPU", ""), Show_("vram", "GPU", "Memory temperature", "GPU memory", "mem"), Show_("gpuload", "GPU", "Load", "GPU load", ""), Show_("gpuwatt", "GPU", "Power", "GPU power", ""),
        Show_("gpuclock", "GPU", "Speed", "GPU speed", ""), Show_("gpufan", "GPU", "Fans", "GPU fans", "fan"), Show_("vramused", "GPU", "Memory used", "Memory used", ""), Show_("pin", "GPU", "Cable pin", "Cable pin", "pin"),
        Show_("cpu", "CPU", "Temperature", "CPU", ""), Show_("cpuload", "CPU", "Load", "CPU load", ""), Show_("cpuwatt", "CPU", "Power", "CPU power", ""), Show_("cpuclock", "CPU", "Speed", "CPU speed", ""),
        Show_("water", "PC", "Water", "Water", "water"), Show_("ram", "PC", "PC memory", "PC memory", "RAM"), Show_("time", "PC", "Clock", "Clock", ""), Show_("played", "PC", "Time played", "Played", "played")
    };
    static readonly string[] OverlayGroups = { "FPS", "GPU", "CPU", "PC" }, OverlayGroupNames = { "Frames (needs Unlock)", "Graphics card", "CPU (temperature and power need Unlock)", "Your PC" };
    static readonly string[] Corners = { "Top left", "Top right", "Bottom left", "Bottom right", "Top middle", "Bottom middle" };
    static readonly string[] OverlayStyles = { "List", "Compact", "One line" };
    static readonly int[] OverlaySizes = { 80, 90, 100, 115, 130, 160 }, OverlaySolid = { 50, 65, 82, 100 };
    static readonly string[] OverlaySolidNames = { "Very see-through", "See-through", "Usual", "Solid" };
    static readonly string[] OverlayKeyNames = { "None", "Ctrl+Shift+F9", "Ctrl+Shift+F10", "Ctrl+Shift+F11" };
    const string OverlaySmall = "fps,gpu,cpu", OverlayUsual = "fps,low,gpu,gpuwatt,cpu";

    TabPage overlayTab;
    Button overlayButton, overlayUnlock;
    Label overlayStatus;
    ThemedButton[] overlayPicks;
    OverlayPreview overlayLook = new OverlayPreview();
    OverlayWindow overlay;
    HotKey overlayKey;
    bool overlayAway, overlayKeyTaken; // put away with the key; the key belongs to another program
    DateTime overlayPreview, framesUsed, framesTried;
    readonly Timer overlayTimer = new Timer { Interval = 1000 };

    static bool OverlayOn { get { return Prefs.On("overlay", false); } }
    static HashSet<string> OverlayItems
    {
        get
        {
            string w = Prefs.Word("overlay-items");
            var s = new HashSet<string>((w == "" ? OverlayUsual : w).Split(',').Where(k => OverlayAll.Any(x => x.Key == k)));
            return s.Count > 0 ? s : new HashSet<string>(OverlayUsual.Split(','));
        }
    }
    static int OverlayStyle { get { return Prefs.Number("overlay-style", 0, new[] { 0, 1, 2 }); } }
    static int OverlayOpaque { get { return Prefs.Number("overlay-solid", 82, OverlaySolid); } }

    ComboBox OverlayPick(string name, string key, string[] words, int now, Func<int, string> save)
    {
        ComboBox c = Pick(name, words, now, delegate(int i) { Prefs.Set(key, save(i)); OverlayShow(); });
        c.Width = Ui.Z(190);
        return c;
    }

    TabPage OverlayPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Overlay", out g);
        g.AutoScroll = true;
        overlayStatus = Text_("");
        overlayStatus.Tag = "accent";
        Add(g, overlayStatus, false);
        Add(g, overlayLook, false);

        Add(g, Heading("On top of your game"), false);
        overlayButton = Btn("", delegate { Prefs.Set("overlay", !OverlayOn); overlayAway = false; OverlayShow(); }, false);
        Setting(g, "Overlay", "Shows while a game fills the screen. Use borderless mode: a true full screen game can cover it. Clicks go through it.", overlayButton);
        Setting(g, "Show or hide it in the game", "This key works while you play, as long as the overlay is on.", OverlayPick("Key to show or hide the overlay", "overlay-key", OverlayKeyNames, OverlayKeyNow, i => i.ToString()));
        Setting(g, "Style", "List is easiest to read. Compact has one line for each part. One line is a bar.", OverlayPick("Overlay style", "overlay-style", OverlayStyles, OverlayStyle, i => i.ToString()));
        Setting(g, "Place", "Where it sits.", OverlayPick("Place", "overlay-corner", Corners, OverlayCorner, i => i.ToString()));
        Setting(g, "Screen", "On the other screen it also works with full screen games, and covers nothing.", OverlayPick("Overlay screen", "overlay-other", new[] { "With the game", "Other screen" }, Prefs.On("overlay-other", false) ? 1 : 0, i => i == 1 ? "on" : "off"));
        Setting(g, "Size", "How big the text is.", OverlayPick("Overlay size", "overlay-size", OverlaySizes.Select(x => x + "%").ToArray(), Array.IndexOf(OverlaySizes, Prefs.Number("overlay-size", 100, OverlaySizes)), i => OverlaySizes[i].ToString()));
        Setting(g, "Background", "How much of the game you see through it.", OverlayPick("Overlay background", "overlay-solid", OverlaySolidNames, Array.IndexOf(OverlaySolid, OverlayOpaque), i => OverlaySolid[i].ToString()));
        FlowLayoutPanel run = Row(Btn("Show it here for 10 seconds", delegate { overlayPreview = DateTime.Now.AddSeconds(10); tempsOpened = true; OverlayTick(); }, false));
        if (!Sys.IsAdmin()) { overlayUnlock = Btn("Unlock frames and CPU", delegate { Unlock("--overlay"); }, true); run.Controls.Add(overlayUnlock); }
        Add(g, run, false);

        Add(g, Heading("What it shows"), false);
        Label quick = Text_("Quick choice:");
        quick.Margin = new Padding(3, 11, 3, 3);
        Add(g, Row(quick, Btn("Small", delegate { OverlaySet(OverlaySmall.Split(',')); }, false), Btn("Usual", delegate { OverlaySet(OverlayUsual.Split(',')); }, false), Btn("Everything", delegate { OverlaySet(OverlayAll.Select(x => x.Key)); }, false)), false);
        overlayPicks = OverlayAll.Select(x => (ThemedButton)Btn(x.Name, delegate
        {
            HashSet<string> now = OverlayItems;
            if (now.Contains(x.Key)) { if (now.Count == 1) throw new Exception("Keep at least one."); now.Remove(x.Key); } else now.Add(x.Key);
            OverlaySet(now);
        }, false)).ToArray();
        for (int i = 0; i < OverlayGroups.Length; i++)
        {
            Add(g, Text_(OverlayGroupNames[i]), false);
            Add(g, Row(overlayPicks.Where((b, k) => OverlayAll[k].Group == OverlayGroups[i]).ToArray()), false);
        }
        Add(g, new Label(), true);

        overlayKey = new HotKey(delegate { if (!OverlayOn) return; overlayAway = !overlayAway; OverlayTick(); OverlaySay(); });
        overlayTimer.Tick += delegate { OverlayTick(); };
        overlayTimer.Start();
        FormClosed += delegate { overlayTimer.Stop(); overlayKey.Dispose(); if (overlay != null) overlay.Dispose(); Frames.Stop(); };
        OverlayShow();
        return p;
    }

    static int OverlayKeyNow { get { return Prefs.Number("overlay-key", 2, new[] { 0, 1, 2, 3 }); } }
    static int OverlayCorner { get { return Prefs.Number("overlay-corner", 0, new[] { 0, 1, 2, 3, 4, 5 }); } }

    void OverlaySet(IEnumerable<string> keys)
    {
        string[] want = keys.ToArray();
        Prefs.Set("overlay-items", string.Join(",", OverlayAll.Select(x => x.Key).Where(want.Contains)));
        OverlayShow();
    }

    void OverlayShow()
    {
        bool on = OverlayOn;
        overlayButton.Text = on ? "On" : "Off";
        ((ThemedButton)overlayButton).Primary = on;
        overlayButton.Invalidate();
        HashSet<string> items = OverlayItems;
        for (int i = 0; i < overlayPicks.Length; i++)
        {
            bool yes = items.Contains(OverlayAll[i].Key);
            overlayPicks[i].AccessibleName = OverlayAll[i].Group + " " + OverlayAll[i].Name + (yes ? ", shown" : ", not shown");
            if (overlayPicks[i].Primary != yes) { overlayPicks[i].Primary = yes; overlayPicks[i].Invalidate(); }
        }
        overlayKeyTaken = !Testing && !overlayKey.Set(on && OverlayKeyNow > 0 ? (uint)(0x77 + OverlayKeyNow) : 0);
        overlayLook.Cells = OverlayCells(Sample, 31, new FpsNow { Average = 141.6f, Low = 97 }, new DateTime(2027, 1, 1, 20, 41, 0), TimeSpan.FromMinutes(72));
        overlayLook.Trace = items.Contains("graph") ? Enumerable.Range(0, 100).Select(i => 7 + 0.6f * (float)Math.Sin(i * 1.7) + (i == 62 ? 9 : 0)).ToArray() : null;
        overlayLook.Style_ = OverlayStyle;
        overlayLook.Solid = OverlayOpaque;
        overlayLook.Invalidate();
        FpsNeeded();
        OverlaySay();
        if (!Testing && overlay != null && overlay.Visible) OverlayTick();
    }

    static readonly Readings Sample = new Readings { GpuTemp = 62, GpuMemoryTemp = 74, GpuLoad = 98, GpuPower = 310, GpuClock = 2820, GpuFan = 52, GpuMemory = 9.8f, CpuTemp = 58, CpuLoad = 34, CpuPower = 78, CpuClock = 5210, RamUsed = 17.4f, Pins = new[] { new Pin { Volts = 12, Amps = 7.4f } } };

    void OverlaySay()
    {
        string key = OverlayKeyNames[OverlayKeyNow];
        string s = !OverlayOn ? "Off. Turn it on to see FPS and temperatures while you play."
            : overlayAway ? "Put away. Press " + key + " to bring it back."
            : !Sys.IsAdmin() ? "On, but without FPS: Windows only lets administrators count frames. Unlock to add them."
            : Frames.Problem != "" ? Frames.Problem
            : overlayKeyTaken ? "On. Another program already uses " + key + ", so pick another key below."
            : "On. It appears when a game fills the screen." + (OverlayKeyNow > 0 ? " " + key + " hides it and brings it back." : "");
        if (overlayStatus.Text != s) overlayStatus.Text = s;
    }

    // Counting costs a little, so it only runs when something uses it.
    bool FpsWanted { get { return !Testing && Sys.IsAdmin() && (OverlayOn || trialNow != null || Prefs.On("record", true)); } }
    void FpsNeeded() { if (!FpsWanted) Frames.Stop(); }

    // And only in a game: on the desktop it stops after half a minute.
    void FpsTick(string game)
    {
        DateTime now = DateTime.Now;
        if (!FpsWanted || (game == null && now - framesUsed > TimeSpan.FromSeconds(30))) { Frames.Stop(); return; }
        if (game == null) return;
        framesUsed = now;
        if (!Frames.On && now - framesTried > TimeSpan.FromSeconds(30)) { framesTried = now; if (Frames.Start()) framesTried = DateTime.MinValue; OverlaySay(); }
        Frames.Watch(Foreground.Id);
    }

    void OverlayTick()
    {
        if (Testing) return;
        bool preview = DateTime.Now < overlayPreview;
        string game = Foreground.Game();
        FpsTick(game);
        if ((game == null || !OverlayOn || overlayAway) && !preview) { if (overlay != null && overlay.Visible) overlay.Hide(); return; }
        if (overlay == null) overlay = new OverlayWindow();
        FpsNow f = game == null ? null : Frames.Now();
        overlay.Cells = OverlayCells(lastReadings, lastReadings == null ? null : Board(lastReadings, waterKey), f, DateTime.Now, recorder.Active ? DateTime.Now - recorder.Start : (TimeSpan?)null);
        overlay.Trace = f != null && OverlayItems.Contains("graph") ? f.Trace : null;
        if (overlay.Cells.Count == 0 && overlay.Trace == null) { overlay.Hide(); return; }
        Rectangle on = game == null ? Screen.FromControl(this).Bounds : Foreground.Screen_;
        if (game != null && Prefs.On("overlay-other", false)) { Screen o = Screen.AllScreens.FirstOrDefault(s => s.Bounds != on); if (o != null) on = o.Bounds; }
        PlaceOverlay(on);
        bool fresh = overlay.Renew();
        if (!overlay.Visible) { overlay.Show(); if (!fresh) overlay.Invalidate(); }
    }

    void PlaceOverlay(Rectangle s)
    {
        overlay.Zoom = Prefs.Number("overlay-size", 100, OverlaySizes) / 100f;
        bool same = overlay.Style_ == OverlayStyle;
        overlay.Style_ = OverlayStyle;
        double solid = OverlayOpaque / 100.0;
        if (Math.Abs(overlay.Opacity - solid) > 0.01) overlay.Opacity = solid;
        overlay.Room = s.Width - Ui.S(20);
        Size z = overlay.Wanted();
        if (same && overlay.Visible && z.Width < overlay.Width && overlay.Width - z.Width < Ui.S(26) && z.Height == overlay.Height) z.Width = overlay.Width; // does not twitch with every digit
        int c = OverlayCorner, gap = Ui.S(10);
        z = new Size(Math.Min(z.Width, s.Width - 2 * gap), Math.Min(z.Height, s.Height - 2 * gap));
        bool bottom = c == 2 || c == 3 || c == 5;
        var at = new Rectangle(c >= 4 ? s.Left + (s.Width - z.Width) / 2 : c % 2 == 0 ? s.Left + gap : s.Right - gap - z.Width, bottom ? s.Bottom - gap - z.Height : s.Top + gap, z.Width, z.Height);
        if (overlay.Bounds != at) { overlay.Bounds = at; overlay.Invalidate(); }
    }

    static List<OverlayCell> OverlayCells(Readings r, float? water, FpsNow f, DateTime now, TimeSpan? played)
    {
        var l = new List<OverlayCell>();
        HashSet<string> want = OverlayItems;
        Action<string, string, bool> put = delegate(string key, string text, bool hot) { if (want.Contains(key)) l.Add(new OverlayCell { Is = OverlayAll.First(x => x.Key == key), Value = text, Hot = hot }); };
        Action<string, float?, string, string, bool> add = delegate(string key, float? v, string format, string unit, bool hot) { if (v != null) put(key, v.Value.ToString(format) + unit, hot); };
        if (f != null) { add("fps", f.Average, "0", "", false); add("low", f.Low, "0", "", false); if (f.Average > 0) add("ms", 1000 / f.Average, "0.0", " ms", false); }
        if (r != null)
        {
            float? pin = r.Pins == null || r.Pins.Length == 0 ? (float?)null : r.Pins.Max(x => x.Amps);
            add("gpu", r.GpuTemp, "0", "°", r.GpuTemp >= GpuLimit);
            add("vram", r.GpuMemoryTemp, "0", "°", r.GpuMemoryTemp >= MemoryLimit);
            add("gpuload", r.GpuLoad, "0", "%", false);
            add("gpuwatt", r.GpuPower, "0", " W", false);
            add("gpuclock", r.GpuClock, "0", " MHz", false);
            add("gpufan", r.GpuFan, "0", "%", false);
            add("vramused", r.GpuMemory, "0.0", " GB", false);
            add("pin", pin, "0.0", " A", pin > PinPanel.Limit);
            add("cpu", r.CpuTemp, "0", "°", r.CpuTemp >= CpuLimit);
            add("cpuload", r.CpuLoad, "0", "%", false);
            add("cpuwatt", r.CpuPower, "0", " W", false);
            add("cpuclock", r.CpuClock, "0", " MHz", false);
            add("water", water, "0", "°", water >= WaterLimit);
            add("ram", r.RamUsed, "0.0", " GB", false);
        }
        if (l.Count > 0 || r != null) put("time", now.ToString("HH:mm"), false);
        if (played != null) put("played", Session.Span(played.Value), false);
        return l;
    }

    void TestOverlay(string dir, Action<string, bool> check)
    {
        Tabs.SelectedTab = overlayTab; SetTab(OverlayIndex, 0);
        DateTime now = new DateTime(2027, 1, 1, 20, 41, 0);
        var r = new Readings { GpuTemp = 88, GpuPower = 310, CpuTemp = 61, GpuMemoryTemp = 80 };
        var fps = new FpsNow { Average = 141.6f, Low = 97 };
        Func<FpsNow, List<OverlayCell>> cells = f => OverlayCells(r, 34, f, now, null);
        Func<string, ThemedButton> pick = key => overlayPicks[Array.FindIndex(OverlayAll, x => x.Key == key)];
        List<OverlayCell> l = cells(fps);
        check("overlay shows what was picked: " + string.Join(", ", l.Select(x => x.Is.Short + " " + x.Value)), l.Count == 5 && l[0].Value == "142" && l[2].Hot && !l[4].Hot);
        SetTab(OverlayIndex, 1);
        pick("water").PerformClick(); pick("fps").PerformClick();
        check("picks are kept", cells(fps).Any(x => x.Is.Key == "water") && !cells(fps).Any(x => x.Is.Key == "fps") && pick("water").Primary && !pick("fps").Primary);
        pick("fps").PerformClick();
        check("without administrator rights there is simply no FPS", !cells(null).Any(x => x.Is.Group == "FPS"));
        Shot(this, Path.Combine(dir, "overlay-picks.png"));
        OverlaySet(OverlayAll.Select(x => x.Key));
        check("everything: " + overlayLook.Cells.Count, overlayLook.Cells.Count == OverlayAll.Length - 1 && overlayLook.Trace != null);
        Prefs.Set("overlay-items", "nonsense"); check("a nonsense list means the usual ones", cells(fps).Count == 5);
        // Drawn without ever being on the screen.
        foreach (string items in new[] { OverlaySmall, OverlayUsual, string.Join(",", OverlayAll.Select(x => x.Key)) })
            for (int style = 0; style < 3; style++)
                using (var o = new OverlayWindow())
                {
                    OverlaySet(items.Split(','));
                    Prefs.Set("overlay-style", style.ToString());
                    var hot = new Readings { GpuTemp = 88, GpuMemoryTemp = 74, GpuLoad = 98, GpuPower = 310, GpuClock = 2820, GpuFan = 52, GpuMemory = 9.8f, CpuTemp = 58, CpuLoad = 34, CpuPower = 78, CpuClock = 5210, RamUsed = 17.4f, Pins = Sample.Pins };
                    o.Cells = OverlayCells(hot, 34, fps, now, TimeSpan.FromMinutes(72));
                    OverlayShow();
                    o.Trace = overlayLook.Trace;
                    overlay = o;
                    var screen = new Rectangle(1920, 0, 2560, 1440);
                    var outside = new List<string>();
                    foreach (int c in Enumerable.Range(0, Corners.Length)) { Prefs.Set("overlay-corner", c.ToString()); PlaceOverlay(screen); if (!screen.Contains(o.Bounds)) outside.Add(Corners[c]); }
                    check("overlay " + OverlayStyles[style] + " with " + o.Cells.Count + " items fits: " + o.Size + string.Join(", ", outside), outside.Count == 0 && o.Width > 40 && o.Height > 15 && o.Width >= o.Wanted().Width);
                    check("it only draws when something changed", o.Renew() && !o.Renew());
                    using (var b = new Bitmap(o.Width, o.Height)) { o.CreateControl(); o.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(dir, "overlay-window-" + style + "-" + o.Cells.Count + ".png")); }
                    overlay = null;
                }
        Prefs.Set("overlay-corner", "0"); Prefs.Set("overlay-style", "0");
        OverlaySet((OverlayUsual + ",graph,gpuload,vram").Split(','));
        SetTab(OverlayIndex, 0);
        Shot(this, Path.Combine(dir, "overlay.png"));
        OverlaySet(OverlayUsual.Split(','));
    }
}
