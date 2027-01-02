// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

enum State { None, Good, Warm, Hot }

// Turns sizes meant for 100% display scaling into sizes for this screen.
static class Ui
{
    // Text size in percent, chosen with the A- and A+ buttons.
    public static readonly int[] Sizes = { 100, 125, 150, 175 };
    const int Usual = 125;
    static int percent;
    static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
    static string FilePath { get { return Path.Combine(MainForm.UserDir, "text-size.txt"); } }

    public static int Percent
    {
        get
        {
            if (percent != 0) return percent;
            int saved;
            percent = Usual;
            if (int.TryParse(Disk.Word(FilePath), out saved) && Sizes.Contains(saved)) percent = saved;
            return percent;
        }
    }

    // The next size up or down, or the same one at either end.
    public static int Next(int step)
    {
        return step == 0 ? Usual : Sizes[Math.Max(0, Math.Min(Sizes.Length - 1, Array.IndexOf(Sizes, Percent) + step))];
    }

    // Used the next time the window opens.
    public static void Save(int size)
    {
        Disk.Save(FilePath, size.ToString());
    }

    public static Font F(string name, float size)
    {
        Font f;
        string key = name + size;
        if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new Font(name, size * Percent / 100f);
        return f;
    }

    // Grows with the text size only, for sizes already meant for this screen.
    public static int Z(int v) { return v * Percent / 100; }

    static readonly float Factor = Read();
    static float Read() { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
    public static int S(int v) { return (int)Math.Round(v * Factor * Percent / 100); }
    public static Rectangle R(int x, int y, int w, int h) { return new Rectangle(S(x), S(y), S(w), S(h)); }
}

static class StateLook
{
    // A state is always shown with a shape and a word too, never by colour alone.
    public static Color Of(State s)
    {
        return s == State.Hot ? Color.FromArgb(220, 60, 61) : s == State.Warm ? Color.FromArgb(251, 179, 21) : s == State.Good ? Color.FromArgb(10, 172, 35) : Theme.Muted;
    }

    public static void Mark(Graphics g, State s, int x, int y, int size)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(Of(s)))
        {
            if (s == State.Warm) g.FillPolygon(b, new[] { new Point(x + size / 2, y), new Point(x + size, y + size), new Point(x, y + size) });
            else if (s == State.Hot) g.FillRectangle(b, x, y, size, size);
            else g.FillEllipse(b, x, y, size, size);
        }
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
    }
}

abstract class Card : Control
{
    protected Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Fill;
        Margin = new Padding(3, 3, 9, 9);
    }

    protected const TextFormatFlags Plain = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextFormatFlags.NoPadding;

    protected void Frame(Graphics g)
    {
        g.Clear(Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(8)))
        {
            using (var b = new SolidBrush(Theme.Field)) g.FillPath(b, p);
            using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, p);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }
}

// One big reading.
class Tile : Card
{
    public string Title = "", Value = "--", Detail = "", Word = "";
    public State Now;
    static Font Big { get { return Ui.F("Segoe UI Semibold", 26f); } }
    static Font Small { get { return Ui.F("Segoe UI", 9f); } }

    readonly Hue hue;
    const int Keep = 200; // about five minutes
    readonly List<float> past = new List<float>();

    // The line keeps moving even while the number stays the same.
    public void Add(float? v)
    {
        if (v == null) return;
        past.Add(v.Value);
        if (past.Count > Keep) past.RemoveAt(0);
        Invalidate();
    }

