// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// A small see-through window on top of the game. It is an ordinary window: nothing goes inside the game.
// Clicks go through it, and it never takes the keyboard.
class OverlayWindow : Form
{
    public List<string[]> Lines = new List<string[]>(); // name, value, "hot" when over its limit
    public float Zoom = 1;

    public OverlayWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(16, 14, 28);
        Opacity = 0.82;
        DoubleBuffered = true;
        Text = App.Name + " overlay";
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    // On top, see-through for the mouse, not in Alt+Tab, never active.
    protected override CreateParams CreateParams { get { CreateParams c = base.CreateParams; c.ExStyle |= 0x8 | 0x20 | 0x80 | 0x80000 | 0x08000000; return c; } }

    Font Face(bool bold) { return Ui.F(bold ? "Segoe UI Semibold" : "Segoe UI", 11f * Zoom); }

    public Size Wanted()
    {
        int name = 0, value = 0, line = TextRenderer.MeasureText("0", Face(true)).Height;
        foreach (string[] l in Lines) { name = Math.Max(name, TextRenderer.MeasureText(l[0], Face(false)).Width); value = Math.Max(value, TextRenderer.MeasureText(l[1], Face(true)).Width); }
        return new Size(name + value + Ui.S(26), Lines.Count * line + Ui.S(12));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int line = TextRenderer.MeasureText("0", Face(true)).Height, y = Ui.S(6), pad = Ui.S(8);
        using (var b = new SolidBrush(Color.FromArgb(255, 128, 58))) e.Graphics.FillRectangle(b, 0, 0, Ui.S(3), Height);
        foreach (string[] l in Lines)
        {
            TextRenderer.DrawText(e.Graphics, l[0], Face(false), new Rectangle(pad, y, Width, line), Color.FromArgb(180, 185, 210), TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, l[1], Face(true), new Rectangle(0, y, Width - Ui.S(6), line), l[2] == "hot" ? Color.FromArgb(255, 110, 110) : Color.White, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            y += line;
        }
    }
}

partial class MainForm
{
    const int OverlayIndex = 20;
    static readonly string[] OverlayKeys = { "fps", "low", "gpu", "vram", "gpuwatt", "cpu", "water", "pin", "vramused" };
    static readonly string[] OverlayNames = { "FPS", "Slowest 1%", "GPU", "GPU memory", "GPU power", "CPU", "Water", "Cable pin", "Memory used" };
    static readonly string[] Corners = { "Top left", "Top right", "Bottom left", "Bottom right" };
    static readonly int[] OverlaySizes = { 80, 100, 130, 160 };
    TabPage overlayTab;
    Button overlayButton, overlayUnlock;
    Label overlayStatus;
    ThemedButton[] overlayPicks;
    OverlayWindow overlay;
    DateTime overlayPreview;
    readonly Timer overlayTimer = new Timer { Interval = 1000 };

    static bool OverlayOn { get { return Prefs.On("overlay", false); } }
    static string[] OverlayItems { get { string w = Prefs.Word("overlay-items"); return (w == "" ? "fps,low,gpu,gpuwatt,cpu" : w).Split(','); } }

