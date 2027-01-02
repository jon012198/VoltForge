// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

// VoltForge: uses only documented Windows/UEFI features.
// It never writes BIOS settings memory directly and never flashes the chip itself.

class BootEntry
{
    public string Id;
    public string Name;
    public override string ToString() { return Name + "   " + Id; }
}

class BootConfig
{
    public List<BootEntry> Ordered = new List<BootEntry>();

    // Parses "bcdedit /enum firmware". Only the {ids} and the untranslated
    // "displayorder"/"description" names are used, so it works in any Windows language.
    public static BootConfig Parse(string text)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (string block in Regex.Split(text.Replace("\r", ""), "\n\\s*\n"))
        {
            string[] lines = block.Split('\n').Where(l => l.Trim().Length > 0).ToArray();
            int dash = Array.FindIndex(lines, l => Regex.IsMatch(l, "^-{5,}\\s*$"));
            if (dash < 0 || dash + 1 >= lines.Length) continue;
            Match idMatch = Regex.Match(lines[dash + 1], "\\{[^}]+\\}");
            if (!idMatch.Success) continue;
            string id = idMatch.Value;
            bool inOrder = false;
            for (int i = dash + 2; i < lines.Length; i++)
            {
                bool continuation = char.IsWhiteSpace(lines[i][0]);
                if (!continuation) inOrder = false;
                Match d = Regex.Match(lines[i], "^description\\s+(.+)$");
                if (d.Success) names[id] = d.Groups[1].Value.Trim();
                if (id.Equals("{fwbootmgr}", StringComparison.OrdinalIgnoreCase))
                {
                    if (lines[i].StartsWith("displayorder")) inOrder = true;
                    if (inOrder)
                    {
                        Match g = Regex.Match(lines[i], "\\{[^}]+\\}");
                        if (g.Success) order.Add(g.Value);
                    }
                }
            }
        }
        var cfg = new BootConfig();
        foreach (string id in order)
            cfg.Ordered.Add(new BootEntry { Id = id, Name = names.ContainsKey(id) ? names[id] : "Unknown device" });
        return cfg;
    }
}

static class Sys
{
    public static bool IsAdmin()
    {
        return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string Tool(string exe) { return Path.Combine(Environment.SystemDirectory, exe); }

    public static string Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(Tool(exe), args);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using (Process p = Process.Start(psi))
        {
            Task<string> err = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0)
                throw new Exception(exe + " failed (code " + p.ExitCode + "): " + (output + " " + err.Result).Trim());
            return output;
        }
    }

    public static List<Dictionary<string, object>> Wmi(string scope, string query)
    {
        var rows = new List<Dictionary<string, object>>();
        try
        {
            using (var s = new ManagementObjectSearcher(scope, query))
                foreach (ManagementObject o in s.Get())
                {
                    var row = new Dictionary<string, object>();
                    foreach (PropertyData p in o.Properties) row[p.Name] = p.Value;
                    rows.Add(row);
                }
        }
        catch (Exception) { } // shown to the user as "Unknown"
        return rows;
    }

    public static string Str(List<Dictionary<string, object>> rows, string key)
    {
        if (rows.Count == 0 || !rows[0].ContainsKey(key) || rows[0][key] == null) return "Unknown";
        return rows[0][key].ToString().Trim();
    }

    // Reads the same value Explorer shows; does not need administrator rights.
    public static string BitLocker()
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            string root = Path.GetPathRoot(Environment.SystemDirectory);
            object v = shell.NameSpace(root).Self.ExtendedProperty("System.Volume.BitLockerProtection");
            if (v == null) return "Unknown";
            switch (Convert.ToInt32(v))
            {
                case 1: case 6: return "On";
                case 2: return "Off";
                case 3: return "Encrypting";
                case 4: return "Decrypting";
                case 5: return "Suspended";
                default: return "Unknown";
            }
        }
        catch (Exception) { return "Unknown"; }
    }
}

static class BiosFile
{
    public static bool LooksRight(string name, long size)
    {
        return Pc.Brand.Image != null && Pc.Brand.Image(name, size);
    }

    // Returns the image name, and copies it to destDir when destDir is given.
    public static string Process(string source, string destDir)
    {
        if (Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using (ZipArchive zip = ZipFile.OpenRead(source))
            {
                List<ZipArchiveEntry> hits = zip.Entries.Where(e => LooksRight(e.Name, e.Length)).ToList();
                if (hits.Count != 1)
                    throw new Exception("Expected one " + Pc.Brand.Name + " BIOS image in this ZIP but found " + hits.Count + ".");
                if (destDir != null)
                    CopyVerified(delegate { return hits[0].Open(); }, Path.Combine(destDir, hits[0].Name));
                return hits[0].Name;
            }
        }
        if (!LooksRight(source, new FileInfo(source).Length))
            throw new Exception("This does not look like a " + Pc.Brand.Name + " BIOS image. Pick the ZIP from the support page for your board.");
        string name = Path.GetFileName(source);
        if (destDir != null) CopyVerified(delegate { return File.OpenRead(source); }, Path.Combine(destDir, name));
        return name;
    }

    static string Hash(Stream s)
    {
        using (s) using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s));
    }

    public static void CopyVerified(Func<Stream> open, string dest)
    {
        using (Stream input = open())
        using (var output = new FileStream(dest, FileMode.Create, FileAccess.Write))
        {
            input.CopyTo(output);
            output.Flush(true);
        }
        if (Hash(open()) != Hash(File.OpenRead(dest)))
            throw new Exception("The copy does not match the original. Do not use it; try another USB drive.");
    }
}

class CpuMode
{
    public string Name, Details;
    public int Boost, Epp; // -1 = this entry only explains something
    public bool AmdOnly;
}

// CPU behaviour through the normal Windows power plan. No driver and no overclocking.
static class Power
{
    const string BoostId = "be337238-0d82-4146-a960-4f3749d470c7";
    const string EppId = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863";
    const string Cpu = "54533251-82be-4824-96c1-47b60b740d00";
    const string GuidRx = "[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}";

    public static string Active() { return Regex.Match(Sys.Run("powercfg.exe", "/getactivescheme"), GuidRx).Value; }

    static int ReadOne(string plan, string id)
    {
        // The last two 0x values are always plugged in, then battery, in every Windows language.
        MatchCollection m = Regex.Matches(Sys.Run("powercfg.exe", "/qh " + plan + " " + Cpu + " " + id), "0x([0-9a-fA-F]{8})");
        if (m.Count < 2) throw new Exception("Windows did not report the CPU power settings.");
        return Convert.ToInt32(m[m.Count - 2].Groups[1].Value, 16);
    }

    public static int[] Read(string plan) { return new[] { ReadOne(plan, BoostId), ReadOne(plan, EppId) }; }

    public static void Write(string plan, int boost, int epp)
    {
        Sys.Run("powercfg.exe", "/setacvalueindex " + plan + " " + Cpu + " " + BoostId + " " + boost);
        Sys.Run("powercfg.exe", "/setacvalueindex " + plan + " " + Cpu + " " + EppId + " " + epp);
        int[] now = Read(plan);
        if (now[0] != boost || now[1] != epp) throw new Exception("Windows did not keep the new CPU settings.");
    }

    public static string Duplicate(string plan) { return Regex.Match(Sys.Run("powercfg.exe", "/duplicatescheme " + plan), GuidRx).Value; }
}

partial class MainForm : Form
{
    static readonly CpuMode[] Modes = new[]
    {
        new CpuMode { Name = "Cool and quiet", Boost = 0, Epp = 50, Details =
            "WHAT IT DOES\nTurns off boost, the extra speed the CPU adds on top of its normal speed.\n\n" +
            "WHAT YOU WILL NOTICE\nLess heat and quieter fans.\n\n" +
            "THE DOWNSIDE\nLower frame rates in games that lean on the CPU. Good for browsing, video and work.\n\n" +
            "RISK\nNone to the hardware. Switch back at any time." },
        new CpuMode { Name = "Everyday (Windows default)", Boost = 2, Epp = 25, Details =
            "WHAT IT DOES\nLets the CPU boost when there is work and slow down when there is not.\n\n" +
            "WHAT YOU WILL NOTICE\nFull gaming speed. This is the right choice most of the time.\n\n" +
            "THE DOWNSIDE\nNone. These are the standard settings.\n\n" +
            "RISK\nNone." },
        new CpuMode { Name = "Fastest response", Boost = 2, Epp = 0, Details =
            "WHAT IT DOES\nTells the CPU to always prefer speed over saving power.\n\n" +
            "WHAT YOU WILL NOTICE\nIt speeds up a little sooner. Top speed is the same as Everyday, so do not expect a big jump in games.\n\n" +
            "THE DOWNSIDE\nMay use more power and run warmer in light use.\n\n" +
            "RISK\nNone to the hardware. This is not overclocking." },
        new CpuMode { Name = "Explain: EXPO and XMP", Boost = -1, Details =
            "IN PLAIN WORDS\nYour RAM's advertised speed. Until EXPO or XMP is on (EXPO for DDR5 on AMD, XMP or DOCP for DDR4), the RAM runs at a slower safe speed.\n\n" +
            "WORTH IT?\nYes, if your kit is rated faster than it is running. See Memory speed on the Overview tab.\n\n" +
            "RISK\nLow, but it counts as overclocking. If the PC will not start, reset the BIOS (clear CMOS).\n\n" +
            "WHERE\nIn the BIOS, once. Look for XMP, EXPO or DOCP. The first start afterwards can take several minutes." },
        new CpuMode { Name = "Explain: Curve Optimizer (undervolt)", AmdOnly = true, Boost = -1, Details =
            "IN PLAIN WORDS\nGives the CPU slightly less voltage. It runs cooler, and often boosts a little higher.\n\n" +
            "WHAT THE NUMBERS MEAN\nNegative means less voltage. -10 is gentle, -20 is moderate, and -30 is where many chips become unstable.\n\n" +
            "RISK\nToo low causes crashes or errors, sometimes only when idle. Every chip is different, so go in small steps and test.\n\n" +
            "WHERE\nTry it under CPU tuning, Undervolt. To keep it for good, set it in the BIOS under Precision Boost Overdrive." },
        new CpuMode { Name = "Explain: PBO", AmdOnly = true, Boost = -1, Details =
            "IN PLAIN WORDS\nPrecision Boost Overdrive raises the CPU's power limits so it can boost for longer.\n\n" +
            "WORTH IT?\nOn its own it does little in games, which rarely reach the power limit. Curve Optimizer helps more.\n\n" +
            "RISK\nMore heat, and it counts as overclocking, which can affect the warranty.\n\n" +
            "WHERE\nIn the BIOS, under Precision Boost Overdrive." }
    }.Where(m => Pc.CurveOptimizer || !m.AmdOnly).ToArray();
    ListBox modeList = new ListBox();
    StoryBox modeText = new StoryBox();
    Label modeStatus, liveSpeed;
    Button modeApply;
    TabPage cpuTab;
    Timer liveTimer = new Timer();
    bool liveBusy;
    Button themeButton;
    static string DataDir { get { return Home(Environment.SpecialFolder.CommonApplicationData); } }
    static string BackupFile { get { return Path.Combine(DataDir, "boot-order-backup.txt"); } }

    public TabControl Tabs = new ThemedTabs();
    ListView info = new ListView();
    ListBox boot = new ListBox();
    Label bootStatus, fileStatus, updateStatus;
    ComboBox drives = new ThemedCombo();
    Button prepare;
    List<Button> bootButtons = new List<Button>();
    string biosSource;
    // Personal files live on this PC, outside Documents, so OneDrive never copies them. Settings has a button that opens the folder.
    // Another folder can be given for trying things out.
    public static string UserDir = App.Variable("DATA") ?? Place.Data();

    static string Home(Environment.SpecialFolder where) { return App.FolderIn(Environment.GetFolderPath(where)); }