    void DrawPast(Graphics g, Rectangle r)
    {
        if (past.Count < 2 || r.Width < 20) return;
        // At least 15 degrees tall, so tiny changes do not look like big swings.
        float low = past.Min(), high = past.Max(), middle = (low + high) / 2, span = Math.Max(15, high - low);
        PointF[] line = past.Select((v, i) => new PointF(r.Right - (past.Count - 1 - i) * (float)r.Width / (Keep - 1), r.Y + r.Height * (0.5f - (v - middle) / span))).ToArray();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PointF[] area = line.Concat(new[] { new PointF(line.Last().X, r.Bottom), new PointF(line[0].X, r.Bottom) }).ToArray();
        using (var b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), Color.FromArgb(90, hue.A), Color.FromArgb(0, hue.A), 90f)) g.FillPolygon(b, area);
        using (var p = new Pen(hue.A, Ui.S(2)) { LineJoin = LineJoin.Round }) g.DrawLines(p, line);
        PointF end = line.Last();
        int dot = Ui.S(4);
        using (var b = new SolidBrush(hue.A)) g.FillEllipse(b, end.X - dot, end.Y - dot, 2 * dot, 2 * dot);
        g.SmoothingMode = SmoothingMode.Default;
    }

    public Tile(string title, Hue color) { Title = title; hue = color; Height = Ui.S(118); AccessibleRole = AccessibleRole.StaticText; }

    public void Set(string value, State state, string word, string detail)
    {
        if (Value == value && Now == state && Word == word && Detail == detail) return;
        Value = value; Now = state; Word = word; Detail = detail;
        AccessibleName = Title + " " + value + " " + word + " " + detail;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Frame(e.Graphics);
        int pad = Ui.S(14), wide = Width - 2 * pad;
        Theme.Bar(e.Graphics, hue, new Rectangle(pad, 0, wide, Ui.S(3)), false);
        DrawPast(e.Graphics, new Rectangle(pad + Ui.S(82), Ui.S(42), wide - Ui.S(88), Ui.S(38)));
        TextRenderer.DrawText(e.Graphics, Title, Font, new Rectangle(pad, Ui.S(9), wide, Ui.S(22)), hue.A, Plain);
        TextRenderer.DrawText(e.Graphics, Value, Big, new Rectangle(pad - Ui.S(2), Ui.S(32), wide, Ui.S(52)), Theme.Text, Plain);
        if (Word != "")
        {
            int w = TextRenderer.MeasureText(e.Graphics, Word, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + Ui.S(4), x = Width - w - pad;
            TextRenderer.DrawText(e.Graphics, Word, Font, new Rectangle(x, Ui.S(9), w, Ui.S(22)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            StateLook.Mark(e.Graphics, Now, x - Ui.S(17), Ui.S(13), Ui.S(11));
        }
        TextRenderer.DrawText(e.Graphics, Detail, Small, new Rectangle(pad, Ui.S(88), wide, Ui.S(20)), Theme.Muted, Plain);
    }
}
// The six 12 V pins of the graphics card's power cable.
class PinPanel : Card
{
    public const float Limit = 9.5f; // sustained current above this on one pin is where connectors start to overheat
    const float FullBar = 12f;
    public Pin[] Pins;
    public readonly float[] High = new float[6];
    public State Now;
    public string Word = "Waiting for a reading";
    static Font Amps { get { return Ui.F("Segoe UI Semibold", 13f); } }
    static Font Small { get { return Ui.F("Segoe UI", 9f); } }

    public PinPanel() { Height = Ui.S(142); AccessibleRole = AccessibleRole.StaticText; }

    public static State Judge(Pin[] p, out string word)
    {
        word = "No reading. This does not mean the cable is fine.";
        if (p == null) return State.Warm;
        float max = p.Max(x => x.Amps), average = p.Average(x => x.Amps), min = p.Min(x => x.Amps);
        if (max >= Limit) { word = "Too much current on pin " + (Array.FindIndex(p, x => x.Amps == max) + 1) + ". Stop the game and check the cable."; return State.Hot; }
        // At light load small differences mean nothing, so only judge the balance when the card is working.
        if (average >= 2 && (min < average * 0.5f || max > average * 1.5f)) { word = "Uneven. Turn the PC off and reseat the GPU power cable."; return State.Warm; }
        if (max >= 8.5f) { word = "Close to the limit"; return State.Warm; }
        word = average >= 2 ? "Even and within the limit" : "Fine. The real test is during a game.";
        return State.Good;
    }

    public void Set(Pin[] p)
    {
        Pins = p;
        Now = Judge(p, out Word);
        if (p != null) for (int i = 0; i < 6; i++) High[i] = Math.Max(High[i], p[i].Amps);
        AccessibleName = "GPU power cable. " + Word + (p == null ? "" : " " + string.Join(", ", p.Select((x, i) => "pin " + (i + 1) + " " + x.Amps.ToString("0.0") + " amps")));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Frame(g);
        const string title = "GPU power cable";
        string total = Pins == null ? "" : Pins.Sum(x => x.Volts * x.Amps).ToString("0") + " W, " + Pins.Sum(x => x.Amps).ToString("0.0") + " A in total";
        int pad = Ui.S(14), line = Ui.S(22), right = Ui.S(170);
        int after = pad + TextRenderer.MeasureText(g, title, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + Ui.S(18);
        TextRenderer.DrawText(g, title, Font, new Rectangle(pad, Ui.S(9), after, line), Theme.For(this).A, Plain);
        StateLook.Mark(g, Now, after, Ui.S(13), Ui.S(11));
        TextRenderer.DrawText(g, Word, Font, new Rectangle(after + Ui.S(18), Ui.S(9), Math.Max(10, Width - after - Ui.S(18) - right - pad), line), Theme.Text, Plain);
        TextRenderer.DrawText(g, total, Font, new Rectangle(Width - right - pad, Ui.S(9), right, line), Theme.Muted, Plain | TextFormatFlags.Right);
        int gap = Ui.S(18), step = (Width - 2 * pad + gap) / 6, bar = step - gap, top = Ui.S(72), thick = Ui.S(9);
        for (int i = 0; i < 6; i++)
        {
            int x = pad + i * step;
            TextRenderer.DrawText(g, "Pin " + (i + 1), Small, new Rectangle(x, Ui.S(46), Ui.S(46), Ui.S(20)), Theme.Muted, Plain);
            TextRenderer.DrawText(g, Pins == null ? "--" : Pins[i].Amps.ToString("0.0") + " A", Amps, new Rectangle(x + Ui.S(42), Ui.S(40), bar - Ui.S(42), Ui.S(28)), Theme.Text, Plain | TextFormatFlags.Right);
            using (var b = new SolidBrush(Theme.Disabled)) g.FillRectangle(b, x, top, bar, thick);
            if (Pins != null)
            {
                float a = Pins[i].Amps;
                var full = new Rectangle(x, top, Math.Max(2, (int)(bar * Math.Min(a, FullBar) / FullBar)), thick);
                if (a < 8.5f) Theme.Bar(g, Theme.For(this), full, false);
                else using (var b = new SolidBrush(StateLook.Of(a >= Limit ? State.Hot : State.Warm))) g.FillRectangle(b, full);
            }
            int at = x + (int)(bar * Limit / FullBar);
            using (var p = new Pen(Theme.Text, 2)) g.DrawLine(p, at, top - Ui.S(3), at, top + thick + Ui.S(3));
            TextRenderer.DrawText(g, "highest " + High[i].ToString("0.0"), Small, new Rectangle(x, Ui.S(88), bar, Ui.S(20)), Theme.Muted, Plain);
        }
        TextRenderer.DrawText(g, "The line on each bar is the 9.5 A limit.", Small, new Rectangle(pad, Ui.S(114), Width - 2 * pad, Ui.S(20)), Theme.Muted, Plain);
    }
}
class NavButton : Button
{
    public int[] Pages; // more than one when they share a place in the menu
    public bool Selected, Off; // Off: hidden from the menu by the user
    public string Glyph;
    public ColorPage Page;
    static readonly string Icons = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets"; // Windows 11, Windows 10
    bool hover;

    static void Fan(Graphics g, Color c, float x, float y, float r)
    {
        GraphicsState was = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(x, y);
        using (var p = new Pen(c, Math.Max(1.2f, r / 7)))
            for (int i = 0; i < 4; i++) { g.DrawBezier(p, 0, 0, -r * 0.75f, -r * 0.35f, -r * 0.6f, -r * 1.05f, r * 0.05f, -r); g.DrawBezier(p, r * 0.05f, -r, r * 0.55f, -r * 0.95f, r * 0.45f, -r * 0.35f, 0, 0); g.RotateTransform(90); }
        g.Restore(was);
    }

    public NavButton() { Size = new Size(Ui.S(164), Ui.S(32)); Margin = new Padding(8, 1, 8, 1); AccessibleRole = AccessibleRole.PageTab; }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Hue h = Theme.Of(Page.Hue);
        e.Graphics.Clear(Theme.Side);
        if (Selected || hover)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var p = Theme.Round(r, Ui.S(7)))
            using (var b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), Theme.Mix(Theme.Side, h.A, Selected ? 0.42f : 0.18f), Theme.Mix(Theme.Side, h.B, Selected ? 0.14f : 0.06f), 0f)) e.Graphics.FillPath(b, p);
            e.Graphics.SmoothingMode = SmoothingMode.Default;
        }
        if (Selected) Theme.Bar(e.Graphics, h, new Rectangle(0, Height / 4, Ui.S(3), Height / 2), true);
        if (Glyph == "\0") Fan(e.Graphics, h.A, Ui.S(21), Height / 2f, Ui.S(8));
        else TextRenderer.DrawText(e.Graphics, Glyph, Ui.F(Icons, 11f), new Rectangle(Ui.S(9), 0, Ui.S(24), Height), h.A, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Ui.S(36), 0, Width - Ui.S(36), Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues) using (var p = new Pen(h.A)) e.Graphics.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
    }
}

