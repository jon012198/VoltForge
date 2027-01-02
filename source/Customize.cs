// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// One thing the user can show or hide.
class Look
{
    public string Id, Name, Note = "";
    public int Group;
    public bool Usual = true;   // how it is until the user changes it
    public bool Simple = true;  // whether it stays in the simple view
    public Control[] Parts = new Control[0]; // the rows of a page it stands for
    public PageGrid Page;
}

class LookItem : ListViewItem
{
    public Look Is;
    public LookItem(string[] text) : base(text) { }
}

partial class MainForm
{
    const int PagesGroup = 0, PartsGroup = 1, RowsGroup = 2, SideGroup = 3, AlertGroup = 4;
    static readonly string[] LookGroups = { "Pages in the menu", "Parts of pages", "Readings on Temps and power", "Beside every page", "Heat alerts" };
    static readonly string[] LookHelp =
    {
        "A hidden page only leaves the menu, or its tabs leave the page they are on. Buttons and keys such as Ctrl+5 still open it. You can also right-click a page in the menu.",
        "Untick what you never use. The rest of the page moves up.",
        "Hiding a reading changes nothing else: lowest, highest and its heat alert go on.",
        "The small box at the bottom left. In a small window it makes room for the menu.",
        "Untick one to stop its message and beep. It still turns red. Best left on for everything, above all the GPU power cable."
    };
    const int OverviewIndex = 0, SettingsIndex = 13, CustomizeIndex = 17;

    readonly List<Look> looks = new List<Look>();
    ListView lookList = new ListView();
    ComboBox lookPick = new ThemedCombo(), startPick;
    Label lookHelp;

