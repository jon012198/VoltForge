// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// The app's own mark, live readings beside every page, heat alerts, and remembering the window.

static class AppMark
{
    // A V whose right arm is a lightning bolt, on a dark tile. Drawn in hundredths, so it fits every size.
    public static void Draw(Graphics g, Rectangle r)
    {
        GraphicsState before = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 100f, r.Height / 100f);
        Color deep = Color.FromArgb(20, 17, 38);
        using (GraphicsPath tile = Theme.Round(new Rectangle(2, 2, 96, 96), 22))
        using (LinearGradientBrush b = Down(0, 100, Color.FromArgb(56, 46, 98), deep))
        using (var edge = new Pen(Color.FromArgb(104, 92, 160), 2.5f)) { g.FillPath(b, tile); g.DrawPath(edge, tile); }
        if (r.Width < 40) { g.TranslateTransform(50, 50); g.ScaleTransform(1.1f, 1.1f); g.TranslateTransform(-50, -50); } // fills more of a small icon
        using (LinearGradientBrush b = Down(10, 92, Color.FromArgb(76, 208, 255), Color.FromArgb(118, 112, 255))) Shape(g, b, 3, 14, 21, 31, 21, 49, 63, 43, 84);
        float[] bolt = { 86, 13, 62, 13, 50, 47, 63, 47, 47, 85, 85, 37, 71, 37 };
        using (var gap = new SolidBrush(Color.FromArgb(33, 28, 60))) Shape(g, gap, 10, bolt);
        using (LinearGradientBrush b = Down(5, 95, Color.FromArgb(255, 226, 120), Color.FromArgb(255, 84, 150)))
        {
            b.InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(255, 230, 130), Color.FromArgb(255, 128, 58), Color.FromArgb(255, 84, 150) }, Positions = new[] { 0f, 0.5f, 1f } };
            Shape(g, b, 3, bolt);
        }
        g.Restore(before);
    }

    static LinearGradientBrush Down(float from, float to, Color a, Color b) { return new LinearGradientBrush(new PointF(0, from), new PointF(0, to), a, b); }

    // The outline in the same color makes the corners round.
    static void Shape(Graphics g, Brush b, float corner, params float[] v)
    {
        using (var p = new GraphicsPath())
        using (var pen = new Pen(b, corner) { LineJoin = LineJoin.Round })
        {
            p.AddPolygon(Enumerable.Range(0, v.Length / 2).Select(i => new PointF(v[2 * i], v[2 * i + 1])).ToArray());
            g.FillPath(b, p);
            g.DrawPath(pen, p);
        }
    }

    // An icon file with one picture per size.
    public static byte[] File_()
    {
        int[] sizes = { 16, 20, 24, 32, 48, 64, 256 };
        var pictures = new List<byte[]>();
        foreach (int s in sizes)
            using (var b = new Bitmap(s, s, PixelFormat.Format32bppArgb))
            using (var m = new MemoryStream())
            {
                using (Graphics g = Graphics.FromImage(b)) Draw(g, new Rectangle(0, 0, s, s));
                b.Save(m, ImageFormat.Png);
                pictures.Add(m.ToArray());
            }
        using (var m = new MemoryStream())
        using (var w = new BinaryWriter(m))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int at = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); // 256 is written as 0
                w.Write((short)1); w.Write((short)32); w.Write(pictures[i].Length); w.Write(at);
                at += pictures[i].Length;
            }
            foreach (byte[] p in pictures) w.Write(p);
            w.Flush();
            return m.ToArray();
        }
    }

    static Icon icon;
    public static Icon Icon { get { return icon ?? (icon = new Icon(new MemoryStream(File_()))); } }
}

class Logo : Card
{
    public Logo() { Height = Ui.S(44); Margin = new Padding(8, 12, 8, 0); AccessibleName = "VoltForge"; AccessibleRole = AccessibleRole.StaticText; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        int s = Ui.S(34);
        AppMark.Draw(e.Graphics, new Rectangle(Ui.S(4), (Height - s) / 2, s, s));
        int x = Ui.S(46);
        TextRenderer.DrawText(e.Graphics, "VoltForge", Ui.F("Segoe UI Semibold", 11f), new Rectangle(x, Ui.S(2), Width - x, Ui.S(21)), Theme.Text, Plain);
        TextRenderer.DrawText(e.Graphics, "All in one for your PC", Ui.F("Segoe UI", 9f), new Rectangle(x, Ui.S(22), Width - x, Ui.S(20)), Theme.Muted, Plain);
    }
}