class ScreenInfo
{
    public string Card;
    public int Width, Height, Hz, Best;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Device
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public short SpecVersion, DriverVersion, Size, Extra;
        public int Fields, X, Y, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueType, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public short LogPixels;
        public int Bits, Width, Height, DisplayFlags, Hz, A, B, C, D, E, F, G, H;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string d, uint i, ref Device x, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string d, int m, ref Mode x);

    // In real pixels, also on a screen that Windows stretches the app on.
    public static int RealWidth(string screen)
    {
        var m = new Mode { Size = (short)Marshal.SizeOf(typeof(Mode)) };
        return EnumDisplaySettingsW(screen, -1, ref m) ? m.Width : 0;
    }

    public static List<ScreenInfo> All()
    {
        var list = new List<ScreenInfo>();
        for (uint i = 0; ; i++)
        {
            var d = new Device { Size = Marshal.SizeOf(typeof(Device)) };
            if (!EnumDisplayDevicesW(null, i, ref d, 0)) return list;
            if ((d.Flags & 1) == 0) continue; // not part of the desktop
            var m = new Mode { Size = (short)Marshal.SizeOf(typeof(Mode)) };
            if (!EnumDisplaySettingsW(d.Name, -1, ref m)) continue;
            var s = new ScreenInfo { Card = d.Text, Width = m.Width, Height = m.Height, Hz = m.Hz, Best = m.Hz };
            for (int k = 0; ; k++)
            {
                var q = new Mode { Size = m.Size };
                if (!EnumDisplaySettingsW(d.Name, k, ref q)) break;
                if (q.Width == m.Width && q.Height == m.Height) s.Best = Math.Max(s.Best, q.Hz);
            }
            list.Add(s);
        }
    }
}

