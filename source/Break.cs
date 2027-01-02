// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// Tries to break the app: damaged files, files held by another program, and thousands of random actions.
// It never presses a button, so nothing on the PC can change.
partial class MainForm
{
    static readonly List<string> caught = new List<string>();
    static string trailFile;

    // Where the tests are, so a hang can be found.
    public static void Trail(string s) { if (trailFile != null) File.AppendAllText(trailFile, DateTime.Now.ToString("ss.f ") + s + "\r\n"); }

    static string FirstLines(Exception ex) { return string.Join(" < ", ex.ToString().Split('\n').Select(x => x.Trim()).Where(x => x != "").Take(4)); }

    static readonly string[] KeptFiles = { "settings.txt", "fans.txt", "color.txt", "heat-alerts.txt", "water-sensor.txt", "text-size.txt", "window.txt", "gpu-saved.txt", "gpu-top-speed.txt", "gpu-bios.txt",
        "gpu-last.txt", "games.txt", "games-undo.txt", "history.txt", "problems-cleared.txt", "problems-seen.txt", "my-bios-settings.txt", "undervolt-last.txt", "ignored.txt", "last-state.txt", "stress.txt", "stress-now.txt", "before-after.txt", "autotune.txt",
        "sessions\\2026-12-01 1200.txt", "log\\2026-12-25.csv" };

    static void ClearUser()
    {
        foreach (string n in KeptFiles.Concat(Directory.GetFiles(UserDir, "*", SearchOption.AllDirectories).Select(f => f.Substring(UserDir.Length + 1))).Distinct())
        {
            string f = Path.Combine(UserDir, n);
            if (Directory.Exists(f)) Directory.Delete(f, true);
            if (File.Exists(f)) File.Delete(f);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
        }
        Prefs.Forget();
    }

    // Opens the app with what is in the folder now, looks at every page and closes it. "" when nothing went wrong.
    static string OpenOnce(Point at, Func<MainForm, string> look)
    {
        caught.Clear();
        try
        {
            using (var m = new MainForm())
            {
                m.StartPosition = FormStartPosition.Manual; m.Location = at; m.ShowInTaskbar = false;
                m.LoadWindow();
                m.Tabs.SelectedIndex = StartPage;
                m.Show();
                Trail("shown");
                m.SaveNotesQuietly();
                var sw = Stopwatch.StartNew(); while (!m.LoadTask.IsCompleted && sw.ElapsedMilliseconds < 8000) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
                for (int i = 0; i < m.Tabs.TabCount; i++) { Trail("page " + i); m.Tabs.SelectedIndex = i; Application.DoEvents(); m.EachTab(delegate { }); }
                m.ShowTemps(new Readings { GpuTemp = 50 });
                m.SaveWindow();
                Trail("closing");
                string bad = look == null ? "" : look(m);
                if (bad != "") caught.Add(bad);
                m.Close();
                Application.DoEvents();
            }
        }
        catch (Exception ex) { caught.Add(FirstLines(ex)); }
        return string.Join(" || ", caught.Distinct());
    }

    static void TestDamage(Point at, bool firstHalf, Action<string, bool> check)
    {
        var random = new Random(7);
        var noise = new byte[4000]; random.NextBytes(noise);
        var kinds = new Dictionary<string, Action<string>>
        {
            { "empty files", f => File.WriteAllText(f, "") },
            { "files full of zeros, as after a power loss", f => File.WriteAllBytes(f, new byte[3000]) },
            { "files full of noise", f => File.WriteAllBytes(f, noise) },
            { "one endless line", f => File.WriteAllText(f, new string('9', 2000000)) },
            { "only separators", f => File.WriteAllText(f, "=\n==\n;;;\n|||\n,,,\n:\n  \n-\n%\n{\n") },
            { "folders where files should be", f => Directory.CreateDirectory(f) }
        };
        foreach (var k in firstHalf ? kinds.Take(4) : kinds.Skip(4))
        {
            ClearUser();
            foreach (string n in KeptFiles) k.Value(Path.Combine(UserDir, n));
            Trail(k.Key);
            string bad = OpenOnce(at, null);
            check("opens with " + k.Key + ": " + bad, bad == "");
        }

        ClearUser();
        if (firstHalf) return;
        var held = new List<FileStream>();
        foreach (string n in KeptFiles) { string f = Path.Combine(UserDir, n); File.WriteAllText(f, "x=1"); held.Add(new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)); }
        string locked = OpenOnce(at, null);
        foreach (FileStream s in held) s.Dispose();
        check("opens while another program holds every file: " + locked, locked == "");

