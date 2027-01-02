// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

// One session over time. Move the mouse over it to read any moment.
// The lines are drawn once and kept as a picture, so following the mouse costs next to nothing.
class SessionChart : Card
{
    public class View_ { public string Name, Unit; public int[] Lines; public string[] Names; public int[] Ink; public bool Zero; }
    public static readonly View_[] Views =
    {
        new View_ { Name = "Temperatures", Unit = "°", Lines = new[] { Session.Gpu, Session.Cpu, Session.Water }, Names = new[] { "GPU", "CPU", "Water" }, Ink = new[] { 0, 1, 2 } },
        new View_ { Name = "FPS", Unit = "", Lines = new[] { Session.Fps, Session.Low }, Names = new[] { "FPS", "Slowest 1%" }, Ink = new[] { 2, 1 }, Zero = true },
        new View_ { Name = "Power", Unit = " W", Lines = new[] { Session.GpuPower, Session.CpuPower }, Names = new[] { "GPU", "CPU" }, Ink = new[] { 0, 1 }, Zero = true },
        new View_ { Name = "Load", Unit = "%", Lines = new[] { Session.GpuLoad, Session.CpuLoad }, Names = new[] { "GPU", "CPU" }, Ink = new[] { 0, 1 }, Zero = true },
        new View_ { Name = "GPU speed", Unit = " MHz", Lines = new[] { Session.Speed }, Names = new[] { "GPU" }, Ink = new[] { 0 } },
        new View_ { Name = "Cable pin", Unit = " A", Lines = new[] { Session.Pin }, Names = new[] { "Highest pin" }, Ink = new[] { 0 }, Zero = true }
    };
    // Extra lines in the box at the mouse, when they are not in the chart already.
    static readonly int[] Also = { Session.Fps, Session.Gpu, Session.GpuPower };
    static readonly string[] AlsoNames = { "FPS", "GPU", "GPU power" }, AlsoUnits = { "", "°", " W" };
    // The same color names as the tiles on Temps, a little deeper: checked to stay apart for color-blind eyes too.
    static readonly Color[] Inks = { Color.FromArgb(0x9B, 0x6B, 0xF2), Color.FromArgb(0xD9, 0x8A, 0x00), Color.FromArgb(0x1C, 0x9F, 0xC4) };
    static readonly float[] Steps = { 0.5f, 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 };

    public string Empty = "Pick a session above to see it here.";
    public int Drawn; // how often the lines were really drawn, for the test
    Session shown;
    View_ view = Views[0];
    int at = -1; // the row under the mouse
    Rectangle plot;
    float low, high;
    Bitmap kept;
    string keptFor = "";

    public SessionChart() { Margin = new Padding(3, 6, 9, 6); AccessibleRole = AccessibleRole.Chart; }
    protected override void Dispose(bool all) { if (all && kept != null) { kept.Dispose(); kept = null; } base.Dispose(all); }

    public void Set(Session s) { shown = s; Fresh(); }
    public void Look(int v) { view = Views[v]; Fresh(); }

    void Fresh()
    {
        at = -1;
        keptFor = "";
        AccessibleName = shown == null ? "No session selected" : view.Name + " over time, " + shown.Game + ". " + string.Join(", ", view.Lines.Select((l, i) => view.Names[i] + " " + Peak(l)));
        Invalidate();
    }

    string Say(float v) { return v.ToString(view.Unit == " A" ? "0.0" : "0") + view.Unit; }
    string Peak(int line) { float? m = shown.Max(line); return m == null ? "not read" : (line == Session.Low ? "down to " : "up to ") + Say(m.Value); }
    float X(int s) { return plot.Left + (float)s * plot.Width / Math.Max(1, shown.Seconds.Last()); }
    float Y(float v) { return plot.Bottom - (v - low) * plot.Height / (high - low); }

