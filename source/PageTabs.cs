// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

// Tabs inside a page, so a long page does not have to scroll. The strip stays in place above the page.

class PageTab : Button
{
    public bool On;
    bool hover;

    public PageTab() { AutoSize = true; AccessibleRole = AccessibleRole.PageTab; Margin = new Padding(0, 0, Ui.S(4), 0); UseMnemonic = false; }
    public override Size GetPreferredSize(Size room)
    {
        Size s = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix);
        return new Size(s.Width + Ui.S(18), s.Height + Ui.S(16));
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Hue h = Theme.For(this);
        Color back = On ? Theme.Mix(Theme.Back, h.A, 0.14f) : hover ? Theme.Mix(Theme.Back, h.A, 0.08f) : Theme.Back;
        g.Clear(back);
        int line = Ui.S(3);
        if (On) Theme.Bar(g, h, new Rectangle(0, Height - line, Width, line), false);
        else using (var b = new SolidBrush(Theme.Border)) g.FillRectangle(b, 0, Height - 1, Width, 1);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height - line), On || hover ? Theme.Text : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) using (var pen = new Pen(h.A, 1.5f)) g.DrawRectangle(pen, 3, 3, Width - 7, Height - line - 6);
    }
}

// The tabs of one page. Rows that are in none of them show on every tab, and a row can be in more than one.
class TabSet
{
    public int Index;
    public PageGrid Page;
    public string[] Names;
    public Control[][] Rows;
    public int Wish, Now;  // the tab that was picked, and the one that shows: the picked one can be empty in Easy
    public bool[] Can;
    public PageTab[] Buttons;
    public FlowLayoutPanel Strip;

    public Control[] All { get { return Rows.SelectMany(x => x).Distinct().ToArray(); } }
    // What only this tab has.
    public Control[] Own(int i) { return Rows[i].Where(c => Rows.Count(r => r.Contains(c)) == 1).ToArray(); }
}

partial class MainForm
{
    readonly List<TabSet> tabSets = new List<TabSet>();

    TabSet TabsOf(int page) { return tabSets.FirstOrDefault(t => t.Index == page); }

    // The row of a page something is on.
    static Control RowOf(Control c) { while (c.Parent != null && !(c.Parent is PageGrid)) c = c.Parent; return c; }
    static Control[] RowsOf(params Control[] parts) { return parts.Select(c => RowOf(c)).Distinct().ToArray(); }