// A few readings that stay in view on every page.
class LiveStrip : Card
{
    public class Line { public string Name, Value; public State Now; }
    public Line[] Lines = new Line[0];
    public int Rows = 3; // before the first reading, room for the usual three
    public LiveStrip() { Height = Ui.S(16) + Ui.S(26) * 3; Margin = new Padding(8, 4, 8, 6); AccessibleRole = AccessibleRole.StaticText; }

    public void Set(params Line[] lines)
    {
        Lines = lines;
        Rows = lines.Length;
        if (Rows > 0) Height = Ui.S(16) + Ui.S(26) * Rows;
        AccessibleName = "Live: " + string.Join(", ", lines.Select(x => x.Name + " " + x.Value));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Frame(e.Graphics);
        int y = Ui.S(8), row = Ui.S(26), pad = Ui.S(10), dot = Ui.S(9);
        foreach (Line l in Lines)
        {
            StateLook.Mark(e.Graphics, l.Now, pad, y + (row - dot) / 2, dot);
            TextRenderer.DrawText(e.Graphics, l.Name, Ui.F("Segoe UI", 9f), new Rectangle(pad + Ui.S(16), y, Ui.S(44), row), Theme.Muted, Plain | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, l.Value, Ui.F("Segoe UI Semibold", 9f), new Rectangle(pad + Ui.S(56), y, Width - 2 * pad - Ui.S(56), row), Theme.Text, Plain | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            y += row;
        }
    }
}

// The colorful strip at the top of the overview: what this PC is, and whether anything needs attention.
class Banner : Card
{
    public string Title = "", Detail = "", Word = "";
    public State Now;
    public Banner() { Height = Ui.S(78); Margin = new Padding(3, 0, 9, 10); AccessibleRole = AccessibleRole.StaticText; }

    public void Set(string title, string detail, string word, State now)
    {
        Title = title; Detail = detail; Word = word; Now = now;
        AccessibleName = title + ". " + detail + ". " + word;
        Invalidate();
    }

    // "AMD Ryzen 7 9800X3D 8-Core Processor" is mostly filler.
    public static string Short(string name)
    {
        return Regex.Replace(Regex.Replace(name, "\\((R|TM)\\)", ""), "NVIDIA GeForce |^AMD |^Intel |\\s+(\\d+|\\w+)-Core Processor.*| with Radeon.*| CPU @.*| Graphics$", "").Trim();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        Hue h = Theme.For(this);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Theme.Round(r, Ui.S(10)))
        {
            using (var b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), Theme.Mix(Theme.Back, h.A, 0.42f), Theme.Mix(Theme.Back, h.C, 0.42f), 0f)) g.FillPath(b, p);
            using (var pen = new Pen(Theme.Mix(Theme.Back, h.A, 0.7f))) g.DrawPath(pen, p);
        }
        g.SmoothingMode = SmoothingMode.Default;
        int pad = Ui.S(18), w = Word == "" ? 0 : TextRenderer.MeasureText(g, Word, Ui.F("Segoe UI Semibold", 11f), Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + Ui.S(4);
        int room = Width - 2 * pad - w - Ui.S(34);
        TextRenderer.DrawText(g, Title, Ui.F("Segoe UI Semibold", 15f), new Rectangle(pad, Ui.S(12), room, Ui.S(32)), Color.White, Plain);
        TextRenderer.DrawText(g, Detail, Font, new Rectangle(pad, Ui.S(44), room, Ui.S(24)), Color.FromArgb(225, 230, 245), Plain);
        if (w == 0) return;
        TextRenderer.DrawText(g, Word, Ui.F("Segoe UI Semibold", 11f), new Rectangle(Width - pad - w, 0, w, Height), Color.White, Plain | TextFormatFlags.VerticalCenter);
        StateLook.Mark(g, Now, Width - pad - w - Ui.S(22), (Height - Ui.S(14)) / 2, Ui.S(14));
    }
}

