// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle(App.Name)]
[assembly: AssemblyProduct(App.Name)]
[assembly: AssemblyDescription("Tunes and watches a Windows gaming PC. Open source: https://github.com/" + App.Owner + "/" + App.Name)]
[assembly: AssemblyCompany("jon012198 and contributors")]
[assembly: AssemblyCopyright("Copyright (C) 2026 jon012198 and contributors. GNU GPL, version 3 or later.")]
[assembly: AssemblyVersion(About.Version + ".0.0")]
[assembly: AssemblyFileVersion(About.Version + ".0.0")]

class Release
{
    public string Version, Day; // the day as yyyy-MM-dd
    public string[] Changes;
    public string Date { get { return DateTime.ParseExact(Day, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM d, yyyy", CultureInfo.InvariantCulture); } }
}

// For every update: raise Version and add a Release on top. The self-test fails when the two do not match.
static class About
{
    public const string Version = "2.6";

    public static readonly Release[] Log =
    {
        new Release { Version = "2.6", Day = "2027-01-02", Changes = new[]
        {
            "A much shorter menu: 14 places instead of 21. What belongs together is one page with tabs now. CPU tuning has the modes and the undervolt, GPU tuning has the game settings, Test and compare has the stress test and before and after, BIOS has updates, profile and boot order, Drivers has the driver updates, and Settings has Customize. Nothing is gone.",
            "New: a short tour shows you around on a new install. You can also start it in Settings, About and updates.",
            "New: choose how the app opens, normally or always as administrator. In the tour, or in Settings, Background.",
            "Temps and power is one full page now, without Easy and Advanced. Double-click a reading to see its graph, which has more room.",
            "Easy and Advanced are only left on Fans and GPU tuning, where they hide a lot. Every other page simply shows everything, in its tabs. Parts you never use can still be hidden in Customize.",
            "Cleaner lists: no more stray lines below the last row, and all lists look the same.",
            "The hints in the search box and on Before and after can be read now, and fan choices are no longer cut off.",
            "Polished all over: tick boxes that fit the dark look, no odd gaps, colored headings in every explanation, arrows that grow with the text, and empty lists say what will be in them.",
            "Drive health: the values and the explanation fit on one page, without scroll bars inside scroll bars.",
            "Fixed: text and choices could blink for a moment when you opened another page.",
            "Fixed: the level of each core on CPU undervolt was cut off.",
            "Fixed: the names above the chart in the Problem log ran out of the picture."
        } },
        new Release { Version = "2.5", Day = "2027-01-02", Changes = new[]
        {
            "Temps and power: choose what you see right on the page. Show only the readings you select, hide one with a right-click, or pick Main ones or Only temperatures. Usual readings brings everything back.",
            "Overlay: 11 more things to show, such as a frame graph, load, speed, fans, the clock and time played. New styles, Compact and One line, and a picture of it on the page.",
            "Overlay: a key shows or hides it in the game, it can sit on your other screen, and you choose how see-through it is.",
            "Game sessions also keep FPS, the slowest 1% and load. The chart can show FPS, power, load, GPU speed or the cable pin.",
            "Game sessions: list one game, see its totals, add a note, and read how long something was too hot.",
            "Lighter: frames are only counted in a game, the overlay only draws when a number changes, and sessions are only read when you open them.",
            "The phone page is gone."
        } },
        new Release { Version = "2.4", Day = "2026-12-26", Changes = new[]
        {
            "Nothing goes into OneDrive any more. Your settings, notes, sessions and backups move from Documents to a folder that is only on this PC. Each file is checked before the old one goes.",
            "When the app itself is in a OneDrive folder, it offers to move out. Your shortcuts follow.",
            "Fixed: an update could stop with access denied when the version before it was still open."
        } },
        new Release { Version = "2.3", Day = "2026-12-26", Changes = new[]
        {
            "The app's old names are gone. Folders that still had one, such as the one in Documents, get the new name at the next start, with everything in them.",
            "The name now comes from one place in the source code, so it is the same everywhere.",
            "The small buttons at the bottom left now take the color of the page at once. Sometimes they kept the one from the page before."
        } },
        new Release { Version = "2.2", Day = "2026-12-26", Changes = new[]
        {
            "Pages, tabs and Easy or Advanced now change in one step, without parts drawing one by one. The window opens the same way.",
            "Fixed: opening Customize or switching Easy and Advanced made the app redo every setting, which took over a second."
        } },
        new Release { Version = "2.1", Day = "2026-12-26", Changes = new[]
        {
            "Long pages now have tabs, so you no longer scroll past what you do not need. Ctrl+Page Down and Ctrl+Page Up go through them, and the search box opens the right one.",
            "With very large text, the window now also fits on a smaller second screen.",
            "Temps and power: pick the reading for the graph right beside it.",
            "The program file now says who made it, under which license, and where its source code is. Windows Defender wrongly took 2.0 for a virus."
        } },
        new Release { Version = "2.0", Day = "2026-12-26", Changes = new[]
        {
            "Crash detective, on the Problem log: lays your crashes side by side and shows what they share, compared with normal play.",
            "Before and after: measure a game, change one thing, measure again, and read in plain words what it did.",
            "Overlay: FPS, the slowest 1% and temperatures in a corner of your game. FPS needs Unlock.",
            "Auto tune, on CPU undervolt: finds a level for each core by itself and goes on after a crash.",
            "Phone page: your readings on any phone on your own Wi-Fi. Off until you turn it on, and only to look at.",
            "Updates inside the app, from its own page on GitHub. It asks before it downloads.",
            App.Name + " is now free software with its source code on GitHub. The licenses of the parts it uses come with it.",
            "The readings log is twice as fast while a game runs, so there is more to see after a crash."
        } },
        new Release { Version = "1.9", Day = "2026-12-26", Changes = new[]
        {
            "A new icon: a V with a lightning bolt."
        } },
        new Release { Version = "1.8", Day = "2026-12-26", Changes = new[]
        {
            "A better name for the app: " + App.Name + ". Your settings, notes, recordings and backups stay as they are.",
            "New page: Stress test. It works the CPU, the memory, the graphics card or the graphics memory as hard as it can and checks every answer.",
            "A failed CPU test names the core. A failed test also says what to try next, and an undervolt from this app is taken off.",
            "It stops by itself when something gets too hot, when a pin of the GPU power cable carries too much, or when the pump stops.",
            "Works with NVIDIA, AMD and Intel graphics cards. Only NVIDIA cards show their temperature here, so others are not stopped by heat.",
            "Earlier tests stay in a list, also one that ended with a frozen PC."
        } },
        new Release { Version = "1.7", Day = "2026-12-26", Changes = new[]
        {
            "A new name for the app. Your settings, notes, recordings and backups stay as they are.",
            "Easy and Advanced at the top right of ten pages. Easy shows what you need most, Advanced shows everything. Customize switches all pages at once.",
            "A search box above every page finds pages, buttons, settings and readings. Ctrl+F jumps to it.",
            "Overview, advanced: memory sticks, Windows, uptime, graphics driver and network.",
            "Temps, advanced: a graph of any reading over the last hour, and all readings saved for Excel. Game sessions can be saved for Excel too.",
            "CPU modes, advanced: your own boost and speed values. CPU undervolt, advanced: a level for each core.",
            "Fans, advanced: another fan mode while a game runs.",
            "Fans, easy: four big mode buttons that work right away, with the speed each one gives now. Run the fans from here proposes a setup by itself when nothing is chosen yet, and Set up for me does it again.",
            "Fans, advanced: the curves, your own reaction times, a boost for each fan, and why the selected fan runs at its speed.",
            "A fan that turns as fast as a pump is treated as one when the app sets things up, so it runs at full speed until you say otherwise.",
            "The list shows all your fans without scrolling.",
            "Fixed: changing what a fan follows while the app ran the fans could stop fan control with a wrong message.",
            "The app's folder is tidy: the source code has its own folder."
        } },
        new Release { Version = "1.6", Day = "2026-12-26", Changes = new[]
        {
            "New page: Customize. Show or hide pages, parts of pages, readings, the box at the bottom left and each heat alert. Or pick Simple view, Show everything or Back to usual.",
            "Right-click a page in the menu to hide it or to start the app with it.",
            "Temps: an Average column, and new readings: hottest drive, PC memory, and errors on the graphics card's slot. More are ready to switch on: slot speed, card fans, graphics memory speed and load.",
            "Settings: alert limits by the degree, also for graphics memory, drives and VRM. Alert sound, how often to alert, and how often to read the sensors.",
            "Fans: Calm, Normal or Quick reaction, and a lowest speed for each fan.",
            "GPU tuning: fine steps for power and memory.",
            "The Settings page opens faster.",
            "Fixed: a page could stay cut off, without a scroll bar, after making the window small a second time.",
            "Fixed: saved choices could be lost, or the app would not open, when another program such as OneDrive held its files. A power loss while saving no longer damages them either.",
            "Fixed: after a graphics driver crash the card's readings stayed empty until the app was opened again.",
            "Fixed: when the clock went back an hour, fans run by the app could react late, and heat alerts could stay quiet.",
            "An unexpected error is now written to errors.txt and the app goes on. A drive or log that hangs can no longer hold up the fans."
        } },
        new Release { Version = "1.5", Day = "2026-12-25", Changes = new[]
        {
            "Storage: every SMART value now has its ID, the same number CrystalDiskInfo shows, and its official name. Damaged data is 0E.",
            "Select a value to read what it is, what is normal, when to worry, and the technical details.",
            "More values: warning flags, error log, each sensor, the drive's own heat limits, slowing down by heat, read and write jobs, and time at work. SATA drives show their whole table with score and limit.",
            "Copy everything puts the full list on the clipboard, without the serial number."
        } },
        new Release { Version = "1.4", Day = "2026-12-25", Changes = new[]
        {
            "Storage: Drive health (SMART) shows what each drive keeps about itself, with a plain verdict on top. Temperature, wear, life left, damage, total written, hours and more, each with what it means.",
            "NVMe drives show this without Unlock.",
            "Worth fixing: warns when a drive reports damage, failing or too much heat, also when Windows still calls it healthy."
        } },
        new Release { Version = "1.3", Day = "2026-12-25", Changes = new[]
        {
            "Game settings: 26 settings instead of 10. New are Ultra low latency, Adaptive V-Sync, a frame limit in the background, G-SYNC per game, Smooth Motion, DLSS quality, frame generation, and settings for older games.",
            "Each setting now explains when to change it, what it costs, and what every choice means.",
            "Pick what to show: what matters most, DLSS, picture, older games, or everything. Settings your card cannot do are left out."
        } },
        new Release { Version = "1.2", Day = "2026-12-25", Changes = new[]
        {
            "Every page scrolls when its content does not fit the window. Before, some pages were cut off at the bottom.",
            "The mouse wheel scrolls the page, and no longer changes a setting by accident when it is over a closed drop-down list. Page Up and Page Down work too."
        } },
        new Release { Version = "1.1", Day = "2026-12-25", Changes = new[]
        {
            "Worth fixing: Ignore any item you do not want to see. It comes back by itself if it gets a new cause, such as another crash.",
            "Worth fixing: Hide list folds it away. Show ignored lists what you ignored, with Bring back.",
            "Settings: the version number and this list of changes."
        } },
        new Release { Version = "1.0", Day = "2026-12-24", Changes = new[]
        {
            "Everything before the app had version numbers.",
            "BIOS information, updates and profiles, boot order, CPU modes and CPU undervolt.",
            "Temperatures, power pins, heat alerts, GPU tuning, fans and game settings.",
            "Drivers, storage, startup apps, game sessions, and a problem log that explains crashes."
        } }
    };

    public static string Text(IEnumerable<Release> log)
    {
        return string.Join("\n\n", log.Select(r => "Version " + r.Version + ", " + r.Date + "\n" + string.Join("\n", r.Changes.Select(c => "•  " + c))));
    }
}

partial class MainForm
{
    Button aboutButton;
    Label aboutLog;

    void AboutPart(TableLayoutPanel g)
    {
        Add(g, Heading("About"), false);
        aboutButton = Btn("What's new", ToggleChanges, false);
        Setting(g, App.Name + " " + About.Version, "Updated " + About.Log[0].Date + ".", aboutButton);
        UpdatePart(g);
        Setting(g, "Tour", "A short look at what is where. It takes about a minute.", Btn("Show me around", StartTour, false));
        aboutLog = Text_(About.Text(About.Log));
        aboutLog.Margin = new Padding(15, 4, 9, 12);
        aboutLog.Visible = false;
        Add(g, aboutLog, false);
    }

    void ToggleChanges()
    {
        Smooth();
        bool open = aboutButton.Text == "What's new";
        aboutLog.Visible = open;
        aboutButton.Text = open ? "Close" : "What's new";
        var page = (PageGrid)aboutLog.Parent;
        page.PerformLayout();
        if (open) page.ScrollBy(aboutButton.Parent.Top - Ui.S(8));
    }

    // ---------- the items the user chose not to see ----------
    static HashSet<string> Ignored() { return new HashSet<string>(Prefs.Word("ignored").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)); }

    void Ignore(Finding f, bool on)
    {
        if (f.Key == null) return; // a danger right now is always shown
        HashSet<string> all = Ignored();
        if (on) all.Add(f.Key); else all.Remove(f.Key);
        Prefs.Set("ignored", string.Join("|", all));
        if (all.Count == 0 || !AllFindings().Any(x => x.Key != null && all.Contains(x.Key))) showIgnored = false;
        ShowFindings();
    }

    static string KeyOf(params object[] parts) { return string.Join(":", parts).Replace('|', '/').Replace('\r', ' ').Replace('\n', ' '); }

    static void TestAbout(Action<string, bool> check)
    {
        System.Version built = Assembly.GetExecutingAssembly().GetName().Version;
        check("version " + About.Version + " has its own entry on top of the change log", About.Log[0].Version == About.Version && About.Log[0].Changes.Length > 0 && built.Major + "." + built.Minor == About.Version);
        check("change log runs from new to old", About.Log.Zip(About.Log.Skip(1), (a, b) => new System.Version(a.Version) > new System.Version(b.Version) && string.CompareOrdinal(a.Day, b.Day) >= 0).All(x => x));
    }

    void TestIgnore(string dir, Action<string, bool> check)
    {
        int page = Tabs.SelectedIndex;
        Tabs.SelectedIndex = 0;
        List<DateTime> before = crashes;
        int stops = shutdowns;
        crashes = new List<DateTime> { DateTime.Now.AddDays(-5) };
        missing.Clear(); missing.Add("PCI\\x");
        ShowFindings();
        int all = Findings().Count;
        Finding crash = Findings().First(x => x.Title.StartsWith("The graphics card crashed"));
        Shot(this, System.IO.Path.Combine(dir, "worth.png"));
        Ignore(crash, true); Prefs.Forget();
        check("an ignored item is gone and stays gone", Findings().Count == all - 1 && !Findings().Any(x => x.Key == crash.Key) && worthIgnored.Visible && worthIgnored.Text == "Show ignored (1)");
        crashes.Add(DateTime.Now.AddDays(-4));
        check("a newer crash comes back by itself", Findings().Any(x => x.Title.StartsWith("The graphics card crashed 2")));
        crashes.RemoveAt(1);
        worthIgnored.PerformClick();
        check("ignored items can be listed", shown.Count == all && shown.Last().Key == crash.Key);
        Shot(this, System.IO.Path.Combine(dir, "worth-ignored.png"));
        Ignore(crash, false);
        check("an item can be brought back", Findings().Count == all && !worthIgnored.Visible);
        worthHide.PerformClick(); Prefs.Forget();
        check("the list can be hidden: " + findingsTitle.Text, shown.Count == 0 && worthHide.Text == "Show list" && findingsTitle.Text.Contains("hidden"));
        Shot(this, System.IO.Path.Combine(dir, "worth-hidden.png"));
        pumpDown = "Test pump"; ShowFindings();
        check("a danger shows even then, and has no Ignore button", shown.Count == 1 && shown[0].Key == null && !findings.Controls.OfType<Button>().Any(b => b.Text == "Ignore"));
        pumpDown = "";
        worthHide.PerformClick();
        check("and shown again", shown.Count == all && worthHide.Text == "Hide list");
        foreach (Finding x in Findings()) Ignore(x, true);
        check("all ignored is not called all good: " + banner.Word, findingsTitle.Text == "Nothing else needs fixing" && banner.Word.EndsWith("ignored"));
        Prefs.Set("ignored", "");
        crashes = before; shutdowns = stops; missing.Clear();
        ShowFindings();
        Tabs.SelectedIndex = 13;
        SetTab(13, 4);
        ToggleChanges();
        Application.DoEvents();
        check("the change log opens", aboutLog.Visible && aboutLog.Text.StartsWith("Version " + About.Version));
        Shot(this, System.IO.Path.Combine(dir, "about.png"));
        ToggleChanges();
        SetTab(13, 0);
        Tabs.SelectedIndex = page;
    }
}