class Finding
{
    public State Level;
    public string Title, Why, Button;
    public string Key; // what is remembered when the user ignores it. None for a danger right now, which is always shown
    public Action Do;
}

partial class MainForm
{
    List<NavButton> nav = new List<NavButton>();
    TableLayoutPanel findings = new TableLayoutPanel();
    Label findingsTitle;
    bool ramSlow;
    int ramNow, ramRated, shutdowns;
    DateTime lastShutdown;
    Button worthHide, worthIgnored;
    bool showIgnored;
    List<ScreenInfo> screens = new List<ScreenInfo>();
    List<DateTime> crashes = new List<DateTime>();

    // Problems older than the last time the user chose to clear them are not shown again.
    static DateTime ProblemsSince()
    {
        DateTime month = DateTime.Now.AddDays(-30), t;
        try
        {
            string f = Path.Combine(UserDir, "problems-cleared.txt");
            if (File.Exists(f) && DateTime.TryParse(File.ReadAllText(f).Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out t) && t > month) return t;
        }
        catch (Exception) { }
        return month;
    }

    static void ClearProblems()
    {
        Directory.CreateDirectory(UserDir);
        File.WriteAllText(Path.Combine(UserDir, "problems-cleared.txt"), DateTime.Now.ToString("o"));
    }

    void AskProblems(string help)
    {
        if (Dialog.Show(this, help + "\n\nClear this from the list? It comes back only if it happens again.", true) != DialogResult.Yes) return;
        ClearProblems();
        RefreshAll();
    }