partial class MainForm
{
    LiveStrip strip = new LiveStrip();
    Banner banner = new Banner();
    string gpuName = "";
    NotifyIcon tray;
    bool alerts = true;
    Button alertButton;
    readonly Dictionary<string, int> hotFor = new Dictionary<string, int>();
    DateTime lastAlert = DateTime.MinValue;
    int alertCount;
    static string AlertFile { get { return Path.Combine(UserDir, "heat-alerts.txt"); } }
    static string WindowFile { get { return Path.Combine(UserDir, "window.txt"); } }

    void ShowBanner()
    {
        int n = Findings().Count, ignored = AllFindings().Count - n;
        banner.Set(Banner.Short(cpuName) + (gpuName == "" ? "" : "  +  " + Banner.Short(gpuName)), Join(Pc.Brand.Name + " " + model, "BIOS " + biosVersion, ramNow > 0 ? "RAM at " + ramNow : ""),
            n == 0 ? (ignored > 0 ? ignored + " ignored" : "All good") : n + (n == 1 ? " thing to fix" : " things to fix"), n == 0 ? State.Good : Findings().Max(x => x.Level));
    }

    void ShowStrip(Readings r, float? water)
    {
        var l = new List<LiveStrip.Line>();
        int had = strip.Rows;
        bool wet = Shows("strip:water");
        if (r.GpuTemp != null && Shows("strip:gpu")) l.Add(new LiveStrip.Line { Name = "GPU", Value = Degrees(r.GpuTemp) + "  " + Part(r.GpuPower, " W"), Now = gpuTile.Now });
        if (Shows("strip:cpu")) l.Add(new LiveStrip.Line { Name = "CPU", Value = (r.CpuTemp != null ? Degrees(r.CpuTemp) + "  " : "") + Part(r.CpuLoad, "%"), Now = cpuTile.Now });
        if (water != null && wet) l.Add(new LiveStrip.Line { Name = "Water", Value = Degrees(water) + PumpSpeed(r), Now = waterTile.Now });
        if (Shows("strip:vram") || (water == null && wet)) l.Add(new LiveStrip.Line { Name = "VRAM", Value = r.GpuMemory == null ? "--" : r.GpuMemory.Value.ToString("0.0") + " GB", Now = State.None });
        if (Shows("strip:ram")) l.Add(new LiveStrip.Line { Name = "RAM", Value = r.RamUsed == null ? "--" : r.RamUsed.Value.ToString("0.0") + " GB", Now = State.None });
        if (Shows("strip:drive")) l.Add(new LiveStrip.Line { Name = "Drive", Value = Degrees(r.DriveTemp), Now = r.DriveTemp == null ? State.None : r.DriveTemp >= DriveLimit ? State.Hot : r.DriveTemp >= DriveLimit - 5 ? State.Warm : State.Good });
        if (Shows("strip:fans")) l.Add(new LiveStrip.Line { Name = "Fans", Value = r.GpuFan == null ? "--" : Part(r.GpuFan, "%"), Now = State.None });
        if (Shows("strip:cable") && r.Pins != null) { string word; l.Add(new LiveStrip.Line { Name = "Cable", Value = r.Pins.Max(p => p.Amps).ToString("0.0") + " A", Now = PinPanel.Judge(r.Pins, out word) }); }
        strip.Set(l.ToArray());
        if (strip.Rows != had) fitMenu();
    }

    void SetupAlerts()
    {
        alerts = Disk.Word(AlertFile) != "off";
        alertButton = Btn("", ToggleAlerts, false);
        AlertText();
        tips.SetToolTip(alertButton, "While this app is open, even minimized, it beeps and shows a message if a temperature or the GPU power cable goes past its limit.");
    }

    void AlertText() { alertButton.Text = "Heat alerts: " + (alerts ? "On" : "Off"); }

    // Three readings in a row, so one odd reading never sets it off. Then quiet for ten minutes.
    void Alert(List<string> hot)
    {
        hot = hot.Where(h => Shows(AlertId(h))).ToList();
        foreach (string old in hotFor.Keys.Where(k => !hot.Contains(k)).ToArray()) hotFor.Remove(old);
        foreach (string h in hot) { int n; hotFor.TryGetValue(h, out n); hotFor[h] = n + 1; }
        string[] now = hotFor.Where(x => x.Value >= 3).Select(x => x.Key).ToArray();
        if (!alerts || now.Length == 0 || (DateTime.Now - lastAlert).Duration() < TimeSpan.FromMinutes(Prefs.Number("alert-again", 10, AlertAgain))) return;
        lastAlert = DateTime.Now;
        alertCount++;
        if (Testing) return;
        if (Prefs.On("alert-sound", true)) System.Media.SystemSounds.Exclamation.Play();
        trayPage = tempsTab;
        Tray().Visible = true;
        tray.ShowBalloonTip(10000, "Check your PC", string.Join(", ", now) + (now.Length == 1 ? " needs" : " need") + " attention. Open Temps and power to see it.", ToolTipIcon.Warning);
    }