    TabPage OverlayPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Overlay and phone", out g);
        g.AutoScroll = true;
        Add(g, Heading("On top of your game"), false);
        overlayStatus = Text_("");
        overlayStatus.Tag = "accent";
        Add(g, overlayStatus, false);
        overlayButton = Btn("", delegate { Prefs.Set("overlay", !OverlayOn); OverlayShow(); }, false);
        Setting(g, "Overlay", "Shows in a corner while a game fills the screen. Use borderless mode: a true full screen game can cover it. Clicks go through it.", overlayButton);
        Setting(g, "Corner", "Where it sits.", Pick("Corner", Corners.Cast<object>().ToArray(), Prefs.Number("overlay-corner", 0, new[] { 0, 1, 2, 3 }), delegate(int i) { Prefs.Set("overlay-corner", i.ToString()); }));
        Setting(g, "Size", "How big the text is.", Pick("Overlay size", OverlaySizes.Select(x => (object)(x + "%")).ToArray(), Array.IndexOf(OverlaySizes, Prefs.Number("overlay-size", 100, OverlaySizes)), delegate(int i) { Prefs.Set("overlay-size", OverlaySizes[i].ToString()); }));
        overlayPicks = OverlayKeys.Select((k, i) => (ThemedButton)Btn(OverlayNames[i], delegate
        {
            List<string> now = OverlayItems.ToList();
            if (now.Contains(k)) { if (now.Count == 1) throw new Exception("Keep at least one."); now.Remove(k); } else now.Add(k);
            Prefs.Set("overlay-items", string.Join(",", OverlayKeys.Where(x => now.Contains(x))));
            OverlayShow();
        }, false)).ToArray();
        Add(g, Text_("What it shows:"), false);
        Add(g, Row(overlayPicks), false);
        FlowLayoutPanel run = Row(Btn("Show it here for 10 seconds", delegate { overlayPreview = DateTime.Now.AddSeconds(10); tempsOpened = true; OverlayTick(); }, false));
        if (!Sys.IsAdmin()) { overlayUnlock = Btn("Unlock frames and CPU", delegate { Unlock("--overlay"); }, true); run.Controls.Add(overlayUnlock); }
        Add(g, run, false);
        PhonePart(g);
        Add(g, new Label(), true);
        overlayTimer.Tick += delegate { OverlayTick(); };
        overlayTimer.Start();
        FormClosed += delegate { overlayTimer.Stop(); if (overlay != null) overlay.Dispose(); Frames.Stop(); };
        OverlayShow();
        return p;
    }

    void OverlayShow()
    {
        bool on = OverlayOn;
        overlayButton.Text = on ? "On" : "Off";
        ((ThemedButton)overlayButton).Primary = on;
        overlayButton.Invalidate();
        string[] items = OverlayItems;
        for (int i = 0; i < overlayPicks.Length; i++) { overlayPicks[i].Primary = items.Contains(OverlayKeys[i]); overlayPicks[i].AccessibleName = OverlayNames[i] + (overlayPicks[i].Primary ? ", shown" : ", not shown"); overlayPicks[i].Invalidate(); }
        FpsNeeded();
        overlayStatus.Text = !on ? "Off. Turn it on to see FPS and temperatures while you play." : !Sys.IsAdmin() ? "On, but without FPS: Windows only lets administrators count frames. Unlock to add them." : Frames.Problem != "" ? Frames.Problem : "On. It appears when a game fills the screen.";
    }

    // Counting costs a little, so it only runs when something shows it.
    void FpsNeeded()
    {
        if (Testing || !Sys.IsAdmin()) return;
        if (OverlayOn || trialNow != null) Frames.Start(); else Frames.Stop();
    }

    void OverlayTick()
    {
        if (Testing) return;
        bool preview = DateTime.Now < overlayPreview;
        if (!OverlayOn && trialNow == null && !preview) { if (overlay != null && overlay.Visible) overlay.Hide(); return; }
        string game = Foreground.Game();
        if (game != null) Frames.Watch(Foreground.Id);
        if ((game == null || !OverlayOn) && !preview) { if (overlay != null && overlay.Visible) overlay.Hide(); return; }
        if (overlay == null) overlay = new OverlayWindow();
        overlay.Lines = OverlayLines(lastReadings, lastReadings == null ? null : Board(lastReadings, waterKey), Frames.Now());
        if (overlay.Lines.Count == 0) { overlay.Hide(); return; }
        PlaceOverlay(game == null ? Screen.FromControl(this).Bounds : Foreground.Screen_);
        if (!overlay.Visible) overlay.Show();
        overlay.Invalidate();
    }

