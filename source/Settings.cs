// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// The app's own choices, the tray icon, and making sure only one copy runs.

static class Prefs
{
    static string FilePath { get { return Path.Combine(MainForm.UserDir, "settings.txt"); } }
    static Dictionary<string, string> all;
    static readonly Dictionary<string, string> early = new Dictionary<string, string>(); // chosen while the file could not be read
    static string readFrom;
    static bool read;
    static int tried;

    static Dictionary<string, string> All()
    {
        if (all != null && readFrom == FilePath && (read || unchecked(Environment.TickCount - tried) < 2000)) return all;
        if (readFrom != FilePath) early.Clear();
        all = new Dictionary<string, string>();
        readFrom = FilePath;
        try
        {
            foreach (string l in Disk.Lines(Disk.Read(FilePath) ?? "")) { int i = l.IndexOf('='); if (i > 0) all[l.Substring(0, i).Trim()] = l.Substring(i + 1).Trim(); }
            read = true;
        }
        catch (IOException) { read = false; tried = Environment.TickCount; } // the usual choices for now, and nothing is written over the file
        foreach (var x in early) all[x.Key] = x.Value;
        if (read && early.Count > 0) { early.Clear(); Write(); }
        return all;
    }

    static void Write() { Disk.Save(FilePath, string.Concat(all.Select(x => x.Key + "=" + x.Value + Environment.NewLine))); }

    public static void Forget() { all = null; }
    public static bool On(string key, bool usual) { string v; return All().TryGetValue(key, out v) ? v == "on" : usual; }
    public static int Number(string key, int usual, int[] allowed) { string v; int n; return All().TryGetValue(key, out v) && int.TryParse(v, out n) && allowed.Contains(n) ? n : usual; }
    public static string Word(string key) { string v; return All().TryGetValue(key, out v) ? v : ""; }
    public static void Set(string key, bool on) { Set(key, on ? "on" : "off"); }
    public static void Set(string key, string value)
    {
        All()[key] = value;
        if (read) Write(); else early[key] = value;
    }
}

// Two copies would record every game twice, so a second start only brings the first one to the front.
static class OneCopy
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr w, uint m, IntPtr a, IntPtr b);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr w, uint m, uint action, IntPtr info);
    public static readonly int ShowMessage = (int)RegisterWindowMessageW(App.Name + ".Show");
    static readonly List<Mutex> mine = new List<Mutex>();

    // Waits a little when the old window is still closing, for example after Unlock.
    public static bool Claim(bool wait)
    {
        foreach (string n in App.AllNames) // the old names too: an earlier version may still be open
        {
            Mutex m = null;
            bool got = false;
            try
            {
                m = new Mutex(false, n + ".OneCopy");
                try { got = m.WaitOne(wait ? 8000 : 0); }
                catch (AbandonedMutexException) { got = true; }
            }
            catch (UnauthorizedAccessException) { } // the other copy runs as administrator
            if (got) { mine.Add(m); continue; }
            if (m != null) m.Dispose();
            Release();
            return false;
        }
        return true;
    }

    public static void Release() { foreach (Mutex m in mine) { m.ReleaseMutex(); m.Dispose(); } mine.Clear(); }
    public static void ShowOther()
    {
        AllowSetForegroundWindow(-1);
        foreach (string n in App.AllNames) PostMessage((IntPtr)0xFFFF, RegisterWindowMessageW(n + ".Show"), IntPtr.Zero, IntPtr.Zero);
    }
    public static void Listen(IntPtr w) { ChangeWindowMessageFilterEx(w, (uint)ShowMessage, 1, IntPtr.Zero); } // lets a normal start reach an administrator window
}

class DarkMenu : ProfessionalColorTable
{
    public override Color MenuItemSelected { get { return Theme.Disabled; } }
    public override Color MenuItemSelectedGradientBegin { get { return Theme.Disabled; } }
    public override Color MenuItemSelectedGradientEnd { get { return Theme.Disabled; } }
    public override Color MenuItemBorder { get { return Theme.Border; } }
    public override Color MenuBorder { get { return Theme.Border; } }
    public override Color ToolStripDropDownBackground { get { return Theme.Field; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Field; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Field; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Field; } }
}