    // The window opens where it was left, at the same size.
    void SaveWindow()
    {
        try
        {
            Rectangle at = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Directory.CreateDirectory(UserDir);
            File.WriteAllText(WindowFile, at.X + " " + at.Y + " " + at.Width + " " + at.Height + " " + Ui.Percent + (WindowState == FormWindowState.Maximized ? " max" : ""));
        }
        catch (Exception) { } // only a convenience
    }

    void LoadWindow()
    {
        try
        {
            if (!File.Exists(WindowFile)) return;
            string[] p = File.ReadAllText(WindowFile).Trim().Split(' ');
            int[] n = p.Take(5).Select(x => int.Parse(x)).ToArray();
            if (n.Length < 5) return;
            Rectangle at = Fit(new Rectangle(n[0], n[1], n[2], n[3]), n[4] == Ui.Percent ? new Size(n[2], n[3]) : Size, Screen.FromRectangle(new Rectangle(n[0], n[1], n[2], n[3])).WorkingArea);
            StartPosition = FormStartPosition.Manual;
            Bounds = at;
            if (p.Length > 5) WindowState = FormWindowState.Maximized;
        }
        catch (Exception) { } // a damaged file only means the usual place
    }

    // Fully on the screen, even when a monitor was unplugged since.
    public static Rectangle Fit(Rectangle at, Size size, Rectangle room)
    {
        int w = Math.Min(size.Width, room.Width), h = Math.Min(size.Height, room.Height);
        return new Rectangle(Math.Max(room.Left, Math.Min(room.Right - w, at.X)), Math.Max(room.Top, Math.Min(room.Bottom - h, at.Y)), w, h);
    }

    static void TestLook(Action<string, bool> check)
    {
        check("window kept on a screen", Fit(new Rectangle(5000, -900, 800, 600), new Size(800, 600), new Rectangle(0, 0, 1920, 1040)) == new Rectangle(1120, 0, 800, 600)
            && Fit(new Rectangle(10, 10, 3000, 2000), new Size(3000, 2000), new Rectangle(0, 0, 1920, 1040)) == new Rectangle(0, 0, 1920, 1040));
        check("short names", Banner.Short("AMD Ryzen 7 9800X3D 8-Core Processor") == "Ryzen 7 9800X3D" && Banner.Short("NVIDIA GeForce RTX 5080") == "RTX 5080" && Banner.Short("AMD Ryzen 7 5700G with Radeon Graphics") == "Ryzen 7 5700G" && Banner.Short("Intel(R) Core(TM) i7-14700K") == "Core i7-14700K");
        check("text on every color is readable", Theme.All.All(h => new[] { h.A, h.B, h.C }.All(c => Theme.Contrast(c, Theme.Ink) >= 4.5 && Theme.Contrast(Color.White, Theme.Mix(Theme.Back, c, 0.42f)) >= 4.5) && Theme.Contrast(h.A, Theme.Back) >= 4.5)
            && Theme.Contrast(Theme.Muted, Theme.Field) >= 4.5 && Theme.Contrast(Theme.Text, Theme.WarnBack) >= 4.5);
        string before = Theme.ColorName;
        var seen = new List<string>();
        for (int i = 0; i <= Theme.All.Length; i++) { Theme.NextColor(); seen.Add(Theme.ColorName); }
        check("every color comes round once", seen.Distinct().Count() == Theme.All.Length + 1 && Theme.ColorName == before);
        Theme.NextColor(); string kept = Theme.ColorName; Theme.Load();
        check("color choice remembered", Theme.ColorName == kept && kept != before);
        while (Theme.ColorName != before) Theme.NextColor();
        using (var i = new Icon(new MemoryStream(AppMark.File_()), 32, 32)) check("app icon made", i.Width == 32);
    }
}