    Control BuildNav()
    {
        var side = new TableLayoutPanel { Dock = DockStyle.Left, Width = Ui.S(180), ColumnCount = 1, RowCount = 5, Tag = "side" };
        side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) side.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        AddNav(list, "", Theme.Blue, 0, 1, 10, 14, 20);
        AddNav(list, "TUNE", Theme.Pink, 16, 8, 2, StressIndex);
        AddNav(list, "YOUR PC", Theme.Teal, 5, 6, 11, 12);
        AddNav(list, "APP", Theme.Gold, SettingsIndex);
        side.Controls.Add(new Logo(), 0, 0);
        side.Controls.Add(list, 0, 1);
        side.Controls.Add(strip, 0, 2);
        themeButton = Btn("Colors: Mix", delegate { Theme.NextColor(); ApplyTheme(); colorPick.SelectedItem = Theme.ColorName; }, false);
        tips.SetToolTip(themeButton, "One color per group of pages, or one color for everything");
        themeButton.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        themeButton.Margin = new Padding(12, 4, 8, 16);
        Button smaller = Btn("A-", delegate { ChangeTextSize(-1); }, false), bigger = Btn("A+", delegate { ChangeTextSize(1); }, false);
        smaller.AutoSizeMode = bigger.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        smaller.AccessibleName = "Smaller text"; bigger.AccessibleName = "Bigger text";
        smaller.Enabled = Ui.Next(-1) != Ui.Percent;
        bigger.Enabled = Ui.Next(1) != Ui.Percent;
        tips.SetToolTip(smaller, "Smaller text (Ctrl and -)");
        tips.SetToolTip(bigger, "Bigger text (Ctrl and +)");
        FlowLayoutPanel size = Row(smaller, bigger);
        size.Margin = new Padding(9, 4, 3, 0);
        side.Controls.Add(size, 0, 3);
        side.Controls.Add(themeButton, 0, 4);
        // In a small window the page names matter more than the readings, and the rows move closer together.
        Func<Control, int> takes = c => c.Height + c.Margin.Vertical;
        fitMenu = delegate
        {
            // Overview and Settings are never off, so there is always something to measure.
            int gap = nav[0].Margin.Vertical, count = nav.Count(b => !b.Off), least = count * (Ui.S(20) + gap);
            Label[] used = navGroups.Where(x => x.Value.Any(b => !b.Off)).Select(x => x.Key).ToArray();
            int room = side.Height - takes(side.GetControlFromPosition(0, 0)) - list.Margin.Vertical - Ui.S(6), titles = used.Sum(l => takes(l));
            bool sizes = Shows("side:size");
            size.Visible = sizes;
            if (sizes) room -= takes(size);
            bool colors = Shows("side:colors") && room - takes(themeButton) >= least; // also on the Customize page
            themeButton.Visible = colors;
            if (colors) room -= takes(themeButton);
            bool named = room - titles >= least; // the group names go when every row is needed
            if (named) room -= titles;
            bool live = strip.Rows > 0 && named && room - takes(strip) >= count * (Ui.S(24) + gap);
            strip.Visible = live;
            if (live) room -= takes(strip);
            int tall = Math.Max(Ui.S(20), Math.Min(Ui.S(32), room / count - gap));
            list.SuspendLayout();
            foreach (Label l in navGroups.Keys) l.Visible = named && used.Contains(l);
            foreach (NavButton b in nav) { b.Height = tall; b.Visible = !b.Off; }
            list.ResumeLayout();
        };
        side.SizeChanged += delegate { fitMenu(); };
        return side;
    }

    readonly Dictionary<Label, List<NavButton>> navGroups = new Dictionary<Label, List<NavButton>>();
    Action fitMenu;
    ToolTip tips = new ToolTip();
    bool reopen;

    // Every size in the window depends on the text size, so the window opens again on the same page.
    void ChangeTextSize(int step)
    {
        int size = Ui.Next(step);
        if (size == Ui.Percent) return;
        if (copying || stressOn || trialNow != null || uvBusy || gpuBusy || driverButtons.Any(b => !b.Enabled)) throw new Exception("Wait until the current job has finished, then change the text size.");
        Ui.Save(size);
        reopen = true;
        Close();
        reopen = IsDisposed || !Visible;
    }

    string ReopenArguments()
    {
        Rectangle at = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        return "--page " + Tabs.SelectedIndex + " --at " + (at.X + at.Width / 2) + " " + (at.Y + at.Height / 2) + (WindowState == FormWindowState.Maximized ? " --max" : "");
    }

    // Puts the window back around the same middle point, fully on that screen.
    void ReadReopenArguments(string[] args)
    {
        int i = Array.IndexOf(args, "--page"), page, x, y;
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out page) && page >= 0 && page < Tabs.TabCount) Tabs.SelectedIndex = page;
        i = Array.IndexOf(args, "--at");
        if (i >= 0 && i + 2 < args.Length && int.TryParse(args[i + 1], out x) && int.TryParse(args[i + 2], out y))
        {
            Rectangle room = Screen.FromPoint(new Point(x, y)).WorkingArea;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(Math.Min(Width, room.Width), Math.Min(Height, room.Height));
            Location = new Point(Math.Max(room.Left, Math.Min(room.Right - Width, x - Width / 2)), Math.Max(room.Top, Math.Min(room.Bottom - Height, y - Height / 2)));
        }
        if (args.Contains("--max")) WindowState = FormWindowState.Maximized;
    }

    // Pictures from the icon font that comes with Windows, by page number.
    // The fan has none there, so 0 means drawn by hand.
    static readonly int[] Glyphs = { 0xE80F, 0xE9D9, 0xEC4A, 0xEEA1, 0xE8CB, 0xE777, 0xE772, 0xE74E, 0xF211, 0xE896, 0xE7FC, 0xE7E8, 0xEDA2, 0xE713, 0xE7BA, 0xE9E9, 0, 0xE7B3, 0xE95E, 0xE9D2, 0xE7F4 };
    // The keys stay the same when pages are added: Ctrl+1 is the first of these, Ctrl+0 the tenth.
    static readonly int[] KeyPages = { 0, 1, 8, 2, 3, 5, 7, 4, 6, 9 };

    void AddNav(FlowLayoutPanel list, string section, Hue hue, params int[] pages)
    {
        var mine = new List<NavButton>();
        if (section != "")
        {
            Label l = Text_(section);
            navGroups[l] = mine;
            l.Font = Ui.F("Segoe UI Semibold", 8f);
            l.Tag = "muted";
            l.Margin = new Padding(14, 14, 3, 4);
            list.Controls.Add(l);
        }
        foreach (int i in pages)
        {
            var page = (ColorPage)Tabs.TabPages[i];
            Family f = FamilyOf(i);
            var b = new NavButton { Page = page, Pages = f == null ? new[] { i } : f.Pages, Glyph = ((char)Glyphs[f == null ? i : f.Icon]).ToString() };
            Action name = delegate { b.Text = f == null ? page.Text : f.Name + string.Concat(f.Pages.Select(p => System.Text.RegularExpressions.Regex.Match(Tabs.TabPages[p].Text, @" \(\d+\)$").Value)); }; // how many there are stays behind it
            name();
            foreach (int p in b.Pages) { ((ColorPage)Tabs.TabPages[p]).Hue = hue; Tabs.TabPages[p].TextChanged += delegate { name(); }; }
            string[] inside = f == null ? new string[0] : f.Pages.Select(p => PageText(p)).ToArray();
            int key = Array.FindIndex(KeyPages, k => b.Pages.Contains(k));
            tips.SetToolTip(b, (string.Join(", ", inside) + (key >= 0 ? (f == null ? "" : ". ") + "Ctrl and " + (key + 1) % 10 : "")).Trim());
            b.Click += delegate
            {
                int go = f != null && f.Last >= 0 && Shows("page:" + f.Last) ? f.Last : b.Pages.FirstOrDefault(p => Shows("page:" + p));
                if (!b.Pages.Contains(Tabs.SelectedIndex)) Tabs.SelectedIndex = b.Pages.Contains(go) ? go : i;
            };
            b.Name = i.ToString();
            nav.Add(b);
            mine.Add(b);
            list.Controls.Add(b);
        }
    }

    // Without the number of things to look at behind it.
    string PageText(int page) { return System.Text.RegularExpressions.Regex.Replace(Tabs.TabPages[page].Text, @" \(\d+\)$", ""); }

    void MarkNav()
    {
        Family now = FamilyOf(Tabs.SelectedIndex);
        if (now != null) now.Last = Tabs.SelectedIndex;
        bool moved = false;
        foreach (NavButton b in nav)
        {
            bool on = b.Pages.Contains(Tabs.SelectedIndex);
            if (b.Selected != on) { b.Selected = on; b.Invalidate(); moved = true; }
        }
        if (moved && themeButton != null && themeButton.Parent != null) themeButton.Parent.Invalidate(true); // the small buttons below the menu wear the color of the page
    }

    // The things worth doing, most important first. Everything is worked out from this PC, nothing is fixed text.
    List<Finding> Findings()
    {
        HashSet<string> off = Ignored();
        return AllFindings().Where(x => x.Key == null || !off.Contains(x.Key)).ToList();
    }

    List<Finding> AllFindings()
    {
        var f = new List<Finding>();
        foreach (DriveView d in diskViews.Where(x => x.Now == State.Hot))
            f.Add(new Finding { Level = State.Hot, Title = "Drive " + d.Letter + " is failing", Why = d.Why, Button = "Open Storage", Do = delegate { Tabs.SelectedTab = storageTab; } });
        if (pumpDown != "")
            f.Add(new Finding { Level = State.Hot, Title = pumpDown + " shows no speed", Why = "It was turning before. Without a pump the CPU overheats fast, so stop your game and check it.", Button = "Open Fans", Do = delegate { Tabs.SelectedTab = fansTab; } });
        if (cardWatch.Now != "")
            f.Add(new Finding { Level = State.Hot, Title = cardWatch.Title, Why = cardWatch.Advice, Button = "Open Temps", Do = delegate { Tabs.SelectedTab = tempsTab; } });
        bool fresh = crashes.Count > 0 && crashes.Max() > DateTime.Now.AddDays(-3);
        Action crashed = delegate
        {
            f.Add(new Finding { Key = KeyOf("crash", crashes.Max().ToString("yyyyMMddHHmm")), Level = fresh ? State.Hot : State.Warm, Title = "The graphics card crashed " + crashes.Count + (crashes.Count == 1 ? " time" : " times") + ", last on " + crashes.Max().ToString("MMM d"), Why = fresh ? "Windows recorded that it stopped responding. Find the cause before tuning anything." : "Not since then. If you fixed the cause, choose What to check and clear this line.", Button = "What to check", Do = delegate { AskProblems(CrashHelp); } });
        };
        if (fresh) crashed();
        else if (crashes.Count == 0 && shutdowns > 0)
            f.Add(new Finding { Key = KeyOf("shutdown", lastShutdown.ToString("yyyyMMddHHmmss")), Level = State.Hot, Title = "The PC turned off without warning " + shutdowns + (shutdowns == 1 ? " time" : " times") + " in 30 days", Why = "Fine if you cut the power yourself. If not, find the cause before tuning anything.", Button = "What to check", Do = delegate { AskProblems(ShutdownHelp); } });
        bool twoCards = !Pc.Laptop && screens.Any(s => !Pc.BuiltInGraphics(s.Card)); // laptops are wired this way on purpose
        foreach (ScreenInfo s in screens.Where(x => twoCards && Pc.BuiltInGraphics(x.Card)))
            f.Add(new Finding { Key = KeyOf("cable", s.Width, s.Height), Level = State.Hot, Title = "Your " + s.Width + " x " + s.Height + " monitor is not on the graphics card", Why = "It uses the slow built-in graphics. Move its cable to the graphics card.", Button = "Display settings", Do = delegate { Open("ms-settings:display"); } });
        bool wifi = missing.Any(x => x.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)), blue = missing.Any(x => x.StartsWith("USB", StringComparison.OrdinalIgnoreCase));
        if (wifi || blue)
            f.Add(new Finding { Key = KeyOf("network", wifi, blue), Level = State.Hot, Title = (wifi && blue ? "Wi-Fi and Bluetooth do" : wifi ? "Wi-Fi does" : "Bluetooth does") + " not work: the driver is missing or failed", Why = "The app can get the right one from Microsoft. It shows the name and size and asks before it downloads.", Button = "Get the driver", Do = delegate { Tabs.SelectedTab = devicesTab; GetDrivers(); } });
        if (newApp != null)
            f.Add(new Finding { Key = KeyOf("app", newApp.Version), Level = State.Good, Title = App.Name + " " + newApp.Version + " is out", Why = "See what is new. It asks before it downloads.", Button = "See", Do = InstallApp });
        if (!Testing && Place.InCloud(Application.StartupPath))
            f.Add(new Finding { Key = "cloud", Level = State.Warm, Title = App.Name + " is in a OneDrive folder", Why = "OneDrive can hold its files while it updates. Move puts it on this PC only, and your shortcuts follow.", Button = "Move", Do = MoveOut });
        if (Pc.Amd && Pawn.Missing)
            f.Add(new Finding { Key = "pawn", Level = State.Warm, Title = "The app cannot read your CPU yet", Why = "Temperatures and the undervolt need the free PawnIO driver. The app shows its name and size and asks first.", Button = "Get the driver", Do = delegate { GetPawn("--temps"); } });
        if (crashes.Count > 0 && !fresh) crashed(); // days without a new one, so what is broken now comes first
        if (IsMyBoard() && VersionNumber(biosVersion) > 0 && VersionNumber(biosVersion) < 13)
            f.Add(new Finding { Key = KeyOf("bios", biosVersion), Level = State.Warm, Title = "Your BIOS is old: " + biosVersion + ", newest is F13 or later", Why = "Do this before EXPO, because an update resets the BIOS settings.", Button = "Update BIOS", Do = delegate { Tabs.SelectedIndex = 5; } });
        if (ramSlow)
            f.Add(new Finding { Key = KeyOf("ram", ramNow, ramRated), Level = State.Warm, Title = "Your RAM runs at " + ramNow + " instead of " + ramRated, Why = "Free speed in games. In the BIOS, turn on " + MemoryProfile + (IsMyBoard() ? ": XMP/EXPO Profile, Profile 1." : "."), Button = "Restart into BIOS", Do = RestartToBios });
        foreach (ScreenInfo s in screens.Where(x => x.Best > x.Hz + 5))
            f.Add(new Finding { Key = KeyOf("hz", s.Width, s.Height, s.Hz), Level = State.Warm, Title = "Your " + s.Width + " x " + s.Height + " monitor runs at " + s.Hz + " Hz but can do " + s.Best, Why = "In Display settings, pick that monitor, then Advanced display.", Button = "Display settings", Do = delegate { Open("ms-settings:display-advanced"); } });
        foreach (DriveView d in diskViews.Where(x => x.Now == State.Warm && x.OldFirmware))
            f.Add(new Finding { Key = KeyOf("firmware", d.Letter, d.Firmware), Level = State.Warm, Title = "Drive " + d.Letter + " needs a firmware update", Why = DriveLink.BadFirmware(d.Model, d.Firmware) + " Copy your files first, then update it with Samsung Magician.", Button = "Get Magician", Do = delegate { Open("https://semiconductor.samsung.com/consumer-storage/support/tools/"); } });
        foreach (DriveView d in diskViews.Where(x => x.Now == State.Warm && !x.OldFirmware))
            f.Add(new Finding { Key = d.Damaged ? KeyOf("drive", d.Letter, d.Word, d.Smart.Errors, d.Smart.Moved) : KeyOf("drive", d.Letter, d.Word), Level = State.Warm, Title = "Drive " + d.Letter + " is " + d.Word.ToLowerInvariant(), Why = d.Why, Button = "Open Storage", Do = delegate { Tabs.SelectedTab = storageTab; } });
        foreach (var d in broken.GroupBy(x => x[0]))
            f.Add(new Finding { Key = KeyOf("device", d.Key, d.First()[1]), Level = State.Warm, Title = d.Key + ": " + d.First()[1], Why = d.First()[2] + ". If everything you plug in works, it can wait.", Button = "Open Drivers", Do = delegate { Tabs.SelectedTab = devicesTab; } });
        return f;
    }

    // Name, problem and what to try, for devices the app has no driver button for.
    List<string[]> broken = new List<string[]>();

    const string CrashHelp = "The graphics card stopped responding, so the PC froze or lost its picture.\n\n" +
        "Check in this order:\n1. With the PC off and unplugged, reseat the card and push its power cable in fully at both ends.\n2. Remove any graphics card overclock or undervolt: GPU tuning, Back to standard.\n" +
        "3. Play with the Temps page open and watch the GPU, its memory and the power pins.\n4. Update the BIOS. If it still happens, set the graphics card slot one PCIe generation lower in the BIOS as a test.\n5. If it still crashes after that, contact the shop or the maker of the card about the warranty.";

    const string ShutdownHelp = "Windows recorded these as sudden power loss, with no error code. That usually means power, a freeze, or someone holding the power button.\n\n" +
        "Check in this order:\n1. Did you do it yourself, for example while working on the PC?\n2. Did the screen go black first? Then suspect the graphics card. With the PC off and unplugged, reseat the card and push its power cable in fully.\n" +
        "3. Watch the temperatures on the Temps page during a game.\n4. Update the BIOS. If it still happens, set the graphics card slot one PCIe generation lower in the BIOS as a test.\n5. Leave EXPO and undervolting until it has been stable for a few days.";

    List<Finding> shown = new List<Finding>();
    void ShowFindings()
    {
        if (Tabs.SelectedIndex == OverviewIndex) Smooth();
        List<Finding> list = Findings(), ignored = AllFindings().Where(x => !list.Any(y => y.Key == x.Key)).ToList();
        bool hidden = Prefs.On("worth-hidden", false);
        int folded = 0, open = list.Count;
        if (hidden) { folded = list.RemoveAll(x => x.Key != null); }
        else if (showIgnored) list.AddRange(ignored);
        if (findings.Tag == null)
        {
            findings.Tag = "card";
            findings.CellPaint += delegate(object o, TableLayoutCellPaintEventArgs e)
            {
                Rectangle r = e.CellBounds;
                if (e.Column == 0 && e.Row < shown.Count) using (var b = new SolidBrush(StateLook.Of(shown[e.Row].Level))) e.Graphics.FillRectangle(b, r.X, r.Y, Ui.S(4), r.Height);
                using (var b = new SolidBrush(Theme.Back)) e.Graphics.FillRectangle(b, r.X, r.Bottom - Ui.S(4), r.Width, Ui.S(4));
            };
        }
        shown = list;
        findings.SuspendLayout();
        foreach (Control c in findings.Controls.Cast<Control>().ToArray()) c.Dispose();
        findings.Controls.Clear();
        findings.RowStyles.Clear();
        findings.RowCount = list.Count;
        for (int i = 0; i < list.Count; i++)
        {
            Finding f = list[i];
            bool off = ignored.Contains(f);
            if (off) f.Level = State.None;
            findings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var mark = new Panel { Size = new Size(Ui.Z(20), Ui.Z(20)), Margin = new Padding(12, Ui.Z(13), 3, 3), AccessibleName = off ? "Ignored" : f.Level == State.Hot ? "Important" : "Worth doing" };
            mark.Paint += delegate(object o, PaintEventArgs e) { StateLook.Mark(e.Graphics, f.Level, 3, 2, Ui.Z(13)); };
            var text = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(3, 5, 3, 9) };
            Label t = Text_(f.Title), w = Text_(f.Why);
            t.Font = Ui.F("Segoe UI Semibold", 10f);
            t.Margin = new Padding(0, 1, 0, 0);
            w.Margin = new Padding(0, 1, 0, 0);
            w.Tag = "muted";
            text.Controls.Add(t, 0, 0);
            text.Controls.Add(w, 0, 1);
            if (off) t.Tag = "muted";
            Button b = Btn(f.Button, f.Do, i == 0 && !off);
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(3, 6, 8, 10);
            findings.Controls.Add(mark, 0, i);
            findings.Controls.Add(text, 1, i);
            findings.Controls.Add(b, 2, i);
            if (f.Key == null) continue;
            // The button goes away with its row, so that waits until the click is over.
            Button skip = Btn(off ? "Bring back" : "Ignore", delegate { BeginInvoke((Action)delegate { Ignore(f, !off); }); }, false);
            skip.Dock = DockStyle.Fill;
            skip.Margin = new Padding(0, 6, 8, 10);
            skip.AccessibleName = skip.Text + ": " + f.Title;
            tips.SetToolTip(skip, off ? "Show it in the list again" : "Do not show this again unless it changes");
            findings.Controls.Add(skip, 3, i);
        }
        findings.Visible = list.Count > 0;
        findingsTitle.Text = folded > 0 ? "Worth fixing (" + folded + " hidden)" : open > 0 ? "Worth fixing, most important first" : ignored.Count > 0 ? "Nothing else needs fixing" : "Nothing needs fixing";
        worthHide.Text = hidden ? "Show list" : "Hide list";
        worthHide.Visible = hidden || open > 0;
        worthIgnored.Text = showIgnored ? "Hide ignored" : "Show ignored (" + ignored.Count + ")";
        worthIgnored.Visible = !hidden && ignored.Count > 0;
        findings.ResumeLayout();
        Theme.Apply(findings);
        ShowBanner();
    }
}