partial class MainForm
{
    // Every degree in a sensible range.
    static int[] Range(int low, int high) { return Enumerable.Range(low, high - low + 1).ToArray(); }
    static readonly int[] CpuLimits = Range(70, 95), GpuLimits = Range(65, 87), WaterLimits = Range(35, 60), MemoryLimits = Range(80, 105), VrmLimits = Range(70, 105), DriveLimits = Range(55, 80);
    static readonly int[] AlertAgain = { 2, 5, 10, 30, 60 }, Paces = { 1000, 1500, 2000, 3000, 5000 };
    static int MemoryLimit { get { return Prefs.Number("vram-limit", 95, MemoryLimits); } }
    static int VrmLimit { get { return Prefs.Number("vrm-limit", 95, VrmLimits); } }
    static int DriveLimit { get { return Prefs.Number("drive-limit", 75, DriveLimits); } }
    static bool HasLimit(string row) { return row != "Chipset"; }
    static int CpuLimit { get { return Prefs.Number("cpu-limit", 90, CpuLimits); } }
    static int GpuLimit { get { return Prefs.Number("gpu-limit", 83, GpuLimits); } }
    static int WaterLimit { get { return Prefs.Number("water-limit", 50, WaterLimits); } }
    bool quitting, startHidden;
    Button settingsAlert, settingsRecord, settingsLog, settingsTray, settingsStart, settingsSound, settingsAdmin;

