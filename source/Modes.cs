// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

// The bar above the pages with the search box, Easy and Advanced for the two pages that need it, and the deeper parts of some pages.

// Something the search box can lead to.
class Spot
{
    public string Text, Words, PageName;
    public int Page;
    public Control At;
    public ListViewItem Item;
    public override string ToString() { return Text == PageName ? Text : Text + "   ·   " + PageName; }

    // Every word has to be somewhere in it. Lower is a better match, -1 is none.
    public static int Match(Spot s, string typed)
    {
        string[] words = typed.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        string name = s.Text.ToLowerInvariant(), all = name + " " + (s.Words + " " + s.PageName).ToLowerInvariant();
        if (words.Length == 0 || !words.All(w => all.Contains(w))) return -1;
        int page = s.Text == s.PageName ? 0 : 1;
        return (name.StartsWith(words[0]) ? 0 : words.All(w => name.Contains(w)) ? 2 : 4) + page;
    }
}

// One reading over the last while.
class ReadingGraph : Card
{
    public string Name_ = "";
    public Func<float, string> Say = v => v.ToString("0");
    public List<KeyValuePair<DateTime, float>> Data = new List<KeyValuePair<DateTime, float>>();
    public int Minutes = 15;
    int mouse = -1;

    public ReadingGraph() { MinimumSize = new Size(0, Ui.S(170)); Margin = new Padding(3, 6, 9, 6); AccessibleRole = AccessibleRole.Chart; }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); mouse = e.X; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mouse = -1; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Frame(g);
        Font small = Ui.F("Segoe UI", 9f);
        int pad = Ui.S(14), line = Ui.S(20);
        DateTime now = DateTime.Now, from = now.AddMinutes(-Minutes);
        KeyValuePair<DateTime, float>[] d = Data.Where(x => x.Key >= from && x.Key <= now).ToArray();
        TextRenderer.DrawText(g, Name_, Ui.F("Segoe UI Semibold", 10f), new Rectangle(pad, Ui.S(8), Width / 2, line), Theme.Text, Plain);
        if (d.Length < 2)
        {
            TextRenderer.DrawText(g, "Nothing to show yet. The line grows while the app is open.", Font, new Rectangle(pad, 0, Width - 2 * pad, Height), Theme.Muted, Plain | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            return;
        }
        float low = d.Min(x => x.Value), high = d.Max(x => x.Value), room = Math.Max((high - low) * 0.1f, Math.Max(Math.Abs(high) * 0.02f, 0.001f));
        string facts = "lowest " + Say(low) + "   average " + Say(d.Average(x => x.Value)) + "   highest " + Say(high);
        TextRenderer.DrawText(g, facts, small, new Rectangle(Width / 2, Ui.S(8), Width / 2 - pad, line), Theme.Muted, Plain | TextFormatFlags.Right);
        float bottom = low >= 0 ? Math.Max(0, low - room) : low - room, top = high + room;
        int left = Ui.S(82);
        var plot = new Rectangle(left, Ui.S(44), Math.Max(20, Width - left - pad), Math.Max(20, Height - Ui.S(74)));
        Func<float, float> Y = v => plot.Bottom - (v - bottom) * plot.Height / (top - bottom);
        Func<DateTime, float> X = t => plot.Left + (float)((t - from).TotalSeconds / (Minutes * 60.0)) * plot.Width;
        using (var grid = new Pen(Theme.Mix(Theme.Field, Theme.Border, 0.7f)))
            for (int i = 0; i <= 3; i++)
            {
                float v = bottom + (top - bottom) * i / 3;
                g.DrawLine(grid, plot.Left, Y(v), plot.Right, Y(v));
                TextRenderer.DrawText(g, Say(v), small, new Rectangle(Ui.S(4), (int)Y(v) - line / 2, left - Ui.S(12), line), Theme.Muted, Plain | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        TextRenderer.DrawText(g, Minutes + " min ago", small, new Rectangle(plot.Left, plot.Bottom + Ui.S(5), Ui.S(120), line), Theme.Muted, Plain);
        TextRenderer.DrawText(g, "now", small, new Rectangle(plot.Right - Ui.S(60), plot.Bottom + Ui.S(5), Ui.S(60), line), Theme.Muted, Plain | TextFormatFlags.Right);
        Hue h = Theme.For(this);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var part = new List<PointF>();
        Action draw = delegate { if (part.Count > 1) using (var p = new Pen(h.A, Ui.S(2)) { LineJoin = LineJoin.Round }) g.DrawLines(p, part.ToArray()); part.Clear(); };
        for (int i = 0; i < d.Length; i++)
        {
            if (i > 0 && (d[i].Key - d[i - 1].Key).TotalSeconds > 30) draw(); // a break in the readings is a break in the line
            part.Add(new PointF(X(d[i].Key), Y(d[i].Value)));
        }
        draw();
        if (mouse >= plot.Left && mouse <= plot.Right)
        {
            KeyValuePair<DateTime, float> near = d.OrderBy(x => Math.Abs(X(x.Key) - mouse)).First();
            float x0 = X(near.Key), y0 = Y(near.Value);
            using (var p = new Pen(Theme.Muted)) g.DrawLine(p, x0, plot.Top, x0, plot.Bottom);
            using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, x0 - Ui.S(4), y0 - Ui.S(4), Ui.S(8), Ui.S(8));
            string say = near.Key.ToString("HH:mm:ss") + "   " + Say(near.Value);
            int w = TextRenderer.MeasureText(g, say, small, Size.Empty, TextFormatFlags.NoPadding).Width + Ui.S(16);
            var box = new Rectangle((int)Math.Min(x0 + Ui.S(10), Width - w - Ui.S(6)), plot.Top + Ui.S(2), w, Ui.S(24));
            using (var b = new SolidBrush(Theme.Side)) g.FillRectangle(b, box);
            TextRenderer.DrawText(g, say, small, box, Theme.Text, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }
}

partial class MainForm
{
    // ---------- easy and advanced ----------
    readonly Dictionary<int, string> deepIds = new Dictionary<int, string>();
    TextBox find;
    ListBox found = new ListBox();
    ThemedButton easyButton, deepButton;
    List<Spot> spots;

    static Control LastRow(TableLayoutPanel g) { return g.GetControlFromPosition(0, g.RowCount - 1); }

    void Deep(int page, string note, params Control[] parts)
    {
        Part(page + ".depth", page, "Advanced", note, parts);
        Look l = looks[looks.Count - 1];
        l.Usual = l.Simple = false;
        deepIds[page] = l.Id;
    }

    bool IsDeep(int page) { string id; return deepIds.TryGetValue(page, out id) && Shows(id); }
    Control[] DeepParts(int page) { string id; return deepIds.TryGetValue(page, out id) ? looks.First(l => l.Id == id).Parts : new Control[0]; }

    void SetDeep(int page, bool on)
    {
        if (!deepIds.ContainsKey(page) || IsDeep(page) == on) return;
        SetLook(deepIds[page], on);
        ListLooks();
        if (Tabs.SelectedIndex == page) PageOpened(); // lists that were away get their height now
    }

    void SetAllDeep(bool on)
    {
        HashSet<string> f = Flipped();
        foreach (string id in deepIds.Values) if (on) f.Add(id); else f.Remove(id);
        SaveFlipped(f);
        ApplyLooks();
        ListLooks();
        PageOpened();
    }

    // Something extra that the simple view leaves out. It has a tab of its own, so it needs no switch.
    void Extra(string id, int page, string name, string note, params Control[] parts)
    {
        Part(id, page, name, note, parts);
        looks[looks.Count - 1].Simple = false;
    }

    // Easy and Advanced only where Advanced brings a lot at once. Called when all pages exist.
    void DeepLooks()
    {
        Extra("overview.more", OverviewIndex, "More details", "Memory sticks, Windows, network and more about your PC", Section(OverviewIndex, 1).Take(2).ToArray());
        Extra("temps.graph", 1, "Graph", "A graph of any reading, and saving them for Excel", tempsDeep);
        Extra("modes.own", 2, "Your own values", "Your own boost and speed values", ownRows);
        Extra("undervolt.cores", 3, "Each core", "A level for each core by itself", uvDeep);
        Deep(8, "The sliders, fine steps and the card's BIOS", gpuBios, gpuCore, gpuMemory, gpuPower, gpuCap);
        Deep(16, "Curves, reaction times and settings for each fan", fanDeep);
        foreach (Look l in looks.Where(x => x.Page != null && !deepIds.ContainsValue(x.Id)))
            if (looks.Any(d => deepIds.ContainsValue(d.Id) && l.Parts.All(c => d.Parts.Contains(c)))) l.Note += ". Shows in Advanced";
    }

    // The things on shared rows that also belong to Advanced, and the two buttons.
    void ApplyDeep()
    {
        gpuFine.Visible = IsDeep(8);
        ShowBar();
    }

    void ShowBar()
    {
        if (easyButton == null) return;
        int page = Tabs.SelectedIndex;
        bool two = deepIds.ContainsKey(page), deep = IsDeep(page);
        easyButton.Visible = deepButton.Visible = two;
        easyButton.Primary = !deep;
        deepButton.Primary = deep;
        easyButton.AccessibleName = "Easy" + (deep ? "" : ", chosen");
        deepButton.AccessibleName = "Advanced" + (deep ? ", chosen" : "");
        if (two) tips.SetToolTip(deepButton, looks.First(l => l.Id == deepIds[page]).Note);
        easyButton.Parent.Invalidate(true); // each group of pages has its own color
    }

    Control BuildBar()
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(50), ColumnCount = 4, RowCount = 1, Padding = new Padding(16, 8, 22, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        find = new HintBox { Hint = "Find a page or setting (Ctrl+F)", Width = Ui.Z(330), BorderStyle = BorderStyle.FixedSingle, Font = Ui.F("Segoe UI", 11f), Margin = new Padding(3, 4, 3, 3), AccessibleName = "Find a page or setting", MaxLength = 60 };
        easyButton = (ThemedButton)Btn("Easy", delegate { SetDeep(Tabs.SelectedIndex, false); }, true);
        deepButton = (ThemedButton)Btn("Advanced", delegate { SetDeep(Tabs.SelectedIndex, true); }, false);
        easyButton.Margin = new Padding(3, 0, 3, 3);
        deepButton.Margin = new Padding(0, 0, 3, 3);
        easyButton.MinimumSize = deepButton.MinimumSize = new Size(Ui.Z(100), 0);
        tips.SetToolTip(easyButton, "Only what you need most. What is hidden goes on working.");
        bar.Controls.Add(find, 0, 0);
        bar.Controls.Add(easyButton, 2, 0);
        bar.Controls.Add(deepButton, 3, 0);
        Theme.Setup(found);
        found.Visible = false;
        found.AccessibleName = "Found";
        Controls.Add(found);
        find.Enter += delegate { spots = Spots(); };
        find.TextChanged += delegate { ShowFound(); };
        find.Leave += delegate { if (!found.Focused) found.Visible = false; };
        found.Leave += delegate { found.Visible = false; };
        found.MouseClick += delegate(object o, MouseEventArgs e) { int i = found.IndexFromPoint(e.Location); if (i >= 0) { found.SelectedIndex = i; GoFound(); } };
        KeyEventHandler keys = delegate(object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { find.Text = ""; found.Visible = false; Tabs.Focus(); }
            else if (e.KeyCode == Keys.Enter) GoFound();
            else if (o == find && e.KeyCode == Keys.Down && found.Items.Count > 0) found.SelectedIndex = Math.Min(found.Items.Count - 1, found.SelectedIndex + 1);
            else if (o == find && e.KeyCode == Keys.Up && found.Items.Count > 0) found.SelectedIndex = Math.Max(0, found.SelectedIndex - 1);
            else return;
            e.Handled = e.SuppressKeyPress = true;
        };
        find.KeyDown += keys;
        found.KeyDown += keys;
        return bar;
    }

    // ---------- the search box ----------
    string PageName(int page) { Family f = FamilyOf(page); return f == null ? PageText(page) : f.Name; }

    // Read from the pages themselves, so whatever is added later can be found too.
    List<Spot> Spots()
    {
        var l = new List<Spot>();
        for (int i = 0; i < Tabs.TabCount; i++)
        {
            Look about = looks.FirstOrDefault(x => x.Id == "page:" + i);
            string name = PageName(i);
            l.Add(new Spot { Text = PageText(i), PageName = name, Page = i, Words = about == null ? "" : about.Note });
            foreach (Control c in GridOf(i).Everything()) Collect(c, i, name, l);
            TabSet t = TabsOf(i);
            if (t != null) for (int k = 0; k < t.Names.Length; k++) l.Add(new Spot { Text = t.Names[k], Words = "tab", PageName = name, Page = i, At = t.Own(k)[0] });
        }
        foreach (Row_ r in rows) l.Add(new Spot { Text = r.Name, PageName = PageName(1), Page = 1, Words = r.About + " temperature reading sensor", At = temps, Item = r.Item });
        foreach (Look x in looks.Where(x => x.Group == PagesGroup || x.Group == SideGroup)) l.Add(new Spot { Text = "Show or hide: " + x.Name, PageName = PageName(CustomizeIndex), Page = CustomizeIndex, Words = x.Note, At = lookList, Item = null });
        return l.GroupBy(x => x.Page + x.Text).Select(x => x.First()).ToList();
    }

    static void Collect(Control c, int page, string name, List<Spot> l)
    {
        string text = "", words = "";
        bool inside = true;
        if ((c.Tag as string) == "card")
        {
            string[] said = Below(c).OfType<Label>().Select(x => x.Text).Where(x => x != "").ToArray();
            if (said.Length > 0) { text = said[0]; words = string.Join(" ", said.Skip(1)); }
            inside = false;
        }
        else if (c is HeadingLabel || c is Button) { text = c.Text; words = c.AccessibleName; }
        else if (c is ComboBox) text = c.AccessibleName;
        else if (c is Label && c.Text.EndsWith(":")) text = c.Text.TrimEnd(':'); // the name in front of a drop-down
        else if (c is TuneSlider) { text = ((TuneSlider)c).Title; words = ((TuneSlider)c).Help; }
        if (!string.IsNullOrEmpty(text) && text.Length >= 3 && text.Length <= 70) l.Add(new Spot { Text = text, Words = words, Page = page, PageName = name, At = c });
        if (inside) foreach (Control x in c.Controls) Collect(x, page, name, l);
    }

    void ShowFound()
    {
        if (spots == null) spots = Spots();
        Spot[] best = spots.Select(s => new { S = s, M = Spot.Match(s, find.Text) }).Where(x => x.M >= 0).OrderBy(x => x.M).ThenBy(x => x.S.Text.Length).Take(9).Select(x => x.S).ToArray();
        found.BeginUpdate();
        found.Items.Clear();
        found.Items.AddRange(best);
        found.EndUpdate();
        if (best.Length > 0) found.SelectedIndex = 0;
        found.Visible = best.Length > 0;
        if (best.Length == 0) return;
        Point at = PointToClient(find.PointToScreen(new Point(0, find.Height)));
        found.SetBounds(at.X, at.Y, Math.Min(Ui.Z(520), ClientSize.Width - at.X - 10), best.Length * found.ItemHeight + 4);
        found.BringToFront();
    }

    void GoFound()
    {
        var s = found.SelectedItem as Spot;
        if (s == null) return;
        found.Visible = false;
        find.Text = "";
        Tabs.SelectedIndex = s.Page;
        Tabs.Focus();
        if (s.At == null) return;
        PageGrid g = GridOf(s.Page);
        Control row = s.At;
        while (row.Parent != null && row.Parent != g) row = row.Parent; // the row of the page it is on, also when that is hidden
        if (DeepParts(s.Page).Contains(row) || s.At == gpuFine) SetDeep(s.Page, true);
        ShowTabOf(s.Page, row);
        g.ShowChild(row);
        if (s.Item != null && s.Item.ListView == temps) { temps.SelectedItems.Clear(); s.Item.Selected = true; s.Item.EnsureVisible(); }
        if (s.At == lookList) lookPick.SelectedIndex = s.Text.EndsWith("buttons") || !looks.Any(x => x.Group == PagesGroup && s.Text.EndsWith(": " + x.Name)) ? SideGroup : PagesGroup;
        var b = s.At as ThemedButton;
        if (b != null) b.Flash(); // not chosen, so a second Enter does not press it
        else if (s.At.CanSelect) s.At.Focus();
    }

    // ---------- Overview: more about the PC ----------
    ListView moreList = new ListView();
    bool moreRead;

    void MoreControls(TableLayoutPanel g)
    {
        Label h = Heading("More about your PC");
        h.Margin = new Padding(3, 10, 3, 6);
        Add(g, h, false);
        Theme.Setup(moreList);
        moreList.View = View.Details;
        moreList.FullRowSelect = true;
        moreList.Columns.Add("Part", Ui.Z(210));
        moreList.Columns.Add("What it is", Ui.Z(470));
        moreList.Columns.Add("Good to know", Ui.Z(300));
        Add(g, moreList, false);
    }

    static string Text_(Dictionary<string, object> d, string key) { object v; return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture).Trim() : ""; }
    static double Num(Dictionary<string, object> d, string key) { double v; return double.TryParse(Text_(d, key), NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : 0; }

    // No serial numbers and no network addresses, so the list is safe to share.
    static List<string[]> ReadMore()
    {
        var l = new List<string[]>();
        Action<Action> one = delegate(Action a) { try { a(); } catch (Exception) { } }; // what one PC does not know should not cost the rest
        one(delegate
        {
            foreach (var d in Sys.Wmi("root\\cimv2", "SELECT Caption, BuildNumber, InstallDate, LastBootUpTime FROM Win32_OperatingSystem"))
            {
                Func<string, DateTime> when = k => DateTime.ParseExact(Text_(d, k).Substring(0, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                l.Add(new[] { "Windows", Text_(d, "Caption").Replace("Microsoft ", "") + ", build " + Text_(d, "BuildNumber"), "Installed on " + when("InstallDate").ToString("MMMM d, yyyy", CultureInfo.InvariantCulture) });
                TimeSpan on = DateTime.Now - when("LastBootUpTime");
                l.Add(new[] { "On since", when("LastBootUpTime").ToString("MMMM d, HH:mm", CultureInfo.InvariantCulture) + ", " + (on.TotalDays >= 1 ? (int)on.TotalDays + (on.TotalDays < 2 ? " day " : " days ") : "") + on.Hours + " h", on.TotalDays > 7 ? "A restart now and then clears small problems" : "Shut down does not reset this, Restart does" });
            }
        });
        one(delegate
        {
            foreach (var d in Sys.Wmi("root\\cimv2", "SELECT NumberOfCores, NumberOfLogicalProcessors, L3CacheSize, SocketDesignation FROM Win32_Processor"))
                l.Add(new[] { "CPU cores", Text_(d, "NumberOfCores") + " cores, " + Text_(d, "NumberOfLogicalProcessors") + " threads", (Num(d, "L3CacheSize") / 1024).ToString("0") + " MB L3 cache, socket " + Text_(d, "SocketDesignation") });
        });
        one(delegate
        {
            List<Dictionary<string, object>> sticks = Sys.Wmi("root\\cimv2", "SELECT DeviceLocator, BankLabel, Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, ConfiguredVoltage FROM Win32_PhysicalMemory");
            foreach (var d in sticks)
            {
                double volts = Num(d, "ConfiguredVoltage"), now = Num(d, "ConfiguredClockSpeed");
                l.Add(new[] { "Memory stick", (Num(d, "Capacity") / (1L << 30)).ToString("0") + " GB  " + Text_(d, "Manufacturer") + " " + Text_(d, "PartNumber"), "In " + (Text_(d, "BankLabel") + " " + Text_(d, "DeviceLocator")).Trim() + (now > 0 ? ", " + now.ToString("0") + " MT/s" : "") + (volts > 0 ? ", " + (volts / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " V" : "") });
            }
            int slots = (int)Sys.Wmi("root\\cimv2", "SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").Sum(d => Num(d, "MemoryDevices"));
            if (slots > 0) l.Add(new[] { "Memory slots", sticks.Count + " of " + slots + " used", sticks.Count == 1 ? "Two sticks are much faster than one" : sticks.Count > 2 ? "Four sticks often have to run slower" : "Two sticks is best for speed" });
        });
        one(delegate
        {
            foreach (var d in Sys.Wmi("root\\cimv2", "SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController"))
            {
                string name = Text_(d, "Name"), version = Text_(d, "DriverVersion");
                Version v;
                if (name.Contains("NVIDIA") && Version.TryParse(version, out v)) version = Nvidia.Friendly(v).ToString();
                string date = Text_(d, "DriverDate");
                l.Add(new[] { "Graphics driver", version + "  (" + name + ")", date.Length >= 8 ? "From " + date.Substring(0, 4) + "-" + date.Substring(4, 2) + "-" + date.Substring(6, 2) : "" });
            }
        });
        one(delegate
        {
            foreach (var d in Sys.Wmi("root\\cimv2", "SELECT Name, Speed FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE AND NetConnectionStatus=2"))
            {
                double bits = Num(d, "Speed");
                l.Add(new[] { "Network", Text_(d, "Name"), bits >= 1e9 ? "Connected at " + (bits / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + " Gbit/s" : "Connected at " + (bits / 1e6).ToString("0") + " Mbit/s" });
            }
        });
        return l;
    }

    async void FillMore()
    {
        if (moreRead) return;
        moreRead = true;
        try { List<string[]> l = await Task.Run(() => ReadMore()); if (!IsDisposed) ShowMore(l); }
        catch (Exception) { moreRead = false; }
    }

    void ShowMore(List<string[]> l)
    {
        moreList.BeginUpdate();
        moreList.Items.Clear();
        foreach (string[] x in l) { var i = new ListViewItem(x); Theme.Paint(i); moreList.Items.Add(i); }
        moreList.EndUpdate();
        FitRows(moreList);
    }

    // ---------- Temps: the graph ----------
    ReadingGraph graph = new ReadingGraph();
    ComboBox graphPick;
    Control[] tempsDeep;
    static readonly int[] Spans = { 5, 15, 30, 60 };

    void GraphControls(TableLayoutPanel g)
    {
        Add(g, graph, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 60);
        Label t = Text_("Reading:");
        t.Margin = new Padding(3, 11, 3, 3);
        ComboBox span = Pick("Time in the graph", Spans.Select(x => (object)(x + " minutes")).ToArray(), 1, delegate(int i) { graph.Minutes = Spans[i]; graph.Invalidate(); });
        span.Margin = new Padding(3, 8, 12, 3);
        graphPick = Pick("Reading in the graph", rows.Select(r => (object)r.Name).ToArray(), -1, delegate(int i)
        {
            if (graph.Name_ == rows[i].Name) return;
            temps.SelectedItems.Clear();
            if (temps.Items.Contains(rows[i].Item)) rows[i].Item.Selected = true;
            ShowReading(rows[i]);
        });
        graphPick.Width = Ui.Z(230);
        graphPick.Margin = new Padding(3, 8, 8, 3);
        Add(g, Row(t, graphPick, span, Btn("Save readings for Excel", SaveReadings, false)), false);
        tempsDeep = new Control[] { graph, span.Parent };
        temps.HideSelection = false;
        temps.MultiSelect = true;
        temps.SelectedIndexChanged += delegate { ShowGraph(); };
        temps.ItemActivate += delegate { OpenGraph(); };
    }

    void ShowGraph()
    {
        Row_ r = temps.SelectedItems.Count == 0 ? null : rows.FirstOrDefault(x => x.Item == temps.SelectedItems[0]);
        if (r == null && graph.Name_ != "") { graph.Invalidate(); return; } // stays on the last one
        ShowReading(r ?? rows.First(x => x.Name == "GPU temperature"));
    }

    // From a reading in the list to its line.
    void OpenGraph()
    {
        if (temps.SelectedItems.Count == 0) return;
        Row_ r = rows.First(x => x.Item == temps.SelectedItems[0]);
        SetTab(1, 1);
        ShowReading(r);
    }

    void ShowReading(Row_ r)
    {
        graph.Name_ = r.Name;
        graph.Data = r.Past;
        graph.Say = v => Show(v, r);
        graph.AccessibleName = r.Name + " over time";
        graphPick.SelectedIndex = rows.IndexOf(r);
        graph.Invalidate();
    }

    // Kept for an hour, also while the page is closed.
    static void Remember(Row_ r, float v, DateTime now)
    {
        r.Past.Add(new KeyValuePair<DateTime, float>(now, v));
        if (r.Past.Count > 2600) r.Past.RemoveRange(0, 200);
    }

    static string Cell(string s) { return s.IndexOfAny(new[] { ',', '"', '\n' }) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\""; }

    static string ReadingsCsv(List<Row_> rows)
    {
        Row_[] used = rows.Where(r => r.Past.Count > 0).ToArray();
        var b = new StringBuilder("Time," + string.Join(",", used.Select(r => Cell((r.Name + " " + r.Unit.Trim()).Trim()))) + "\r\n");
        var at = new SortedDictionary<DateTime, string[]>();
        for (int i = 0; i < used.Length; i++)
            foreach (var x in used[i].Past)
            {
                string[] line;
                if (!at.TryGetValue(x.Key, out line)) at[x.Key] = line = new string[used.Length];
                line[i] = x.Value.ToString("0.###", CultureInfo.InvariantCulture);
            }
        foreach (var x in at) b.Append(x.Key.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "," + string.Join(",", x.Value) + "\r\n");
        return b.ToString();
    }

    static string SessionCsv(Session s)
    {
        string[] names = { "CPU °C", "GPU °C", "GPU memory °C", "Water °C", "CPU W", "GPU W", "Highest pin A", "GPU MHz", "FPS", "Slowest 1% FPS", "GPU load %", "CPU load %" };
        var b = new StringBuilder("Time," + string.Join(",", names) + "," + string.Join(",", names.Select(n => (n.StartsWith("Slowest") ? "Lowest " : "Highest ") + n)) + "\r\n");
        for (int i = 0; i < s.Seconds.Count; i++)
            b.Append(s.Start.AddSeconds(s.Seconds[i]).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "," + string.Join(",", s.Average[i].Concat(s.Highest[i]).Select(v => v == null ? "" : v.Value.ToString("0.##", CultureInfo.InvariantCulture))) + "\r\n");
        return b.ToString();
    }

    bool SaveCsv(string name, string text)
    {
        name = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        using (var d = new SaveFileDialog { Title = "Save for Excel", Filter = "Table|*.csv", FileName = name + ".csv" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return false;
            File.WriteAllText(d.FileName, text, new UTF8Encoding(true)); // Excel needs the mark to show the degree sign
            return true;
        }
    }

    void SaveReadings()
    {
        if (rows.All(r => r.Past.Count == 0)) throw new Exception("There are no readings yet. Try again in a few seconds.");
        SaveCsv("Readings " + DateTime.Now.ToString("yyyy-MM-dd HH-mm"), ReadingsCsv(rows));
    }

    void SaveSession()
    {
        SessionRow[] pick = sessions.SelectedItems.Cast<SessionRow>().ToArray();
        if (pick.Length != 1) throw new Exception("Select one session in the list first.");
        Session s = pick[0].Session;
        SaveCsv((s.Game == "" ? "Session" : s.Game) + " " + s.Start.ToString("yyyy-MM-dd HH-mm"), SessionCsv(s));
    }

    // ---------- CPU modes: your own values ----------
    static readonly string[] BoostNames = { "Off", "Normal", "Strong (Windows default)", "Efficient", "Efficient and strong" };
    ComboBox ownBoost;
    TuneSlider ownEpp = new TuneSlider();
    Control[] ownRows;
    bool ownFilled;

    void OwnControls(TableLayoutPanel g)
    {
        Add(g, Heading("Your own values"), false);
        Control h = LastRow(g);
        h.Margin = new Padding(3, 12, 3, 6);
        ownBoost = Pick("Boost", BoostNames, 2, delegate { });
        ownBoost.Width = Ui.Z(290);
        ownBoost.Margin = new Padding(3, 8, 12, 3);
        tips.SetToolTip(ownBoost, "How eagerly the CPU goes above its normal speed. Efficient waits until there is enough work to make it worth the power.");
        Label l = Text_("Boost:");
        l.Margin = new Padding(3, 11, 3, 3);
        Add(g, Row(l, ownBoost, Btn("Use my own values", delegate { ApplyValues(ownBoost.SelectedIndex, ownEpp.Value); }, false)), false);
        Control r = LastRow(g);
        ownEpp.Title = "Speed or saving";
        ownEpp.Help = "0 is all speed, 100 saves the most power. 25 is usual";
        ownEpp.Min = 0; ownEpp.Max = 100; ownEpp.Step = 5; ownEpp.Home = 25; ownEpp.Value = 25;
        Add(g, ownEpp, false);
        ownRows = new[] { h, r, ownEpp };
    }

    void FillOwn(int[] now)
    {
        if (now[0] >= 0 && now[0] < BoostNames.Length) ownBoost.SelectedIndex = now[0];
        ownEpp.Value = now[1];
        ownFilled = true;
    }

    // ---------- CPU undervolt: each core ----------
    Control[] uvDeep;
    FlowLayoutPanel uvEach;
    Button uvSetEach;
    readonly List<ComboBox> uvPicks = new List<ComboBox>();
    int[] uvShown;

    void CoreControls(TableLayoutPanel g)
    {
        Add(g, Heading("Each core by itself"), false);
        Control h = LastRow(g);
        h.Margin = new Padding(3, 12, 3, 6);
        Label t = Text_("Cores differ. When the check says one core made a mistake, give only that one a gentler level. Choose Read my CPU first.");
        Add(g, t, false);
        uvEach = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        Add(g, uvEach, false);
        uvSetEach = Btn("Try these levels", UvApplyEach, false);
        Add(g, Row(uvSetEach), false);
        uvDeep = new[] { h, t, uvEach, uvSetEach.Parent };
        uvSetEach.Enabled = false;
    }

    // From none down to the deepest level the app allows. What the BIOS has set stays a choice, even when it is lower.
    static int[] CoreLevels(int now) { return Enumerable.Range(0, -CpuLink.Deepest + 1).Select(v => -v).Concat(new[] { now }).Distinct().OrderByDescending(v => v).ToArray(); }

    void ShowCores(int[] now)
    {
        if (uvShown != null && uvShown.SequenceEqual(now)) return; // keeps what is being picked
        uvShown = now;
        uvEach.SuspendLayout();
        foreach (Control c in uvEach.Controls.Cast<Control>().ToArray()) c.Dispose();
        uvEach.Controls.Clear();
        uvPicks.Clear();
        for (int i = 0; i < now.Length; i++)
        {
            int[] can = CoreLevels(now[i]);
            Label l = Text_("Core " + (i + 1));
            l.Margin = new Padding(3, 8, 3, 3);
            ComboBox c = Pick("Core " + (i + 1), can.Select(v => (object)v.ToString()).ToArray(), Array.IndexOf(can, now[i]), delegate { });
            c.Width = Ui.Z(95);
            c.Margin = new Padding(3, 5, 14, 3);
            uvPicks.Add(c);
            FlowLayoutPanel both = Row(l, c); // a label never ends up on another line than its box
            both.Dock = DockStyle.None; both.WrapContents = false; both.AutoSizeMode = AutoSizeMode.GrowAndShrink; both.Margin = new Padding(0);
            uvEach.Controls.Add(both);
        }
        uvEach.ResumeLayout();
        Theme.Apply(uvEach);
    }

    int[] PickedCores() { return uvPicks.Select(c => int.Parse(c.Text)).ToArray(); }

    void UvApplyEach()
    {
        int[] wanted = PickedCores();
        if (link == null || wanted.Length != link.Cores) throw new Exception("Choose Read my CPU first.");
        if (wanted.SequenceEqual(uvShown)) throw new Exception("These levels are on already. Pick something else for at least one core.");
        if (!Ask("Try these levels?\n\n" + string.Join("\n", wanted.Select((v, i) => "- Core " + (i + 1) + ": " + v)) + "\n\nSave your work first: if it is too much for your chip, the PC can crash.\nA restart clears it.")) return;
        UvJob("Applying...", delegate { UvSet(wanted); return "Applied and confirmed. Now run the 3-minute check."; });
    }

    // ---------- tests ----------
    void TestModes(string dir, Action<string, bool> check)
    {
        int before = Tabs.SelectedIndex;
        UseView("usual");
        var wrong = new List<string>();
        foreach (bool deep in new[] { false, true })
            for (int i = 0; i < Tabs.TabCount; i++)
            {
                Tabs.SelectedIndex = i;
                if (deep) deepButton.PerformClick();
                if (i == 3) ShowCores(new[] { -10, -10, -30, 0, -10, -10, -10, -10 });
                if (i == 8) { GpuOpen(); var sw = System.Diagnostics.Stopwatch.StartNew(); while ((gpuLast == null || gpuReading) && sw.ElapsedMilliseconds < 5000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); } }
                if (i == 0 && deep) { SetTab(0, 2); var sw = System.Diagnostics.Stopwatch.StartNew(); while (moreList.Items.Count == 0 && sw.ElapsedMilliseconds < 9000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); } }
                if (i == 1 && deep) { Row_ r = rows.First(x => x.Name == "GPU temperature"); r.Past.Clear(); for (int k = 500; k > 0; k--) Remember(r, 55 + 8 * (float)Math.Sin(k / 40.0), DateTime.Now.AddSeconds(-1.7 * k)); r.Item.Selected = true; }
                Application.DoEvents();
                if (deep || i == 8 || i == 16) Shot(this, Path.Combine(dir, (deep ? "deep" : "easy") + i + ".png"));
                if (i == 0) SetTab(0, 0);
                Control[] parts = DeepParts(i);
                bool two = deepIds.ContainsKey(i);
                if (easyButton.Visible != two || (two && (deep ? !deepButton.Primary : !easyButton.Primary))) wrong.Add(Tabs.SelectedTab.Text + " buttons");
                Dictionary<Control, int> all = OnPage(GridOf(i));
                if (parts.Any(c => all.ContainsKey(c) != deep)) wrong.Add(Tabs.SelectedTab.Text + " rows");
            }
        check("easy and advanced on " + deepIds.Count + " pages: " + string.Join(", ", wrong), wrong.Count == 0 && deepIds.Keys.OrderBy(k => k).SequenceEqual(new[] { 8, 16 }));
        check("more about the PC: " + string.Join("; ", moreList.Items.Cast<ListViewItem>().Select(x => x.Text)), moreList.Items.Count >= 5 && moreList.Items.Cast<ListViewItem>().Any(x => x.Text == "Memory stick"));
        check("the graph follows the selected reading", graph.Name_ == "GPU temperature" && graph.Data.Count > 100);
        string csv = ReadingsCsv(rows);
        check("readings as a table", csv.StartsWith("Time,") && csv.Split('\n')[0].Contains("GPU temperature °C") && csv.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).All(x => x.Split(',').Length == csv.Split('\n')[0].Split(',').Length));
        var s = new Session { Start = new DateTime(2026, 1, 1, 20, 0, 0), Game = "x" }; s.Seconds.Add(0); s.Average.Add(new float?[] { 60, 61.5f, null, 30, 80, 300, 8, 2800, 120, null, 97, 30 }); s.Highest.Add(new float?[Session.Count]);
        check("a session as a table", SessionCsv(s).Split('\n')[1].StartsWith("2026-01-01 20:00:00,60,61.5,,30,80,300,8,2800,120,,97,30,,"));
        check("a level for each core: " + string.Join(" ", PickedCores()), PickedCores().SequenceEqual(new[] { -10, -10, -30, 0, -10, -10, -10, -10 }) && uvPicks[0].Items.Count == 21 && uvPicks[2].Items.Count == 22 && !uvSetEach.Enabled && CoreLevels(0).Min() == CpuLink.Deepest);
        FillOwn(new[] { 3, 40 }); check("own CPU values shown", ownBoost.Text == "Efficient" && ownEpp.Value == 40); FillOwn(new[] { 9, 400 }); check("odd CPU values do no harm", ownBoost.Text == "Efficient" && ownEpp.Value == 100);
        SetAllDeep(false);
        check("easy everywhere again", Prefs.Word("view") == "" && !deepIds.Keys.Any(IsDeep));

        spots = Spots();
        var gone = new List<string>();
        foreach (var x in new[] { new[] { "never below", "Fans" }, new[] { "undervolt", "CPU tuning" }, new[] { "alert limits", "Settings" }, new[] { "vrm", "Temps and power" }, new[] { "recycle", "Storage" }, new[] { "g-sync", "GPU tuning" }, new[] { "core speed", "GPU tuning" }, new[] { "text size", "Settings" }, new[] { "boot order", "BIOS" }, new[] { "stress test", "Test and compare" }, new[] { "FAN CURVES", "Fans" }, new[] { "memory", "" } })
        {
            find.Text = x[0]; Application.DoEvents();
            var hit = found.SelectedItem as Spot;
            if (hit == null || !found.Items.Cast<Spot>().Any(h => x[1] == "" || PageName(h.Page) == x[1])) gone.Add(x[0] + " gives " + hit);
        }
        Shot(this, Path.Combine(dir, "find.png"));
        find.Text = "zzz qqq"; bool none = !found.Visible && found.Items.Count == 0; find.Text = "";
        check("the search box finds " + spots.Count + " things: " + string.Join(", ", gone), gone.Count == 0 && none && !found.Visible);
        int failed = 0;
        foreach (Spot x in spots) { found.Items.Clear(); found.Items.Add(x); found.SelectedIndex = 0; GoFound(); if (Tabs.SelectedIndex != x.Page) failed++; }
        Application.DoEvents();
        check("and every one of them opens its page", failed == 0);
        find.Text = "never below"; GoFound();
        check("something from Advanced switches to it", Tabs.SelectedTab == fansTab && IsDeep(16) && fanLeast.Parent.Parent == GridOf(16));
        UseView("usual");
        Tabs.SelectedIndex = before;
    }
}
