// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// Records temperatures and power while a game runs, so two evenings can be compared.
// Every ten seconds goes straight to a file, so a recording survives a crash. Nothing leaves the PC.

class Session
{
    public const int Cpu = 0, Gpu = 1, Memory = 2, Water = 3, CpuPower = 4, GpuPower = 5, Pin = 6, Speed = 7, Fps = 8, Low = 9, GpuLoad = 10, CpuLoad = 11, Count = 12;
    const int Before = 8; // values in files from before 2.5
    public const int Step = 10; // seconds per row
    public DateTime Start;
    public string Game = "", File = "", Note = "";
    public bool Ended;
    public readonly List<int> Seconds = new List<int>();
    public readonly List<float?[]> Average = new List<float?[]>(), Highest = new List<float?[]>();

    public TimeSpan Length { get { return TimeSpan.FromSeconds(Seconds.Count == 0 ? 0 : Seconds.Last() + Step); } }
    readonly float?[] max = new float?[Count], mean = new float?[Count];
    int summed = -1;

    // Every list and line on the page asks for these, so they are worked out once. For the slowest 1% the lowest is what counts.
    void Sum()
    {
        if (summed == Seconds.Count) return;
        summed = Seconds.Count;
        for (int i = 0; i < Count; i++) { max[i] = i == Low ? Highest.Min(r => r[i]) : Highest.Max(r => r[i]); mean[i] = Average.Average(r => r[i]); }
    }
    public float? Max(int what) { Sum(); return max[what]; }
    public float? Mean(int what) { Sum(); return mean[what]; }

    // How long a reading was at its limit or above.
    public TimeSpan Over(int what, float limit) { return TimeSpan.FromSeconds(Highest.Count(r => r[what] >= limit) * Step); }

    public static float?[] Take(Readings r, float? water, FpsNow f)
    {
        return new[] { r.CpuTemp, r.GpuTemp, r.GpuMemoryTemp, water, r.CpuPower, r.GpuPower, r.Pins == null ? (float?)null : r.Pins.Max(p => p.Amps), r.GpuClock, f == null ? (float?)null : f.Average, f == null ? (float?)null : f.Low, r.GpuLoad, r.CpuLoad };
    }

    public static string Line(int seconds, float?[] average, float?[] highest)
    {
        return seconds + ";" + string.Join(";", average.Concat(highest).Select(v => v == null ? "" : v.Value.ToString("0.##", CultureInfo.InvariantCulture)));
    }

    // Returns null for a file that is not a recording. A half-written last line is skipped.
    public static Session Read(string file)
    {
        string[] lines;
        using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var r = new StreamReader(s)) lines = r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var x = new Session { File = file };
        if (lines.Length < 2 || !lines[0].StartsWith("start;") || !DateTime.TryParse(lines[0].Substring(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out x.Start)) return null;
        foreach (string l in lines.Skip(1))
        {
            if (l == "end") { x.Ended = true; continue; }
            if (l.StartsWith("game;")) { x.Game = l.Substring(5); continue; }
            if (l.StartsWith("note;")) { x.Note = l.Substring(5); continue; }
            string[] p = l.Split(';');
            int at;
            int n = p.Length == 1 + 2 * Count ? Count : p.Length == 1 + 2 * Before ? Before : 0;
            if (n == 0 || !int.TryParse(p[0], out at)) continue;
            float?[] v = p.Skip(1).Select(t => { float f; return float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : (float?)null; }).ToArray();
            x.Seconds.Add(at);
            float?[] a = new float?[Count], h = new float?[Count];
            Array.Copy(v, 0, a, 0, n);
            Array.Copy(v, n, h, 0, n);
            x.Average.Add(a);
            x.Highest.Add(h);
        }
        return x.Seconds.Count == 0 ? null : x;
    }

    // What is different from an earlier session of the same game.
    public static string Compare(Session now, Session before)
    {
        var parts = new List<string>();
        Action<int, string, string, string, string, float> add = delegate(int what, string name, string unit, string less, string more, float small)
        {
            float? a = now.Mean(what), b = before.Mean(what);
            if (a == null || b == null) return;
            float d = a.Value - b.Value;
            parts.Add(name + " " + (Math.Abs(d) < small ? "about the same" : Math.Abs(d).ToString("0") + unit + (d < 0 ? less : more)));
        };
        add(Fps, "FPS", "", " lower", " higher", 2);
        add(Gpu, "GPU", "°", " cooler", " warmer", 1);
        add(Cpu, "CPU", "°", " cooler", " warmer", 1);
        add(Water, "water", "°", " cooler", " warmer", 1);
        add(GpuPower, "GPU power", " W", " lower", " higher", 5);
        return parts.Count == 0 ? "" : "Compared with " + before.Start.ToString("MMM d, HH:mm") + ", on average: " + string.Join(", ", parts) + ".";
    }