    // Name, rows, name, rows...
    void Split(int page, params object[] tabs)
    {
        var t = new TabSet { Index = page, Page = GridOf(page), Names = tabs.OfType<string>().ToArray(), Rows = tabs.OfType<Control[]>().ToArray() };
        t.Can = t.Names.Select(x => true).ToArray();
        t.Strip = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(19, 2, 16, 8), AccessibleRole = AccessibleRole.PageTabList };
        t.Buttons = t.Names.Select((name, i) =>
        {
            var b = new PageTab { Text = name, Font = Ui.F("Segoe UI Semibold", 10f) };
            b.Click += delegate { SetTab(page, i); };
            return b;
        }).ToArray();
        t.Strip.Controls.AddRange(t.Buttons);
        t.Page.Parent.Controls.Add(t.Strip); // added after the page, so it takes its space first
        tabSets.Add(t);
    }

    // Called once, when all pages exist and nothing is hidden yet.
    void SetupTabs()
    {
        Split(OverviewIndex, "To do", RowsOf(findingsTitle, findings), "Your PC", Section(OverviewIndex, 0), "More details", Section(OverviewIndex, 1).Take(2).ToArray());
        Split(1, "Readings", RowsOf(temps, tempsShow), "Graph", tempsDeep);
        Split(2, "Modes", RowsOf(modeList, modeApply), "Your own values", ownRows);
        Split(3, "All cores", Section(3, 0).Except(RowsOf(uvStatus, uvTemp, uvCores, uvCheck)).ToArray(), "Auto tune", Section(3, 1), "Each core", uvDeep);
        Split(6, "Problems", Section(6, 0), "Safety copy", Section(6, 1), "Old drivers", Section(6, 2));
        Split(7, "Back up and restore", Section(7, 0), "Your notes", Section(7, 1));
        Split(8, "Tune", RowsOf(gpuPreset, gpuCore, gpuMemory, gpuPower, gpuCap, LastRowOf(8, gpuCap)), "How it works", RowsOf(gpuHelp));
        Split(9, "Driver updates", Section(9, 0), Pc.Laptop ? "Your PC" : "Your motherboard", Section(9, 1));
        Split(12, "Drives", Section(12, 0), "Drive health", Section(12, 1), "Clean up", Section(12, 2), "What takes up space", Section(12, 3));
        Split(SettingsIndex, "Alerts", Section(SettingsIndex, 0), "Recording", Section(SettingsIndex, 1), "Background", Section(SettingsIndex, 2), "Your files", Section(SettingsIndex, 3), "About and updates", Section(SettingsIndex, 4));
        Split(16, "Your fans", RowsOf(fanModes[0], fanModeNote, fanList, fanSetup, fanGame), "Selected fan", RowsOf(fanList, fanSetup, fanWhy, fanFollow, fanFixed), "Curves", RowsOf(fanReact, curvePick, fanGraph));
        Split(CustomizeIndex, "What you see", Section(CustomizeIndex, 0), "Start and colors", Section(CustomizeIndex, 1));
        Split(StressIndex, "Test", Section(StressIndex, 0), "Earlier tests", Section(StressIndex, 1));
        Split(TrialIndex, "Measure", Section(TrialIndex, 0), "Result", Section(TrialIndex, 1));
        Split(OverlayIndex, "On and place", Section(OverlayIndex, 0), "What it shows", Section(OverlayIndex, 1));
        if (cpuTuner != null && !cpuTuner.Finished) TabsOf(3).Wish = 1; // it is waiting to go on
    }

    // The row right below another one.
    Control LastRowOf(int page, Control after) { PageGrid g = GridOf(page); return g.GetControlFromPosition(0, g.GetRow(RowOf(after)) + 1); }

    // What the user or Easy hides, without looking at the tabs.
    HashSet<Control> LooksOff()
    {
        HashSet<string> flipped = Flipped();
        return new HashSet<Control>(looks.Where(x => x.Page != null && x.Usual == flipped.Contains(x.Id)).SelectMany(x => x.Parts));
    }

    void ShowTab(TabSet t, HashSet<Control> off)
    {
        for (int i = 0; i < t.Names.Length; i++) t.Can[i] = t.Own(i).Any(c => !off.Contains(c));
        int now = t.Can[t.Wish] ? t.Wish : Math.Max(0, Array.IndexOf(t.Can, true));
        if (now != t.Now) t.Page.AutoScrollPosition = Point.Empty;
        t.Now = now;
        for (int i = 0; i < t.Buttons.Length; i++)
        {
            PageTab b = t.Buttons[i];
            b.Visible = t.Can[i];
            b.On = i == now;
            b.AccessibleName = b.Text + (b.On ? ", chosen" : "");
            b.Invalidate();
        }
        t.Strip.Visible = t.Can.Count(x => x) > 1;
        Control[] all = t.All, on = t.Rows[now].Where(c => !off.Contains(c)).ToArray();
        t.Page.SuspendLayout();
        t.Page.ShowRows(all.Except(on).ToArray(), false);
        t.Page.ShowRows(on, true);
        t.Page.ResumeLayout();
        if (Tabs.SelectedTab == t.Page.Parent) FitWaiting();
    }

    // Lists that were filled while their tab was away get their height when it opens.
    void FitWaiting() { foreach (ListView v in fitLater.Where(x => x.Parent == OpenGrid).ToArray()) FitRows(v); }

    void SetTab(int page, int tab)
    {
        TabSet t = TabsOf(page);
        if (t == null) return;
        if (Tabs.SelectedIndex == page && t.Wish != tab) Smooth();
        t.Wish = tab;
        ShowTab(t, LooksOff());
        if (Tabs.SelectedIndex == page) PageOpened(); // lists that were away get their height now
    }

    // Opens the tab a row is on, unless it shows already.
    void ShowTabOf(int page, Control row)
    {
        TabSet t = TabsOf(page);
        if (t == null || t.Page.Controls.Contains(row)) return;
        int i = Array.FindIndex(t.Rows, r => r.Contains(row));
        if (i >= 0) SetTab(page, i);
    }

    bool StepTab(int step)
    {
        TabSet t = TabsOf(Tabs.SelectedIndex);
        if (t == null || t.Can.Count(x => x) < 2) return false;
        int i = t.Now;
        do i = (i + step + t.Names.Length) % t.Names.Length; while (!t.Can[i]);
        SetTab(t.Index, i);
        return true;
    }

    // Before anything else sees the key: the pages themselves would use it too.
    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        if (key == (Keys.Control | Keys.PageDown) && StepTab(1) || key == (Keys.Control | Keys.PageUp) && StepTab(-1)) return true;
        return base.ProcessCmdKey(ref m, key);
    }

    // Everything a page shows with all its tabs together, and the row it is in. For the tests.
    Dictionary<Control, int> OnPage(PageGrid g)
    {
        var l = new Dictionary<Control, int>();
        Action take = delegate { foreach (Control c in g.Controls) l[c] = g.GetRow(c); };
        TabSet t = tabSets.FirstOrDefault(x => x.Page == g);
        if (t == null) { take(); return l; }
        int was = t.Wish;
        HashSet<Control> off = LooksOff();
        for (int i = 0; i < t.Names.Length; i++) { t.Wish = i; ShowTab(t, off); take(); }
        t.Wish = was;
        ShowTab(t, off);
        return l;
    }

    // Does something on every tab of the open page.
    void EachTab(Action<string> look)
    {
        TabSet t = TabsOf(Tabs.SelectedIndex);
        if (t == null) { look(""); return; }
        int was = t.Wish;
        for (int i = 0; i < t.Names.Length; i++) if (t.Can[i]) { SetTab(t.Index, i); Application.DoEvents(); look(t.Names[i]); }
        SetTab(t.Index, was);
    }

    void TestTabs(string dir, Action<string, bool> check)
    {
        int before = Tabs.SelectedIndex;
        UseView("all");
        var wrong = new List<string>();
        long slowest = 0; string slow = "";
        foreach (TabSet t in tabSets)
        {
            Tabs.SelectedIndex = t.Index;
            string name = Tabs.SelectedTab.Text;
            if (t.Names.Length != t.Rows.Length || t.Rows.Any(r => r.Length == 0 || r.Any(c => c == null))) wrong.Add(name + " has an empty tab");
            if (t.Can.Any(x => !x) || !t.Strip.Visible) wrong.Add(name + " misses a tab");
            for (int i = 0; i < t.Names.Length; i++)
            {
                var w = System.Diagnostics.Stopwatch.StartNew();
                t.Buttons[i].PerformClick();
                Update();
                if (w.ElapsedMilliseconds > slowest) { slowest = w.ElapsedMilliseconds; slow = name + ", " + t.Names[i]; }
                Application.DoEvents();
                if (t.Now != i || t.Buttons.Count(b => b.On) != 1) wrong.Add(name + " does not open " + t.Names[i]);
                if (t.All.Any(c => t.Page.Controls.Contains(c) != t.Rows[i].Contains(c))) wrong.Add(name + ", " + t.Names[i] + " shows the wrong rows");
                if (t.Strip.Bottom > t.Page.Top + 1 || t.Buttons.Max(b => b.Bottom) > t.Strip.Height) wrong.Add(name + " strip is in the way");
                Shot(this, System.IO.Path.Combine(dir, "tab" + t.Index + "-" + i + ".png"));
            }
            t.Buttons[0].PerformClick();
        }
        check(tabSets.Count + " pages with tabs: " + string.Join(", ", wrong), wrong.Count == 0 && tabSets.Count == 15);
        check("tabs open quickly, the slowest is " + slow + " with " + slowest + " ms", slowest < 1000);
        Tabs.SelectedIndex = SettingsIndex;
        Message none = new Message();
        ProcessCmdKey(ref none, Keys.Control | Keys.PageDown); bool next = TabsOf(SettingsIndex).Now == 1;
        ProcessCmdKey(ref none, Keys.Control | Keys.PageUp); ProcessCmdKey(ref none, Keys.Control | Keys.PageUp);
        check("Ctrl+Page Down and Up go through the tabs, and around", next && TabsOf(SettingsIndex).Now == 4 && Tabs.SelectedIndex == SettingsIndex);
        SetTab(SettingsIndex, 0);
        UseView("usual");
        SetTab(16, 2);
        check("a tab that is only for Advanced is gone in Easy", TabsOf(16).Now == 0 && TabsOf(16).Can.Count(x => x) == 1 && GridOf(16).Controls.Contains(fanList));
        SetDeep(16, true);
        check("and comes back where it was", TabsOf(16).Now == 2 && GridOf(16).Controls.Contains(fanGraph) && !GridOf(16).Controls.Contains(fanList));
        UseView("usual");
        SetTab(16, 0);
        Tabs.SelectedIndex = 1;
        SetDeep(1, true);
        SetTab(1, 1);
        graphPick.SelectedIndex = rows.FindIndex(r => r.Name == "GPU power");
        ShowGraph();
        check("the reading in the graph can be picked beside it", graph.Name_ == "GPU power");
        graphPick.SelectedIndex = rows.FindIndex(r => r.Name == "GPU temperature");
        SetTab(1, 0);
        UseView("usual");
        Tabs.SelectedIndex = before;
    }
}