    // Only what differs from the usual is kept, so things added later appear by themselves.
    static HashSet<string> Flipped() { return new HashSet<string>(Prefs.Word("view").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)); }
    static void SaveFlipped(IEnumerable<string> ids) { Prefs.Set("view", string.Join("|", ids)); }

    bool Shows(string id)
    {
        Look l = looks.FirstOrDefault(x => x.Id == id);
        return l == null || l.Usual != Flipped().Contains(id);
    }

    void SetLook(string id, bool on)
    {
        if (id.StartsWith("row:") && TempsView != 0) { Prefs.Set("temps-view", "0"); if (Shows(id) == on) ApplyLooks(); } // so the choice can be seen
        if (Shows(id) == on) return;
        HashSet<string> f = Flipped();
        if (!f.Remove(id)) f.Add(id);
        SaveFlipped(f);
        ApplyLooks();
    }

    TabPage CustomizePage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Customize", out g);
        Add(g, Heading("Choose what you see"), false);
        lookPick.DropDownStyle = ComboBoxStyle.DropDownList;
        lookPick.Width = Ui.Z(330);
        lookPick.Margin = new Padding(3, 8, 14, 3);
        lookPick.AccessibleName = "What to change";
        lookPick.Items.AddRange(LookGroups);
        Add(g, Row(lookPick, Btn("Simple view", delegate { AskView("simple"); }, false), Btn("Show everything", delegate { AskView("all"); }, false), Btn("Back to usual", delegate { AskView("usual"); }, false)), false);
        lookHelp = Text_("");
        lookHelp.Tag = "muted";
        Add(g, lookHelp, false);
        lookList.View = View.Details;
        lookList.CheckBoxes = true;
        lookList.FullRowSelect = true;
        lookList.MultiSelect = false;
        lookList.ShowItemToolTips = true;
        lookList.MinimumSize = new Size(0, Ui.S(240));
        lookList.Columns.Add("Show", Ui.Z(330));
        lookList.Columns.Add("What it is", Ui.Z(560));
        lookList.ItemChecked += delegate(object o, ItemCheckedEventArgs e)
        {
            var i = (LookItem)e.Item;
            if (!IsHandleCreated || i.Checked == Shows(i.Is.Id)) return;
            // Windows also sends this while it only rebuilds the list, first without the tick and then with it. What counts is how it ends.
            BeginInvoke((Action)delegate { if (i.ListView != null && i.Checked != Shows(i.Is.Id)) { lookChanges++; SetLook(i.Is.Id, i.Checked); } });
        };
        Add(g, lookList, true);
        Add(g, Heading("Start and colors"), false);
        startPick = Pick("Page to open with", new object[0], -1, delegate(int i) { Prefs.Set("start-page", ((PageChoice)startPick.Items[i]).Index.ToString()); });
        startPick.Width = Ui.Z(210);
        Setting(g, "Page to open with", "The page you see when the app starts.", startPick);
        string[] colors = new[] { "Mix" }.Concat(Theme.All.Select(h => h.Name)).ToArray();
        Setting(g, "Colors", "Mix gives each group of pages its own color.", colorPick = Pick("Colors", colors, Math.Max(0, Array.IndexOf(colors, Theme.ColorName)), delegate(int i) { if (Theme.ColorName == colors[i]) return; Theme.SetColor(colors[i]); ApplyTheme(); }));
        Add(g, new Label(), true);
        lookPick.SelectedIndexChanged += delegate { ListLooks(); };
        return p;
    }

    ComboBox colorPick;
    int lookChanges; // for the test

    class PageChoice { public int Index; public string Text; public override string ToString() { return Text; } }

    // A drop-down for the settings cards.
    static ComboBox Pick(string name, object[] items, int now, Action<int> chosen)
    {
        var c = new ThemedCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = Ui.Z(150), Margin = new Padding(3, 5, 10, 3), AccessibleName = name, MaxDropDownItems = 14 };
        Theme.Setup(c);
        c.Items.AddRange(items);
        if (now >= 0 && now < items.Length) c.SelectedIndex = now;
        c.SelectedIndexChanged += delegate { if (c.SelectedIndex >= 0) chosen(c.SelectedIndex); };
        return c;
    }

    // Everything that can be hidden. Called once all pages exist.
    void SetupLooks()
    {
        int[] simpleAway = { 2, 3, 4, 7, 8, 11 };
        string[] what = { "", "Temperatures, power and speeds", "Cool and quiet, everyday or fastest", "Run the CPU cooler with less voltage", "Which device starts first", "Newer BIOS versions and help to install them",
            "Broken devices, old drivers and a safety copy", "Copies of your BIOS settings, and your notes", "Undervolt and overclock the graphics card", "Newer drivers from the makers", "Every game recorded: FPS, temperatures and power",
            "Programs that start with Windows", "Drive health, cleanup and what takes up space", "", "Crashes and errors, and what happened just before", "NVIDIA driver settings for each game", "Fan speeds and curves", "", "Finds out if the CPU, memory and graphics card are stable", "Measure a game before and after a change", "FPS and temperatures on top of your game" };
        foreach (int i in nav.SelectMany(b => b.Pages))
        {
            if (i == OverviewIndex || i == SettingsIndex || i == CustomizeIndex) continue; // always there, so there is a way back
            looks.Add(new Look { Id = "page:" + i, Group = PagesGroup, Name = PageText(i), Note = what[i], Simple = !simpleAway.Contains(i) });
        }

        Part("overview.banner", OverviewIndex, "Colored strip on top", "Your PC in one line, and how many things need fixing", banner);
        Part("overview.pc", OverviewIndex, "Your PC", "The table with your board, CPU, memory and more", Section(OverviewIndex, 0).Take(3).ToArray());
        foreach (var t in new[] { new[] { "cpu", "CPU tile" }, new[] { "gpu", "GPU tile" }, new[] { "water", "Water tile" } })
            looks.Add(new Look { Id = "tile:" + t[0], Group = PartsGroup, Name = "Temps and power: " + t[1], Note = "The big number with its line" });
        Part("temps.pins", 1, "GPU power cable", "The current on each of the six pins, on cards that measure it", tempsPins);

        Part("gpu.bios", 8, "Card BIOS", "The BIOS version on the graphics card", gpuBios);
        Part("gpu.help", 8, "How the undervolt works", "The explanation at the bottom", gpuHelp);
        Part("drivers.copy", 6, "Safety copy", "Save all drivers before you reinstall Windows", Section(6, 1));
        Part("drivers.old", 6, "Old drivers", "Clear out drivers that were replaced", Section(6, 2));
        Part("profile.notes", 7, "Your notes", "Your BIOS settings written down", Section(7, 1));
        Part("updates.board", 9, Pc.Laptop ? "Your PC" : "Your motherboard", "The support page of the maker", Section(9, 1));
        Part("storage.drives", 12, "Your drives", "Free space, connection and health of each drive", Section(12, 0));
        Part("storage.smart", 12, "Drive health (SMART)", "Every value a drive keeps about itself", Section(12, 1));
        Part("storage.clean", 12, "Clean up", "Files that can go", Section(12, 2));
        Part("storage.space", 12, "What takes up space", "Your biggest folders", Section(12, 3));

        DeepLooks();
        SetupTabs();
        string[] usualOff = { "GPU memory speed", "GPU memory load", "GPU fans", "GPU slot speed" };
        string[] simple = { "CPU temperature", "GPU temperature", "GPU memory", "Water", "Hottest drive", "CPU power", "CPU load", "GPU power", "GPU load" };
        var about = new Dictionary<string, string>
        {
            { "CPU temperature", "The hottest point, the one the CPU protects itself by" }, { "CPU cores", "The cores themselves" }, { "GPU temperature", "The graphics chip" }, { "GPU memory", "The memory chips on the graphics card, usually its warmest part" },
            { "Water", "Your water loop, by the sensor you picked" }, { "VRM (CPU power)", "The parts beside the CPU that feed it" }, { "Chipset", "The motherboard's own chip" }, { "CPU power", "What the CPU uses now" }, { "CPU top speed", "The fastest core at this moment" },
            { "CPU load", "How busy the CPU is" }, { "GPU power", "What the graphics card uses now" }, { "GPU voltage", "What an undervolt lowers" }, { "GPU speed", "How fast the graphics chip runs" }, { "GPU load", "How busy the graphics chip is" }, { "GPU memory used", "How full the graphics memory is" }
        };
        foreach (Row_ r in rows)
        {
            if (about.ContainsKey(r.Name)) r.About = about[r.Name];
            r.Item.ToolTipText = (r.About == "" ? "" : r.About + ".\n") + "Double-click for its graph.";
        }
        foreach (Row_ r in rows) looks.Add(new Look { Id = "row:" + r.Name, Group = RowsGroup, Name = r.Name, Note = r.About, Usual = !usualOff.Contains(r.Name), Simple = simple.Contains(r.Name) });

        Side("strip:gpu", "GPU temperature and power", "", true);
        Side("strip:cpu", "CPU temperature and load", "", true);
        Side("strip:water", "Water temperature", "Without a water sensor, the graphics memory in use shows here", true);
        Side("strip:vram", "Graphics memory in use", "", false);
        Side("strip:ram", "PC memory in use", "", false);
        Side("strip:drive", "Hottest drive", "NVMe drives", false);
        Side("strip:fans", "Graphics card fans", "", false);
        Side("strip:cable", "GPU power cable", "The pin with the most current, on cards that measure it", false);
        Side("side:size", "Text size buttons", "A- and A+. Ctrl with + or - works too", true);
        Side("side:colors", "Colors button", "You can also pick the color on this page", true);

        foreach (Row_ r in rows.Where(x => x.Warn != null)) looks.Add(new Look { Id = "alert:" + r.Name, Group = AlertGroup, Name = r.Name, Note = "Its limit is on the Settings page" });
        looks.Add(new Look { Id = "alert:cable", Group = AlertGroup, Name = "GPU power cable", Note = "Too much current on one pin, or an uneven cable" });

        foreach (Look l in looks.Where(x => x.Group == AlertGroup && !HasLimit(x.Name) && x.Id != "alert:cable")) l.Note = "At " + rows.First(r => r.Name == l.Name).Warn + "°";
        DropOldLooks();
        foreach (NavButton b in nav) PageMenu(b);
        foreach (int i in nav.SelectMany(b => b.Pages))
        {
            startPick.Items.Add(new PageChoice { Index = i, Text = PageText(i) });
            if (i == StartPage) startPick.SelectedIndex = startPick.Items.Count - 1;
        }
        lookPick.SelectedIndex = 0;
        ApplyLooks();
    }

    // Choices that no longer exist, such as Advanced on a page that now always shows everything.
    void DropOldLooks()
    {
        HashSet<string> kept = Flipped();
        if (kept.RemoveWhere(x => looks.All(l => l.Id != x)) > 0) SaveFlipped(kept);
    }

    void Side(string id, string name, string note, bool usual) { looks.Add(new Look { Id = id, Group = SideGroup, Name = name, Note = note, Usual = usual }); }

    void Part(string id, int page, string name, string note, params Control[] parts)
    {
        looks.Add(new Look { Id = "part:" + id, Group = PartsGroup, Name = Tabs.TabPages[page].Text + ": " + name, Note = note, Parts = parts, Page = GridOf(page) });
    }

    PageGrid GridOf(int page) { return Tabs.TabPages[page].Controls.OfType<PageGrid>().First(); }

    // A heading of a page and everything below it, up to the next heading.
    Control[] Section(int page, int heading)
    {
        PageGrid g = GridOf(page);
        Control[] all = g.Controls.Cast<Control>().OrderBy(c => g.GetRow(c)).ToArray();
        int[] at = Enumerable.Range(0, all.Length).Where(i => all[i] is HeadingLabel).ToArray();
        int end = heading + 1 < at.Length ? at[heading + 1] : all.Length;
        return all.Skip(at[heading]).Take(end - at[heading]).ToArray();
    }

    static int StartPage { get { return Prefs.Number("start-page", 0, Enumerable.Range(0, Glyphs.Length).ToArray()); } }

    void ListLooks()
    {
        if (lookPick.SelectedIndex < 0) return;
        lookHelp.Text = LookHelp[lookPick.SelectedIndex];
        string had = lookList.SelectedItems.Count == 0 ? "" : ((LookItem)lookList.SelectedItems[0]).Is.Id;
        lookList.BeginUpdate();
        lookList.Items.Clear();
        foreach (Look l in looks.Where(x => x.Group == lookPick.SelectedIndex))
        {
            var i = new LookItem(new[] { l.Name, l.Note }) { Is = l, Checked = Shows(l.Id), ToolTipText = l.Note };
            Theme.Paint(i);
            lookList.Items.Add(i);
            if (l.Id == had) i.Selected = true;
        }
        lookList.EndUpdate();
        Theme.FillLast(lookList);
    }

    // The heat alerts are never part of a view: nobody should lose a warning by picking a look.
    void AskView(string kind)
    {
        if (Flipped().Any(x => !x.StartsWith("alert:")) && !Ask((kind == "usual" ? "Go back to the usual view?" : kind == "all" ? "Show everything?" : "Use the simple view?") + "\n\nThis replaces what you chose to show and hide. Your heat alerts and other settings stay.")) return;
        UseView(kind);
    }

    void UseView(string kind)
    {
        if (TempsView != 0) Prefs.Set("temps-view", "0");
        SaveFlipped(Flipped().Where(x => x.StartsWith("alert:")).Concat(kind == "usual" ? new string[0]
            : looks.Where(x => x.Group != AlertGroup && x.Usual != (kind == "all" || (x.Usual && x.Simple))).Select(x => x.Id)).ToArray());
        ApplyLooks();
        ListLooks();
    }

    // Puts every page the way it was chosen. Only what is different is touched.
    void ApplyLooks()
    {
        Smooth();
        HashSet<string> flipped = Flipped();
        Dictionary<string, bool> on = looks.ToDictionary(x => x.Id, x => x.Usual != flipped.Contains(x.Id));
        // A row can be both a part of its own and a part of Advanced: it shows when both say so.
        HashSet<Control> off = LooksOff();
        var tabbed = new HashSet<Control>(tabSets.SelectMany(t => t.All));
        foreach (NavButton b in nav) b.Off = b.Pages.All(p => { bool v; return on.TryGetValue("page:" + p, out v) && !v; });
        foreach (Look l in looks.Where(x => x.Page != null))
        {
            l.Page.ShowRows(l.Parts.Where(c => off.Contains(c) && !tabbed.Contains(c)).ToArray(), false);
            l.Page.ShowRows(l.Parts.Where(c => !off.Contains(c) && !tabbed.Contains(c)).ToArray(), true);
        }
        foreach (TabSet t in tabSets) ShowTab(t, off);
        ApplyDeep();
        HashSet<string> only = TempsSet();
        ShowTiles(on["tile:cpu"] && InTemps("CPU temperature"), on["tile:gpu"] && InTemps("GPU temperature"), on["tile:water"] && InTemps("Water"));
        ListViewItem[] want = rows.Where(r => only == null ? on["row:" + r.Name] : only.Contains(r.Name)).Select(r => r.Item).ToArray();
        if (!want.SequenceEqual(temps.Items.Cast<ListViewItem>()))
        {
            temps.BeginUpdate();
            temps.Items.Clear();
            temps.Items.AddRange(want);
            foreach (ListViewItem i in want) Theme.Paint(i);
            temps.EndUpdate();
            Theme.FillLast(temps);
        }
        ShowTempsPick();
        if (lastReadings != null) ShowStrip(lastReadings, Board(lastReadings, waterKey));
        fitMenu();
    }

    void ShowTiles(params bool[] on)
    {
        Tile[] want = new[] { cpuTile, gpuTile, waterTile }.Where((t, i) => on[i]).ToArray();
        if (!want.SequenceEqual(tempsTop.Controls.Cast<Tile>()))
        {
            tempsTop.SuspendLayout();
            tempsTop.Controls.Clear();
            tempsTop.ColumnStyles.Clear();
            tempsTop.ColumnCount = Math.Max(1, want.Length);
            for (int i = 0; i < want.Length; i++) { tempsTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / want.Length)); tempsTop.Controls.Add(want[i], i, 0); }
            tempsTop.ResumeLayout();
            Theme.Apply(tempsTop);
        }
        GridOf(1).ShowRows(new Control[] { tempsTop }, want.Length > 0);
    }

    // Right-click on a page in the menu.
    void PageMenu(NavButton b)
    {
        int i = int.Parse(b.Name);
        var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkMenu()), BackColor = Theme.Field, ForeColor = Theme.Text, ShowImageMargin = false, Font = Ui.F("Segoe UI", 9f) };
        if (b.Pages.All(p => looks.Any(x => x.Id == "page:" + p))) menu.Items.Add("Hide from the menu", null, delegate { foreach (int p in b.Pages) SetLook("page:" + p, false); ListLooks(); });
        menu.Items.Add("Open the app with this page", null, delegate { startPick.SelectedIndex = Enumerable.Range(0, startPick.Items.Count).First(k => ((PageChoice)startPick.Items[k]).Index == i); });
        menu.Items.Add("Customize...", null, delegate { OpenLooks(PagesGroup); });
        b.ContextMenuStrip = menu;
    }

    void OpenLooks(int group) { lookPick.SelectedIndex = group; SetTab(CustomizeIndex, 0); Tabs.SelectedIndex = CustomizeIndex; }

    static string AlertId(string name) { return name.EndsWith("GPU power cable") ? "alert:cable" : "alert:" + name; }

    // Hides a bit of everything, for the tests.
    void HideSome()
    {
        foreach (string id in new[] { "part:storage.space", "part:storage.clean", "part:overview.pc", "part:gpu.help", "part:updates.board", "part:profile.notes", "part:drivers.old", "tile:cpu", "tile:gpu", "tile:water" }) SetLook(id, false);
    }

    void TestLooks(string dir, Action<string, bool> check)
    {
        int before = Tabs.SelectedIndex;
        Func<int, string> seen = page => string.Join(",", OnPage(GridOf(page)).OrderBy(c => c.Value).Select(c => c.Key.GetType().Name + c.Value));
        string[] full = Enumerable.Range(0, Tabs.TabCount).Select(seen).ToArray();
        float[] shares = Enumerable.Range(0, Tabs.TabCount).Select(i => GridOf(i).RowStyles.Cast<RowStyle>().Sum(s => s.Height)).ToArray();
        check("every page, part, reading and alert can be chosen: " + looks.Count, looks.Select(x => x.Id).Distinct().Count() == looks.Count && looks.All(x => x.Name != "" && !x.Id.Contains("|")) && looks.Count(x => x.Group == PagesGroup) == Tabs.TabCount - 3 && looks.Where(x => x.Page != null).All(x => x.Parts.Length > 0 && x.Parts.All(c => c != null)));
        Prefs.Set("view", "part:1.depth|page:4|part:13.depth"); DropOldLooks(); check("choices that no longer exist are dropped", Prefs.Word("view") == "page:4"); Prefs.Set("view", ""); ApplyLooks();
        check("usual view: the new extra readings are off", temps.Items.Count == rows.Count - looks.Count(x => x.Group == RowsGroup && !x.Usual) && nav.All(b => !b.Off));

        OpenLooks(PagesGroup);
        LookItem boot = lookList.Items.Cast<LookItem>().First(x => x.Is.Id == "page:11");
        boot.Checked = false; Application.DoEvents(); Prefs.Forget();
        NavButton button = nav.First(b => b.Name == "11");
        check("a page leaves the menu and that is remembered", button.Off && !button.Visible && !Shows("page:11") && Prefs.Word("view") == "page:11");
        Shot(this, Path.Combine(dir, "looks.png"));
        Tabs.SelectedIndex = 11; check("a hidden page still opens", Tabs.SelectedIndex == 11); OpenLooks(PagesGroup);
        SetLook("page:11", true); check("and comes back", button.Visible && Prefs.Word("view") == "");
        SetLook("page:4", false); NavButton shared = nav.First(b => b.Pages.Contains(4));
        check("a hidden page takes its tab along, and the others stay", !shared.Off && TabsOf(5).Links.Count(x => x.On) == 3 && TabsOf(5).Strip.Controls.Count == 4);
        SetLook("page:5", false); SetLook("page:7", false); check("with all of them hidden the place in the menu goes too", shared.Off);
        foreach (int p in shared.Pages) SetLook("page:" + p, true); check("and all of it comes back", !shared.Off && TabsOf(5).Links.All(x => x.On) && Prefs.Word("view") == "");

        HideSome();
        check("parts leave their pages", seen(12).Split(',').Length < full[12].Split(',').Length && tempsTop.Parent == null && !OnPage(GridOf(16)).ContainsKey(fanGraph) && !OnPage(GridOf(0)).ContainsKey(info));
        foreach (int i in new[] { 0, 1, 12, 16 }) { Tabs.SelectedIndex = i; Application.DoEvents(); Shot(this, Path.Combine(dir, "less" + i + ".png")); }
        ShowTemps(lastReadings ?? new Readings()); FitRows(cleanList); // hidden parts are still filled in
        UseView("usual");
        check("and come back in the same place", Enumerable.Range(0, Tabs.TabCount).All(i => seen(i) == full[i] && GridOf(i).RowStyles.Cast<RowStyle>().Sum(s => s.Height) == shares[i]) && tempsTop.Controls.Count == 3);

        OpenLooks(RowsGroup); Shot(this, Path.Combine(dir, "looks-rows.png"));
        check("no needless bar under the list", !Theme.Sideways(lookList));
        SetLook("row:GPU voltage", false); SetLook("row:GPU slot speed", true);
        check("readings chosen one by one, in their usual order", !temps.Items.Cast<ListViewItem>().Any(x => x.Text == "GPU voltage") && temps.Items.Cast<ListViewItem>().Select(x => x.Text).SequenceEqual(rows.Select(r => r.Name).Where(n => Shows("row:" + n))));

        SetLook("alert:CPU temperature", false);
        UseView("simple"); Tabs.SelectedIndex = 1; Application.DoEvents();
        check("simple view hides pages and readings, never an alert", looks.Count(x => x.Group == PagesGroup && !Shows(x.Id)) == 6 && nav.Count(b => b.Off) == 2 && temps.Items.Count <= 9 && Shows("alert:GPU temperature") && !Shows("alert:CPU temperature"));
        Shot(this, Path.Combine(dir, "simple.png"));
        var hot = new Readings { CpuTemp = 97, GpuTemp = 40 };
        int count = alertCount;
        alerts = true; hotFor.Clear(); lastAlert = DateTime.MinValue;
        for (int k = 0; k < 5; k++) ShowTemps(hot);
        check("a muted alert stays quiet, but the page still shows it", alertCount == count && tempsNote.Text.StartsWith("Too high: CPU temperature"));
        SetLook("alert:CPU temperature", true); hotFor.Clear();
        for (int k = 0; k < 5; k++) ShowTemps(hot);
        check("switched on again, it warns", alertCount == count + 1);
        alertCount = count; lastAlert = DateTime.MinValue; hotFor.Clear();

        UseView("all");
        check("show everything shows everything", looks.All(x => Shows(x.Id)) && temps.Items.Count == rows.Count);
        var r2 = new SensorHub(false).Read(); ShowTemps(r2);
        Tabs.SelectedIndex = 1; Application.DoEvents(); Shot(this, Path.Combine(dir, "everything.png"));
        check("the new readings are read: " + string.Join(", ", rows.Where(x => x.About != "" && x.Get(r2) != null).Select(x => x.Name + " " + Show(x.Get(r2), x))), r2.RamUsed > 1 && r2.RamUsed < r2.RamTotal && r2.DriveTemp > 10 && r2.GpuSlot > 100 && r2.GpuSlotErrors != null && r2.GpuMemoryClock > 0);
        check("the box beside the pages grows with its lines", strip.Lines.Length >= 6 && strip.Height == Ui.S(16) + Ui.S(26) * strip.Lines.Length && nav.Max(n => n.Bottom) <= nav[0].Parent.ClientSize.Height);
        foreach (string id in new[] { "strip:gpu", "strip:cpu", "strip:water", "strip:vram", "strip:ram", "strip:drive", "strip:fans", "strip:cable", "side:size", "side:colors" }) SetLook(id, false);
        check("and goes when it is empty", !strip.Visible && !themeButton.Visible);
        UseView("usual");
        check("usual again", strip.Lines.Length == 3 && strip.Visible == (strip.Height > 0 && strip.Visible) && Prefs.Word("view") == "");

        Row_ a = rows.First(x => x.Name == "GPU temperature");
        ResetRow(a); ShowTemps(new Readings { GpuTemp = 40 }); ShowTemps(new Readings { GpuTemp = 60 });
        check("average next to lowest and highest", a.Item.SubItems[2].Text == "40 °C" && a.Item.SubItems[3].Text == "60 °C" && a.Item.SubItems[4].Text == "50 °C" && a.Item.SubItems[5].Text == a.Normal);
        ResetRow(a);

        check("starts with Overview until another page is chosen", StartPage == 0);
        startPick.SelectedIndex = 1; Prefs.Forget(); check("start page remembered", StartPage == ((PageChoice)startPick.Items[1]).Index && StartPage != 0); startPick.SelectedIndex = 0;
        string color = Theme.ColorName; colorPick.SelectedIndex = 3; check("color picked from the list", Theme.ColorName == "Violet" && themeButton.Text == "Colors: Violet"); Shot(this, Path.Combine(dir, "violet.png")); colorPick.SelectedItem = color;
        Tabs.SelectedIndex = before;
    }
}