    void PlaceOverlay(Rectangle s)
    {
        overlay.Zoom = Prefs.Number("overlay-size", 100, OverlaySizes) / 100f;
        Size z = overlay.Wanted();
        if (overlay.Visible && Math.Abs(z.Width - overlay.Width) < Ui.S(16) && z.Height == overlay.Height) z = new Size(Math.Max(z.Width, overlay.Width), z.Height); // does not twitch with every digit
        int corner = Prefs.Number("overlay-corner", 0, new[] { 0, 1, 2, 3 }), gap = Ui.S(10);
        overlay.Bounds = new Rectangle(corner % 2 == 0 ? s.Left + gap : s.Right - gap - z.Width, corner < 2 ? s.Top + gap : s.Bottom - gap - z.Height, z.Width, z.Height);
    }

    static List<string[]> OverlayLines(Readings r, float? water, FpsNow f)
    {
        var l = new List<string[]>();
        string[] want = OverlayItems;
        Action<string, float?, string, string, bool> add = delegate(string key, float? v, string format, string unit, bool hot) { if (v != null && want.Contains(key)) l.Add(new[] { OverlayNames[Array.IndexOf(OverlayKeys, key)], v.Value.ToString(format) + unit, hot ? "hot" : "" }); };
        if (f != null) { add("fps", f.Average, "0", "", false); add("low", f.Low, "0", "", false); }
        if (r == null) return l;
        float? pin = r.Pins == null || r.Pins.Length == 0 ? (float?)null : r.Pins.Max(x => x.Amps);
        add("gpu", r.GpuTemp, "0", "°", r.GpuTemp >= GpuLimit);
        add("vram", r.GpuMemoryTemp, "0", "°", r.GpuMemoryTemp >= MemoryLimit);
        add("gpuwatt", r.GpuPower, "0", " W", false);
        add("cpu", r.CpuTemp, "0", "°", r.CpuTemp >= CpuLimit);
        add("water", water, "0", "°", water >= WaterLimit);
        add("pin", pin, "0.0", " A", pin > PinPanel.Limit);
        add("vramused", r.GpuMemory, "0.0", " GB", false);
        return l;
    }

    void TestOverlay(string dir, Action<string, bool> check)
    {
        Tabs.SelectedTab = overlayTab; SetTab(OverlayIndex, 0);
        var r = new Readings { GpuTemp = 88, GpuPower = 310, CpuTemp = 61, GpuMemoryTemp = 80 };
        List<string[]> l = OverlayLines(r, 34, new FpsNow { Average = 141.6f, Low = 97 });
        check("overlay shows what was picked: " + string.Join(", ", l.Select(x => x[0] + " " + x[1])), l.Count == 5 && l[0][1] == "142" && l[2][2] == "hot" && l[4][2] == "");
        overlayPicks[Array.IndexOf(OverlayKeys, "water")].PerformClick();
        overlayPicks[0].PerformClick();
        check("picks are kept", OverlayLines(r, 34, new FpsNow()).Any(x => x[0] == "Water") && !OverlayLines(r, 34, new FpsNow()).Any(x => x[0] == "FPS"));
        overlayPicks[0].PerformClick();
        check("without administrator rights there is simply no FPS", !OverlayLines(r, 34, null).Any(x => x[0] == "FPS" || x[0] == "Slowest 1%"));
        // Drawn without ever being on the screen.
        using (var o = new OverlayWindow { Lines = OverlayLines(r, 34, new FpsNow { Average = 141.6f, Low = 97 }) })
        {
            overlay = o;
            var screen = new Rectangle(1920, 0, 2560, 1440);
            foreach (int c in new[] { 0, 1, 2, 3 }) { Prefs.Set("overlay-corner", c.ToString()); PlaceOverlay(screen); check("overlay sits inside the screen, " + Corners[c], screen.Contains(o.Bounds)); }
            using (var b = new Bitmap(o.Width, o.Height)) { o.CreateControl(); o.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(dir, "overlay-window.png")); }
            overlay = null;
        }
        Prefs.Set("overlay-corner", "0");
        Shot(this, Path.Combine(dir, "overlay.png"));
    }
}