    // Every reading of two sessions side by side: name, older, newer, difference of the averages.
    public static List<string[]> Table(Session older, Session newer)
    {
        var l = new List<string[]> { new[] { "Length", Span(older.Length), Span(newer.Length), "" } };
        Action<int, string, string, string, float, string, string> add = delegate(int what, string name, string unit, string format, float small, string less, string more)
        {
            float? a = older.Mean(what), b = newer.Mean(what);
            if (a == null && b == null) return;
            Func<Session, string> say = s => s.Mean(what) == null ? "not read" : s.Mean(what).Value.ToString(format) + unit + (what == Low ? ", down to " : ", up to ") + s.Max(what).Value.ToString(format) + unit;
            float d = (b ?? 0) - (a ?? 0);
            l.Add(new[] { name, say(older), say(newer), a == null || b == null ? "" : Math.Abs(d) < small ? "About the same" : Math.Abs(d).ToString(format) + unit + " " + (d < 0 ? less : more) });
        };
        add(Fps, "FPS", "", "0", 2, "lower", "higher");
        add(Low, "Slowest 1%", " FPS", "0", 2, "lower", "higher");
        add(Gpu, "GPU temperature", "°", "0", 1, "cooler", "warmer");
        add(Memory, "GPU memory", "°", "0", 1, "cooler", "warmer");
        add(Cpu, "CPU temperature", "°", "0", 1, "cooler", "warmer");
        add(Water, "Water", "°", "0", 1, "cooler", "warmer");
        add(GpuPower, "GPU power", " W", "0", 5, "less", "more");
        add(CpuPower, "CPU power", " W", "0", 5, "less", "more");
        add(Speed, "GPU speed", " MHz", "0", 15, "slower", "faster");
        add(GpuLoad, "GPU load", "%", "0", 3, "less", "more");
        add(CpuLoad, "CPU load", "%", "0", 3, "less", "more");
        add(Pin, "Highest cable pin", " A", "0.0", 0.3f, "less", "more");
        return l;
    }

    public static string Span(TimeSpan t) { return t.TotalHours >= 1 ? (int)t.TotalHours + " h " + t.Minutes + " min" : (int)t.TotalMinutes + " min"; }
}

// Decides when a game starts and stops, and writes the file.
class Recorder
{
    public const int Shortest = 120; // seconds; shorter runs are not worth keeping
    readonly string folder;
    DateTime? busySince, idleSince;
    DateTime last;
    readonly List<float?[]> bucket = new List<float?[]>();
    readonly List<string> waiting = new List<string>();
    readonly Dictionary<string, int> names = new Dictionary<string, int>();
    int bucketAt;
    string file, written;
    public DateTime Start;
    public bool Active;
    public Recorder(string folder) { this.folder = folder; }

    public string Game { get { return names.Count == 0 ? "Other heavy work" : names.OrderByDescending(x => x.Value).First().Key; } }

    // Returns true when a recording was finished or first saved, so the list should be read again.
    public bool Feed(DateTime t, float? load, string game, float?[] values)
    {
        bool changed = false;
        if (Active && t - last > TimeSpan.FromMinutes(2)) changed = Finish(); // the PC slept
        last = t;
        bool busy = load >= 40 || (game != null && load >= 10), still = load >= 25 || (game != null && load >= 5);
        if (!Active)
        {
            if (!busy) { busySince = null; return changed; }
            if (busySince == null) busySince = t;
            if (t - busySince < TimeSpan.FromSeconds(20)) return changed;
            Active = true; Start = t; bucketAt = 0; idleSince = null; file = written = null;
            bucket.Clear(); waiting.Clear(); names.Clear();
        }
        if (game != null) { int n; names.TryGetValue(game, out n); names[game] = n + 1; }
        int at = (int)(t - Start).TotalSeconds / Session.Step * Session.Step;
        if (at != bucketAt) { Close(); bucketAt = at; }
        bucket.Add(values);
        // The quiet minute after the game is not part of it: it is only written if the game goes on.
        if (still) { idleSince = null; changed |= Write(); }
        else if (idleSince == null) idleSince = t;
        else if (t - idleSince >= TimeSpan.FromSeconds(60)) changed |= Finish();
        return changed;
    }

    void Close()
    {
        if (bucket.Count == 0) return;
        waiting.Add(Session.Line(bucketAt, Enumerable.Range(0, Session.Count).Select(i => bucket.Average(r => r[i])).ToArray(), Enumerable.Range(0, Session.Count).Select(i => i == Session.Low ? bucket.Min(r => r[i]) : bucket.Max(r => r[i])).ToArray()));
        bucket.Clear();
    }