    TabPage SettingsPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Settings", out g);
        g.AutoScroll = true;
        Add(g, Heading("Heat alerts"), false);
        settingsAlert = Btn("", ToggleAlerts, false);
        Setting(g, "Heat alerts", "A beep and a message when a temperature or the GPU power cable goes past its limit.", settingsAlert);
        FlowLayoutPanel limits = Row(Limit("CPU", "cpu-limit", CpuLimits, CpuLimit), Limit("GPU", "gpu-limit", GpuLimits, GpuLimit), Limit("Water", "water-limit", WaterLimits, WaterLimit));
        limits.Dock = DockStyle.None;
        limits.WrapContents = false;
        Setting(g, "Alert limits", "Also when the Temps page turns red. The usual ones are 90, 83 and 50.", limits);
        FlowLayoutPanel more = Row(Limit("Graphics memory", "vram-limit", MemoryLimits, MemoryLimit), Limit("Drives", "drive-limit", DriveLimits, DriveLimit));
        if (rows.Any(r => r.Name.StartsWith("VRM"))) more.Controls.Add(Limit("VRM", "vrm-limit", VrmLimits, VrmLimit));
        more.Dock = DockStyle.None;
        more.WrapContents = false;
        Setting(g, "More limits", "The usual ones are 95, 75" + (more.Controls.Count == 3 ? " and 95." : "."), more);
        Setting(g, "Choose the alerts", "Switch them on or off one by one, for example only the graphics card.", Btn("Choose", delegate { OpenLooks(AlertGroup); }, false));
        settingsSound = Btn("", delegate { Prefs.Set("alert-sound", !Prefs.On("alert-sound", true)); ShowSettings(); }, false);
        Setting(g, "Alert sound", "The beep. Off, only the message shows.", settingsSound);
        Setting(g, "Alert again after", "While something stays too hot.", Pick("Alert again after", AlertAgain.Select(x => (object)(x + " minutes")).ToArray(), Array.IndexOf(AlertAgain, Prefs.Number("alert-again", 10, AlertAgain)), delegate(int i) { Prefs.Set("alert-again", AlertAgain[i].ToString()); }));
        Add(g, Heading("Readings and recording"), false);
        Setting(g, "Read the sensors every", "Faster shows short peaks, slower uses less CPU. At least every 1.5 seconds while the app runs your fans.", Pick("Read the sensors every", Paces.Select(x => (object)((x / 1000.0).ToString("0.#") + (x == 1000 ? " second" : " seconds"))).ToArray(), Array.IndexOf(Paces, Prefs.Number("pace", 1500, Paces)), delegate(int i) { Prefs.Set("pace", Paces[i].ToString()); }));
        settingsRecord = Btn("", delegate { SetRecording(!Prefs.On("record", true)); }, false);
        Setting(g, "Record games", "Temperatures and power of every game, on the Game sessions page.", settingsRecord);
        settingsLog = Btn("", delegate { Prefs.Set("log", !Logging); ShowSettings(); ListProblems(); }, false);
        Setting(g, "Readings log", "Saves every reading, every 1.5 seconds in a game, so a crash can be explained. Kept for 14 days.", settingsLog);
        Add(g, Heading("Running in the background"), false);
        settingsTray = Btn("", delegate { Prefs.Set("tray", !Prefs.On("tray", false)); ShowSettings(); }, false);
        Setting(g, "Keep running when I close it", "The window goes to the icon by the clock, so alerts and recording carry on.", settingsTray);
        settingsStart = Btn("", delegate { Startup.SetOwn(!Startup.OwnOn()); ShowSettings(); ListStartup(); }, false);
        Setting(g, "Start with Windows", "Starts at the clock without a window. CPU and water readings still need Unlock.", settingsStart);
        settingsAdmin = Btn("", delegate { Prefs.Set("admin", !Prefs.On("admin", false)); ShowSettings(); }, false);
        Setting(g, "Open as administrator", "No Unlock needed, but Windows asks every time. Not used when it starts with Windows.", settingsAdmin);
        Add(g, Heading("Your files"), false);
        Setting(g, "Notes, profiles, sessions and history", (DataInCloud ? "They could not be moved out of OneDrive yet. The app tries again at the next start." : "Only on this PC, not in OneDrive. Back up saves a copy where you like."), Btn("Open folder", delegate { Directory.CreateDirectory(UserDir); Open(UserDir); }, false));
        FlowLayoutPanel both = Row(Btn("Back up", BackUpApp, false), Btn("Restore", RestoreApp, false));
        both.Dock = DockStyle.None;
        both.WrapContents = false;
        Setting(g, "Backup", "Settings, notes, GPU preset, BIOS profiles, sessions and history in one ZIP. Handy before you reinstall Windows.", both);
        AboutPart(g);
        Add(g, new Label(), true);
        ShowSettings();
        FormClosed += delegate { if (tray != null) tray.Dispose(); };
        return p;
    }

    void Setting(TableLayoutPanel g, string title, string help, Control c)
    {
        var row = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(3, 0, 9, 8), Tag = "card" };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var text = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(12, 7, 3, 9) };
        Label t = Text_(title), h = Text_(help);
        t.Font = Ui.F("Segoe UI Semibold", 10f);
        t.Margin = h.Margin = new Padding(0, 1, 0, 0);
        h.Tag = "muted";
        text.Controls.Add(t, 0, 0);
        text.Controls.Add(h, 0, 1);
        c.Anchor = AnchorStyles.Right;
        if (c is Button) { c.AccessibleName = title; c.Margin = new Padding(3, 3, 10, 3); }
        row.Controls.Add(text, 0, 0);
        row.Controls.Add(c, 1, 0);
        Add(g, row, false);
    }

    Control Limit(string name, string key, int[] choices, int now)
    {
        Label l = Text_(name);
        l.Margin = new Padding(8, 8, 2, 3);
        var c = new ThemedCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = Ui.Z(84), MaxDropDownItems = 14, Margin = new Padding(3, 5, 6, 3), AccessibleName = name + " alert limit" };
        Theme.Setup(c);
        foreach (int x in choices) c.Items.Add(x + "°");
        c.SelectedIndex = Array.IndexOf(choices, now);
        c.SelectedIndexChanged += delegate
        {
            Prefs.Set(key, choices[c.SelectedIndex].ToString());
            UseLimits();
            if (lastReadings != null && !Testing) ShowTemps(lastReadings);
        };
        FlowLayoutPanel both = Row(l, c);
        both.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        both.Dock = DockStyle.None;
        both.WrapContents = false;
        both.Margin = new Padding(0);
        return both;
    }

    void UseLimits()
    {
        foreach (Row_ r in rows)
        {
            if (r.Name == "CPU temperature" || r.Name == "CPU cores") r.Warn = CpuLimit;
            if (r.Name == "GPU temperature") r.Warn = GpuLimit;
            if (r.Name == "GPU memory") r.Warn = MemoryLimit;
            if (r.Name.StartsWith("VRM")) r.Warn = VrmLimit;
            if (r.Name == "Hottest drive") r.Warn = DriveLimit;
            if (r.Name == "Water") { r.Warn = WaterLimit; r.Normal = "25-40. Keep it under " + WaterLimit; if (r.Item != null) r.Item.SubItems[5].Text = r.Normal; }
        }
    }

    void ToggleAlerts()
    {
        alerts = !alerts;
        Disk.Save(AlertFile, alerts ? "on" : "off");
        AlertText();
        ShowSettings();
    }

    void ShowSettings()
    {
        if (settingsStart == null) return;
        Action<Button, bool> show = delegate(Button b, bool on) { b.Text = on ? "On" : "Off"; ((ThemedButton)b).Primary = on; b.Invalidate(); };
        show(settingsAlert, alerts);
        show(settingsSound, Prefs.On("alert-sound", true));
        show(settingsRecord, Prefs.On("record", true));
        show(settingsLog, Logging);
        show(settingsTray, Prefs.On("tray", false));
        show(settingsStart, Startup.OwnOn());
        show(settingsAdmin, Prefs.On("admin", false));
        if (!Testing && (Prefs.On("tray", false) || startHidden)) Tray().Visible = true;
        else if (tray != null) tray.Visible = false;
    }

    TabPage trayPage; // where a click on the last message leads

    // ---------- the icon by the clock ----------
    NotifyIcon Tray()
    {
        if (tray != null) return tray;
        tray = new NotifyIcon { Icon = AppMark.Icon, Text = App.Name };
        var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkMenu()), BackColor = Theme.Field, ForeColor = Theme.Text, ShowImageMargin = false, Font = Ui.F("Segoe UI", 9f) };
        menu.Items.Add("Open", null, delegate { ComeBack(null); });
        menu.Items.Add("Temps and power", null, delegate { ComeBack(tempsTab); });
        menu.Items.Add("Game sessions", null, delegate { ComeBack(sessionsTab); });
        var modes = new ToolStripMenuItem("Fan mode");
        modes.DropDown.BackColor = Theme.Field;
        for (int i = 0; i < FanPlan.Modes.Length; i++) { string mode = FanPlan.Modes[i]; modes.DropDownItems.Add(new ToolStripMenuItem(FanPlan.ModeNames[i], null, delegate { SetFanMode(mode); }) { ForeColor = Theme.Text, Tag = mode }); }
        menu.Items.Add(modes);
        menu.Opening += delegate { modes.Visible = fansOn; foreach (ToolStripMenuItem x in modes.DropDownItems) x.Checked = (string)x.Tag == fanPlan.Mode; };
        menu.Items.Add("Quit", null, delegate { Quit(); });
        tray.ContextMenuStrip = menu;
        tray.BalloonTipClicked += delegate { ComeBack(trayPage ?? tempsTab); };
        tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ComeBack(null); };
        return tray;
    }

    void Quit()
    {
        quitting = true;
        Close();
        quitting = false; // still open when unsaved notes stopped it
    }

    void ComeBack(TabPage page)
    {
        startHidden = false;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (page != null) Tabs.SelectedTab = page;
    }

    // Started with Windows: everything runs, but no window opens until it is asked for.
    protected override void SetVisibleCore(bool value)
    {
        if (startHidden && value)
        {
            if (!IsHandleCreated) CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!shownOnce) Curtain.Cloak(this, true);
        if (!Testing) OneCopy.Listen(Handle);
    }

    bool ToTray(CloseReason why) { return why == CloseReason.UserClosing && !quitting && !reopen && Prefs.On("tray", false); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (ToTray(e.CloseReason))
        {
            e.Cancel = true;
            try { if (notesDirty) SaveNotes(); } catch (Exception) { } // still open, so nothing is lost; asked again on Quit
            SaveWindow();
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    static void TestSettings(Action<string, bool> check)
    {
        check("usual settings", CpuLimit == 90 && GpuLimit == 83 && WaterLimit == 50 && Prefs.On("record", true) && !Prefs.On("tray", false));
        Prefs.Set("water-limit", "45"); Prefs.Set("tray", true); Prefs.Forget();
        check("settings remembered", WaterLimit == 45 && Prefs.On("tray", false));
        Prefs.Set("water-limit", "4500"); Prefs.Forget();
        check("a nonsense limit is ignored", WaterLimit == 50);
        Prefs.Set("water-limit", "50"); Prefs.Set("tray", false);
        check("limits by the degree", MemoryLimit == 95 && VrmLimit == 95 && DriveLimit == 75 && GpuLimits.Contains(83) && GpuLimits.Contains(82) && CpuLimits.Contains(90) && WaterLimits.Contains(50));
        check("readings keep up while the app runs the fans", Pace(5000, true, false) == 1500 && Pace(1000, true, true) == 1000 && Pace(5000, false, true) == 5000 && Pace(1500, false, false) == 3000);
    }
}
