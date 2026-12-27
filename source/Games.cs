// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

// NVIDIA's own settings per game, the ones NVIDIA Profile Inspector shows, explained and with a suggestion.
// Uses NVIDIA's public driver settings interface. The setting codes come from NVIDIA's published list (NvApiDriverSettings.h).

// One open copy of the driver's settings. Nothing is kept until Save is called.
class NvProfiles : IDisposable
{
    const int SettingSize = 12320, ProfileSize = 4116, AppSize = 20492, NotFound = -160, NoProgram = -166, NoProfile = -163;
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Plain();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Opens(out IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OnSession(IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GivesProfile(IntPtr s, out IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FindApp(IntPtr s, IntPtr name, out IntPtr p, IntPtr app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FindProfile(IntPtr s, IntPtr name, out IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int WithProfile(IntPtr s, IntPtr p, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetOne(IntPtr s, IntPtr p, uint id, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ById(IntPtr s, IntPtr p, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int MakeProfile(IntPtr s, IntPtr data, out IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DisplayId(IntPtr name, out uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ScreenInfo(uint id, IntPtr data);

    // Settings NVIDIA does not publish. The driver only takes these through a second set of calls, the one NVIDIA
    // Profile Inspector uses. The public calls answer "not found" for them.
    public static readonly HashSet<uint> Unlisted = new HashSet<uint> { 0x10835000, 0x0005F543, 0x10835005, 0xB0D384C0, 0x00EAD189 };
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetAny(IntPtr s, IntPtr p, IntPtr data, uint x, uint y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetAny(IntPtr s, IntPtr p, uint id, IntPtr data, ref uint x);

    IntPtr session;

    static T Call<T>(uint id) where T : class
    {
        IntPtr p = Query(id);
        if (p == IntPtr.Zero) throw new Exception("This NVIDIA driver does not offer its settings to other apps.");
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }

    static void Must(int code)
    {
        if (code == 0) return;
        throw new Exception(code == -137 ? "Windows only allows this for an administrator. Choose Unlock first." : "The NVIDIA driver refused, code " + code + ".");
    }

    // Zeroed memory for one call, always given back.
    static T With<T>(int size, int version, Func<IntPtr, T> use)
    {
        IntPtr m = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, m, size);
            if (version > 0) Marshal.WriteInt32(m, size | (version << 16));
            return use(m);
        }
        finally { Marshal.FreeHGlobal(m); }
    }

    static void Put(IntPtr m, string s)
    {
        byte[] b = Encoding.Unicode.GetBytes(s.Length > 2047 ? s.Substring(0, 2047) : s);
        Marshal.Copy(b, 0, m, b.Length);
    }

    public NvProfiles()
    {
        try { Must(Call<Plain>(0x0150e828)()); }
        catch (DllNotFoundException) { throw new Exception("This page works with NVIDIA cards only. AMD and Intel have the same kind of settings per game in their own app."); }
        Must(Call<Opens>(0x0694d52e)(out session));
        Must(Call<OnSession>(0x375dbd6b)(session));
    }

    public void Dispose()
    {
        if (session != IntPtr.Zero) Call<OnSession>(0xdad9cff8)(session);
        session = IntPtr.Zero;
    }

    public void Save() { Must(Call<OnSession>(0xfcbc7e14)(session)); }

    // "" is the profile behind all games.
    IntPtr Open(string profile)
    {
        IntPtr p = IntPtr.Zero;
        if (profile == "") { Must(Call<GivesProfile>(0xda8466a0)(session, out p)); return p; }
        int code = With(4096, 0, m => { Put(m, profile); return Call<FindProfile>(0x7e4a9a0b)(session, m, out p); });
        if (code == NoProfile) return IntPtr.Zero;
        Must(code);
        return p;
    }

    // The name of the profile a program uses, or "" if NVIDIA has none for it.
    public string ProfileOf(string exe)
    {
        IntPtr p = IntPtr.Zero;
        int code = With(AppSize, 4, app => With(4096, 0, m => { Put(m, exe); return Call<FindApp>(0xeee566b2)(session, m, out p, app); }));
        if (code == NoProgram) return "";
        Must(code);
        return With(ProfileSize, 1, m => { Must(Call<WithProfile>(0x61cd6fd6)(session, p, m)); return Marshal.PtrToStringUni(m + 4); });
    }

    public void Create(string profile, string exe)
    {
        IntPtr p = Open(profile);
        if (p == IntPtr.Zero) With(ProfileSize, 1, m => { Put(m + 4, profile); Must(Call<MakeProfile>(0xcc176068)(session, m, out p)); return 0; });
        With(AppSize, 4, m => { Put(m + 8, Path.GetFileName(exe).ToLowerInvariant()); Put(m + 8 + 4096, profile); Must(Call<WithProfile>(0x4347a9de)(session, p, m)); return 0; });
    }

    // Null if this profile says nothing about it. "Mine" is false for a value NVIDIA put there.
    public uint? Get(string profile, uint id, out bool mine)
    {
        bool own = false;
        IntPtr p = Open(profile);
        uint? v = p == IntPtr.Zero ? (uint?)null : With(SettingSize, 1, delegate(IntPtr m)
        {
            uint x = 0;
            bool any = Unlisted.Contains(id);
            int code = !any ? Call<GetOne>(0x73bf8338)(session, p, id, m) : Query(0xea99498d) == IntPtr.Zero ? NotFound : Call<GetAny>(0xea99498d)(session, p, id, m, ref x);
            if (code == NotFound) return (uint?)null;
            Must(code);
            if (Marshal.ReadInt32(m, 4108) != 0) return null; // comes from another profile
            own = Marshal.ReadInt32(m, 4112) == 0;
            if (any && !own) return null; // NVIDIA scrambles its own values here
            return (uint)Marshal.ReadInt32(m, 8220);
        });
        mine = own;
        return v;
    }

    public void Set(string profile, uint id, uint value)
    {
        IntPtr p = Open(profile);
        if (p == IntPtr.Zero) throw new Exception("NVIDIA's profile \"" + profile + "\" is gone.");
        With(SettingSize, 1, m => { Marshal.WriteInt32(m, 4100, (int)id); Marshal.WriteInt32(m, 8220, (int)value); Must(Unlisted.Contains(id) ? Call<SetAny>(0x8a2cf5f5)(session, p, m, 0, 0) : Call<WithProfile>(0x577dd202)(session, p, m)); return 0; });
    }

    // Back to what NVIDIA ships: its own value for this profile, or nothing at all.
    public void Clear(string profile, uint id)
    {
        IntPtr p = Open(profile);
        if (p == IntPtr.Zero) return;
        bool any = Unlisted.Contains(id);
        if (any && Query(0x7dd5b261) == IntPtr.Zero) return; // this driver never had it
        int code = Call<ById>(any ? 0x7dd5b261u : 0x53f0381eu)(session, p, id);
        if (code != 0 && code != NotFound) Must(code);
        bool mine;
        if (Get(profile, id, out mine) != null && mine) Must(Call<ById>(any ? 0xd20d29dfu : 0xe4a26362u)(session, p, id));
    }

    // For the tests only, in memory.
    public void Drop(string profile) { Must(Call<OnProfile>(0x17093206)(session, Open(profile))); }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OnProfile(IntPtr s, IntPtr p);

    // Whether this screen can do G-SYNC (any kind), and whether the driver uses it there.
    // NvAPI_Disp_GetVRRInfo is no good for this: it says "not possible" for every screen while no game is running.
    public static void Vrr(string screen, out bool possible, out bool on)
    {
        bool can = false, blocked = false;
        uint? mode = 0;
        try
        {
            uint id = 0;
            IntPtr name = Marshal.StringToHGlobalAnsi(screen);
            int code;
            using (var nv = new NvProfiles())
            {
                bool mine;
                try { code = Call<DisplayId>(0xae457190)(name, out id); } finally { Marshal.FreeHGlobal(name); }
                if (code == 0)
                {
                    With(68, 1, delegate(IntPtr m) { Marshal.WriteInt16(m, 4, 68); Marshal.WriteInt32(m, 8, 0x1002); can = Call<ScreenInfo>(0x3b05c7e1)(id, m) == 0 && (Marshal.ReadByte(m, 16) & 1) != 0 && (Marshal.ReadByte(m, 17) & 1) != 0; return 0; });
                    With(40, 1, delegate(IntPtr m) { blocked = Call<ScreenInfo>(0xb73d1ee9)(id, m) == 0 && (Marshal.ReadInt32(m, 8) & 1) != 0; return 0; });
                }
                mode = nv.Get("", 0x1194F158, out mine);
            }
        }
        catch (Exception) { } // then the advice for a normal screen is used
        possible = can;
        on = can && !blocked && mode != 0; // no value: NVIDIA's standard, which is on
    }
}

class ScreenFacts
{
    public int Hz, Series; // the RTX series, such as 50, or 0 when that is not known
    public bool VrrPossible, VrrOn;
    // Just under the top speed, so G-SYNC never runs out of room.
    public int Limit { get { return (int)(Hz - Hz * Hz / 3600.0); } }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, X, Y, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public short LogPixels;
        public int Bits, Width, Height, Flags, Frequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, ref Mode m);

    public static int SeriesOf(string card)
    {
        Match m = Regex.Match(card, @"\bRTX (\d\d)\d\d\b");
        return m.Success ? int.Parse(m.Groups[1].Value) : Regex.IsMatch(card, @"\bGTX \d") ? 10 : 0;
    }
    static int series = -1;

    public static ScreenFacts Read()
    {
        if (series < 0) series = Sys.Wmi("root\\cimv2", "SELECT Name FROM Win32_VideoController").Select(x => SeriesOf(Convert.ToString(x["Name"]))).DefaultIfEmpty(0).Max();
        string name = Screen.PrimaryScreen.DeviceName;
        var m = new Mode { Size = (short)Marshal.SizeOf(typeof(Mode)) };
        var s = new ScreenFacts { Hz = EnumDisplaySettingsW(name, -1, ref m) && m.Frequency > 1 ? m.Frequency : 60 };
        s.Series = series;
        NvProfiles.Vrr(name, out s.VrrPossible, out s.VrrOn);
        return s;
    }
}

class Game
{
    public string Name, Exe = "";
    public string[] Profiles = new string[0]; // the driver's profiles for its files, the best match first. Empty: none yet
    public bool All;
    public override string ToString() { return Name; }

    static readonly Regex Helper = new Regex("crash|report|unins|redist|setup|install|launcher|helper|service|elevate|update|cef|webview|overlay|editor|server|dotnet|directx|prereq|arm64", RegexOptions.IgnoreCase);

    public static string Plain(string s) { return Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", ""); }

    // The likely programs of a game, biggest first.
    static List<FileInfo> Programs(string folder)
    {
        var l = new List<FileInfo>();
        var todo = new Queue<KeyValuePair<DirectoryInfo, int>>();
        todo.Enqueue(new KeyValuePair<DirectoryInfo, int>(new DirectoryInfo(folder), 0));
        int seen = 0;
        while (todo.Count > 0 && seen++ < 3000)
        {
            var d = todo.Dequeue();
            try
            {
                l.AddRange(d.Key.GetFiles("*.exe").Where(x => !Helper.IsMatch(x.Name)));
                if (d.Value < 4) foreach (DirectoryInfo s in d.Key.GetDirectories()) if ((s.Attributes & FileAttributes.ReparsePoint) == 0) todo.Enqueue(new KeyValuePair<DirectoryInfo, int>(s, d.Value + 1));
            }
            catch (Exception) { } // no access
        }
        return l.OrderByDescending(x => x.Length).Take(12).ToList();
    }

    public static Game From(string name, IEnumerable<string> exes, NvProfiles nv)
    {
        var found = new List<KeyValuePair<string, string>>();
        foreach (string e in exes) { string p = nv.ProfileOf(e); if (p != "" && !found.Any(x => x.Key == p)) found.Add(new KeyValuePair<string, string>(p, e)); }
        string mine = Plain(name);
        found = found.OrderByDescending(x => Plain(x.Key) == mine ? 2 : mine.Contains(Plain(x.Key)) || Plain(x.Key).Contains(mine) ? 1 : 0).Take(2).ToList();
        return new Game { Name = name, Exe = found.Count > 0 ? found[0].Value : exes.FirstOrDefault() ?? "", Profiles = found.Select(x => x.Key).ToArray() };
    }

    public static List<Game> Find(string[] added)
    {
        var folders = new List<KeyValuePair<string, string>>();
        try
        {
            string steam = Convert.ToString(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", ""));
            string list = Path.Combine(steam, "steamapps\\libraryfolders.vdf");
            if (steam != "" && File.Exists(list))
                foreach (Match lib in Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string apps = Path.Combine(lib.Groups[1].Value.Replace("\\\\", "\\"), "steamapps");
                    if (Directory.Exists(apps))
                        foreach (string f in Directory.GetFiles(apps, "appmanifest_*.acf"))
                        {
                            string t = File.ReadAllText(f), n = Regex.Match(t, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value, d = Regex.Match(t, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value;
                            if (n != "" && d != "" && !Regex.IsMatch(n, "Redistributable|Soundtrack|Proton|Steam Linux|SteamVR|Dedicated Server")) folders.Add(new KeyValuePair<string, string>(n, Path.Combine(apps, "common", d)));
                        }
                }
        }
        catch (Exception) { } // no Steam
        try
        {
            string epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic\\EpicGamesLauncher\\Data\\Manifests");
            if (Directory.Exists(epic))
                foreach (string f in Directory.GetFiles(epic, "*.item"))
                {
                    string t = File.ReadAllText(f), n = Regex.Match(t, "\"DisplayName\":\\s*\"([^\"]+)\"").Groups[1].Value, d = Regex.Match(t, "\"InstallLocation\":\\s*\"([^\"]+)\"").Groups[1].Value.Replace("\\\\", "\\");
                    if (n != "" && d != "") folders.Add(new KeyValuePair<string, string>(n, d));
                }
        }
        catch (Exception) { } // no Epic
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
                if (k != null) foreach (string id in k.GetSubKeyNames()) using (RegistryKey g = k.OpenSubKey(id)) { string n = Convert.ToString(g.GetValue("gameName")), d = Convert.ToString(g.GetValue("path")); if (n != "" && d != "") folders.Add(new KeyValuePair<string, string>(n, d)); }
        }
        catch (Exception) { } // no GOG
        var l = new List<Game>();
        using (var nv = new NvProfiles())
        {
            foreach (var f in folders.Where(x => Directory.Exists(x.Value)))
            {
                Game g = From(f.Key, Programs(f.Value).Select(x => x.FullName).ToArray(), nv);
                if (g.Exe != "") l.Add(g);
            }
            foreach (string e in added.Where(File.Exists)) l.Add(From(Path.GetFileNameWithoutExtension(e), new[] { e }, nv));
        }
        return l.GroupBy(x => x.Name).Select(x => x.First()).OrderBy(x => x.Name).ToList();
    }
}

class Change
{
    public string Profile;
    public uint Id;
    public uint? Old, New; // null: nothing of its own, NVIDIA's standard

    public string Line(string stamp) { return stamp + "|" + Id.ToString("X8") + "|" + (Old == null ? "-" : Old.Value.ToString("X")) + "|" + (New == null ? "-" : New.Value.ToString("X")) + "|" + Profile; }

    public static Change Parse(string line, out string stamp)
    {
        string[] p = line.Split(new[] { '|' }, 5);
        stamp = p[0];
        Func<string, uint?> v = x => x == "-" ? (uint?)null : Convert.ToUInt32(x, 16);
        return new Change { Id = Convert.ToUInt32(p[1], 16), Old = v(p[2]), New = v(p[3]), Profile = p[4] };
    }

    public static void Do(NvProfiles nv, string profile, uint id, uint? value)
    {
        if (value == null) nv.Clear(profile, id); else nv.Set(profile, id, value.Value);
    }
}

class SettingRow : ListViewItem
{
    public DriverSetting Setting;
    public uint[] Now, Best;
    public bool Own;
    public bool ToChange { get { return Best != null && !Best.SequenceEqual(Now); } }
    public SettingRow(string[] text) : base(text) { }
}

partial class MainForm
{
    TabPage gamesTab;
    ComboBox gamePick = new ThemedCombo(), goalPick = new ThemedCombo(), valuePick = new ThemedCombo(), gameShow = new ThemedCombo();
    List<SettingRow> gameRows = new List<SettingRow>(); // every setting, also those the list does not show now
    ListView gameList = new ListView();
    RichTextBox gameText = new RichTextBox();
    Label gameStatus;
    Button gameSync, gameBest, gameUndo, gameUse, gameStandard;
    bool gamesOpened, gamesBusy;
    ScreenFacts screenFacts;
    DriverSetting[] driverSettings;

    static string UndoFile { get { return Path.Combine(UserDir, "game-settings-undo.txt"); } }
    static string AddedFile { get { return Path.Combine(UserDir, "games.txt"); } }

    static readonly string[] GoalNames = { "Smooth and sharp", "Fastest reaction", "Best picture", "Cool and quiet" };
    static readonly string[] GoalAbout = { "Good for most games.", "For shooters. You may see tearing.", "For slow, beautiful games.", "Less heat, noise and power." };

    TabPage GamesPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Game settings", out g);
        Add(g, Heading("The best driver settings for each game"), false);
        gameStatus = Text_("Looking for your games...");
        gameStatus.Tag = "accent";
        Add(g, gameStatus, false);
        foreach (ComboBox c in new[] { gamePick, goalPick, valuePick, gameShow }) { c.DropDownStyle = ComboBoxStyle.DropDownList; c.Margin = new Padding(3, 8, 8, 3); }
        gamePick.Width = Ui.Z(330);
        goalPick.Width = Ui.Z(230);
        valuePick.Width = Ui.Z(250);
        gamePick.AccessibleName = "Game";
        goalPick.AccessibleName = "Goal";
        valuePick.AccessibleName = "New value";
        goalPick.Items.AddRange(GoalNames);
        goalPick.SelectedIndex = 0;
        gamePick.SelectedIndexChanged += delegate { ShowGame(); };
        goalPick.SelectedIndexChanged += delegate { ShowGame(); };
        gameShow.Width = Ui.Z(230);
        gameShow.AccessibleName = "Settings to show";
        gameShow.Items.AddRange(new[] { "What matters most", "DLSS and extra frames", "Picture", "Older games", "All settings" });
        gameShow.SelectedIndex = 0;
        gameShow.SelectedIndexChanged += delegate { ListGame(); };
        gameSync = Btn("G-SYNC: ...", FlipSync, false);
        Add(g, Row(gamePick, goalPick, gameShow, Btn("Add a game", AddGame, false), gameSync), false);
        gameList.View = View.Details;
        gameList.FullRowSelect = true;
        gameList.MultiSelect = false;
        gameList.HideSelection = false;
        gameList.Columns.Add("Setting", Ui.Z(265));
        gameList.Columns.Add("Now", Ui.Z(370));
        gameList.Columns.Add("Suggested", Ui.Z(260));
        gameList.SelectedIndexChanged += delegate { ShowSetting(); };
        Add(g, gameList, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 48);
        gameText.ReadOnly = true;
        gameText.BorderStyle = BorderStyle.None;
        gameText.Margin = new Padding(6, 10, 9, 3);
        Add(g, gameText, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 52);
        gameUse = Btn("Set only this one", UseValue, false);
        Add(g, Row(valuePick, gameUse), false);
        gameBest = Btn("Use all suggestions", UseBest, true);
        gameUndo = Btn("Undo last change", UndoGame, false);
        gameStandard = Btn("NVIDIA's standard", UseStandard, false);
        FlowLayoutPanel row = Row(gameBest, gameUndo, gameStandard);
        if (!Sys.IsAdmin()) row.Controls.Add(Btn("Unlock", delegate { Elevate("--games"); }, false));
        Add(g, row, false);
        GameButtons();
        return p;
    }

    void GameButtons()
    {
        bool ready = !gamesBusy && gamePick.SelectedItem != null && gameList.Items.Count > 0;
        gameBest.Enabled = gameUse.Enabled = gameStandard.Enabled = valuePick.Enabled = ready;
        gameUndo.Enabled = !gamesBusy && File.Exists(UndoFile) && new FileInfo(UndoFile).Length > 0;
    }

    static string[] Added() { try { return File.Exists(AddedFile) ? File.ReadAllLines(AddedFile) : new string[0]; } catch (Exception) { return new string[0]; } }

    async void GamesOpen(string pick)
    {
        if (gamesBusy || (gamesOpened && pick == null)) return;
        gamesOpened = gamesBusy = true;
        GameButtons();
        try
        {
            screenFacts = ScreenFacts.Read();
            ReadSync();
            driverSettings = DriverSetting.All(screenFacts);
            string[] added = Added();
            List<Game> l = await Task.Run(() => Game.Find(added));
            if (IsDisposed) return;
            gamesBusy = false;
            gamePick.Items.Clear();
            gamePick.Items.Add(new Game { Name = "All games", All = true, Profiles = new[] { "" } });
            foreach (Game x in l) gamePick.Items.Add(x);
            gamePick.SelectedIndex = Math.Max(0, l.FindIndex(x => x.Name == pick) + 1);
        }
        catch (Exception ex) { if (!IsDisposed) gameStatus.Text = ex.Message; }
        finally { gamesBusy = false; if (!IsDisposed) GameButtons(); }
    }

    // The driver's answer, unless the user knows better.
    void ReadSync()
    {
        string said = Prefs.On("gsync", false) ? "on" : Prefs.On("gsync", true) ? "" : "off";
        if (said != "") screenFacts.VrrOn = said == "on";
        gameSync.Text = "G-SYNC: " + (screenFacts.VrrOn ? "on" : "off");
    }

    void FlipSync()
    {
        if (screenFacts == null) return;
        Prefs.Set("gsync", !screenFacts.VrrOn);
        ReadSync();
        ShowGame();
        gameStatus.Text = screenFacts.VrrOn ? "Suggestions are now for a G-SYNC or FreeSync screen. It must be on in the screen's own menu too." : "Suggestions are now for a screen without G-SYNC.";
    }

    void AddGame()
    {
        if (driverSettings == null || gamePick.Items.Count == 0) throw new Exception(gameStatus.Text);
        using (var d = new OpenFileDialog { Filter = "Games (*.exe)|*.exe", Title = "Choose the game's program" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            Directory.CreateDirectory(UserDir);
            if (!Added().Contains(d.FileName)) File.AppendAllText(AddedFile, d.FileName + Environment.NewLine);
            GamesOpen(Path.GetFileNameWithoutExtension(d.FileName));
        }
    }

    // What counts for this game: its own value, else the one for all games, else what NVIDIA ships.
    static uint[] Effective(NvProfiles nv, Game game, DriverSetting s, out bool own)
    {
        bool any = false;
        uint[] v = s.Ids.Select(delegate(uint id, int i)
        {
            bool mine;
            uint? x = null;
            if (!game.All && game.Profiles.Length > 0) { x = nv.Get(game.Profiles[0], id, out mine); if (x != null) any = true; }
            return x ?? nv.Get("", id, out mine) ?? s.Choices[0].Values[i];
        }).ToArray();
        own = any;
        return s.Read == null ? v : s.Read(v);
    }

    void ShowGame()
    {
        var game = gamePick.SelectedItem as Game;
        if (game == null || driverSettings == null) return;
        var goal = (Goal)goalPick.SelectedIndex;
        var rows = new List<SettingRow>();
        try
        {
            using (var nv = new NvProfiles())
                foreach (DriverSetting s in driverSettings.Where(x => game.All ? !x.OnlyGame : !x.OnlyAll))
                {
                    bool own;
                    uint[] now = Effective(nv, game, s, out own), best = s.Best(goal, screenFacts, game.All);
                    bool change = best != null && !best.SequenceEqual(now);
                    var i = new SettingRow(new[] { s.Name, s.Say(now) + (own ? "" : game.All ? "" : "  (as all games)"), best == null ? "Leave as it is" : change ? s.Say(best) : "Good" }) { Setting = s, Now = now, Best = best, Own = own };
                    if (change) i.Tag = "warn";
                    Theme.Paint(i);
                    rows.Add(i);
                }
        }
        catch (Exception ex) { gameStatus.Text = ex.Message; return; }
        gameRows = rows;
        ListGame();
        int n = gameRows.Count(x => x.ToChange);
        gameStatus.Text = (n == 0 ? "Everything is as suggested." : Many(n, "suggestion", "suggestions") + ", marked below.") + " " + GoalAbout[(int)goal] +
            (game.Profiles.Length > 1 ? " Covers NVIDIA's profiles " + string.Join(" and ", game.Profiles) + "." : "");
    }

    // The first choice also has everything with a suggestion, and everything that is not on NVIDIA's standard, so nothing stays hidden.
    void ListGame()
    {
        int show = gameShow.SelectedIndex, at = gameList.SelectedIndices.Count > 0 ? gameList.SelectedIndices[0] : 0;
        DriverSetting had = gameList.SelectedItems.Cast<SettingRow>().Select(x => x.Setting).FirstOrDefault();
        gameList.BeginUpdate();
        gameList.Items.Clear();
        gameList.Items.AddRange(gameRows.Where(x => show == 4 || x.Setting.Area == (Area)show || (show == 0 && (x.ToChange || !x.Now.SequenceEqual(x.Setting.Choices[0].Values)))).ToArray());
        gameList.EndUpdate();
        GameButtons();
        Theme.FillLast(gameList);
        if (gameList.Items.Count == 0) { gameText.Clear(); return; }
        SettingRow same = gameList.Items.Cast<SettingRow>().FirstOrDefault(x => x.Setting == had);
        (same ?? gameList.Items[Math.Min(at, gameList.Items.Count - 1)]).Selected = true;
        ShowSetting();
    }

    void ShowSetting()
    {
        SettingRow r = gameList.SelectedItems.Cast<SettingRow>().FirstOrDefault();
        if (r == null) return;
        DriverSetting s = r.Setting;
        var goal = (Goal)goalPick.SelectedIndex;
        Rich(gameText, s.Explain(r.Best, goal, screenFacts));
        valuePick.Items.Clear();
        valuePick.Items.AddRange(s.Choices);
        uint[] want = r.Best ?? r.Now;
        int at = Array.FindIndex(s.Choices, x => x.Values.SequenceEqual(want));
        if (at < 0) { valuePick.Items.Add(new Choice_(s.Say(want), want)); at = valuePick.Items.Count - 1; }
        valuePick.SelectedIndex = at;
    }

    void UseBest()
    {
        SettingRow[] rows = gameRows.Where(x => x.ToChange).ToArray();
        if (rows.Length == 0) throw new Exception("Everything is already as suggested for this goal.");
        SetGame(rows.Select(x => new KeyValuePair<SettingRow, uint[]>(x, x.Best)).ToArray());
    }

    void UseValue()
    {
        SettingRow r = gameList.SelectedItems.Cast<SettingRow>().FirstOrDefault();
        var c = valuePick.SelectedItem as Choice_;
        if (r == null || c == null) throw new Exception("Pick a setting in the list first.");
        if (c.Values.SequenceEqual(r.Now)) throw new Exception(r.Setting.Name + " is already on: " + c.Text + ".");
        SetGame(new[] { new KeyValuePair<SettingRow, uint[]>(r, c.Values) });
    }

    void UseStandard()
    {
        SetGame(gameRows.Select(x => new KeyValuePair<SettingRow, uint[]>(x, null)).ToArray());
    }

    // No values means NVIDIA's standard.
    async void SetGame(KeyValuePair<SettingRow, uint[]>[] want)
    {
        var game = (Game)gamePick.SelectedItem;
        bool standard = want[0].Value == null;
        string list = standard ? "Every setting on this page, also those not in the list now, goes back to " + (game.All ? "what NVIDIA ships." : "following \"All games\".") : string.Join("\n", want.Select(x => "-  " + x.Key.Setting.Name + ":  " + x.Key.Setting.Say(x.Key.Now) + "  ->  " + x.Key.Setting.Say(x.Value)));
        if (!Ask("Change the NVIDIA settings for " + (game.All ? "all games" : game.Name) + "?\n\n" + list + "\n\nClose the game first. \"Undo last change\" puts everything back.")) return;
        string what = standard ? "NVIDIA's standard" : string.Join(", ", want.Select(x => x.Key.Setting.Name + " " + x.Key.Setting.Say(x.Value)));
        var ids = want.SelectMany(x => x.Key.Setting.Ids.Select((id, i) => new KeyValuePair<uint, uint?>(id, standard ? (uint?)null : x.Value[i]))).ToArray();
        await GameWork("Saving...", delegate
        {
            using (var nv = new NvProfiles())
            {
                string[] profiles = game.Profiles;
                if (profiles.Length == 0)
                {
                    if (standard) return "This game has no settings of its own.";
                    nv.Create(game.Name, game.Exe);
                    profiles = new[] { game.Name };
                }
                var done = new List<Change>();
                foreach (string p in profiles)
                    foreach (var x in ids)
                    {
                        bool mine;
                        uint? old = nv.Get(p, x.Key, out mine);
                        if (!mine) old = null; // NVIDIA's own value, or none
                        if (old == x.Value) continue;
                        done.Add(new Change { Profile = p, Id = x.Key, Old = old, New = x.Value });
                        Change.Do(nv, p, x.Key, x.Value);
                    }
                if (done.Count == 0) return "Nothing had to change.";
                Remember(done, "NVIDIA settings for " + game.Name + ": " + what);
                try { nv.Save(); } catch (Exception) { Forget(); throw; }
                game.Profiles = profiles;
            }
            return "Saved for " + game.Name + ". Start the game again to use it.";
        });
    }

    // Written down before the driver gets it, so it can always be undone.
    static void Remember(List<Change> done, string text)
    {
        Directory.CreateDirectory(UserDir);
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        File.AppendAllLines(UndoFile, done.Select(x => x.Line(stamp)));
        File.AppendAllText(Path.Combine(UserDir, "history.txt"), stamp.Substring(0, 16) + "  " + text + Environment.NewLine);
    }

    public static List<Change> LastChanges(string[] lines, out string[] rest)
    {
        string stamp = "", s;
        if (lines.Length > 0) Change.Parse(lines.Last(), out stamp);
        rest = lines.Where(x => !x.StartsWith(stamp + "|")).ToArray();
        return lines.Where(x => x.StartsWith(stamp + "|")).Select(x => Change.Parse(x, out s)).ToList();
    }

    static void Forget() { string[] rest; LastChanges(File.ReadAllLines(UndoFile), out rest); File.WriteAllLines(UndoFile, rest); }

    async void UndoGame()
    {
        string[] rest;
        List<Change> l = LastChanges(File.ReadAllLines(UndoFile).Where(x => x != "").ToArray(), out rest);
        if (l.Count == 0) throw new Exception("There is nothing to undo.");
        string who = string.Join(" and ", l.Select(x => x.Profile == "" ? "all games" : x.Profile).Distinct());
        if (!Ask("Put back the NVIDIA settings for " + who + " as they were before your last change here?")) return;
        await GameWork("Putting it back...", delegate
        {
            using (var nv = new NvProfiles())
            {
                foreach (Change c in l) Change.Do(nv, c.Profile, c.Id, c.Old);
                nv.Save();
            }
            File.WriteAllLines(UndoFile, rest);
            File.AppendAllText(Path.Combine(UserDir, "history.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  NVIDIA settings put back for " + who + Environment.NewLine);
            return "The settings for " + who + " are back as they were.";
        });
    }

    async Task GameWork(string busy, Func<string> job)
    {
        gamesBusy = true;
        GameButtons();
        gameStatus.Text = busy;
        string said;
        try { said = await Task.Run(job); } catch (Exception ex) { said = ex.Message; }
        gamesBusy = false;
        if (IsDisposed) return;
        screenFacts = ScreenFacts.Read(); // the change may have been G-SYNC itself
        ReadSync();
        ShowGame();
        gameStatus.Text = said;
        GameButtons();
    }

    // The driver part works on a copy in memory and never saves.
    static void TestGames(Action<string, bool> check)
    {
        var fast = new ScreenFacts { Hz = 240, VrrOn = true, VrrPossible = true };
        var plain = new ScreenFacts { Hz = 60 };
        check("frame limits below the screen: " + fast.Limit, fast.Limit == 224 && new ScreenFacts { Hz = 144 }.Limit == 138);
        foreach (ScreenFacts s in new[] { fast, plain, new ScreenFacts { Hz = 165, VrrPossible = true } })
        {
            DriverSetting[] all = DriverSetting.All(s);
            bool fits = all.All(x => x.Choices.All(c => c.Values.Length == x.Ids.Length));
            foreach (Goal g in Enum.GetValues(typeof(Goal)))
                foreach (bool every in new[] { true, false })
                    fits &= all.All(x => { uint[] b = x.Best(g, s, every); return x.Why(g, s) != "" && (b == null || (b.Length == x.Ids.Length && !x.Say(b).StartsWith("Custom") && (x.Ids[0] != 0x10835002 || b[0] <= s.Hz))); });
            check("suggestions are complete at " + s.Hz + " Hz", fits);
        }
        DriverSetting[] every_ = DriverSetting.All(fast);
        check("every setting is fully explained: " + every_.Length, every_.Length == 26 && every_.All(x => x.What.Length > 30 && x.When.Length > 30 && x.Cost != "" && x.Explain(null, Goal.Smooth, fast).Contains("WHEN TO CHANGE IT")) && every_.Select(x => x.Name).Distinct().Count() == 26 && every_.SelectMany(x => x.Ids).Distinct().Count() == every_.Sum(x => x.Ids.Length));
        check("card series read", ScreenFacts.SeriesOf("NVIDIA GeForce RTX 5080") == 50 && ScreenFacts.SeriesOf("NVIDIA GeForce RTX 3060 Ti") == 30 && ScreenFacts.SeriesOf("NVIDIA GeForce GTX 1660") == 10 && ScreenFacts.SeriesOf("AMD Radeon RX 7800 XT") == 0);
        Func<int, string> fits_ = n => string.Join(",", DriverSetting.All(new ScreenFacts { Hz = 144, Series = n }).Where(x => x.Series > 0).Select(x => x.Name));
        check("only settings the card can do", fits_(10) == "" && !fits_(30).Contains("Smooth Motion") && fits_(40).Contains("Smooth Motion") && !fits_(40).Contains("DLSS frame generation") && fits_(50).Contains("DLSS frame generation"));
        DriverSetting low = every_.First(x => x.Name == "Low latency");
        check("a half filled in latency setting is understood", low.Say(low.Read(new uint[] { 1, 0, 0 })) == "On" && low.Say(low.Read(new uint[] { 1, 1, 0 })) == "Ultra");
        DriverSetting power = DriverSetting.All(fast).First(x => x.Name == "Power mode");
        check("maximum power is never suggested for all games", power.Best(Goal.Fast, fast, true)[0] == 5 && power.Best(Goal.Fast, fast, false)[0] == 1);
        check("DLSS is left alone", Enum.GetValues(typeof(Goal)).Cast<Goal>().All(g => every_.Count(x => x.Area == Area.Dlss) == 6 && every_.Where(x => x.Area == Area.Dlss).All(x => x.Best(g, fast, false) == null)));
        string[] rest;
        string s2;
        var one = new Change { Profile = "A|b", Id = 0x90D384C0, Old = null, New = 0xfffffff6 };
        List<Change> last = LastChanges(new[] { one.Line("1"), one.Line("2"), new Change { Profile = "", Id = 5, Old = 1 }.Line("2") }, out rest);
        check("undo takes only the last change", last.Count == 2 && rest.Length == 1 && last[0].Old == null && last[1].Old == 1 && last[1].Profile == "" && Change.Parse(rest[0], out s2).Profile == "A|b" && Change.Parse(rest[0], out s2).New == 0xfffffff6);
        if (!File.Exists(Sys.Tool("nvapi64.dll"))) return;
        using (var nv = new NvProfiles())
        {
            bool mine;
            const uint sync = 0x00A879CF, mode = 0x1057EB71;
            nv.Create(App.Name + " test", "C:\\x\\voltforge-test-game.exe");
            check("driver: new game gets a profile", nv.ProfileOf("C:\\x\\voltforge-test-game.exe") == App.Name + " test");
            nv.Set(App.Name + " test", sync, 0x47814940);
            bool set = nv.Get(App.Name + " test", sync, out mine) == 0x47814940 && mine;
            nv.Clear(App.Name + " test", sync);
            check("driver: set and cleared", set && nv.Get(App.Name + " test", sync, out mine) == null);
            uint? was = nv.Get("", mode, out mine);
            nv.Set("", mode, 4);
            bool all = nv.Get("", mode, out mine) == 4;
            Change.Do(nv, "", mode, was);
            check("driver: all games set and put back", all && nv.Get("", mode, out mine) == was);
            foreach (DriverSetting d in DriverSetting.All(fast))
                foreach (Choice_ c in d.Choices)
                {
                    for (int i = 0; i < d.Ids.Length; i++) nv.Set(App.Name + " test", d.Ids[i], c.Values[i]);
                    if (!d.Ids.Select(id => nv.Get(App.Name + " test", id, out mine) ?? 77).SequenceEqual(c.Values)) check("driver keeps " + d.Name + " " + c.Text, false);
                }
            bool gone = true;
            foreach (DriverSetting d in every_) foreach (uint id in d.Ids) { nv.Clear(App.Name + " test", id); gone &= nv.Get(App.Name + " test", id, out mine) == null; }
            check("driver: every setting can be taken back", gone);
            nv.Drop(App.Name + " test");
        }
        using (var nv = new NvProfiles()) check("driver: nothing was saved by the test", nv.ProfileOf("C:\\x\\voltforge-test-game.exe") == "");
    }
}