    bool Write()
    {
        if (file == null && (last - Start).TotalSeconds < Shortest) return false;
        bool first = file == null;
        if (first)
        {
            Directory.CreateDirectory(folder);
            file = Path.Combine(folder, Start.ToString("yyyy-MM-dd HHmmss") + ".txt");
            waiting.Insert(0, "start;" + Start.ToString("o"));
        }
        if (Game != written && names.Count > 0) { written = Game; waiting.Add("game;" + written); }
        if (waiting.Count > 0) Save(waiting);
        waiting.Clear();
        return first;
    }

    public bool Finish()
    {
        if (!Active) return false;
        Active = false; busySince = null;
        if (idleSince == null) { Close(); if (file != null && waiting.Count > 0) Save(waiting); }
        waiting.Clear(); bucket.Clear();
        if (file == null) return false;
        Save(new[] { "end" });
        return true;
    }

    void Save(IEnumerable<string> lines) { BlackBox.Append(file, string.Join("", lines.Select(l => l + "\r\n"))); }
}

static class Foreground
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr w, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr w, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out Box r);
    struct Box { public int L, T, R, B; }

    // Programs that fill the screen without being a game. Their window titles are never read.
    static readonly string[] NotGames = { "explorer", "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "vlc", "mpc-hc64", "mpv", "powerpnt", "lockapp", "logonui", "searchhost", "shellexperiencehost", "startmenuexperiencehost", "applicationframehost", "sharex", "obs64", "discord", "mstsc" };

    static IntPtr lastWindow;
    static uint lastId;
    static string lastProcess;
    public static int Id;             // the process and the screen of the game that was found last
    public static Rectangle Screen_;

    // The name of the game that fills a screen right now, or null.
    public static string Game()
    {
        IntPtr w = GetForegroundWindow();
        Box b;
        uint id;
        if (w == IntPtr.Zero || (GetWindowLong(w, -16) & 0xC00000) == 0xC00000 || !GetWindowRect(w, out b)) return null; // has a title bar
        Rectangle s = Screen.FromHandle(w).Bounds;
        if (b.L > s.Left || b.T > s.Top || b.R < s.Right || b.B < s.Bottom) return null;
        GetWindowThreadProcessId(w, out id);
        if (w != lastWindow || id != lastId) // asked every second, and the answer stays the same for the whole game
            try { using (Process p = Process.GetProcessById((int)id)) lastProcess = p.ProcessName; lastWindow = w; lastId = id; } catch (Exception) { lastWindow = IntPtr.Zero; return null; }
        string process = lastProcess;
        if (App.IsOurs(process) || NotGames.Contains(process.ToLowerInvariant())) return null;
        Id = (int)id; Screen_ = s;
        var title = new StringBuilder(200);
        GetWindowTextW(w, title, title.Capacity);
        return Clean(title.ToString(), process);
    }

    public static string Clean(string title, string process)
    {
        string s = Regex.Replace(title, "[;\\p{C}™®]", " ");
        s = Regex.Replace(s, "\\s+", " ").Trim();
        if (s == "") s = process.Replace(";", " ");
        return s.Length > 50 ? s.Substring(0, 50).Trim() : s;
    }
}

class SessionRow : ListViewItem
{
    public Session Session;
    public SessionRow(string[] text) : base(text) { }
}

partial class MainForm
{
    TabPage sessionsTab;
    ListView sessions = new ListView();
    SessionChart chart = new SessionChart();
    ListView compareList = new ListView();
    TableLayoutPanel sessionView = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
    Label sessionNow, sessionText;
    Recorder recorder;
    Button recordButton;
    ComboBox sessionGame, sessionChart;
    Label sessionSum;
    bool sessionsRead, sessionFilling;
    List<Session> sessionAll = new List<Session>();
    readonly Dictionary<string, KeyValuePair<string, Session>> sessionKept = new Dictionary<string, KeyValuePair<string, Session>>(); // by file, with its size and time
    static string SessionDir { get { return Path.Combine(UserDir, "sessions"); } }