    public void Point_(int x)
    {
        int now = -1;
        if (x >= 0 && shown != null && shown.Seconds.Count > 1 && plot.Width > 0)
        {
            int want = (int)((long)(x - plot.Left) * shown.Seconds.Last() / plot.Width), i = shown.Seconds.BinarySearch(want);
            if (i < 0) { i = ~i; if (i >= shown.Seconds.Count || (i > 0 && want - shown.Seconds[i - 1] < shown.Seconds[i] - want)) i--; }
            now = Math.Max(0, i);
        }
        if (now == at) return;
        at = now;
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Point_(plot.Contains(e.Location) ? e.X : -1); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Point_(-1); }

    protected override void OnPaint(PaintEventArgs e)
    {
        string now = Width + " " + Height + " " + Theme.Field.ToArgb() + " " + Theme.Border.ToArgb() + " " + Theme.Text.ToArgb() + " " + Parent.BackColor.ToArgb() + " " + Empty;
        if (kept == null || keptFor != now)
        {
            if (kept != null) kept.Dispose();
            kept = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), e.Graphics);
            using (Graphics g = Graphics.FromImage(kept)) Lines(g);
            keptFor = now;
            Drawn++;
        }
        e.Graphics.DrawImageUnscaled(kept, 0, 0);
        if (at >= 0 && plot.Width >= 50 && at < shown.Seconds.Count) Moment(e.Graphics);
    }

    void Lines(Graphics g)
    {
        Frame(g);
        plot = Rectangle.Empty;
        Font small = Ui.F("Segoe UI", 9f);
        int pad = Ui.S(14), row = Ui.S(20);
        int[] have = shown == null || shown.Seconds.Count < 2 ? new int[0] : Enumerable.Range(0, view.Lines.Length).Where(i => shown.Max(view.Lines[i]) != null).ToArray();
        if (have.Length == 0)
        {
            string say = shown == null || shown.Seconds.Count < 2 ? Empty : view.Name == "FPS" ? "No FPS in this session. They are counted from version 2.5 on, when the app is unlocked." : "This session has no readings for this.";
            TextRenderer.DrawText(g, say, Font, new Rectangle(pad, 0, Width - 2 * pad, Height), Theme.Muted, Plain | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            return;
        }
        int x = pad;
        Func<string, int> wide = s => TextRenderer.MeasureText(g, s, small, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + Ui.S(4);
        bool peaks = have.Sum(i => wide(view.Names[i] + "  " + Peak(view.Lines[i])) + Ui.S(46)) - Ui.S(24) <= Width - 2 * pad; // in a narrow chart only the names
        foreach (int i in have)
        {
            using (var p = new Pen(Inks[view.Ink[i]], Ui.S(3))) g.DrawLine(p, x, Ui.S(18), x + Ui.S(16), Ui.S(18));
            string t = view.Names[i] + (peaks ? "  " + Peak(view.Lines[i]) : "");
            int w = wide(t);
            TextRenderer.DrawText(g, t, small, new Rectangle(x + Ui.S(22), Ui.S(8), w, row), Theme.Text, Plain);
            x += w + Ui.S(46);
        }
        int side = Ui.S(46);
        var room = new Rectangle(pad + side, Ui.S(38), Width - 2 * pad - side, Height - Ui.S(38) - Ui.S(32));
        if (room.Width < 50 || room.Height < 30) return;
        plot = room;
        float least = have.Min(i => shown.Average.Min(r => r[view.Lines[i]]) ?? 0), most = have.Max(i => shown.Average.Max(r => r[view.Lines[i]]) ?? 0);
        if (view.Zero) least = 0;
        float gap = Math.Max(most - least, view.Unit == " A" ? 1 : 4), want = gap / Math.Max(2, plot.Height / Ui.S(38)), step = Steps.First(s => s >= want || s == 5000);
        low = (float)Math.Floor(least / step) * step;
        high = Math.Max(low + step, (float)Math.Ceiling(most / step) * step);
        using (var line = new Pen(Theme.Mix(Theme.Field, Theme.Border, 0.7f)))
            for (int n = 0; low + n * step <= high + step / 10; n++)
            {
                float v = low + n * step;
                g.DrawLine(line, plot.Left, Y(v), plot.Right, Y(v));
                TextRenderer.DrawText(g, v.ToString("0.#") + (view.Unit == " MHz" ? "" : view.Unit), small, new Rectangle(pad - Ui.S(8), (int)Y(v) - row / 2, side, row), Theme.Muted, Plain | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        int end = shown.Seconds.Last();
        int minutes = new[] { 1, 2, 5, 10, 15, 30, 60, 120, 240 }.FirstOrDefault(m => end / 60 / m <= Math.Max(2, plot.Width / Ui.S(90)));
        if (minutes == 0) minutes = 480;
        for (int m = minutes; m * 60 <= end; m += minutes)
        {
            string t = m < 60 ? m + " min" : m % 60 == 0 ? m / 60 + " h" : m / 60 + " h " + m % 60;
            int w = Ui.S(70), left = Math.Min((int)X(m * 60) - w / 2, plot.Right - w);
            TextRenderer.DrawText(g, t, small, new Rectangle(left, plot.Bottom + Ui.S(6), w, row), Theme.Muted, Plain | TextFormatFlags.HorizontalCenter);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (int i in have)
            using (var pen = new Pen(Inks[view.Ink[i]], Ui.S(2)) { LineJoin = LineJoin.Round })
            {
                var part = new List<PointF>();
                Action draw = delegate { if (part.Count > 1) g.DrawLines(pen, part.ToArray()); part.Clear(); };
                for (int k = 0; k < shown.Seconds.Count; k++)
                {
                    float? v = shown.Average[k][view.Lines[i]];
                    if (v == null || (k > 0 && shown.Seconds[k] - shown.Seconds[k - 1] > 6 * Session.Step)) draw(); // a break in the readings is a break in the line
                    if (v != null) part.Add(new PointF(X(shown.Seconds[k]), Y(v.Value)));
                }
                draw();
            }
        g.SmoothingMode = SmoothingMode.Default;
    }

    void Moment(Graphics g)
    {
        Font small = Ui.F("Segoe UI", 9f);
        int row = Ui.S(20), dot = Ui.S(4);
        float x = X(shown.Seconds[at]);
        float?[] r = shown.Average[at];
        using (var p = new Pen(Theme.Muted)) g.DrawLine(p, x, plot.Top, x, plot.Bottom);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var text = new List<string> { shown.Start.AddSeconds(shown.Seconds[at]).ToString("HH:mm") + ", after " + Session.Span(TimeSpan.FromSeconds(shown.Seconds[at])) };
        for (int i = 0; i < view.Lines.Length; i++)
        {
            float? v = r[view.Lines[i]];
            if (v == null) continue;
            using (var ring = new SolidBrush(Theme.Field)) g.FillEllipse(ring, x - dot - 2, Y(v.Value) - dot - 2, 2 * dot + 4, 2 * dot + 4);
            using (var b = new SolidBrush(Inks[view.Ink[i]])) g.FillEllipse(b, x - dot, Y(v.Value) - dot, 2 * dot, 2 * dot);
            text.Add(view.Names[i] + "  " + Say(v.Value));
        }
        for (int i = 0; i < Also.Length; i++) if (!view.Lines.Contains(Also[i]) && r[Also[i]] != null) text.Add(AlsoNames[i] + "  " + r[Also[i]].Value.ToString("0") + AlsoUnits[i]);
        int w = text.Max(t => TextRenderer.MeasureText(g, t, small, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width) + Ui.S(24), h = text.Count * row + Ui.S(14);
        var box = new Rectangle((int)x + Ui.S(12), Math.Max(Ui.S(4), Math.Min(plot.Top, Height - h - Ui.S(4))), w, h);
        if (box.Right > Width - Ui.S(6)) box.X = (int)x - Ui.S(12) - w;
        using (var p = Theme.Round(box, Ui.S(6)))
        {
            using (var b = new SolidBrush(Theme.Side)) g.FillPath(b, p);
            using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, p);
        }
        g.SmoothingMode = SmoothingMode.Default;
        for (int i = 0; i < text.Count; i++) TextRenderer.DrawText(g, text[i], small, new Rectangle(box.X + Ui.S(12), box.Y + Ui.S(7) + i * row, w, row), i == 0 ? Theme.Muted : Theme.Text, Plain);
    }
}