    // Folders from before the app had this name and place. At the start, before anything in them is open.
    static void MoveFolders()
    {
        if (App.Variable("DATA") != null) return;
        App.RenameIn(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        UserDir = Place.MoveData();
    }
    // The one board whose newest BIOS and sensor names are known exactly. Others get the general version.
    public const string MyBoard = "X870 AORUS ELITE WIFI7 ICE";
    const string BoardPage = "https://www.gigabyte.com/Motherboard/X870-AORUS-ELITE-WIFI7-ICE-rev-10-11/support";
    ListView devices = new ListView();
    TextBox notes = new TextBox();
    Label changes, deviceStatus, notesStatus;
    TabPage devicesTab;
    Timer usbTimer = new Timer();
    bool copying, notesDirty;
    string model = "Unknown", biosVersion = "Unknown", bitlocker = "Unknown";

    public static bool Testing;
    protected override bool ShowWithoutActivation { get { return Testing; } }

    public MainForm()
    {
        Trail("building");
        Text = App.Name + (Sys.IsAdmin() ? " (Administrator)" : "");
        Font = Ui.F("Segoe UI", 10f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Rectangle room = Screen.PrimaryScreen.WorkingArea;
        ClientSize = new Size(Math.Min(Ui.S(1060), room.Width * 9 / 10), Math.Min(Ui.S(800), room.Height * 9 / 10));
        MinimumSize = new Size(Math.Min(Ui.Z(980), ClientSize.Width), Math.Min(Ui.S(616), Math.Min(ClientSize.Height, Screen.AllScreens.Min(x => x.WorkingArea.Height)))); // it must also fit on a second, smaller screen
        StartPosition = FormStartPosition.CenterScreen;
        Theme.Load();
        Icon = AppMark.Icon;
        foreach (ListView v in new[] { info, devices, oldDrivers, temps, parts, sessions, compareList, startups, cleanList, smartList, problemList, gameList, fanList, sizeList, lookList, stressList, trialList }) Theme.Setup(v);
        foreach (ListBox v in new[] { modeList, boot, profiles }) Theme.Setup(v);
        foreach (ComboBox c in new[] { drives, uvLevel, waterPick, gpuPreset, profileDrives, problemPick, gamePick, goalPick, valuePick, fanFollow, curvePick, fanReact, fanLeast, sizeDrive, lookPick }) Theme.Setup(c);
        SetupInfo();
        changes = Text_("");
        ReadBoard();
        changes.Text = "Checking your PC...";
        Tabs.Dock = DockStyle.Fill;
        Tabs.Padding = new Point(13, 6);
        Tabs.TabPages.Add(OverviewPage());
        Trail("overview built");
        tempsTab = TempsPage();
        Trail("temps built");
        Tabs.TabPages.Add(tempsTab);
        cpuTab = CpuPage();
        Tabs.TabPages.Add(cpuTab);
        Trail("cpu built");
        uvTab = UndervoltPage();
        Trail("uv built");
        Tabs.TabPages.Add(uvTab);
        Tabs.TabPages.Add(BootPage());
        Tabs.TabPages.Add(UpdatePage());
        devicesTab = DevicesPage();
        Tabs.TabPages.Add(devicesTab);
        Tabs.TabPages.Add(NotesPage());
        Trail("notes built");
        gpuTab = GpuPage();
        Tabs.TabPages.Add(gpuTab);
        updatesTab = UpdatesPage();
        Tabs.TabPages.Add(updatesTab);
        sessionsTab = SessionsPage();
        Tabs.TabPages.Add(sessionsTab);
        startupTab = StartupPage();
        Tabs.TabPages.Add(startupTab);
        storageTab = StoragePage();
        Tabs.TabPages.Add(storageTab);
        Trail("storage built");
        Tabs.TabPages.Add(SettingsPage());
        Trail("settings built");
        problemsTab = ProblemsPage();
        Tabs.TabPages.Add(problemsTab);
        gamesTab = GamesPage();
        Tabs.TabPages.Add(gamesTab);
        fansTab = FansPage();
        Tabs.TabPages.Add(fansTab);
        Trail("fans built");
        Tabs.TabPages.Add(CustomizePage());
        stressTab = StressPage();
        Tabs.TabPages.Add(stressTab);
        Trail("stress built");
        trialTab = TrialPage();
        Tabs.TabPages.Add(trialTab);
        overlayTab = OverlayPage();
        Tabs.TabPages.Add(overlayTab);
        Trail("overlay built");
        ShowSettings();
        usbTimer.Interval = 1200;
        usbTimer.Tick += delegate { usbTimer.Stop(); Load_(false); };
        KeyPreview = true;
        KeyDown += delegate(object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) RefreshAll();
            if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.F) { e.SuppressKeyPress = true; find.Focus(); find.SelectAll(); return; }
            int step = e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add ? 1 : e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract ? -1 : 0;
            if (e.Control && !e.Alt && step != 0)
            {
                e.SuppressKeyPress = true;
                try { ChangeTextSize(step); } catch (Exception ex) { Dialog.Show(this, ex.Message, false); }
                return;
            }
            if (!e.Control && !e.Alt && !e.Shift && PageKey(e.KeyCode)) { e.SuppressKeyPress = true; return; }
            int page = e.KeyCode - Keys.D1; // Ctrl+1 is the first page in the menu, Ctrl+0 the tenth
            if (page == -1) page = 9;
            if (e.Control && !e.Alt && !e.Shift && page >= 0 && page < KeyPages.Length) { e.SuppressKeyPress = true; Tabs.SelectedIndex = KeyPages[page]; return; }
            if (e.Control && e.KeyCode == Keys.S) { e.SuppressKeyPress = true; SaveNotes(); }
        };
        FormClosing += delegate(object o, FormClosingEventArgs e)
        {
            if (!notesDirty) return;
            try { SaveNotes(); }
            catch (Exception ex) { e.Cancel = !Ask("Your notes could not be saved: " + ex.Message + "\n\nClose anyway?"); }
        };
        Trail("pages built");
        Controls.Add(Tabs);
        Controls.Add(BuildBar());
        Controls.Add(BuildNav()); // added last, so it takes the left edge first
        foreach (Button b in bootButtons) b.Enabled = false;
        ShowDrives(new string[0]);
        Trail("menu built");
        SetupLooks();
        Trail("looks set");
        ApplyTheme();
        Trail("theme set");
        ((ThemedTabs)Tabs).Changing = Smooth;
        Tabs.SelectedIndexChanged += delegate { PageOpened(); };
        MarkNav();
        Shown += delegate { fitMenu(); PageOpened(); ReadProblems(true); UpdateTemps(); }; // the first reading is taken early, so Temps opens filled in
        Load_(true);
    }

    bool bootRead;
    void PageOpened()
    {
        MarkNav();
        Theme.Now = ((ColorPage)Tabs.SelectedTab).Hue;
        ShowBar();
        if (Tabs.SelectedIndex == OverviewIndex && moreList.Parent != null) FillMore();
        if (Tabs.SelectedTab == tempsTab || Tabs.SelectedTab == fansTab) { tempsOpened = true; UpdateTemps(); }
        if (Tabs.SelectedTab == stressTab && !stressOn) { tempsOpened = true; UpdateTemps(); StressShow(); }
        if (Tabs.SelectedTab == sessionsTab) OpenSessions();
        if (Tabs.SelectedTab == cpuTab) UpdateLive();
        if (Tabs.SelectedTab == gpuTab) GpuOpen();
        if (Tabs.SelectedTab == gamesTab) GamesOpen(null);
        if (Tabs.SelectedTab == devicesTab && !oldRead) { oldRead = true; ReadOld(); }
        if (Tabs.SelectedTab == problemsTab && problemsRead) { CountUnseen(); ShowProblem(); }
        if (Tabs.SelectedTab == startupTab) ListStartup();
        if (Tabs.SelectedTab == storageTab && smartList.Visible) FitRows(smartList);
        if (Tabs.SelectedTab == storageTab && !cleanMeasured) { cleanMeasured = true; FitRows(cleanList); MeasureClean(); }
        FitWaiting();
        if (Tabs.SelectedIndex == 4 && !bootRead) { bootRead = true; RefreshBoot(); }
    }

    void ApplyTheme()
    {
        Smooth();
        Theme.Apply(this);
        themeButton.Text = "Colors: " + Theme.ColorName;
        ShowMode(); // redraws the colored headings
    }

    void RefreshAll()
    {
        Load_(true);
        ReadProblems(true);
    }