    TabPage SessionsPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Game sessions", out g);
        recorder = new Recorder(SessionDir);
        Add(g, Heading("Every game, recorded"), false);
        sessionNow = Text_("");
        sessionNow.Tag = "accent";
        Add(g, sessionNow, false);
        Label of = Text_("Game:"), see = Text_("Chart:");
        of.Margin = see.Margin = new Padding(3, 11, 3, 3);
        sessionGame = Pick("Which game to list", new object[] { AllGames }, 0, delegate { if (!sessionFilling) FillSessions(); });
        sessionGame.Width = Ui.Z(250);
        sessionChart = Pick("What the chart shows", SessionChart.Views.Select(x => (object)x.Name).ToArray(), 0, delegate(int i) { chart.Look(i); if (compareList.Visible) OneSession(); });
        sessionChart.Width = Ui.Z(170);
        sessionGame.Margin = sessionChart.Margin = new Padding(3, 8, 14, 3);
        Add(g, Row(of, sessionGame, see, sessionChart), false);
        sessionSum = Text_("");
        sessionSum.Tag = "muted";
        Add(g, sessionSum, false);
        CleanList.Empty[sessions] = "No games recorded yet. Keep the app open while you play.";
        sessions.View = View.Details;
        sessions.FullRowSelect = true;
        sessions.HideSelection = false;
        sessions.ShowItemToolTips = true;
        sessions.Columns.Add("When", Ui.Z(134));
        sessions.Columns.Add("Game", Ui.Z(170));
        sessions.Columns.Add("Length", Ui.Z(112));
        sessions.Columns.Add("FPS", Ui.Z(58));
        foreach (string s in new[] { "GPU max", "CPU max", "Water max", "Power max" }) sessions.Columns.Add(s, Ui.Z(s.Length > 8 ? 134 : 116));
        sessions.Columns.Add("Your note", Ui.Z(120));
        sessions.SelectedIndexChanged += delegate { ShowSession(); };
        Add(g, sessions, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 45);
        compareList.View = View.Details;
        compareList.FullRowSelect = true;
        compareList.Margin = new Padding(3, 6, 9, 6);
        compareList.AccessibleName = "Two sessions compared";
        compareList.Columns.Add("On average", Ui.Z(210));
        for (int i = 0; i < 2; i++) compareList.Columns.Add("", Ui.Z(285));
        compareList.Columns.Add("Difference", Ui.Z(200));
        compareList.Visible = false;
        sessionView.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sessionView.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sessionView.RowStyles.Add(new RowStyle(SizeType.Percent, 0));
        chart.Dock = compareList.Dock = DockStyle.Fill;
        sessionView.Controls.Add(chart, 0, 0);
        sessionView.Controls.Add(compareList, 0, 1);
        Add(g, sessionView, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 55);
        sessionText = Text_("");
        Add(g, sessionText, false);
        recordButton = Btn("", delegate { SetRecording(!Prefs.On("record", true)); }, false);
        Add(g, Row(Btn("Compare with the one before", ComparePair, true), Btn("Add a note", NoteSession, false), recordButton, Btn("Save for Excel", SaveSession, false), Btn("Delete selected", DeleteSessions, false), Btn("Open folder", delegate { Directory.CreateDirectory(SessionDir); Open(SessionDir); }, false)), false);
        ShowRecording();
        FormClosed += delegate { try { recorder.Finish(); } catch (Exception) { } };
        return p;
    }

    void SetRecording(bool on)
    {
        Prefs.Set("record", on);
        if (!on && recorder.Finish()) ListSessions();
        ShowRecording();
        ShowSettings();
    }

    bool inGame;
    // Called with every reading, about every second or three.
    void Record(Readings r, float? water)
    {
        if (Testing) return;
        string game = stressOn ? "Stress test" : Foreground.Game();
        inGame = game != null;
        TrialTick(r, water, game, DateTime.Now);
        try { if (Logging) box.Add(LogRow.From(DateTime.Now, r, water, game)); }
        catch (Exception ex) { problemStatus.Text = "The readings log could not be saved: " + ex.Message; }
        if (!Prefs.On("record", true)) return;
        try { if (recorder.Feed(DateTime.Now, r.GpuLoad, game, Session.Take(r, water, game == null || stressOn ? null : Frames.Now()))) ListSessions(); }
        catch (Exception ex) { sessionNow.Text = "Could not save the recording: " + ex.Message; return; }
        ShowRecording();
    }

    void ShowRecording()
    {
        bool on = Prefs.On("record", true);
        recordButton.Text = "Recording: " + (on ? "On" : "Off");
        string s = !on ? "Recording is off." : recorder.Active ? "Recording now: " + recorder.Game + ", " + Session.Span(DateTime.Now - recorder.Start)
            : lastReadings != null && lastReadings.GpuLoad == null ? "This needs an NVIDIA graphics card for now."
            : "Keep the app open, minimized is fine. It starts by itself when a game does." + (Sys.IsAdmin() ? "" : " Unlock on the Temps page to include FPS, CPU and water.");
        if (sessionNow.Text != s) sessionNow.Text = s;
    }

    const string AllGames = "All games";
    static string GameName(Session s) { return s.Game == "" ? "Other heavy work" : s.Game; }

    // Only files that are new or changed are read again. Before the page was ever opened nothing is read at all.
    void ListSessions()
    {
        if (!sessionsRead) return;
        sessionAll = new List<Session>();
        var gone = new HashSet<string>(sessionKept.Keys);
        if (Directory.Exists(SessionDir))
            foreach (FileInfo f in new DirectoryInfo(SessionDir).GetFiles("*.txt"))
                try
                {
                    string now = f.Length + " " + f.LastWriteTimeUtc.Ticks;
                    KeyValuePair<string, Session> had;
                    if (!sessionKept.TryGetValue(f.FullName, out had) || had.Key != now) sessionKept[f.FullName] = had = new KeyValuePair<string, Session>(now, Session.Read(f.FullName));
                    gone.Remove(f.FullName);
                    if (had.Value != null) sessionAll.Add(had.Value);
                }
                catch (Exception) { }
        foreach (string f in gone) sessionKept.Remove(f);
        sessionAll = sessionAll.OrderByDescending(x => x.Start).ToList();
        sessionFilling = true;
        string was = sessionGame.SelectedIndex > 0 ? (string)sessionGame.SelectedItem : AllGames;
        string[] games = new[] { AllGames }.Concat(sessionAll.Select(GameName).Distinct()).ToArray();
        if (!games.SequenceEqual(sessionGame.Items.Cast<string>())) { sessionGame.Items.Clear(); sessionGame.Items.AddRange(games); }
        sessionGame.SelectedIndex = Math.Max(0, Array.IndexOf(games, was));
        sessionFilling = false;
        FillSessions();
    }

    void OpenSessions() { if (!sessionsRead) { sessionsRead = true; ListSessions(); } }

    void FillSessions()
    {
        string game = sessionGame.SelectedIndex > 0 ? (string)sessionGame.SelectedItem : null;
        Session[] list = sessionAll.Where(x => game == null || GameName(x) == game).ToArray();
        string picked = sessions.SelectedItems.Cast<SessionRow>().Select(x => x.Session.File).FirstOrDefault();
        sessions.BeginUpdate();
        sessions.Items.Clear();
        foreach (Session s in list)
        {
            bool running = recorder.Active && s.Start == recorder.Start;
            Func<int, string> max = what => s.Max(what) == null ? "-" : s.Max(what).Value.ToString("0") + (what == Session.GpuPower ? " W" : "°");
            var i = new SessionRow(new[] { s.Start.ToString("MMM d, HH:mm"), GameName(s), Session.Span(s.Length), s.Mean(Session.Fps) == null ? "-" : s.Mean(Session.Fps).Value.ToString("0"), max(Session.Gpu), max(Session.Cpu), max(Session.Water), max(Session.GpuPower), s.Note }) { Session = s, ToolTipText = s.Note };
            if (!s.Ended && !running) { i.Tag = "warn"; i.ToolTipText = "Cut off: the PC or the app stopped during this session."; }
            Theme.Paint(i);
            sessions.Items.Add(i);
            if (s.File == picked) i.Selected = true;
        }
        sessions.EndUpdate();
        Theme.FillLast(sessions);
        sessionSum.Text = Totals(list);
        if (sessions.SelectedItems.Count == 0 && sessions.Items.Count > 0) sessions.Items[0].Selected = true;
        ShowSession();
    }

    static string Totals(Session[] l)
    {
        if (l.Length == 0) return "Nothing recorded yet.";
        var parts = new List<string> { l.Length == 1 ? "1 session" : l.Length + " sessions", Session.Span(TimeSpan.FromSeconds(l.Sum(s => s.Length.TotalSeconds))) + " in all" };
        Action<int, string, string> add = delegate(int what, string name, string unit) { float? m = l.Max(s => s.Max(what)); if (m != null) parts.Add(name + " " + m.Value.ToString("0") + unit); };
        add(Session.Gpu, "hottest GPU", "°");
        add(Session.Cpu, "hottest CPU", "°");
        int cut = l.Count(s => !s.Ended);
        if (cut > 1) parts.Add(cut + " cut off");
        return string.Join("  ·  ", parts);
    }

    // Goes from two sessions side by side back to the newest of them.
    void OneSession()
    {
        foreach (ListViewItem i in sessions.SelectedItems.Cast<ListViewItem>().Skip(1).ToArray()) i.Selected = false;
        ShowSession();
    }

    void NoteSession()
    {
        SessionRow[] pick = sessions.SelectedItems.Cast<SessionRow>().ToArray();
        if (pick.Length != 1) throw new Exception("Select one session in the list first.");
        string t = Dialog.AskText(this, "What was different this time? For example: new fan curve, undervolt on.", pick[0].Session.Note);
        if (t != null) SaveNote(pick[0].Session, t);
    }

    // The last note in the file counts.
    void SaveNote(Session s, string text)
    {
        text = Regex.Replace(text, "[;\\p{C}]", " ").Trim();
        if (text.Length > 200) text = text.Substring(0, 200);
        BlackBox.Append(s.File, "note;" + text + "\r\n");
        ListSessions();
    }

    // One session in a line of words: averages, and how long something was too hot.
    static string Words(Session s)
    {
        var parts = new List<string>();
        Action<int, string, string, string> add = delegate(int what, string before, string unit, string after) { if (s.Mean(what) != null) parts.Add(before + s.Mean(what).Value.ToString("0") + unit + after); };
        add(Session.Fps, "", " FPS", ""); add(Session.Low, "slowest 1% ", "", "");
        add(Session.Gpu, "GPU ", "°", ""); add(Session.Cpu, "CPU ", "°", ""); add(Session.Water, "water ", "°", ""); add(Session.GpuPower, "GPU power ", " W", "");
        string t = parts.Count == 0 ? "" : "On average: " + string.Join(", ", parts) + ".";
        foreach (var x in new[] { new { W = Session.Gpu, N = "The GPU", L = GpuLimit }, new { W = Session.Memory, N = "The GPU memory", L = MemoryLimit }, new { W = Session.Cpu, N = "The CPU", L = CpuLimit }, new { W = Session.Water, N = "The water", L = WaterLimit } })
        {
            TimeSpan over = s.Over(x.W, x.L);
            if (over.TotalSeconds > 0) t += " " + x.N + " was at " + x.L + "° or more for " + (over.TotalMinutes < 1 ? (int)over.TotalSeconds + " seconds" : Session.Span(over)) + ".";
        }
        return t;
    }

    // Selects the last time the same game was played too, which shows the two side by side.
    void ComparePair()
    {
        SessionRow[] pick = sessions.SelectedItems.Cast<SessionRow>().ToArray();
        if (pick.Length == 2) { ShowSession(); return; }
        if (pick.Length != 1) throw new Exception("Select one session first, or two to compare those. Hold Ctrl to select the second one.");
        SessionRow before = sessions.Items.Cast<SessionRow>().FirstOrDefault(x => x.Session.Start < pick[0].Session.Start && x.Session.Game == pick[0].Session.Game);
        if (before == null) throw new Exception("There is no earlier session of this game. To compare with another one, hold Ctrl and select it.");
        before.Selected = true;
        before.EnsureVisible();
        sessions.Focus();
    }

    // What was changed in the app between two moments, from its own history.
    static List<string> ChangesBetween(DateTime from, DateTime to)
    {
        var l = new List<string>();
        string f = Path.Combine(UserDir, "history.txt");
        DateTime t;
        if (File.Exists(f))
            foreach (string s in File.ReadAllLines(f))
                if (s.Length > 18 && !s.Contains("First check") && DateTime.TryParseExact(s.Substring(0, 16), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) && t >= from && t <= to) l.Add(s.Substring(18));
        return l;
    }

    void ShowPair(Session a, Session b)
    {
        Session older = a.Start < b.Start ? a : b, newer = older == a ? b : a;
        compareList.Columns[1].Text = older.Start.ToString("MMM d, HH:mm");
        compareList.Columns[2].Text = newer.Start.ToString("MMM d, HH:mm");
        compareList.BeginUpdate();
        compareList.Items.Clear();
        foreach (string[] r in Session.Table(older, newer)) { var i = new ListViewItem(r); Theme.Paint(i); compareList.Items.Add(i); }
        compareList.EndUpdate();
        Theme.FillLast(compareList);
        List<string> did = new List<string>();
        try { did = ChangesBetween(older.Start, newer.Start + newer.Length); } catch (Exception) { }
        sessionText.Text = (older.Game != newer.Game ? "These are two different games, so a difference says little. " : Math.Min(older.Length.TotalMinutes, newer.Length.TotalMinutes) < 10 ? "One of them is shorter than 10 minutes, too short to say much. " : "") +
            (did.Count == 0 ? "No change was made in this app between the two." : "Changed in between: " + string.Join("; ", did.Skip(Math.Max(0, did.Count - 3))) + (did.Count > 3 ? "; and " + (did.Count - 3) + " earlier" : "") + ".");
    }

    void ShowSession()
    {
        SessionRow[] two = sessions.SelectedItems.Cast<SessionRow>().Take(3).ToArray();
        bool pair = two.Length == 2;
        if (compareList.Visible != pair || chart.Visible == pair)
        {
            sessionView.SuspendLayout();
            chart.Visible = !pair;
            compareList.Visible = pair;
            sessionView.RowStyles[0].Height = pair ? 0 : 100;
            sessionView.RowStyles[1].Height = pair ? 100 : 0;
            sessionView.ResumeLayout();
        }
        if (pair) { ShowPair(two[0].Session, two[1].Session); return; }
        SessionRow i = sessions.SelectedItems.Cast<SessionRow>().FirstOrDefault();
        chart.Set(i == null ? null : i.Session);
        if (i == null) { sessionText.Text = sessions.Items.Count == 0 && sessionsRead ? "No sessions yet. The first one shows up here two minutes into a game." : ""; return; }
        Session s = i.Session, before = sessions.Items.Cast<SessionRow>().Select(x => x.Session).FirstOrDefault(x => x.Start < s.Start && x.Game == s.Game && x.Game != "" && x.Length.TotalMinutes >= 10);
        string cut = (i.Tag as string) == "warn" ? "Cut off: the PC or the app stopped during this session. " : "";
        string same = before != null && s.Length.TotalMinutes >= 10 ? Session.Compare(s, before) : "Play the same game twice, 10 minutes or more, and this line compares the two.";
        sessionText.Text = cut + Words(s) + (s.Note == "" ? "" : "\nYour note: " + s.Note) + "\n" + same;
    }

    void DeleteSessions()
    {
        SessionRow[] pick = sessions.SelectedItems.Cast<SessionRow>().ToArray();
        if (pick.Length == 0) throw new Exception("Select one or more sessions in the list first.");
        if (recorder.Active && pick.Any(x => x.Session.Start == recorder.Start)) throw new Exception("That session is still being recorded.");
        if (!Ask("Delete " + (pick.Length == 1 ? "this session" : "these " + pick.Length + " sessions") + "? This cannot be undone.")) return;
        foreach (SessionRow x in pick) File.Delete(x.Session.File);
        ListSessions();
    }

    static void TestSessions(string dir, Action<string, bool> check)
    {
        string folder = Path.Combine(dir, "recorder-" + DateTime.Now.Ticks);
        var r = new Recorder(folder);
        DateTime t = new DateTime(2026, 1, 2, 20, 0, 0);
        Func<float, float?[]> v = gpu => new float?[] { null, gpu, 60, 31, null, 300, 7, 2800, 120, gpu, 97, 30 };
        Action<int, float, string, float> play = delegate(int seconds, float load, string game, float gpu) { for (int i = 0; i < seconds; i += 2) { t = t.AddSeconds(2); r.Feed(t, load, game, v(gpu)); } };
        Func<int> files = () => Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;
        play(300, 5, null, 40);
        check("desktop use is not recorded", !r.Active && files() == 0);
        play(90, 90, "Short", 60); play(120, 3, null, 40);
        check("a short burst is not kept", !r.Active && files() == 0);
        play(600, 95, "Game A", 60); play(30, 3, null, 45); play(600, 15, "Game A", 70); // a loading pause, then a light scene
        string f = Directory.GetFiles(folder).Single();
        check("a game running now is already saved, and shows as cut off after a crash", !Session.Read(f).Ended && Session.Read(f).Length.TotalMinutes > 19);
        play(200, 2, null, 40);
        Session s = Session.Read(f);
        check("one session per game: " + s.Game + ", " + Session.Span(s.Length), s.Ended && files() == 1 && s.Game == "Game A" && Math.Abs(s.Length.TotalSeconds - 1220) < 40);
        check("highest and average", s.Max(Session.Gpu) == 70 && s.Mean(Session.Gpu) > 63 && s.Mean(Session.Gpu) < 66 && s.Max(Session.Cpu) == null);
        check("FPS and load are kept, and for the slowest 1% the lowest counts", s.Mean(Session.Fps) == 120 && s.Max(Session.Low) == 45 && s.Max(Session.GpuLoad) == 97);
        check("time above a limit", s.Over(Session.Gpu, 70).TotalMinutes > 9 && s.Over(Session.Gpu, 70).TotalMinutes < 11 && s.Over(Session.Gpu, 71).TotalSeconds == 0);
        File.AppendAllText(f, "note;first\r\nnote;new fan curve\r\n");
        check("the last note counts, and a file from before 2.5 still opens", Session.Read(f).Note == "new fan curve" && OldFile(folder));
        play(300, 95, "Game B", 60); t = t.AddHours(8); play(200, 95, "Game B", 60); r.Finish();
        check("sleep ends a session", files() == 3);
        var cooler = new Session { Start = t };
        cooler.Seconds.Add(0); cooler.Average.Add(v(61)); cooler.Highest.Add(v(61));
        var hotter = new Session { Start = t };
        hotter.Seconds.Add(0); hotter.Average.Add(v(65)); hotter.Highest.Add(v(65));
        string words = Session.Compare(cooler, hotter);
        check("sessions compared", words.Contains("GPU 4° cooler") && words.Contains("water about the same") && !words.Contains("CPU"));
        List<string[]> table = Session.Table(hotter, cooler);
        check("comparison table: " + string.Join(" / ", table.Select(x => x[0] + " " + x[3])), table.Any(x => x[0] == "GPU temperature" && x[1].StartsWith("65°") && x[2].StartsWith("61°") && x[3] == "4° cooler") && table.Any(x => x[0] == "Water" && x[3] == "About the same") && !table.Any(x => x[0] == "CPU temperature"));
        Directory.CreateDirectory(UserDir);
        File.WriteAllLines(Path.Combine(UserDir, "history.txt"), new[] { "2026-01-01 10:00  First check: x", "2026-01-02 10:00  before", "2026-01-03 10:00  Graphics card set to y", "2026-01-05 10:00  after" });
        check("changes between two sessions found", string.Join("|", ChangesBetween(new DateTime(2026, 1, 2, 20, 0, 0), new DateTime(2026, 1, 4))) == "Graphics card set to y");
        File.Delete(Path.Combine(UserDir, "history.txt"));
        File.WriteAllText(Path.Combine(folder, "x.txt"), "something else");
        check("other files are ignored", Session.Read(Path.Combine(folder, "x.txt")) == null);
        check("game names tidied", Foreground.Clean("Path of Exile 2;\n", "x") == "Path of Exile 2" && Foreground.Clean("", "game") == "game");
    }

    static bool OldFile(string folder)
    {
        string f = Path.Combine(folder, "old.tmp");
        File.WriteAllText(f, "start;2026-01-01T20:00:00\r\n0;46.2;53.4;53;27;58;203;2.77;2866;46.5;54;54;27;62;204;2.78;2872\r\nend\r\n");
        Session s = Session.Read(f);
        File.Delete(f);
        return s != null && s.Ended && s.Max(Session.Gpu) == 54 && s.Max(Session.Speed) == 2872 && s.Max(Session.Fps) == null;
    }

    void TestSessionPage(string dir, Action<string, bool> check)
    {
        check("games to pick from: " + sessionSum.Text, sessionGame.Items.Count == 3 && sessionSum.Text.StartsWith("4 sessions"));
        sessionGame.SelectedItem = "Another Game";
        check("one game only", sessions.Items.Count == 1 && sessionSum.Text.StartsWith("1 session "));
        sessionGame.SelectedIndex = 0;
        for (int i = 0; i < SessionChart.Views.Length; i++) { sessionChart.SelectedIndex = i; Shot(this, Path.Combine(dir, "chart" + i + ".png")); }
        sessionChart.SelectedIndex = 1;
        chart.Refresh();
        int drawn = chart.Drawn;
        for (int x = 100; x < chart.Width - 50; x += 7) { chart.Point_(x); chart.Update(); }
        check("following the mouse does not draw the lines again", chart.Drawn == drawn);
        Shot(this, Path.Combine(dir, "sessions-fps.png"));
        Session s = ((SessionRow)sessions.Items[1]).Session;
        SaveNote(s, "new fan;\r\ncurve");
        check("a note is kept and shown", sessions.Items.Cast<SessionRow>().First(r => r.Session.File == s.File).SubItems[8].Text.StartsWith("new fan") && sessions.Items.Count == 4);
        var w = Stopwatch.StartNew(); for (int i = 0; i < 20; i++) ListSessions();
        check("listing again takes " + w.ElapsedMilliseconds / 20 + " ms", w.ElapsedMilliseconds < 20 * 60);
        sessionChart.SelectedIndex = 0;
        sessions.SelectedItems.Clear(); sessions.Items[0].Selected = true;
    }

    // Made-up sessions for the test pictures only.
    static void SampleSessions()
    {
        Directory.CreateDirectory(SessionDir);
        for (int n = 0; n < 4; n++)
        {
            DateTime start = DateTime.Now.Date.AddDays(-n).AddHours(20);
            var l = new List<string> { "start;" + start.ToString("o"), "game;" + (n == 2 ? "Another Game" : "Sample Game") };
            for (int i = 0; i < 700 - 90 * n; i++)
            {
                float warm = 1 - (float)Math.Exp(-i / 60.0), wave = (float)Math.Sin(i / 23.0);
                var a = new float?[] { 55 + 14 * warm + 3 * wave, 42 + 20 * warm + 2 * n + wave, 60, 28 + 8 * warm, 80, 300 + 10 * wave, 7.4f, 2800 + 15 * wave, 130 + 12 * wave - 3 * n, 92 + 8 * wave, 97 + wave, 35 + 6 * wave };
                l.Add(Session.Line(i * 10, a, a.Select((x, k) => k == Session.Low ? x - 9 : x + 1).ToArray()));
            }
            if (n != 3) l.Add("end");
            File.WriteAllLines(Path.Combine(SessionDir, "sample" + n + ".txt"), l);
        }
    }
}