        ClearUser();
        string card = tunerSeen == null ? "x" : tunerSeen.Name;
        File.WriteAllLines(Path.Combine(UserDir, "settings.txt"), new[] { "start-page=99", "cpu-limit=abc", "gpu-limit=5000", "pace=0", "alert-again=-1", "view=page:0|page:13|page:17|nonsense|row:|row:Water|tile:cpu|part:|||=", "view2", "=5", "gpu-fine=maybe" });
        File.WriteAllLines(Path.Combine(UserDir, "fans.txt"), new[] { "board=" + Pc.Board, "mode=turbo", "game=turbo", "react=", "own=-5;999;x;", "own=-5;999;x;0", "curve water=1:1", "curve nobody=30:30 40:40", "fan it8696e/0=fixed;-500;pump;9999", "fan it8696e/1=water;x;;", "fan =;;", "fan gpu/0=water;50;;", "fan it8696e/2=cpu;50;;33;900", "name it8696e/0=" + new string('W', 500) });
        File.WriteAllLines(Path.Combine(UserDir, "gpu-saved.txt"), new[] { card, "99999,-99999,5000,1" });
        File.WriteAllText(Path.Combine(UserDir, "window.txt"), "-99999 99999 1 1 125");
        File.WriteAllText(Path.Combine(UserDir, "text-size.txt"), "9000");
        string wrong = OpenOnce(at, delegate(MainForm m)
        {
            if (m.nav.First(b => b.Name == "0").Off || m.nav.First(b => b.Name == "13").Off) return "a page that must stay is hidden";
            if (m.fanPlan.Rule("it8696e/0").Fixed != 0 || m.fanPlan.Floor("it8696e/0") > 100 || m.fanPlan.Mode != "normal" || m.fanPlan.React != "normal" || m.fanPlan.GameMode != "" || !m.fanPlan.Own.SequenceEqual(new float[] { 4, 15, 4, 2 }) || m.fanPlan.Rule("it8696e/2").Boost != 20 || m.fanPlan.Rule("it8696e/0").Follows != "fixed") return "fan choices are wrong";
            if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(m.Bounds)) || m.Width < 300) return "the window is off the screen: " + m.Bounds;
            return CpuLimit == 90 && GpuLimit == 83 ? "" : "limits are wrong";
        });
        check("impossible values are ignored: " + wrong, wrong == "");
        ClearUser();
    }

    // Random plans, temperatures, missing sensors and clock changes. Fans must stay in their range, and go full when it is too hot.
    static void TestBrain(Action<string, bool> check)
    {
        var x = new Random(3);
        string bad = "";
        int steps = 0;
        for (int round = 0; round < 300 && bad == ""; round++)
        {
            FanPlan p = FanPlan.Usual(MyBoard);
            p.React = FanPlan.Reacts[x.Next(FanPlan.Reacts.Length)];
            for (int i = 0; i < p.Own.Length; i++) p.Own[i] = FanPlan.TimeChoices[i][x.Next(FanPlan.TimeChoices[i].Length)];
            p.Mode = FanPlan.Modes[x.Next(FanPlan.Modes.Length)];
            foreach (string k in p.Rules.Keys.Concat(new[] { "gpu/0" }).ToArray())
            {
                List<FanChoice> can = FanChoice.For(k);
                FanRule r = p.Rule(k);
                r.Follows = can[x.Next(can.Count)].Id; r.Fixed = x.Next(101); r.Least = x.Next(3) == 0 ? x.Next(101) : 0; r.Boost = x.Next(-20, 21);
            }
            var b = new FanBrain(p);
            DateTime now = new DateTime(2026, 12, 26);
            float cpu = 50, gpu = 50, water = 32;
            for (int i = 0; i < 200 && bad == ""; i++, steps++)
            {
                int jump = x.Next(60);
                now = jump == 0 ? now.AddHours(-1) : jump == 1 ? now.AddHours(9) : jump == 2 ? now : now.AddSeconds(1.5);
                cpu = Math.Max(20, Math.Min(105, cpu + x.Next(-9, 10))); gpu = Math.Max(20, Math.Min(100, gpu + x.Next(-7, 8))); water = Math.Max(15, Math.Min(60, water + x.Next(-1, 2)));
                var t = new Dictionary<string, float?> { { "cpu", x.Next(12) == 0 ? (float?)null : cpu }, { "gpu", x.Next(12) == 0 ? (float?)null : gpu }, { "water", x.Next(12) == 0 ? (float?)null : water } };
                var fans = p.Rules.Keys.ToDictionary(k => k, k => new FanNow { Rpm = x.Next(20) == 0 ? 0 : 900, Percent = 50 });
                Dictionary<string, int> o;
                b.Jump = x.Next(6) == 0;
                try { o = b.Next(t, fans, now, x.Next(6) != 0); } catch (Exception ex) { bad = FirstLines(ex); break; }
                bool hot = t["cpu"] >= FanBrain.CpuMax || t["gpu"] >= FanBrain.GpuMax || t["water"] >= FanBrain.WaterMax;
                foreach (var f in o)
                    if (f.Value > 100 || f.Value < Math.Min(100, p.Floor(f.Key)) || (hot && f.Value != 100)) bad = f.Key + " at " + f.Value + "%, lowest " + p.Floor(f.Key) + ", follows " + p.Rule(f.Key).Follows + ", CPU " + t["cpu"] + " GPU " + t["gpu"] + " water " + t["water"] + ", jump " + jump;
            }
        }
        check("fan logic holds in " + steps + " random situations: " + bad, bad == "");
        // A clock set back an hour must not freeze the fans.
        FanPlan q = FanPlan.Usual(MyBoard);
        var c = new FanBrain(q);
        DateTime at = new DateTime(2026, 12, 26);
        Dictionary<string, int> last = null;
        Func<float, int, int> run = delegate(float w, int seconds) { for (int i = 0; i < seconds; i++) { at = at.AddSeconds(1); last = c.Next(new Dictionary<string, float?> { { "cpu", 50f }, { "gpu", 45f }, { "water", w } }, new Dictionary<string, FanNow>(), at); } return last["it8696e/0"]; };
        int cool = run(30, 60);
        run(37, 2); // it waits for this small rise to last
        at = at.AddHours(-1);
        int warm = run(37, 60);
        check("fans still follow after the clock was set back: " + cool + "% to " + warm + "%", warm >= cool + 8);
    }

    static GpuTuner tunerSeen;
    void SaveNotesQuietly() { try { SaveNotes(); } catch (IOException) { } }

    static void TestLocks(Action<string, bool> check)
    {
        ClearUser();
        string file = Path.Combine(UserDir, "settings.txt"), fans = Path.Combine(UserDir, "fans.txt");
        File.WriteAllLines(file, new[] { "tray=on", "start-page=5" });
        Prefs.Forget();
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            try { Prefs.Set("pace", "2000"); } catch (Exception) { }
        System.Threading.Thread.Sleep(2100);
        try { Prefs.Set("record", true); } catch (Exception) { }
        string now = File.ReadAllText(file);
        check("settings held by another program at the start are not lost: " + now.Replace("\r\n", " "), now.Contains("tray=on") && now.Contains("start-page=5") && now.Contains("pace=2000"));

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            try { Prefs.Set("pace", "3000"); } catch (Exception ex) { caught.Add(ex.Message); }
        KeepTick();
        check("a choice made while the file is held is saved later", File.ReadAllText(file).Contains("pace=3000"));

        FanPlan p = FanPlan.Load(fans, Pc.Board);
        p.Board = Pc.Board; p.Curves[0].Read("20:20 60:100"); p.Save(fans);
        string saved = File.ReadAllText(fans);
        using (new FileStream(fans, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) p = FanPlan.Load(fans, Pc.Board);
        try { p.Board = Pc.Board; p.Save(fans); } catch (Exception) { }
        check("fan curves that could not be read are not replaced", File.ReadAllText(fans) == saved);

        string notesFile = Path.Combine(UserDir, "my-bios-settings.txt");
        File.WriteAllText(notesFile, "EXPO: on");
        using (var hold = new FileStream(notesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            string bad = OpenOnce(new Point(0, 0), delegate(MainForm m) { hold.Dispose(); try { m.notes.AppendText("!"); m.SaveNotes(); } catch (Exception) { m.notesDirty = false; } return ""; });
            check("notes that could not be read are not replaced: " + bad, bad == "" && File.ReadAllText(notesFile) == "EXPO: on");
        }

        ClearUser();
        Prefs.Set("tray", true); Prefs.Set("pace", "2000"); Prefs.Set("pace", "3000");
        File.WriteAllBytes(file, new byte[200]); Prefs.Forget();
        check("after a power loss the choices come from the copy before it", Prefs.On("tray", false) && Prefs.Word("pace") == "2000");
        ClearUser();
    }

    static IEnumerable<Control> Below(Control c) { return c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(Below(x))); }

    void TestRandom(string dir, int seed, int seconds, Action<string, bool> check)
    {
        caught.Clear();
        var x = new Random(seed);
        var steps = new List<string>();
        var sw = Stopwatch.StartNew();
        int n = 0;
        Func<float?> any = delegate { switch (x.Next(8)) { case 0: return null; case 1: return 0; case 2: return -5; case 3: return 100000; case 4: return float.NaN; default: return x.Next(20, 110); } };
        Size usual = Size;
        while (sw.Elapsed.TotalSeconds < seconds && caught.Count == 0)
        {
            n++;
            if (steps.Count > 0) Trail(steps[steps.Count - 1]);
            string did = "";
            try
            {
                switch (x.Next(13))
                {
                    case 0: case 1: did = "page " + x.Next(Tabs.TabCount); steps.Add(did); Tabs.SelectedIndex = int.Parse(did.Substring(5)); break;
                    case 2: case 3: { Look l = looks[x.Next(looks.Count)]; steps.Add("look " + l.Id); SetLook(l.Id, !Shows(l.Id)); break; }
                    case 4: { var s = new Size(x.Next(300, 1500), x.Next(200, 1050)); steps.Add("size " + s); Size = s; break; }
                    case 5:
                    {
                        ComboBox[] all = Below(Tabs.SelectedTab).OfType<ComboBox>().Where(c => c.Enabled && c.Items.Count > 0).ToArray();
                        if (all.Length == 0) break;
                        ComboBox c0 = all[x.Next(all.Length)];
                        int i = x.Next(c0.Items.Count);
                        steps.Add("choice " + c0.AccessibleName + " " + c0.Items[i]); c0.SelectedIndex = i; break;
                    }
                    case 6:
                    {
                        ListView[] all = Below(Tabs.SelectedTab).OfType<ListView>().Where(v => v.Items.Count > 0).ToArray();
                        if (all.Length == 0) break;
                        ListView v0 = all[x.Next(all.Length)];
                        ListViewItem i = v0.Items[x.Next(v0.Items.Count)];
                        steps.Add("row " + i.Text); i.Selected = !i.Selected;
                        if (v0 == lookList || v0 == cleanList) i.Checked = !i.Checked;
                        break;
                    }
                    case 7: case 8:
                    {
                        var r = new Readings { CpuTemp = any(), CpuPower = any(), CpuClock = any(), CpuLoad = any(), GpuTemp = any(), GpuMemoryTemp = any(), GpuPower = any(), GpuClock = any(), GpuLoad = any(), GpuMemory = any(), GpuMemoryTotal = any(), GpuPowerLimit = any(), GpuVolts = any(), GpuMemoryClock = any(), GpuMemoryLoad = any(), GpuFan = any(), GpuSlot = any(), GpuSlotErrors = any(), RamUsed = any(), RamTotal = any(), DriveTemp = any() };
                        if (x.Next(2) == 0) r.Board["External #1"] = x.Next(20, 70);
                        for (int i = x.Next(4); i > 0; i--) r.Fans["gpu/" + i] = new FanNow { Percent = x.Next(100), Rpm = x.Next(3000) };
                        steps.Add("readings"); ShowTemps(r); break;
                    }
                    case 10: case 11: { TabSet t = tabSets[x.Next(tabSets.Count)]; int k = x.Next(t.Names.Length); steps.Add("tab " + t.Index + "-" + k); if (x.Next(2) == 0) Tabs.SelectedIndex = t.Index; SetTab(t.Index, k); break; }
                    case 9:
                        if (tourCard == null) { steps.Add("tour"); StartTour(); }
                        else if (x.Next(6) == 0) { steps.Add("tour ends"); EndTour(); }
                        else { int go = x.Next(3) == 0 ? -1 : 1; steps.Add("tour " + go); TourGo(go); }
                        break;
                    default:
                        if (x.Next(3) == 0) { string k = new[] { "usual", "simple", "all" }[x.Next(3)]; steps.Add("view " + k); UseView(k); }
                        else { steps.Add("color"); Theme.NextColor(); ApplyTheme(); }
                        break;
                }
                Application.DoEvents();
                NavButton[] shown = nav.Where(b => b.Visible).ToArray();
                if (shown.Length != nav.Count(b => !b.Off) || shown.Max(b => b.Bottom) > nav[0].Parent.ClientSize.Height + 1) throw new Exception("the menu does not fit at " + Size + ": " + shown.Length + " pages, " + shown.Max(b => b.Bottom) + " of " + nav[0].Parent.ClientSize.Height);
                if (temps.Items.Cast<ListViewItem>().Any(i => i.SubItems.Cast<ListViewItem.ListViewSubItem>().Any(s => s.Text.Contains("NaN")))) throw new Exception("NaN is shown");
            }
            catch (Exception ex) { caught.Add(FirstLines(ex)); }
        }
        string bad = caught.Count == 0 ? "" : string.Join(" || ", caught.Take(3)) + " AFTER " + string.Join(", ", steps.Skip(Math.Max(0, steps.Count - 6)));
        if (bad != "") try { Shot(this, Path.Combine(dir, "broken.png")); } catch (Exception) { }
        EndTour();
        check(n + " random actions, seed " + seed + ": " + bad, bad == "");
        Size = usual;
        UseView("usual");
        check("back to usual after all that", temps.Items.Count == rows.Count - looks.Count(l => l.Group == RowsGroup && !l.Usual) && looks.Where(l => l.Page != null).GroupBy(l => l.Page).Select(p => new { P = p, On = OnPage(p.Key) }).All(p => p.P.All(l => l.Parts.All(c => p.On.ContainsKey(c) == looks.All(o => o.Usual || !o.Parts.Contains(c))))));
    }

    // Opens every page a few times and writes down how long each takes, and what the app is busy with meanwhile.
    void TestSpeed(string dir, Action<string, bool> check)
    {
        System.Threading.Thread main = System.Threading.Thread.CurrentThread;
        var seen = new Dictionary<string, int>();
        bool stop = false;
        string now = "";
        var spy = new System.Threading.Thread(delegate()
        {
            while (!stop)
            {
                System.Threading.Thread.Sleep(4);
                string at = now;
                if (at == "") continue;
                StackTrace t = null;
#pragma warning disable 618
                try { main.Suspend(); try { t = new StackTrace(main, false); } finally { main.Resume(); } } catch (Exception) { continue; }
#pragma warning restore 618
                var names = t.GetFrames().Select(f => f.GetMethod()).Where(m => m != null && m.DeclaringType != null).Select(m => m.DeclaringType.Name + "." + m.Name).ToArray();
                foreach (string n in names.Distinct()) { string k = at + " " + n; int c; seen.TryGetValue(k, out c); seen[k] = c + 1; }
            }
        }) { IsBackground = true };
        for (int i = 0; i < Tabs.TabCount; i++) { Tabs.SelectedIndex = i; Application.DoEvents(); } // the first time builds the windows
        if (App.Variable("SPY") == "1") spy.Start();
        var took = new List<string>();
        long worst = 0;
        for (int i = 0; i < Tabs.TabCount; i++)
        {
            var times = new List<long>();
            for (int k = 0; k < 5; k++)
            {
                Tabs.SelectedIndex = i == 4 ? 5 : 4; Application.DoEvents();
                now = "p" + i;
                var sw = Stopwatch.StartNew(); Tabs.SelectedIndex = i; Refresh(); Application.DoEvents(); times.Add(sw.ElapsedMilliseconds);
                now = "";
            }
            times.Sort();
            took.Add(Tabs.TabPages[i].Text + " " + times[2]);
            worst = Math.Max(worst, times[2]);
        }
        stop = true;
        check("pages open quickly, in ms: " + string.Join(", ", took), worst < 600); // on a busy PC too
        File.WriteAllLines(Path.Combine(dir, "spy.txt"), seen.GroupBy(x => x.Key.Split(' ')[0]).SelectMany(g => g.OrderByDescending(x => x.Value).Take(40).Select(x => x.Value + " " + x.Key)));
    }

    static void TestLostCard(Action<string, bool> check)
    {
        var h = new SensorHub(false);
        bool before = h.Read().GpuTemp != null;
        h.LoseCard();
        check("the card's readings come back after a driver crash", before && h.Read().GpuTemp != null);
    }
}