    // Windows sends this when a USB drive is plugged in or removed.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == OneCopy.ShowMessage && !Testing) { ComeBack(null); return; }
        if (m.Msg == 0x219 && usbTimer != null) { usbTimer.Stop(); usbTimer.Start(); }
    }

    // ---------- layout helpers ----------
    static TabPage Page(string title, out TableLayoutPanel grid)
    {
        var page = new ColorPage(title);
        grid = new PageGrid();
        grid.Dock = DockStyle.Fill;
        grid.Padding = new Padding(16, 2, 16, 16); // the bar above has its own space
        grid.ColumnCount = 1;
        grid.RowCount = 0;
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.Controls.Add(grid);
        return page;
    }

    static void Add(TableLayoutPanel grid, Control c, bool fill)
    {
        grid.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        if (fill) c.Dock = DockStyle.Fill;
        grid.Controls.Add(c, 0, grid.RowCount++);
    }

    // As tall as its rows, for short lists with something below them. Follows the window from then on.
    static readonly Dictionary<ListView, int> headers = new Dictionary<ListView, int>();
    static readonly HashSet<ListView> fitLater = new HashSet<ListView>();
    static readonly Dictionary<ListView, int> mostRows = new Dictionary<ListView, int>(); // 14 for the others
    static void FitRows(ListView v)
    {
        v.Dock = DockStyle.Fill;
        if (v.Parent == null) { fitLater.Add(v); return; } // on a tab that is not open, where it cannot be measured
        fitLater.Remove(v);
        if (v.Items.Count == 0) return;
        if (!headers.ContainsKey(v))
        {
            IntPtr ready = v.Handle; // rows have no size before this
            v.Height = Ui.S(600); // nothing is scrolled, so the first row starts right below the header
            headers[v] = v.GetItemRect(0).Top;
            int width = v.Width;
            v.SizeChanged += delegate
            {
                if (v.Width == width || !v.IsHandleCreated) return; // its own new height is no reason to start over
                width = v.Width;
                v.BeginInvoke((Action)delegate { if (!v.IsDisposed) FitRows(v); }); // once the page has finished moving things
            };
            v.Disposed += delegate { headers.Remove(v); fitLater.Remove(v); };
        }
        Theme.FillLast(v);
        bool bar = v.Columns.Cast<ColumnHeader>().Sum(c => c.Width) > v.Width - 4; // a scroll bar below takes room too
        int most;
        if (!mostRows.TryGetValue(v, out most)) most = 14;
        int tall = headers[v] + Math.Min(most, v.Items.Count) * v.GetItemRect(0).Height + 4 + (bar ? SystemInformation.HorizontalScrollBarHeight : 0);
        if (v.Height != tall) v.Height = tall;
    }
    static Label Text_(string s)
    {
        var l = new TextLabel();
        l.UseMnemonic = false; // show "&" as it is
        l.Text = s;
        l.AutoSize = true;
        l.Margin = new Padding(3, 4, 3, 8);
        return l;
    }

    static Label Heading(string s)
    {
        var l = new HeadingLabel { UseMnemonic = false, Text = s, AutoSize = true, Margin = new Padding(3, 4, 3, 8), Padding = new Padding(Ui.Z(12), 0, 0, 0) };
        l.Font = Ui.F("Segoe UI Semibold", 13f);
        return l;
    }

    Button Btn(string text, Action action, bool primary)
    {
        var b = new ThemedButton { Primary = primary };
        b.Text = text;
        b.AutoSize = true;
        b.Padding = new Padding(Ui.S(8), 4, Ui.S(8), 4);
        b.Margin = new Padding(3, 3, 8, 8);
        b.Click += delegate
        {
            try { action(); }
            catch (Exception ex) { Dialog.Show(this, ex.Message, false); }
        };
        return b;
    }

    static FlowLayoutPanel Row(params Control[] items)
    {
        var f = new FlowLayoutPanel();
        f.AutoSize = true;
        f.Dock = DockStyle.Fill;
        f.Controls.AddRange(items);
        return f;
    }

    bool Ask(string question)
    {
        return Dialog.Show(this, question, true) == DialogResult.Yes;
    }

    // ---------- overview ----------
    void SetupInfo()
    {
        info.View = View.Details;
        info.FullRowSelect = true;
        info.ShowItemToolTips = true;
        info.Columns.Add("Item", Ui.Z(170));
        info.Columns.Add("Current", Ui.Z(400));
        info.Columns.Add("What it means", Ui.Z(400));
    }

    string maker = "Unknown", biosDate = "Unknown", cpuName = "Unknown";

    // Windows keeps these in the registry from start-up, so reading them is instant.
    void ReadBoard()
    {
        const string b = "HKEY_LOCAL_MACHINE\\HARDWARE\\DESCRIPTION\\System\\BIOS";
        model = Reg(b, "BaseBoardProduct");
        maker = Reg(b, "BaseBoardManufacturer");
        biosVersion = Reg(b, "BIOSVersion");
        cpuName = Reg("HKEY_LOCAL_MACHINE\\HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0", "ProcessorNameString");
        DateTime d;
        biosDate = Reg(b, "BIOSReleaseDate");
        if (DateTime.TryParse(biosDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)) biosDate = d.ToString("yyyy-MM-dd");
    }

    static string Reg(string key, string name) { return Convert.ToString(Registry.GetValue(key, name, null) ?? "Unknown").Trim(); }

    void ShowInfo(Loaded r)
    {
        var ram = r.Ram; var pc = r.Pc; var cpu = r.Virtual;
        bitlocker = r.BitLocker;
        info.BeginUpdate();
        info.Items.Clear();
        Item("Motherboard", model, maker, false);
        Item("BIOS version", biosVersion + "  (" + biosDate + ")", IsMyBoard() && VersionNumber(biosVersion) < 13 ? "F13 or newer is available. See Update BIOS" : "See the Update BIOS tab", IsMyBoard() && VersionNumber(biosVersion) < 13);
        Item("Processor", cpuName, "", false);
        int speed;
        int.TryParse(Sys.Str(ram, "ConfiguredClockSpeed"), out speed);
        ddr4 = Sys.Str(ram, "SMBIOSMemoryType") == "26";
        int rated = RatedSpeed(Sys.Str(ram, "PartNumber"), ddr4);
        bool slow = speed > 0 && rated > speed;
        ramSlow = slow; ramNow = speed; ramRated = rated;
        screens = r.Screens; shutdowns = r.Shutdowns; lastShutdown = r.LastShutdown; crashes = r.Crashes;
        Item("Memory speed", speed > 0 ? speed + " MT/s" : "Unknown",
            slow ? "Kit looks like " + rated + ". " + MemoryProfile + " is likely off" : "", slow);

        object sb = Registry.GetValue("HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Control\\SecureBoot\\State", "UEFISecureBootEnabled", null);
        bool sbOff = sb != null && Convert.ToInt32(sb) == 0;
        Item("Secure Boot", sb == null ? "Unknown" : sbOff ? "Off" : "On",
            sbOff ? "Some games and Windows features need this" : "", sbOff);

        bool virt = Sys.Str(pc, "HypervisorPresent") == "True" || Sys.Str(cpu, "VirtualizationFirmwareEnabled") == "True";
        Item("CPU virtualization", virt ? "On" : "Off or unknown", "Called SVM Mode in the BIOS", false);
        bool locked = bitlocker != "Off";
        Item("BitLocker (C:)", bitlocker, locked ? "Have your recovery key before updating the BIOS" : "", locked);
        gpuName = r.Gpu.Select(x => Convert.ToString(x["Name"])).OrderBy(x => Pc.BuiltInGraphics(x)).FirstOrDefault() ?? "";
        foreach (var gpu in r.Gpu)
            Item("Graphics", Convert.ToString(gpu["Name"]), Pc.BuiltInGraphics(Convert.ToString(gpu["Name"])) ? "Built into the CPU" : "", false);
        foreach (ScreenInfo d in screens) Item("Monitor", d.Width + " x " + d.Height + " at " + d.Hz + " Hz", d.Best > d.Hz + 5 ? "Can do " + d.Best + " Hz" : "Full speed, on " + d.Card, d.Best > d.Hz + 5);
        info.EndUpdate();
        Theme.FillLast(info);
        TrackChanges();
        blText.Text = "BitLocker is " + bitlocker.ToLower() + ". " + (locked ? "Windows may ask for your recovery key after the update, so make sure you have it." : "No recovery key is needed for C:.");
        blText.Tag = locked ? "warn" : null;
        blButton.Visible = locked;
        Theme.Apply(blText);
    }
    Label blText;
    Control blButton;

    bool IsMyBoard() { return model == MyBoard; }

    // "F13" and "X870.F13e" both give 13; 0 means unknown.
    public static int VersionNumber(string v)
    {
        Match m = Regex.Match(v, "F[A-Z]?(\\d+)[a-z]?$", RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    static readonly string[] Tracked = { "BIOS version", "Memory speed", "Secure Boot", "CPU virtualization" };

    public static List<string> Compare(string[] old, string[] now)
    {
        var before = new Dictionary<string, string>();
        foreach (string l in old) { int i = l.IndexOf('='); if (i > 0) before[l.Substring(0, i)] = l.Substring(i + 1); }
        var diff = new List<string>();
        foreach (string l in now)
        {
            int i = l.IndexOf('=');
            string key = l.Substring(0, i), val = l.Substring(i + 1), was;
            if (before.TryGetValue(key, out was) && was != val && !was.StartsWith("Unknown") && !val.StartsWith("Unknown"))
                diff.Add(key + ": " + was + " -> " + val);
        }
        return diff;
    }

    void TrackChanges()
    {
        try
        {
            string last = Path.Combine(UserDir, "last-check.txt");
            string[] now = info.Items.Cast<ListViewItem>().Where(i => Tracked.Contains(i.Text))
                .Select(i => i.Text + "=" + i.SubItems[1].Text).ToArray();
            Directory.CreateDirectory(UserDir);
            if (!File.Exists(last))
            {
                changes.Text = "First check saved. After a BIOS change or update, this line tells you what is different.";
                File.AppendAllText(Path.Combine(UserDir, "history.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  First check: " + string.Join("; ", now) + Environment.NewLine);
            }
            else
            {
                List<string> diff = Compare(File.ReadAllLines(last), now);
                changes.Text = diff.Count == 0 ? "Nothing has changed since the last check."
                    : "Changed since the last check:  " + string.Join(";  ", diff);
                if (diff.Count > 0)
                    File.AppendAllText(Path.Combine(UserDir, "history.txt"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + string.Join("; ", diff) + Environment.NewLine);
            }
            File.WriteAllLines(last, now);
        }
        catch (Exception ex) { changes.Text = "Could not save the check history: " + ex.Message; }
    }

    void CopyReport()
    {
        var sb = new StringBuilder(App.Name + " " + About.Version + " report " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + Environment.NewLine);
        foreach (ListViewItem i in info.Items)
            sb.AppendLine(i.Text + ": " + i.SubItems[1].Text + (i.SubItems[2].Text == "" ? "" : "  (" + i.SubItems[2].Text + ")"));
        sb.AppendLine("Devices with problems:" + (devices.Items.Count == 0 ? " none" : ""));
        foreach (ListViewItem i in devices.Items) sb.AppendLine("- " + i.Text + ": " + i.SubItems[1].Text);
        Clipboard.SetText(sb.ToString());
        changes.Text = "Report copied. Paste it anywhere with Ctrl+V.";
    }

    void OpenHistory()
    {
        string f = Path.Combine(UserDir, "history.txt");
        if (!File.Exists(f)) throw new Exception("There is no history yet.");
        Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
    }

    // ---------- devices ----------
    TabPage DevicesPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Drivers", out g);
        Add(g, Heading("Hardware Windows is having trouble with"), false);
        g.AutoScroll = true;
        deviceStatus = Text_("");
        Add(g, deviceStatus, false);
        devices.View = View.Details;
        devices.FullRowSelect = true;
        devices.ShowItemToolTips = true;
        devices.Columns.Add("Device", Ui.Z(250));
        devices.Columns.Add("Problem", Ui.Z(300));
        devices.Columns.Add("What to try", Ui.Z(350));
        Add(g, devices, false);
        getDrivers = Btn("Get Wi-Fi and Bluetooth drivers", GetDrivers, true);
        Add(g, Row(getDrivers, Btn("Driver page for your PC", delegate { OpenMaker("#support-dl-driver"); }, false),
            Btn("Device Manager", delegate { Open(Sys.Tool("devmgmt.msc")); }, false),
            Btn("Check again", delegate { Load_(false); }, false)), false);
        OldDriverControls(g);
        return p;
    }

    public static string[] Explain(string id, string name, int code)
    {
        string problem = code == 28 ? "No driver installed" : code == 22 ? "Turned off in Device Manager"
            : code == 10 || code == 43 ? "Failed to start" : code == 31 ? "Driver not loading" : "Not working";
        string fix = code == 22 ? "Turn it back on in Device Manager" : "Look for its driver on the page for your PC";
        id = id.ToUpperInvariant();
        if (id.Contains("VEN_14C3&DEV_7925")) { name = "MediaTek MT7925 Wi-Fi 7"; if (code != 22) fix = "Install the MediaTek Wi-Fi driver"; }
        else if (id.Contains("VID_0489&PID_E124")) { name = "MediaTek Bluetooth"; if (code != 22) fix = "Install the MediaTek Bluetooth driver"; }
        else if (id.Contains("ITE8800")) { name = "USB-C controller (UCSI)"; if (code != 22) fix = "Try the newest BIOS and chipset driver"; }
        return new[] { name, problem + " (code " + code + ")", fix };
    }

    void ShowDevices(List<Dictionary<string, object>> found)
    {
        devices.BeginUpdate();
        devices.Items.Clear();
        missing.Clear();
        broken.Clear();
        foreach (var d in found)
        {
            int code = Convert.ToInt32(d["ConfigManagerErrorCode"]);
            if (code == 45) continue; // simply unplugged
            var i = new ListViewItem(Explain(Convert.ToString(d["PNPDeviceID"]), Convert.ToString(d["Name"] ?? "Unknown device"), code));
            i.ToolTipText = Convert.ToString(d["PNPDeviceID"]);
            Match known = Regex.Match(i.ToolTipText, "^(PCI\\\\VEN_14C3&DEV_7925&SUBSYS_\\w+|USB\\\\VID_0489&PID_E124&MI_00)", RegexOptions.IgnoreCase);
            if (known.Success && code != 22) missing.Add(known.Value);
            else if (code != 22) broken.Add(i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(x => x.Text).ToArray()); // turned off is a choice
            Theme.Paint(i);
            devices.Items.Add(i);
        }
        devices.EndUpdate();
        int n = devices.Items.Count;
        devices.Visible = n > 0;
        FitRows(devices);
        devicesTab.Text = n == 0 ? "Drivers" : "Drivers (" + n + ")";
        getDrivers.Visible = missing.Count > 0;
        deviceStatus.Text = n == 0 ? "No problems reported." : "Install the driver, restart, then choose Check again." + (IsMyBoard() ? " On Gigabyte's page, pick MediaTek, not Realtek or Qualcomm." : "");
    }

    // ---------- notes ----------
    const string NotesTemplate = "MY BIOS SETTINGS\r\nFill this in before an update. A BIOS update resets everything.\r\n\r\n" +
        "XMP/EXPO profile:\r\nPBO / Curve Optimizer:\r\nSVM Mode (virtualization):\r\nSecure Boot:\r\nResizable BAR:\r\nFan curves:\r\nBoot order:\r\nAnything else:\r\n";

    TabPage NotesPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("BIOS profile", out g);
        ProfileControls(g);
        Add(g, Heading("Your notes"), false);
        notesStatus = Text_("An update resets the BIOS and old profiles no longer fit, so keep your settings written down too.");
        Add(g, notesStatus, false);
        notes.Multiline = true;
        notes.ScrollBars = ScrollBars.Vertical;
        notes.AcceptsReturn = true;
        notes.BorderStyle = BorderStyle.None;
        notes.Font = Ui.F("Consolas", 11f);
        string f = Path.Combine(UserDir, "my-bios-settings.txt");
        try { notes.Text = Disk.Read(f) ?? NotesTemplate; if (notes.TextLength > 200000) throw new IOException("The file is far too big for notes, so it is probably damaged."); }
        catch (IOException ex)
        {
            notesUnread = true;
            notes.ReadOnly = true;
            notes.Text = "Your notes could not be read: " + ex.Message + "\r\n\r\nNothing is lost and nothing will be written over them. Close the app and open it again.";
        }
        notes.TextChanged += delegate { notesDirty = true; };
        Add(g, notes, true);
        Add(g, Row(Btn("Save notes (Ctrl+S)", SaveNotes, false), Btn("Add the best settings for my PC", AddBestSettings, false),
            Btn("Open folder", delegate { Directory.CreateDirectory(UserDir); Open(UserDir); }, false)), false);
        return p;
    }

    bool notesUnread;

    void SaveNotes()
    {
        if (notesUnread) throw new IOException("Your saved notes could not be read, so they are not replaced. Close the app and open it again.");
        if (!Disk.Try(Path.Combine(UserDir, "my-bios-settings.txt"), notes.Text, 5)) throw new IOException("Your notes could not be saved. Another program is using the file, or Windows does not let the app write to " + UserDir + ".");
        notesDirty = false;
        notesStatus.Text = "Saved at " + DateTime.Now.ToShortTimeString() + " on this PC.";
    }

    bool ddr4;
    // DDR4 has no EXPO. ASUS calls XMP "DOCP" on its AMD boards.
    string MemoryProfile { get { return !ddr4 && Pc.Amd ? "EXPO" : Pc.Amd && Pc.Brand.Name == "ASUS" ? "DOCP (XMP)" : "XMP"; } }

    public static int RatedSpeed(string part, bool ddr4)
    {
        foreach (Match m in Regex.Matches(part, "\\d{4,5}"))
        {
            int n = int.Parse(m.Value);
            if (!ddr4 && n >= 4800 && n <= 10000 && n % 100 == 0) return n;
            if (ddr4 && new[] { 2666, 2800, 2933, 3000, 3200, 3333, 3466, 3600, 3733, 3800, 4000, 4133, 4266, 4400, 4600, 4800 }.Contains(n)) return n;
        }
        return 0;
    }

    void Item(string name, string value, string note, bool warn)
    {
        var i = new ListViewItem(new[] { name, value, note });
        if (warn) i.Tag = "warn";
        Theme.Paint(i);
        info.Items.Add(i);
    }

    TabPage OverviewPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Overview", out g);
        banner.Set(Banner.Short(cpuName), Join(Pc.Brand.Name + " " + model, "BIOS " + biosVersion), "", State.None);
        Add(g, banner, false);
        findingsTitle = Heading("Checking your PC...");
        worthHide = Btn("Hide list", delegate { Prefs.Set("worth-hidden", !Prefs.On("worth-hidden", false)); ShowFindings(); }, false);
        worthIgnored = Btn("", delegate { showIgnored = !showIgnored; ShowFindings(); }, false);
        worthHide.Visible = worthIgnored.Visible = false; // until the checks are done
        var top = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 3, Margin = new Padding(0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        findingsTitle.Anchor = AnchorStyles.Left;
        top.Controls.Add(findingsTitle, 0, 0);
        top.Controls.Add(worthIgnored, 1, 0);
        top.Controls.Add(worthHide, 2, 0);
        Add(g, top, false);
        findings.AutoSize = true;
        findings.Dock = DockStyle.Fill;
        findings.ColumnCount = 4;
        findings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        findings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        findings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        findings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Add(g, findings, false);
        Label pc = Heading("Your PC");
        pc.Margin = new Padding(3, 14, 3, 6);
        Add(g, pc, false);
        Add(g, info, true);
        Add(g, changes, false);
        MoreControls(g);
        Add(g, Row(Btn("Support and downloads", delegate { OpenMaker(""); }, false), Btn("Restart into BIOS", RestartToBios, false), Btn("Copy report", CopyReport, false),
            Btn("History", OpenHistory, false), Btn("Refresh (F5)", RefreshAll, false)), false);
        return p;
    }
    void RestartToBios()
    {
        if (!Ask("Restart now and open the BIOS?\n\nSave your work first. Other programs will be closed.")) return;
        var psi = new ProcessStartInfo(Sys.Tool("shutdown.exe"), "/r /fw /t 5");
        psi.UseShellExecute = true;
        psi.WindowStyle = ProcessWindowStyle.Hidden;
        if (!Sys.IsAdmin()) psi.Verb = "runas";
        using (Process s = Process.Start(psi))
        {
            s.WaitForExit();
            if (s.ExitCode != 0)
                throw new Exception("Windows refused the request (code " + s.ExitCode + "). Try once more, or restart and press Delete.");
        }
    }

    static void Open(string url) { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }

    // ---------- CPU tuning ----------
    TabPage CpuPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("CPU modes", out g);
        Add(g, Heading("How should your CPU behave?"), false);
        liveSpeed = Text_("Reading CPU speed...");
        liveSpeed.Tag = "accent";
        Add(g, liveSpeed, false);
        var split = new TableLayoutPanel();
        split.ColumnCount = 2;
        split.RowCount = 1;
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        modeList.Dock = DockStyle.Fill;
        modeList.IntegralHeight = false;
        foreach (CpuMode m in Modes) modeList.Items.Add(m.Name);
        modeText.Dock = DockStyle.Fill;
        modeText.ReadOnly = true;
        modeText.BorderStyle = BorderStyle.None;
        modeText.Margin = new Padding(14, 3, 3, 3);
        split.Controls.Add(modeList, 0, 0);
        split.Controls.Add(modeText, 1, 0);
        Add(g, split, true);
        modeStatus = Text_("");
        Add(g, modeStatus, false);
        modeApply = Btn("Use this mode", ApplyMode, true);
        Add(g, Row(modeApply, Btn("Put back my original settings", RestoreMode, false)), false);
        OwnControls(g);
        modeList.SelectedIndexChanged += delegate { ShowMode(); };
        modeList.SelectedIndex = 1;
        liveTimer.Interval = 1000;
        liveTimer.Tick += delegate { UpdateLive(); };
        liveTimer.Start();
        return p;
    }

    void ShowMode()
    {
        if (modeList.SelectedIndex < 0) return;
        CpuMode m = Modes[modeList.SelectedIndex];
        Rich(modeText, m.Details);
        modeApply.Enabled = m.Boost >= 0;
    }

    void ShowCurrentMode(bool select)
    {
        int[] now = null;
        string error = null;
        try { now = Power.Read(Power.Active()); } catch (Exception ex) { error = ex.Message; }
        ShowCurrentMode(select, now, error);
    }

    void ShowCurrentMode(bool select, int[] now, string error)
    {
        if (now == null) modeStatus.Text = error;
        else
        {
            int i = Array.FindIndex(Modes, m => m.Boost == now[0] && m.Epp == now[1]);
            modeStatus.Text = "In use now: " + (i >= 0 ? Modes[i].Name : "your own values, boost " + (now[0] >= 0 && now[0] < BoostNames.Length ? BoostNames[now[0]].ToLowerInvariant() : now[0].ToString()) + " and " + now[1] + " on speed or saving") + ".";
            if (select || !ownFilled) FillOwn(now);
            if (select) modeList.SelectedIndex = i >= 0 ? i : 1;
        }
    }

    static string PowerBackup(string plan) { return Path.Combine(UserDir, "cpu-original-" + plan + ".txt"); }

    void ApplyMode()
    {
        CpuMode m = Modes[modeList.SelectedIndex];
        ApplyValues(m.Boost, m.Epp);
    }

    void ApplyValues(int boost, int epp)
    {
        string plan = Power.Active();
        int[] old = Power.Read(plan);
        if (!File.Exists(PowerBackup(plan)))
        {
            Directory.CreateDirectory(UserDir);
            File.WriteAllText(PowerBackup(plan), old[0] + " " + old[1]);
        }
        SetMode(plan, boost, epp, old);
        ShowCurrentMode(false);
        modeStatus.Text += " It stays on after a restart.";
    }

    void RestoreMode()
    {
        string plan = Power.Active();
        if (!File.Exists(PowerBackup(plan))) throw new Exception("There is nothing to put back. You have not changed the CPU mode with this app.");
        int[] v = File.ReadAllText(PowerBackup(plan)).Split(' ').Select(x => int.Parse(x)).ToArray();
        SetMode(plan, v[0], v[1], Power.Read(plan));
        File.Delete(PowerBackup(plan));
        ShowCurrentMode(true);
    }

    static void SetMode(string plan, int boost, int epp, int[] old)
    {
        try { Power.Write(plan, boost, epp); }
        catch (Exception)
        {
            Power.Write(plan, old[0], old[1]); // never leave it half changed
            throw;
        }
        Sys.Run("powercfg.exe", "/setactive " + plan);
    }

    // Fastest core and overall load, from the same counters Task Manager uses.
    static string ReadLive()
    {
        double best = 0, load = 0;
        foreach (var r in Sys.Wmi("root\\cimv2", "SELECT Name, PercentProcessorPerformance, ProcessorFrequency, PercentProcessorUtility FROM Win32_PerfFormattedData_Counters_ProcessorInformation"))
        {
            string n = Convert.ToString(r["Name"]);
            if (n == "_Total") load = Math.Min(100, Convert.ToDouble(r["PercentProcessorUtility"]));
            else if (!n.EndsWith("_Total"))
                best = Math.Max(best, Convert.ToDouble(r["ProcessorFrequency"]) * Convert.ToDouble(r["PercentProcessorPerformance"]) / 100000);
        }
        return best == 0 ? "CPU speed is not available" : "Right now: fastest core " + best.ToString("0.00") + " GHz,  CPU load " + load.ToString("0") + "%";
    }

    async void UpdateLive()
    {
        if (liveBusy || Tabs.SelectedTab != cpuTab || WindowState == FormWindowState.Minimized) return;
        liveBusy = true;
        try
        {
            string t = await Task.Run(() => ReadLive());
            if (!IsDisposed) liveSpeed.Text = t;
        }
        catch (Exception) { liveSpeed.Text = "CPU speed is not available"; }
        finally { liveBusy = false; }
    }

    // ---------- boot order ----------
    TabPage BootPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Boot order", out g);
        Add(g, Heading("Which device starts first"), false);
        bootStatus = Text_("");
        Add(g, bootStatus, false);
        boot.IntegralHeight = false;
        Add(g, boot, true);
        bootButtons.Add(Btn("Move up", delegate { Move_(-1); }, false));
        bootButtons.Add(Btn("Move down", delegate { Move_(1); }, false));
        bootButtons.Add(Btn("Save order", SaveOrder, true));
        bootButtons.Add(Btn("Use selected for next restart only", BootOnce, false));
        bootButtons.Add(Btn("Restore previous order", RestoreOrder, false));
        FlowLayoutPanel row = Row(bootButtons.ToArray());
        if (!Sys.IsAdmin()) row.Controls.Add(Btn("Unlock (run as administrator)", delegate { Elevate("--boot"); }, true));
        Add(g, row, false);
        return p;
    }

    void Elevate(string page)
    {
        var psi = new ProcessStartInfo(Application.ExecutablePath, page);
        psi.UseShellExecute = true;
        psi.Verb = "runas";
        Process.Start(psi);
        Quit();
    }

    static BootConfig ReadBoot() { return BootConfig.Parse(Sys.Run("bcdedit.exe", "/enum firmware")); }

    void RefreshBoot()
    {
        bool ok = false;
        boot.Items.Clear();
        if (!Sys.IsAdmin()) bootStatus.Text = "Windows needs administrator permission to read or change the boot order.";
        else
        {
            try
            {
                foreach (BootEntry e in ReadBoot().Ordered) boot.Items.Add(e);
                ok = boot.Items.Count > 0;
                bootStatus.Text = ok ? "Pick a device and move it. Nothing changes until you choose Save order."
                                     : "Windows did not report any boot devices.";
            }
            catch (Exception ex) { bootStatus.Text = ex.Message; }
        }
        foreach (Button b in bootButtons) b.Enabled = ok;
    }

    void Move_(int step)
    {
        int i = boot.SelectedIndex, j = i + step;
        if (i < 0 || j < 0 || j >= boot.Items.Count) return;
        object item = boot.Items[i];
        boot.Items.RemoveAt(i);
        boot.Items.Insert(j, item);
        boot.SelectedIndex = j;
    }

    void SaveOrder()
    {
        if (Ask("Save this boot order?\n\nThe current order is backed up first."))
            ApplyOrder(boot.Items.Cast<BootEntry>().Select(e => e.Id).ToList());
    }

    void ApplyOrder(List<string> ids)
    {
        List<string> before = ReadBoot().Ordered.Select(e => e.Id).ToList();
        if (!new HashSet<string>(before, StringComparer.OrdinalIgnoreCase).SetEquals(ids))
        {
            RefreshBoot();
            throw new Exception("The list of boot devices has changed, so nothing was saved. Check the refreshed list and try again.");
        }
        Directory.CreateDirectory(DataDir);
        File.WriteAllLines(BackupFile, before);
        Sys.Run("bcdedit.exe", "/set {fwbootmgr} displayorder " + string.Join(" ", ids));
        List<string> after = ReadBoot().Ordered.Select(e => e.Id).ToList();
        RefreshBoot();
        if (!after.SequenceEqual(ids, StringComparer.OrdinalIgnoreCase))
            throw new Exception("The BIOS did not keep the new order. The list shows what is set now.");
        bootStatus.Text = "Saved and checked. The new order applies from the next restart.";
    }

    void RestoreOrder()
    {
        if (!File.Exists(BackupFile)) throw new Exception("There is no saved order to restore yet.");
        List<string> ids = File.ReadAllLines(BackupFile).Where(l => Regex.IsMatch(l, "^\\{[\\w-]+\\}$")).ToList();
        if (Ask("Restore the boot order from before your last change?")) ApplyOrder(ids);
    }

    void BootOnce()
    {
        var e = boot.SelectedItem as BootEntry;
        if (e == null) throw new Exception("Pick a device in the list first.");
        if (!Ask("Start from \"" + e.Name + "\" on the next restart only?")) return;
        Sys.Run("bcdedit.exe", "/set {fwbootmgr} bootsequence " + e.Id);
        bootStatus.Text = "Next restart will use " + e.Name + ". After that, the normal order returns.";
    }

    // ---------- update ----------
    TabPage UpdatePage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Update BIOS", out g);
        g.AutoScroll = true;
        Add(g, Heading("You have " + biosVersion + " on " + model), false);
        Add(g, Text_(IsMyBoard()
            ? "1.  Download the newest BIOS ZIP for rev 1.0/1.1. F13 was the newest on December 23, 2026."
            : Pc.Brand.Image == null ? "Your PC's maker is " + Pc.Brand.Name + ". Get BIOS updates from their support page or Windows Update.\nThe steps below are for ASUS, ASRock, Gigabyte and MSI boards only."
            : "1.  Download the newest BIOS ZIP for your exact board and revision."), false);
        if (Pc.Am4(Chipset(model))) Add(g, Text_("     AM4 boards: read the notes beside the BIOS first. Some need an older update before the newest one,\n     and some new ones drop support for the oldest Ryzen chips."), false);
        Add(g, Row(Btn("Open the BIOS page", delegate { OpenMaker("#support-dl-bios"); }, false)), false);
        Add(g, Text_("2.  Choose the ZIP you downloaded. BIOS files for your board in Downloads are found for you (F5)."), false);
        fileStatus = Text_("No file chosen");
        fileStatus.Margin = new Padding(3, 11, 3, 3);
        Button choose = Btn("Choose file...", ChooseFile, false);
        choose.Enabled = Pc.Brand.Image != null;
        Add(g, Row(choose, fileStatus), false);
        Add(g, Text_("3.  Plug in a FAT32 USB drive and copy the BIOS to it. Your other files stay put."), false);
        drives.DropDownStyle = ComboBoxStyle.DropDownList;
        drives.Width = Ui.Z(300);
        drives.Margin = new Padding(3, 8, 8, 3);
        prepare = Btn("Copy to USB", CopyToUsb, true);
        prepare.Enabled = choose.Enabled;
        Add(g, Row(drives, Btn("Refresh", delegate { Load_(false); }, false), prepare), false);
        updateStatus = Text_("");
        updateStatus.Tag = "accent";
        Add(g, updateStatus, false);
        Add(g, Text_("4.  Restart into the BIOS, open " + (Pc.Brand.Flash ?? "its update tool") + " and pick the file on the USB drive.\n" +
            "     Never turn off the PC during the update. It resets BIOS settings, so note yours down first."), false);
        Add(g, Row(Btn("Restart into BIOS", RestartToBios, false)), false);
        blText = Text_("Checking BitLocker...");
        Add(g, blText, false);
        blButton = Row(Btn("Find my recovery key", delegate { Open("https://account.microsoft.com/devices/recoverykey"); }, false));
        blButton.Visible = false;
        Add(g, blButton, false);
        Add(g, new Label(), true);
        return p;
    }

    void OpenMaker(string part)
    {
        string link = Pc.SupportLink(Pc.Brand.Name, Pc.Model, Pc.Amd);
        if (!IsMyBoard() && link == "") throw new Exception("The app does not know the support page for " + Pc.Brand.Name + ". Search the web for \"" + model + "\" and \"support\".");
        Open(IsMyBoard() ? BoardPage + part : link);
    }

    // The chipset in a board's name, such as X870 or B650E. Empty when there is none.
    public static string Chipset(string board) { return Regex.Match(board, "\\b[ABHQWXZ]\\d{3}E?(?=[A-Z]{0,2}\\b)").Value; }

    // Returns a warning to confirm, or "" when nothing looks odd.
    public static string Doubts(string zip, string image, string current)
    {
        string both = Path.GetFileName(zip) + " " + image;
        string w = "";
        if (Regex.IsMatch(both, "X870E(?!LI)", RegexOptions.IgnoreCase)) w += "- This looks like a BIOS for an X870E board. Yours is X870.\n";
        else if (!Regex.IsMatch(both, "X870", RegexOptions.IgnoreCase)) w += "- The file name does not mention X870.\n";
        int v = VersionNumber(image), c = VersionNumber(current);
        if (v > 0 && v == c) w += "- This is the same version number you already have.\n";
        if (v > 0 && v < c) w += "- This is older than the version you have.\n";
        return w;
    }

    string[] FindDownload()
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            string dir = shell.NameSpace("shell:Downloads").Self.Path;
            foreach (FileInfo f in new DirectoryInfo(dir).GetFiles("*.zip").Where(x => x.Length > 4 << 20).OrderByDescending(x => x.LastWriteTime).Take(20))
            {
                string name;
                try { name = BiosFile.Process(f.FullName, null); } catch (Exception) { continue; }
                if (IsMyBoard() ? Doubts(f.Name, name, biosVersion) != "" : Chipset(model) == "" || (f.Name + " " + name).IndexOf(Chipset(model), StringComparison.OrdinalIgnoreCase) < 0) continue;
                return new[] { f.FullName, name };
            }
        }
        catch (Exception) { } // the user can still choose the file by hand
        return null;
    }

    void ChooseFile()
    {
        using (var d = new OpenFileDialog())
        {
            d.Filter = "BIOS download (*.zip)|*.zip|All files|*.*";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            biosSource = null;
            fileStatus.Text = "No file chosen";
            string name = BiosFile.Process(d.FileName, null);
            biosSource = d.FileName;
            fileStatus.Text = "Found " + name;
        }
    }

    static string[] UsbDrives()
    {
        var list = new List<string>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
            try { if (d.DriveType == DriveType.Removable && d.IsReady) list.Add(d.Name + "  " + d.DriveFormat + "  " + d.VolumeLabel); }
            catch (IOException) { } // unplugged while looking
        return list.ToArray();
    }

    void ShowDrives(string[] found)
    {
        foreach (ComboBox c in new[] { drives, profileDrives })
        {
            string had = c.Text;
            c.Items.Clear();
            c.Items.AddRange(found);
            if (found.Length == 0) c.Items.Add("No USB drive found");
            c.SelectedIndex = Math.Max(0, c.Items.IndexOf(had));
        }
    }
    async void CopyToUsb()
    {
        try
        {
            if (biosSource == null) throw new Exception("Choose the BIOS file first.");
            string pick = drives.Text;
            if (pick.Length < 3 || pick[1] != ':') throw new Exception("Plug in a USB drive, then choose Refresh.");
            var d = new DriveInfo(pick.Substring(0, 3));
            if (!d.IsReady || d.DriveType != DriveType.Removable) throw new Exception("That USB drive is no longer available.");
            if (d.DriveFormat != "FAT32")
                throw new Exception(Pc.Brand.Flash + " needs a FAT32 drive, and this one is " + d.DriveFormat +
                    ".\n\nUse another drive, or format this one as FAT32 in File Explorer. Formatting erases everything on it.");
            string src = biosSource, dest = d.RootDirectory.FullName, name = BiosFile.Process(src, null);
            string doubts = IsMyBoard() ? Doubts(src, name, biosVersion) : "- The app cannot tell which board this file is for.\n- Your board is " + model + ". Make sure you downloaded it from the page for exactly that board.\n";
            if (doubts != "" && !Ask("Check this file before you use it:\n\n" + doubts + "\nCopy it anyway?")) return;
            if (File.Exists(Path.Combine(dest, name)) && !Ask(name + " is already on the drive. Replace it?")) return;
            copying = true;
            prepare.Enabled = false;
            updateStatus.Text = "Copying and checking...";
            await Task.Run(delegate { BiosFile.Process(src, dest); });
            updateStatus.Text = name + " is on " + dest + " and matches the original. Leave the drive plugged in.";
        }
        catch (Exception ex)
        {
            updateStatus.Text = "";
            Dialog.Show(this, ex.Message, false);
        }
        finally { copying = false; prepare.Enabled = true; }
    }

    // ---------- start / tests ----------
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--selftest") return SelfTest(args[1], args.Length > 2 ? args[2] : "");
        if (args.Length == 2 && args[0] == "--make-icon") { File.WriteAllBytes(args[1], AppMark.File_()); return 0; }
        if (args.Length == 2 && args[0] == "--probe") return Probe(args[1]);
        if (args.Length == 2 && args[0] == "--probe-sensors") return ProbeSensors(args[1]);
        if (args.Length == 2 && args[0] == "--probe-drivers") return ProbeDrivers(args[1]);
        if (args.Length == 2 && args[0] == "--probe-updates") return ProbeUpdates(args[1]);
        if (args.Length == 5 && args[0] == "--driver-job") return RunDriverJob(args);
        if ((args.Length == 2 || args.Length == 4) && args[0] == "--fan-engine") return FanEngineMain(args);
        if (args.Length == 2 && args[0] == "--probe-frames") return Frames.Probe(args[1]);
        if (args.Length >= 4 && args[0] == "--stress") return StressWork.Main_(args);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        CatchAll();
        if (!OneCopy.Claim(args.Length > 0 && !args.Contains("--tray"))) { if (!args.Contains("--tray")) OneCopy.ShowOther(); return 0; }
        MoveFolders();
        if (OpenAsAdmin(args)) return 0;
        if (NewInstall(UserDir)) Prefs.Set("tour", "open"); // stays until it was seen or skipped
        Place.ClearOld(Application.StartupPath);
        Startup.TakeOver();
        AppUpdate.Clean(Application.StartupPath);
        var f = new MainForm();
        Application.AddMessageFilter(new PageWheel());
        var pages = new Dictionary<string, TabPage> { { "--startup", f.startupTab }, { "--storage", f.storageTab }, { "--undervolt", f.uvTab }, { "--gpu", f.gpuTab }, { "--games", f.gamesTab }, { "--temps", f.tempsTab }, { "--fans", f.fansTab }, { "--stress-test", f.stressTab }, { "--overlay", f.overlayTab }, { "--boot", f.Tabs.TabPages[4] } };
        f.Tabs.SelectedIndex = StartPage;
        foreach (string a in args) if (pages.ContainsKey(a)) f.Tabs.SelectedTab = pages[a];
        if (args.Contains("--tray")) { f.startHidden = true; f.ShowSettings(); }
        if (!args.Contains("--at")) f.LoadWindow();
        f.ReadReopenArguments(args);
        string again = "";
        f.FormClosed += delegate { again = f.ReopenArguments(); f.SaveWindow(); };
        if (!f.startHidden) f.Shown += delegate { f.BeginInvoke((Action)delegate { f.OfferMove(); if (!f.reopen && !f.IsDisposed && Prefs.Word("tour") == "open") f.StartTour(); }); };
        Application.Run(f);
        OneCopy.Release();
        if (f.reopen) Process.Start(f.reopenExe ?? Application.ExecutablePath, again + (adminRefused ? " --asked" : ""));
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmFlush();

    static Dictionary<string, object> Device_(string id, int code) { return new Dictionary<string, object> { { "PNPDeviceID", id }, { "Name", "x" }, { "ConfigManagerErrorCode", code } }; }

    static void Shot(MainForm f, string file)
    {
        f.Refresh(); Application.DoEvents(); System.Threading.Thread.Sleep(200); Application.DoEvents(); System.Threading.Thread.Sleep(80); Application.DoEvents(); DwmFlush(); DwmFlush(); // Windows has to be done drawing it too
        using (var b = new Bitmap(f.Width, f.Height)) { using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(f.Handle, dc, 2); g.ReleaseHdc(dc); } b.Save(file); }
    }

    // Harmless: works only inside the given folder and never touches boot settings.
    // Part 1 is everything without a window, 2 is the window, 3 is scrolling. Without a part, all of it.
    static int SelfTest(string dir, string only)
    {
        Testing = true;
        CatchAll();
        var log = new StringBuilder();
        bool all = true;
        trailFile = Path.Combine(dir, "trail.txt");
        Action<string, bool> check = delegate(string n, bool ok) { Trail(n); all &= ok; log.AppendLine((ok ? "PASS " : "FAIL ") + n); };
        try
        {
            UserDir = Path.Combine(dir, "user");
            if (only == "" || only == "1")
            {
            string sample = "\r\nFirmware Boot Manager\r\n---------------------\r\nidentifier              {fwbootmgr}\r\n" +
                "displayorder            {bootmgr}\r\n                        {11111111-2222-3333-4444-555555555555}\r\ntimeout                 1\r\n\r\n" +
                "Windows Boot Manager\r\n--------------------\r\nidentifier              {bootmgr}\r\ndescription             Windows Boot Manager\r\n" +
                "displayorder            {current}\r\n\r\nFirmware Application (101fffff)\r\n-------------------------------\r\n" +
                "identifier              {11111111-2222-3333-4444-555555555555}\r\ndescription             UEFI: USB Drive\r\n";
            List<BootEntry> o = BootConfig.Parse(sample).Ordered;
            check("boot order parsed", o.Count == 2 && o[0].Id == "{bootmgr}" && o[1].Name == "UEFI: USB Drive");
            check("RAM rating read", RatedSpeed("UD5-6000", false) == 6000 && RatedSpeed("ABC", false) == 0 && RatedSpeed("F4-3600C16", true) == 3600 && RatedSpeed("CMK32GX4M2E3200C16", true) == 3200);
            const long mb = 1024 * 1024;
            check("board makers recognised", Brand.Of("Gigabyte Technology Co., Ltd.").Name == "Gigabyte" && Brand.Of("ASUSTeK COMPUTER INC.").Name == "ASUS" && Brand.Of("Micro-Star International Co., Ltd.").Name == "MSI" && Brand.Of("ASRock").Name == "ASRock" && Brand.Of("Dell Inc.").Name == "Dell" && Brand.Of("Acme").Support == "");
            check("BIOS files recognised per maker", Brand.Of("ASUSTeK").Image("ROG-X870E.CAP", 32 * mb + 4096) && !Brand.Of("ASUSTeK").Image("X.F13", 32 * mb) && Brand.Of("MSI").Image("E7E51AMS.1A0", 32 * mb) && !Brand.Of("MSI").Image("setup.exe", 32 * mb) && Brand.Of("ASRock").Image("X870E Taichi_3.20.ROM", 32 * mb) && !Brand.Of("ASRock").Image("a.ROM", 5) && Brand.Of("HP").Image == null);
            check("chipset read from board names", Chipset("ROG STRIX B650E-F GAMING WIFI") == "B650E" && Chipset("MAG X870 TOMAHAWK WIFI") == "X870" && Chipset("PRIME Z790-P") == "Z790" && Chipset("0XYZ12") == "");
            check("built-in graphics told from cards", Pc.BuiltInGraphics("AMD Radeon(TM) Graphics") && Pc.BuiltInGraphics("Intel(R) UHD Graphics 770") && !Pc.BuiltInGraphics("AMD Radeon RX 7800 XT") && !Pc.BuiltInGraphics("Intel(R) Arc(TM) B580 Graphics") && !Pc.BuiltInGraphics("NVIDIA GeForce RTX 5080"));
            check("CPU undervolt only where it is safe", Pc.UndervoltProblem("AMD Ryzen 7 9800X3D 8-Core Processor") == "" && Pc.UndervoltProblem("AMD Ryzen 7 7800X3D 8-Core Processor") == "" && new[] { "AMD Ryzen 5 5600X 6-Core Processor", "AMD Ryzen 7 5800X3D 8-Core Processor", "AMD Ryzen 7 5700G with Radeon Graphics", "AMD Ryzen 9 5950X 16-Core Processor", "AMD Ryzen 5 9600X 6-Core Processor", "AMD Ryzen 5 5600" }.All(x => Pc.UndervoltProblem(x) == "") && new[] { "AMD Ryzen 5 3600 6-Core Processor", "AMD Ryzen 7 2700X Eight-Core Processor", "AMD Ryzen 5 5600H with Radeon Graphics", "AMD Ryzen 9 7945HX with Radeon Graphics", "AMD Ryzen 7 5800U with Radeon Graphics" }.All(x => Pc.UndervoltProblem(x) != "") && Pc.UndervoltProblem("Intel(R) Core(TM) i7-14700K") != "");
            check("version numbers", VersionNumber("F9") == 9 && VersionNumber("X870A.F13e") == 13 && VersionNumber("?") == 0);
            check("right file accepted", Doubts("mb_bios_x870-a-elite-wf7-ice_f13.zip", "X870AELITE.F13", "F9") == "");
            check("X870E file questioned", Doubts("x870e-a-elite.zip", "X870EAELITE.F13", "F9") != "");
            check("older file questioned", Doubts("x870.zip", "X870.F8", "F9") != "");
            check("changes spotted", Compare(new[] { "A=1", "B=2", "C=Unknown" }, new[] { "A=1", "B=3", "C=4" }).SequenceEqual(new[] { "B: 2 -> 3" }));
            UserDir = Path.Combine(dir, "user");
            App.Test(dir, check);
            Place.Test(dir, check);
            TestBrain(check);
            TestGpu(check);
            TestAm4(check);
            TestPawn(check);
            TestFans(dir, check);
            TestLook(check);
            TestSettings(check);
            TestAbout(check);
            TestSessions(dir, check);
            TestStartup(check);
            TestStress(check);
            Detective.Test(check);
            Trial.Test(check);
            Tuner.Test(check);
            Frames.Test(check);
            AppUpdate.Test(dir, check);
            TestStorage(dir, check);
            TestDrives(dir, check);
            TestSmart(check);
            TestProblems(dir, check);
            TestBackup(dir, check);
            TestGames(check);
            SampleSessions();
            check("undervolt values decoded", CpuLink.Decode(0xFFFFFFF6) == -10 && CpuLink.Decode(0xFFEC) == -20 && CpuLink.Decode(0) == 0);
            bool refused = false;
            try { CpuLink.Decode(0x7FFF); } catch (Exception) { refused = true; }
            check("nonsense undervolt value refused", refused);
            check("undervolt command built correctly", CpuLink.Encode(CpuLink.Mask(0, 0), -10) == 0xFFF6 && CpuLink.Encode(CpuLink.Mask(0, 7), -20) == 0x70FFEC && CpuLink.Encode(CpuLink.Mask(0, 3), 0) == 0x300000);
            check("stability check agrees on all cores", CoreCheck.Run(1, delegate(int c) { }, System.Threading.CancellationToken.None) == -1);
            check("event log readable", CoreCheck.Events("Microsoft-Windows-Kernel-General", 0, DateTime.Now.AddDays(-30)) >= 0);
            // Works on a temporary, never-activated copy of the power plan, then deletes it.
            string activeBefore = Power.Active();
            int[] real = Power.Read(activeBefore);
            string copy = Power.Duplicate(activeBefore);
            try
            {
                foreach (CpuMode m in Modes.Where(x => x.Boost >= 0))
                {
                    Power.Write(copy, m.Boost, m.Epp);
                    int[] v = Power.Read(copy);
                    check("CPU mode on test plan: " + m.Name, v[0] == m.Boost && v[1] == m.Epp);
                }
            }
            finally { Sys.Run("powercfg.exe", "/delete " + copy); }
            check("your real power plan untouched", Power.Active() == activeBefore && Power.Read(activeBefore).SequenceEqual(real));
            System.Threading.Thread.Sleep(300);
            string live = ReadLive();
            check("live CPU speed: " + live, live.StartsWith("Right now"));
            string outDir = Path.Combine(dir, "usb");
            Directory.CreateDirectory(outDir);
            string zip = Path.Combine(dir, "good.zip"), bad = Path.Combine(dir, "bad.zip");
            File.Delete(zip); File.Delete(bad);
            byte[] data = new byte[32 * 1024 * 1024];
            new Random(1).NextBytes(data);
            using (ZipArchive z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using (Stream s = z.CreateEntry("X870TEST.F13").Open()) s.Write(data, 0, data.Length);
                using (Stream s = z.CreateEntry("Efiflash.exe").Open()) s.Write(data, 0, 1000);
            }
            using (ZipArchive z = ZipFile.Open(bad, ZipArchiveMode.Create))
                using (Stream s = z.CreateEntry("readme.txt").Open()) s.Write(data, 0, 10);
            string name = BiosFile.Process(zip, outDir);
            check("image copied intact", name == "X870TEST.F13" && File.ReadAllBytes(Path.Combine(outDir, name)).SequenceEqual(data));
            check("only the image copied", Directory.GetFiles(outDir).Length == 1);
            bool threw = false;
            try { BiosFile.Process(bad, outDir); } catch (Exception) { threw = true; }
            check("wrong ZIP refused", threw);

            Func<string, string, string, string, string, bool, string> pk = (inf, org, cls, prov, ver, use) => "<Driver DriverName=\"" + inf + "\"><OriginalName>" + org + "</OriginalName><ProviderName>" + prov + "</ProviderName><ClassName>" + cls + "</ClassName><DriverVersion>" + ver + "</DriverVersion>" + (use ? "<Devices><Device InstanceId=\"x\"><Status>Disconnected</Status></Device></Devices>" : "") + "</Driver>";
            string packs = "<PnpUtil>" + pk("oem1.inf", "a.inf", "System", "P", "01/01/2020 1.0", false) + pk("oem2.inf", "a.inf", "System", "P", "01/01/2024 2.0", true)
                + pk("oem3.inf", "only.inf", "System", "P", "01/01/2019 1.0", false) + pk("oem4.inf", "b.inf", "System", "P", "01/01/2020 1.0", true) + pk("oem5.inf", "b.inf", "System", "P", "01/01/2024 2.0", false)
                + pk("oem6.inf", "s.inf", "SCSIAdapter", "P", "01/01/2020 1.0", false) + pk("oem7.inf", "s.inf", "SCSIAdapter", "P", "01/01/2024 2.0", true)
                + pk("oem8.inf", "v1.inf", "Display", "N", "01/01/2025 1.0", false) + pk("oem9.inf", "v2.inf", "Display", "N", "01/01/2026 2.0", true) + pk("oem10.inf", "v3.inf", "Display", "Other", "01/01/2025 1.0", false) + "</PnpUtil>";
            string oldOnes = string.Join(" ", DriverStore.Old(DriverStore.Parse(packs)).Select(x => x.Inf));
            check("only unused, replaced drivers offered: " + oldOnes, oldOnes == "oem1.inf oem8.inf");
            check("only Microsoft downloads allowed", Catalog.Trusted("https://catalog.s.download.windowsupdate.com/x/a.cab") && !Catalog.Trusted("https://windowsupdate.com.evil.test/a.cab") && !Catalog.Trusted("http://catalog.s.download.windowsupdate.com/a.cab"));
            Directory.CreateDirectory(Path.Combine(dir, "drv", "a")); File.WriteAllText(Path.Combine(dir, "drv", "a", "x.inf"), "x"); Directory.CreateDirectory(Path.Combine(dir, "none"));
            check("a driver copy is checked first", CopyProblem(Path.Combine(dir, "drv")) == "" && CopyProblem(Path.Combine(dir, "none")).StartsWith("There are no") && CopyProblem("D:\\").StartsWith("Pick the folder"));
            string inUse = DriverStore.Read().First(x => x.InUse).Inf;
            check("a driver in use cannot be removed", !DriverStore.Old(DriverStore.Read()).Any(x => x.Inf == inUse));
            }
            if (only == "1") return Finish(dir, log, all);
            SampleSessions();
            string image = Path.Combine(dir, "X870TEST.F13");
            File.WriteAllBytes(image, new byte[32 * 1024 * 1024]);
            Application.EnableVisualStyles();
            // Keep background results coming back to this thread, as they do in the running app.
            WindowsFormsSynchronizationContext.AutoInstall = false;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using (var f = new MainForm())
            {
                f.StartPosition = FormStartPosition.Manual;
                Screen other = Screen.AllScreens.FirstOrDefault(x => !x.Primary) ?? Screen.PrimaryScreen;
                f.Location = new Point(other.WorkingArea.X + 40, other.WorkingArea.Y + 40); // Windows only draws real pictures of windows that are on the screen
                f.ShowInTaskbar = false;
                f.Show();
                check("no waiting: window shows before the checks finish", f.info.Items.Count == 0);
                check("menu fits at once", f.nav.Max(n => n.Bottom) <= f.nav[0].Parent.ClientSize.Height);
                Action wait = delegate { var sw = Stopwatch.StartNew(); while (!f.LoadTask.IsCompleted && sw.ElapsedMilliseconds < 10000) { Application.DoEvents(); System.Threading.Thread.Sleep(5); } f.lastLoadMs = sw.ElapsedMilliseconds; log.AppendLine("  details loaded after " + sw.ElapsedMilliseconds + " ms: " + f.LoadTimes); };
                wait();
                check("BitLocker state read: " + f.bitlocker, f.bitlocker != "Unknown");
                var wmiBios = Sys.Wmi("root\\cimv2", "SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
                check("quick board details agree with Windows: " + f.biosVersion + " " + f.biosDate, Sys.Str(wmiBios, "SMBIOSBIOSVersion") == f.biosVersion && Sys.Str(wmiBios, "ReleaseDate").StartsWith(f.biosDate.Replace("-", "")));
                string prof = Path.Combine(dir, "MYPROFILE"), stick = Path.Combine(dir, "stick");
                File.WriteAllBytes(prof, new byte[] { 1, 2, 3, 4 });
                Directory.CreateDirectory(stick);
                BiosProfile.Backup(prof, "F9");
                f.ListProfiles();
                var saved = f.profiles.SelectedItem as BiosProfile;
                saved.CopyTo(stick);
                check("profile backup and copy back: " + saved, saved.Version == "F9" && File.ReadAllBytes(Path.Combine(stick, "MYPROFILE")).SequenceEqual(new byte[] { 1, 2, 3, 4 }));
                if (only == "3")
                {
                    f.TestLooks(dir, check);
                    f.TestTempsView(dir, check);
                    f.TestModes(dir, check);
                    f.TestTabs(dir, check);
                    return Finish(dir, log, all);
                }
                if (only == "10") { f.TestScroll(dir, check); return Finish(dir, log, all); }
                if (only == "11")
                {
                    f.SetAllDeep(true);
                    f.TestScroll(dir, (what, ok) => check("advanced: " + what, ok));
                    return Finish(dir, log, all);
                }
                if (only == "13") { f.TestSmooth(dir, check); return Finish(dir, log, all); }
                if (only == "12")
                {
                    f.HideSome();
                    f.TestScroll(dir, (what, ok) => check("with parts hidden: " + what, ok));
                    return Finish(dir, log, all);
                }
                if (only == "7") { f.TestSpeed(dir, check); return Finish(dir, log, all); }
                if (only == "9") { f.TestTrials(dir, check); f.TestOverlay(dir, check); f.TestTune(dir, check); f.TestTour(dir, check); f.TestAppUpdate(dir, check); return Finish(dir, log, all); }
                if (only == "8") { f.TestStressRuns(dir, check); return Finish(dir, log, all); }
                if (only == "5" || only == "6")
                {
                    if (only == "5") TestLostCard(check);
                    if (only == "6") TestLocks(check);
                    f.Tabs.SelectedIndex = 8; f.GpuOpen(); var sw = Stopwatch.StartNew(); while ((f.gpuLast == null || f.gpuReading) && sw.ElapsedMilliseconds < 5000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                    tunerSeen = f.tuner;
                    TestDamage(f.Location, only == "5", check);
                    return Finish(dir, log, all);
                }
                if (only == "4")
                {
                    f.Tabs.SelectedIndex = 8; f.GpuOpen(); var sw = Stopwatch.StartNew(); while ((f.gpuLast == null || f.gpuReading) && sw.ElapsedMilliseconds < 5000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                    int seed; if (!int.TryParse(App.Variable("SEED"), out seed)) seed = 0;
                    f.TestRandom(dir, Ui.Percent + seed, 22, check); // another seed tries other things
                    return Finish(dir, log, all);
                }
                check("BIOS update refused as a profile", BiosProfile.Problem(image) != "");
                f.AddBestSettings(); f.AddBestSettings();
                check("best settings added once", Regex.Matches(f.notes.Text, "BEST SETTINGS TO START").Count == 1 && f.notes.Text.StartsWith("MY BIOS"));
                f.SetAllDeep(true);
                for (int i = 0; i < f.Tabs.TabCount; i++)
                {
                    f.Tabs.SelectedIndex = i;
                    if (i == 1) f.ShowTemps((f.hub = f.hub ?? new SensorHub(false)).Read());
                    if (i == 8) { f.GpuOpen(); var sw = Stopwatch.StartNew(); while ((f.gpuLast == null || f.gpuReading) && sw.ElapsedMilliseconds < 5000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); } if (f.gpuPreset.Items.Count > 2) f.gpuPreset.SelectedIndex = 2; }
                    if (i == 9 && f.parts.Items.Count == 0) { f.CheckParts(); var sw = Stopwatch.StartNew(); while (f.partsBusy && sw.ElapsedMilliseconds < 30000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); } check("driver updates checked: " + f.partsStatus.Text, f.parts.Items.Count > 0 && !f.partsStatus.Text.Contains("could not")); }
                    if (i == 2) { f.modeList.SelectedIndex = 0; f.modeList.SelectedIndex = 4; f.liveSpeed.Text = ReadLive(); }
                    if (i == 16)
                    {
                        Readings fr = new SensorHub(false).Read();
                        check("graphics card fans read: " + string.Join(", ", fr.Fans.Select(x => x.Value.Rpm + " RPM " + x.Value.Percent + "%")), fr.Fans.Count > 0 && fr.Fans.Values.All(x => x.Rpm != null && x.Percent != null));
                        f.SetDeep(16, false);
                        f.SampleFans(fr);
                        check("fans listed", f.fanList.Items.Count == 4 + fr.Fans.Count(x => x.Key.StartsWith("gpu/")) && f.fanList.Items["it87952e/1"].SubItems[3].Text == "Steady at 80%");
                        f.fanList.Items["it8696e/0"].Selected = true; Application.DoEvents(); Shot(f, Path.Combine(dir, "fans-easy.png"));
                        check("easy view: modes and fans, no curves", f.fanModes.All(b => b.Visible) && f.fanGraph.Parent == null && f.fanWhy.Parent == null && f.easyButton.Primary && f.fanModeNote.Text.Contains("Quiet ") && f.fanList.GetItemRect(f.fanList.Items.Count - 1).Bottom <= f.fanList.ClientSize.Height);
                        f.deepButton.PerformClick(); Application.DoEvents(); f.SampleFans(fr); f.SetTab(16, 2); check("in depth: everything, and it says why", f.fanGraph.Parent != null && f.fanReact.Visible && f.deepButton.Primary && f.fanWhy.Text.Contains("asks for"));
                        f.fanTimes[0].SelectedIndex = 1; check("own reaction times: " + f.fanReact.Text, f.fanPlan.React == "own" && f.fanPlan.Times[0] == 1 && f.fanPlan.Times[1] == 15 && f.fanReact.Text == "My own"); f.fanReact.SelectedIndex = 1; check("and back", f.fanPlan.Times[0] == 4 && f.fanTimes[0].Text == "4 s");
                        f.fanBoost.SelectedIndex = 6; check("boost for one fan: " + f.fanList.Items["it8696e/0"].SubItems[3].Text, f.fanList.Items["it8696e/0"].SubItems[3].Text.EndsWith(", +10%")); f.fanBoost.SelectedIndex = 4;
                        File.WriteAllText(FanMarker, Boot()); bool leftOver = f.FansLeftOver(); f.fansOn = true; bool running = f.FansLeftOver(); f.fansOn = false; File.Delete(FanMarker); check("the note of a crash does not count while the app runs the fans", leftOver && !running);
                        string rulesWere = string.Join(" ", f.fanPlan.Rules.Select(x => x.Key + x.Value.Follows)); f.fanPlan.Rule("it8696e/4").Follows = "bios"; f.lastReadings = fr; bool yes = f.TryEasy(false, "x", ""); check("easy setup keeps nothing without a yes", !yes && f.fanPlan.Rule("it8696e/4").Follows == "bios"); f.fanPlan.Rule("it8696e/4").Follows = "water+case"; check("and the rest is as it was", string.Join(" ", f.fanPlan.Rules.Select(x => x.Key + x.Value.Follows)) == rulesWere);
                        f.SetTab(16, 1); f.fanList.Items["it87952e/1"].Selected = true; Application.DoEvents(); check("pump has a slider that stops at 60%", f.fanFixed.Visible && f.fanFixed.Min == 60 && f.fanPump.Text == "Pump: Yes"); Shot(f, Path.Combine(dir, "fan-pump.png"));
                        f.fanList.Items["it8696e/0"].Selected = true; Application.DoEvents();
                        f.SetTab(16, 2); f.fanGraph.Move_(3, 99, 5); PointF mv = f.fanGraph.Curve.Points[3]; check("a point stays between its neighbors", mv.X == 42 && mv.Y == 42); f.fanGraph.Move_(3, 40, 55);
                        f.SampleFans(new SensorHub(false).Read()); Shot(f, Path.Combine(dir, "fans.png"));
                        check("the case fans come first", f.fanList.Items[0].Name == "it8696e/0" && f.fanList.Items[f.fanList.Items.Count - 1].Name.StartsWith("gpu/"));
                        f.SetTab(16, 0); f.fanModes[0].PerformClick(); Shot(f, Path.Combine(dir, "fans-quiet.png")); check("fan mode chosen and saved", f.fanPlan.Mode == "quiet" && File.ReadAllText(FanFile).Contains("mode=quiet") && ((ThemedButton)f.fanModes[0]).Primary && !((ThemedButton)f.fanModes[1]).Primary); f.fanModes[1].PerformClick();
                        f.NameFan("it8696e/0", "Top front"); Application.DoEvents(); check("fan renamed in the list", f.fanList.Items["it8696e/0"].Text == "Top front");
                        f.fanPlan.Rule("it8696e/0").Follows = "water"; f.CopyRule("it8696e/0", f.OtherCaseFans("it8696e/0")); check("one setting for all case fans, not the pump", f.fanPlan.Rule("it87952e/0").Follows == "water" && f.fanPlan.Rule("it87952e/1").Follows == "fixed" && f.fanPlan.Rule("gpu/0").Follows == "bios");
                        var dry = new Readings(); dry.Fans["it87952e/1"] = new FanNow { Rpm = 0 }; for (int k = 0; k < 3; k++) f.WatchPump(dry); bool soon = f.pumpDown != ""; f.WatchPump(new Readings()); f.WatchPump(dry);
                        check("a stopped pump is on top of the overview", !soon && f.Findings()[0].Title == "System fan 6 shows no speed"); f.FanText(); check("and on the Fans page", f.fanStatus.Text.StartsWith("Your pump"));
                        f.SampleFans(new SensorHub(false).Read()); check("gone when it turns again", f.pumpDown == "" && !f.Findings().Any(x => x.Title.Contains("shows no speed")));
                        f.StartFans(); check("tests never start fan control", !f.fansOn && f.fanProcess == null);
                        f.SetTab(16, 2); Size roomy = f.Size; f.Size = f.MinimumSize; Application.DoEvents(); PageGrid fg = f.OpenGrid; fg.ScrollBy(100000); Application.DoEvents();
                        check("the curves fit or scroll to their end in the smallest window", !fg.HorizontalScroll.Visible && f.fanGraph.Bottom <= fg.ClientSize.Height && f.fanGraph.Height >= Ui.S(170)); Shot(f, Path.Combine(dir, "fans-small.png")); f.Size = roomy;
                        f.easyButton.PerformClick(); Application.DoEvents(); check("easy again", f.fanGraph.Parent == null); f.SetDeep(16, true); f.SetTab(16, 0);
                    }
                    if (i == 15)
                    {
                        f.GamesOpen(null);
                        var sw = Stopwatch.StartNew(); while (f.gamesBusy && sw.ElapsedMilliseconds < 15000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                        log.AppendLine("  games found in " + sw.ElapsedMilliseconds + " ms, screen " + f.screenFacts.Hz + " Hz, G-SYNC possible " + f.screenFacts.VrrPossible + ", on " + f.screenFacts.VrrOn);
                        foreach (Game x in f.gamePick.Items)
                        {
                            f.gamePick.SelectedItem = x;
                            log.AppendLine("  " + x.Name + " [" + string.Join("; ", x.Profiles) + "] " + Path.GetFileName(x.Exe) + ": " + f.gameStatus.Text);
                            if (x.All || x.Name == "Path of Exile 2") foreach (ListViewItem r in f.gameList.Items) log.AppendLine("      " + string.Join(" | ", r.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(y => y.Text)));
                        }
                        check("games listed", f.gamePick.Items.Count > 0 && f.gameList.Items.Count > 5);
                        int most = f.gameList.Items.Count; f.gameShow.SelectedIndex = 1; check("DLSS settings on their own", f.gameList.Items.Count == 6 && f.gameText.Text.Contains("WHAT IT COSTS")); Shot(f, Path.Combine(dir, "games-dlss.png"));
                        f.gameShow.SelectedIndex = 4; check("all settings listed", f.gameList.Items.Count == f.gameRows.Count && f.gameRows.Count > most); f.gameShow.SelectedIndex = 0;
                        int poe = f.gamePick.FindStringExact("Path of Exile 2"); f.gamePick.SelectedIndex = Math.Max(0, poe); f.gameList.Items[1].Selected = true;
                        bool sync = f.screenFacts.VrrOn; f.FlipSync(); check("G-SYNC button changes the advice", f.screenFacts.VrrOn != sync && f.gameList.Items[1].SubItems[2].Text.EndsWith("fps") != sync); if (sync) f.FlipSync();
                        f.Refresh(); Application.DoEvents(); System.Threading.Thread.Sleep(150); Application.DoEvents();
                    }
                    if (i == 14)
                    {
                        var sw = Stopwatch.StartNew(); while (!f.problemsRead && sw.ElapsedMilliseconds < 15000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                        f.SampleLog(); f.ShowProblem();
                        ProblemRow gr1 = f.problemList.Items.Cast<ProblemRow>().FirstOrDefault(x => x.Problem != null && x.Problem.Kind == Kind.Graphics);
                        ProblemRow small = f.problemList.Items.Cast<ProblemRow>().FirstOrDefault(x => x.Problem == null);
                        check("minor messages are one line", (small != null) == f.problems.Any(x => x.Minor) && f.problemList.Items.Cast<ProblemRow>().All(x => x.Problem == null || !x.Problem.Minor));
                        if (small != null) { small.Selected = true; log.AppendLine("  " + small.SubItems[2].Text + ": " + f.problemText.Text.Replace("\n", " ")); Shot(f, Path.Combine(dir, "minor.png")); }
                        f.problemPick.SelectedIndex = 1; check("Everything shows them all", f.problemList.Items.Count == f.problems.Count); f.problemPick.SelectedIndex = 0;
                        gr1 = f.problemList.Items.Cast<ProblemRow>().FirstOrDefault(x => x.Problem != null && x.Problem.Kind == Kind.Graphics); if (gr1 != null) gr1.Selected = true;
                        check("problems read: " + f.problemStatus.Text, f.problemsRead);
                        foreach (Problem x in f.problems) log.AppendLine("  " + x.Time.ToString("s") + " " + x.Type + ": " + x.Title + " x" + x.Count);
                        string rep = f.Report(); File.WriteAllText(Path.Combine(dir, "report.txt"), rep); check("report has no user name", rep.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 && rep.Length > 1000);
                    }
                    if (i == 12)
                    {
                        foreach (DriveView v in f.diskViews) log.AppendLine("  SMART " + v.Letter + " " + (v.Smart == null ? "none" : v.Smart.Verdict() + " " + string.Join("; ", v.Smart.Values().Select(x => x.Id + " " + x.Name + " " + x.Value + " (" + x.Short + ")"))));
                        f.SetTab(12, 1); Application.DoEvents(); check("SMART read from the drives", f.diskViews.Any(x => x.Smart != null) && f.smartList.Items.Count >= 6 && f.smartStatus.Text.StartsWith(f.diskViews[0].Letter));
                        check("SMART list shows 8 rows and the explanation: row " + f.smartList.GetItemRect(0) + ", list " + f.smartList.Bounds + " in " + f.smartList.ClientSize + ", text " + f.smartText.Height + ", items " + f.smartList.Items.Count + ", header " + headers[f.smartList], f.smartList.GetItemRect(Math.Min(7, f.smartList.Items.Count - 1)).Bottom <= f.smartList.ClientSize.Height && f.smartText.Height >= Ui.S(250) && f.smartText.Text.Contains("WHEN TO WORRY"));
                        SmartItem hurt = f.smartList.Items.Cast<SmartItem>().FirstOrDefault(x => x.Is.Id == "0E");
                        if (hurt != null) { hurt.Selected = true; f.ShowSmart(); check("the chosen SMART row stays chosen", f.smartList.SelectedItems.Count == 1 && f.smartList.SelectedItems[0].Text == "0E" && f.smartText.Text.Contains("Media and Data Integrity Errors")); }
                    }
                    if (i == 12) { f.SetTab(12, 2); Application.DoEvents(); var sw = Stopwatch.StartNew(); while (f.cleanBusy && sw.ElapsedMilliseconds < 15000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); } check("cleanup measured: " + f.cleanStatus.Text, f.cleanStatus.Text.Contains("can be freed")); f.cleanList.Items[2].Selected = true; check("the whole cleanup list shows", f.cleanList.GetItemRect(f.cleanList.Items.Count - 1).Bottom <= f.cleanList.ClientSize.Height && f.cleanList.GetItemRect(0).Top > 0);
                        f.SetTab(12, 3); Application.DoEvents(); f.sizeDrive.Items.Clear(); f.sizeDrive.Items.Add("C:"); f.sizeDrive.SelectedIndex = 0;
                        var gb = new SizeNode { Name = "C:\\", Folder = true }; long part = 90;
                        foreach (string n in new[] { "Users", "Program Files (x86)", "Windows", "Games", "pagefile.sys" }) { gb.Kids.Add(new SizeNode { Name = n, Folder = !n.EndsWith(".sys"), Size = part << 30, Parent = gb }); gb.Size += part << 30; part /= 2; }
                        gb.Kids[0].Kids.Add(new SizeNode { Name = "Video.mp4", Size = 40L << 30, Parent = gb.Kids[0] });
                        f.sizeTop = gb; f.ShowSizes(gb.Kids[0], null); check("inside a folder", f.sizeList.Items.Count == 1 && f.sizeStatus.Text.StartsWith("C:\\Users"));
                        f.SizeUp(); check("back up keeps the place", f.sizeList.Items.Count == 5 && f.sizeList.SelectedItems.Count == 1 && f.sizeList.SelectedItems[0].Text == "Users" && f.sizeList.Items[2].SubItems[3].Text.StartsWith("Windows itself")); }
                    if (i == 11) { f.startups.Items[1].Selected = true; check("startup apps listed: " + f.startupStatus.Text, f.startups.Items.Count > 0); }
                    if (i == 10) { f.TestSessionPage(dir, check); check("sessions listed and compared: " + f.sessionText.Text, f.sessions.Items.Count == 4 && f.sessionText.Text.Contains("GPU 2° cooler"));
                        f.ComparePair(); check("two sessions side by side: " + f.sessionText.Text, f.sessions.SelectedItems.Count == 2 && f.compareList.Visible && !f.chart.Visible && f.compareList.Items.Count > 5); Shot(f, Path.Combine(dir, "compare.png"));
                        f.sessions.SelectedItems.Clear(); f.sessions.Items[0].Selected = true; check("one session shows the chart again", f.chart.Visible && !f.compareList.Visible); f.chart.Point_(f.chart.Width / 2); }
                    while (f.oldBusy) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                    Application.DoEvents();
                    var paint = Stopwatch.StartNew(); f.Refresh(); Application.DoEvents(); foreach (NavButton n in f.nav) n.Update(); log.AppendLine("  page " + i + " drawn in " + paint.ElapsedMilliseconds + " ms, menu on " + string.Join(",", f.nav.Where(n => n.Selected).Select(n => n.Name))); for (int w = 0; w < 4; w++) { System.Threading.Thread.Sleep(80); Application.DoEvents(); }
                    Shot(f, Path.Combine(dir, "page" + i + ".png"));
                    if (i == 2) { int end = f.modeText.GetPositionFromCharIndex(f.modeText.TextLength).Y; check("no scroll bar beside a short explanation: it ends at " + end + " of " + f.modeText.ClientSize.Height, !f.modeText.Bar && end < f.modeText.ClientSize.Height); }
                }
                    using (var d = new Dialog("Try an undervolt of -10 on all cores?\n\nSave your work first.", true))
                    using (var b = new Bitmap(1300, 800))
                    {
                        d.StartPosition = FormStartPosition.Manual;
                        d.Location = new Point(-5000, -5000);
                        d.Show(); Application.DoEvents();
                        d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size));
                        b.Save(Path.Combine(dir, "dialog.png"));
                    }
                log.AppendLine("  text size " + Ui.Percent + ", body text " + f.Font.SizeInPoints + " pt");
                check("text size follows the setting", Math.Abs(f.Font.SizeInPoints - 10f * Ui.Percent / 100) < 0.1f && f.nav[0].Font.Size == f.Font.Size);
                check("text size steps stop at the ends", Ui.Sizes.Contains(Ui.Next(1)) && Ui.Next(1) >= Ui.Percent && Ui.Next(-1) <= Ui.Percent);
                Rectangle left = f.Bounds; f.SaveWindow(); f.Bounds = new Rectangle(left.X + 30, left.Y + 20, left.Width - 40, left.Height - 40); f.LoadWindow();
                Rectangle area = Screen.FromRectangle(left).WorkingArea;
                check("window comes back where it was: " + f.Bounds + " for " + left + " on " + area + ", at least " + f.MinimumSize, f.Bounds == Fit(left, left.Size, area));
                f.notes.Text = "EXPO: on";
                f.SaveNotes();
                check("notes saved", File.ReadAllText(Path.Combine(UserDir, "my-bios-settings.txt")) == "EXPO: on");
                f.TestIgnore(dir, check);
                if (only == "") f.TestLooks(dir, check);
                check("nothing went wrong on the way: " + string.Join(" || ", caught.Distinct()), caught.Count == 0);
                if (only == "") f.TestScroll(dir, check);
                f.shutdowns = 2; f.crashes = new List<DateTime> { DateTime.Now.AddDays(-2), DateTime.Now.AddDays(-1) };
                check("GPU crashes replace the shutdown warning", f.Findings()[0].Title.StartsWith("The graphics card crashed 2 times") && !f.Findings().Any(x => x.Title.StartsWith("The PC turned off")));
                f.crashes.Clear();
                check("shutdowns alone still shown", f.Findings()[0].Title.StartsWith("The PC turned off"));
                f.shutdowns = 0; f.missing.Clear(); f.broken.Clear(); f.ShowDevices(new List<Dictionary<string, object>> { Device_("PCI\\VEN_14C3&DEV_7925&SUBSYS_E112105B&REV_00\\1", 28), Device_("USB\\VID_0489&PID_E124&MI_00\\1", 43), Device_("ACPI\\ITE8800\\6", 31), Device_("ACPI\\ITE8800\\7", 31), Device_("ROOT\\OFF", 22) });
                f.crashes = new List<DateTime> { DateTime.Now.AddDays(-5) };
                List<Finding> now = f.Findings();
                check("what is broken now comes before an old crash: " + string.Join(" / ", now.Select(x => x.Title)), now[0].Title.StartsWith("Wi-Fi and Bluetooth do not work") && now[1].Title.StartsWith("The graphics card crashed 1 time") && now.Count(x => x.Title.StartsWith("USB-C")) == 1 && !now.Any(x => x.Title.Contains("ROOT")));
                f.crashes = new List<DateTime> { DateTime.Now.AddDays(-1) };
                check("a new crash is on top", f.Findings()[0].Title.StartsWith("The graphics card"));
                f.crashes.Clear();
                ClearProblems();
                check("cleared problems stay cleared", (DateTime.Now - ProblemsSince()).TotalMinutes < 1);
                f.RefreshAll(); wait();
                check("nothing old after clearing", f.shutdowns == 0 && f.crashes.Count == 0);
                File.Delete(Path.Combine(UserDir, "problems-cleared.txt"));
                check("history saved", File.Exists(Path.Combine(UserDir, "history.txt")));
                f.RefreshAll(); wait(); f.RefreshAll(); wait();
                check("BitLocker still read after refresh", f.bitlocker != "Unknown");
                check("refresh is quick", f.lastLoadMs < 1000);
                check("refresh works", f.info.Items.Count > 7 && f.changes.Text.StartsWith("Nothing has changed"));
                check("GPU page read the card: " + f.gpuStatus.Text + " " + f.gpuLive.Text.Replace("\n", " "), f.tuner != null && f.gpuLast.GpuVolts > 0.4f);
                check("card BIOS read: " + f.gpuBios.Text, f.tuner.Bios != "");
                check("a card at standard is shown as standard", !f.gpuNow.Same(f.tuner.Standard) || ((GpuPreset)f.gpuPreset.Items[0]).Values.Same(f.gpuNow));
                foreach (GpuPreset x in f.gpuPreset.Items) if (x.Values != null) log.AppendLine("  " + x.Name + ": " + x.Values);
                f.gpuPreset.SelectedIndex = 0;
                f.gpuCore.Focus();
                check("sliders and presets agree", f.GpuWanted().Same(f.tuner.Standard));
                check("nothing was written to the card", f.tuner.Read().SameReadable(f.gpuNow) && !File.Exists(GpuLastFile));
                check("window opened", true);
                Readings gpuOnly = new SensorHub(false).Read();
                check("GPU readings: " + gpuOnly.GpuTemp + " C, memory " + gpuOnly.GpuMemoryTemp + " C, " + gpuOnly.GpuPower + " W", gpuOnly.GpuTemp > 5 && gpuOnly.GpuPower > 0);
                Size usual = f.Size; f.Size = f.MinimumSize; Application.DoEvents();
                check("menu fits in the smallest window", f.nav.Max(n => n.Bottom) <= f.nav[0].Parent.ClientSize.Height);
                Shot(f, Path.Combine(dir, "small.png"));
                f.Tabs.SelectedTab = f.storageTab; Shot(f, Path.Combine(dir, "small-storage.png")); f.Tabs.SelectedTab = f.devicesTab; Shot(f, Path.Combine(dir, "small-drivers.png")); check("short lists show every row in a small window", new[] { f.devices }.All(v => v.Items.Count == 0 || v.GetItemRect(v.Items.Count - 1).Bottom <= v.ClientSize.Height)); f.Tabs.SelectedTab = f.fansTab;
                f.Size = usual; Application.DoEvents();
                var fake = new Readings { CpuTemp = 93, GpuTemp = 40 };
                fake.Board["External #1"] = 31;
                f.ShowTemps(fake);
                f.alerts = false; f.ShowTemps(fake); f.ShowTemps(fake); f.ShowTemps(fake);
                check("no heat alert while they are off", f.alertCount == 0);
                f.alerts = true; f.hotFor.Clear(); f.ShowTemps(fake); f.ShowTemps(fake);
                bool early = f.alertCount > 0;
                for (int k = 0; k < 5; k++) f.ShowTemps(fake);
                check("heat alert after three hot readings, once", !early && f.alertCount == 1);
                check("menu fits", f.nav.Max(n => n.Bottom) <= f.nav[0].Parent.ClientSize.Height);
                check("drives read: " + string.Join(", ", f.diskViews.Select(d => d.Letter + " " + d.Word)), f.diskViews.Count > 0 && f.diskViews.All(d => d.Health >= 0));
                f.diskViews.Add(new DriveView { Letter = "Z:", Size = 1000L << 30, Free = 5L << 30, Health = 2 });
                check("a failing drive is on top of the overview", f.Findings()[0].Title == "Drive Z: is failing");
                f.diskViews.RemoveAt(f.diskViews.Count - 1);
                Prefs.Set("tray", true);
                check("closing goes to the tray only when asked", f.ToTray(CloseReason.UserClosing) && !f.ToTray(CloseReason.WindowsShutDown));
                f.quitting = true; check("quit really quits", !f.ToTray(CloseReason.UserClosing)); f.quitting = false;
                Prefs.Set("tray", false);
                check("live strip follows", f.strip.Lines.Any(x => x.Name == "CPU" && x.Value.StartsWith("93°") && x.Now == State.Hot) && f.strip.Lines.Any(x => x.Name == "Water"));
                check("copied row", Theme.CopyText(f.info.Items[0]).StartsWith("Motherboard\t"));
                check("hot CPU is flagged, water found", f.tempsNote.Text.Contains("CPU temperature") && f.waterTile.Value == "31°");
                Func<float[], string> judge = delegate(float[] a) { string w; return PinPanel.Judge(a.Select(x => new Pin { Amps = x, Volts = 12 }).ToArray(), out w) + ""; };
                check("pin alarm: even, uneven, overload, idle", judge(new[] { 6f, 6, 6, 6, 6, 6 }) == "Good" && judge(new[] { 1f, 7, 7, 7, 7, 7 }) == "Warm" && judge(new[] { 6f, 6, 9.6f, 6, 6, 6 }) == "Hot" && judge(new[] { .1f, .7f, .7f, .7f, .7f, .7f }) == "Good");
                string none; check("missing pin reading is not called fine", PinPanel.Judge(null, out none) == State.Warm && GpuReader.DecodePins(new byte[24]) == null);
                check("Astral pins read: " + (gpuOnly.Pins == null ? "none" : string.Join(" ", gpuOnly.Pins.Select(x => x.Amps.ToString("0.00")))), gpuOnly.Pins != null && gpuOnly.Pins.Sum(x => x.Amps * x.Volts) < gpuOnly.GpuPower * 1.3);
                foreach (Finding x in f.Findings()) log.AppendLine("  worth fixing: " + x.Title);
                check("no driver offer when it is there", !f.Findings().Any(x => x.Title.StartsWith("The app cannot read")));
                check("screens read", f.screens.Count > 0 && f.screens.All(x => x.Hz > 0));
                f.tempsPins.Visible = true;
                f.tempsPins.Set(new[] { 6.9f, 7.4f, 9.7f, 7.2f, 8.6f, 7.0f }.Select(x => new Pin { Amps = x, Volts = 12 }).ToArray());
                for (int k = 0; k < 120; k++) { f.cpuTile.Add(70 + 12 * (float)Math.Sin(k / 9.0)); f.gpuTile.Add(60 + k / 20f); f.waterTile.Add(31); }
                f.Tabs.SelectedIndex = 1; f.Refresh(); Application.DoEvents(); for (int w = 0; w < 4; w++) { System.Threading.Thread.Sleep(80); Application.DoEvents(); }
                Shot(f, Path.Combine(dir, "alarm.png"));
                Pawn.PretendMissing = true;
                using (var m = new MainForm())
                {
                    m.StartPosition = FormStartPosition.Manual; m.Location = f.Location; m.ShowInTaskbar = false; m.Show();
                    var sw = Stopwatch.StartNew(); while (!m.LoadTask.IsCompleted && sw.ElapsedMilliseconds < 10000) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
                    check("the overview offers the missing driver", m.Findings().Any(x => x.Title.StartsWith("The app cannot read your CPU")));
                    m.ShowFindings(); Shot(m, Path.Combine(dir, "pawn-overview.png"));
                    m.Tabs.SelectedTab = m.tempsTab; m.ShowTemps((m.hub = m.hub ?? new SensorHub(false)).Read());
                    check("Temps says what is missing", m.tempsNote.Text.Contains("PawnIO"));
                    m.pawnButton.Visible = true; Shot(m, Path.Combine(dir, "pawn-temps.png"));
                    m.Tabs.SelectedTab = m.uvTab; check("Undervolt says what is missing", m.uvStatus.Text.Contains("PawnIO") && m.uvRead.Text == "Install the CPU driver"); Shot(m, Path.Combine(dir, "pawn-uv.png"));
                }
                using (var d = new Dialog(Pawn.Question(), true)) { d.StartPosition = FormStartPosition.Manual; d.Location = new Point(-5000, -5000); d.Show(); Application.DoEvents(); using (var b = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size)); b.Save(Path.Combine(dir, "pawn-dialog.png")); } }
                Pawn.PretendMissing = false;
                foreach (ListViewItem i in f.devices.Items) log.AppendLine("  device: " + i.Text + " | " + i.SubItems[1].Text);
            }
        }
        catch (Exception ex) { check(ex.ToString(), false); }
        return Finish(dir, log, all);
    }

    static int Finish(string dir, StringBuilder log, bool all)
    {
        File.WriteAllText(Path.Combine(dir, "result.txt"), log.ToString());
        return all ? 0 : 1;
    }
}
