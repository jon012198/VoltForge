// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Finds an undervolt for each core by itself. This part only decides; it does not touch the CPU, so it can be tested.
// Every core goes down five at a time until it fails. Then it goes back to what passed, three gentler than that,
// and everything is tested again for longer.
class Tuner
{
    public const int Step = 5, Margin = 3;
    public int[] Start, Good, Try;
    public bool[] Done;      // this core goes no lower
    public bool Final, Finished, GaveUp;
    public int Seconds = 60; // for each core in one round
    public int Rounds, Core; // the core that was being tested, for after a crash
    public bool Running;
    public string Boot = "";

    public Tuner() { }
    public Tuner(int[] start, int seconds)
    {
        Start = (int[])start.Clone(); Good = (int[])start.Clone(); Try = (int[])start.Clone();
        Done = new bool[start.Length]; Seconds = seconds;
        Next();
    }

    int Limit(int c) { return Math.Max(0, Start[c]); }

    // What the CPU should be set to for the next round.
    void Next()
    {
        if (!Final)
        {
            for (int c = 0; c < Good.Length; c++) if (Good[c] <= CpuLink.Deepest) Done[c] = true;
            if (Done.All(x => x))
            {
                Final = true;
                for (int c = 0; c < Good.Length; c++) if (Good[c] < Start[c]) Good[c] = Math.Min(Start[c], Good[c] + Margin);
            }
        }
        for (int c = 0; c < Good.Length; c++) Try[c] = Final || Done[c] ? Good[c] : Math.Max(CpuLink.Deepest, Good[c] - Step);
    }

    public void Passed()
    {
        Rounds++;
        if (Final) { Finished = true; return; }
        Good = (int[])Try.Clone();
        Next();
    }

    // -1 when it is not known which core it was.
    public void Failed(int core)
    {
        Rounds++;
        bool known = core >= 0 && core < Good.Length;
        if (known && !Final && !Done[core]) Done[core] = true;
        else if (!known && !Final && Done.Any(x => !x)) for (int c = 0; c < Done.Length; c++) Done[c] = true;
        else
        {
            int[] back = known ? new[] { core } : Enumerable.Range(0, Good.Length).ToArray();
            if (back.All(c => Good[c] >= Limit(c))) { GaveUp = Finished = true; Good = (int[])Start.Clone(); Try = (int[])Start.Clone(); return; }
            foreach (int c in back) Good[c] = Math.Min(Limit(c), Good[c] + Margin);
        }
        Next();
    }

    static string Join(IEnumerable<int> v) { return string.Join(",", v); }
    public string Save()
    {
        return "v1\r\n" + string.Join("\r\n", Join(Start), Join(Good), Join(Try), Join(Done.Select(x => x ? 1 : 0)), Join(new[] { Final ? 1 : 0, Finished ? 1 : 0, GaveUp ? 1 : 0, Seconds, Rounds, Core, Running ? 1 : 0 }), Boot, "end") + "\r\n";
    }

    // Null for anything damaged: then it starts over instead of guessing.
    public static Tuner Load(string text)
    {
        string[] l = (text ?? "").Replace("\r", "").Split('\n');
        if (l.Length < 8 || l[0] != "v1" || l[7] != "end") return null;
        try
        {
            Func<int, int[]> v = i => l[i].Split(',').Select(x => int.Parse(x)).ToArray();
            int[] f = v(5);
            var t = new Tuner { Start = v(1), Good = v(2), Try = v(3), Done = v(4).Select(x => x == 1).ToArray(), Final = f[0] == 1, Finished = f[1] == 1, GaveUp = f[2] == 1, Seconds = f[3], Rounds = f[4], Core = f[5], Running = f[6] == 1, Boot = l[6] };
            int n = t.Start.Length;
            bool sane = n > 0 && n <= 64 && t.Good.Length == n && t.Try.Length == n && t.Done.Length == n && t.Seconds >= 1 && t.Seconds <= 3600 &&
                t.Good.Concat(t.Try).Select((x, i) => x <= Math.Max(0, t.Start[i % n]) && x >= Math.Min(CpuLink.Deepest, t.Start[i % n])).All(x => x) && t.Start.All(x => x >= -60 && x <= 60);
            return sane ? t : null;
        }
        catch (FormatException) { return null; }
        catch (OverflowException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    public string Say()
    {
        if (GaveUp) return "Stopped: a core makes mistakes even without an undervolt from this app. Look at EXPO and the BIOS settings first.";
        int low = Try.Min();
        return Final ? "Final test of everything together" : "Trying down to " + low + ", " + Done.Count(x => x) + " of " + Done.Length + " cores settled";
    }

    public static void Test(Action<string, bool> check)
    {
        // A made-up chip: each core works down to its own limit.
        Func<int[], int[], bool, Tuner> play = delegate(int[] start, int[] works, bool crashes)
        {
            var t = new Tuner(start, 60);
            for (int i = 0; i < 100 && !t.Finished; i++)
            {
                if (t.Try.Min() < Math.Min(CpuLink.Deepest, start.Min())) throw new Exception("went too low");
                int bad = Array.FindIndex(t.Try.Select((v, c) => v < works[c]).ToArray(), x => x);
                t.Core = Math.Max(0, bad);
                t = Load(t.Save()); // as if the PC restarted every time
                if (bad < 0) t.Passed(); else t.Failed(crashes ? t.Core : bad);
            }
            return t;
        };
        Tuner a = play(new int[8], new[] { -30, -17, -8, -30, -12, -22, -3, -30 }, false);
        check("auto tune settles every core: " + string.Join(" ", a.Good) + " in " + a.Rounds + " rounds", a.Finished && !a.GaveUp && a.Good.SequenceEqual(new[] { -17, -12, -2, -17, -7, -17, 0, -17 }));
        a = play(new int[8], new[] { -30, -17, -8, -30, -12, -22, -3, -30 }, true);
        check("also when every failure is a crash", a.Finished && a.Good[2] == -2 && a.Good[6] == 0);
        a = play(new[] { -10, -10 }, new[] { -30, -12 }, false);
        check("a level from the BIOS is where it starts, and is never lost: " + string.Join(" ", a.Good), a.Good[0] == -17 && a.Good[1] == -10);
        a = play(new[] { -30, 0 }, new[] { -40, -40 }, false);
        check("a deeper BIOS level is left alone", a.Finished && a.Good[0] == -30 && a.Good[1] == -17);
        a = play(new[] { 0, 0 }, new[] { 5, -20 }, false);
        check("a core that fails without an undervolt ends it", a.GaveUp && a.Good.SequenceEqual(new[] { 0, 0 }));
        var u = new Tuner(new int[4], 60); u.Passed(); u.Failed(-1);
        check("an error without a core sends all of them back", u.Final && u.Good.All(v => v == -2));
        while (!u.Finished) u.Failed(-1);
        check("it always ends", u.GaveUp && u.Rounds < 12);
        string s = new Tuner(new int[2], 60).Save();
        check("a damaged file is not used", Load("") == null && Load(null) == null && Load(s.Substring(0, s.Length - 8)) == null && Load(s.Replace("-5,-5", "-55,-5")) == null && Load(s.Replace("v1", "v2")) == null && Load(s) != null);
    }
}

partial class MainForm
{
    static readonly int[] TuneSeconds = { 30, 90, 240 };
    Tuner cpuTuner;
    Button tuneButton;
    ComboBox tunePick;
    Label tuneStatus;
    CancellationTokenSource tuneStop;
    volatile string tuneHot = "";
    int tuneHotCount;
    readonly ManualResetEvent tuneEnded = new ManualResetEvent(true);

    static string TuneFile { get { return Path.Combine(UserDir, "autotune.txt"); } }

    void TuneControls(TableLayoutPanel g)
    {
        Label h = Heading("Auto tune");
        h.Margin = new Padding(3, 14, 3, 6);
        Add(g, h, false);
        Add(g, Text_("Finds a level for each core by itself: it lowers one step, tests every core, and backs off where one fails.\n" +
            "Save your work first and leave the PC alone. It may restart by itself, that is how a chip shows its limit.\n" +
            "After a restart, open the app, choose Unlock here, Read my CPU, and Continue."), false);
        tunePick = Pick("How thorough", new object[] { "Quick: up to an hour", "Normal: 2 hours or more", "Thorough: a whole night" }, 1, delegate { });
        tunePick.Width = Ui.Z(300);
        tunePick.Margin = new Padding(3, 8, 8, 3);
        tuneButton = Btn("Start auto tune", TuneClick, true);
        Add(g, Row(tunePick, tuneButton), false);
        tuneStatus = Text_("");
        tuneStatus.Tag = "accent";
        Add(g, tuneStatus, false);
        try { cpuTuner = Tuner.Load(Disk.Read(TuneFile)); } catch (IOException) { }
        TuneShow();
        FormClosing += delegate(object o, FormClosingEventArgs e) { if (e.Cancel || tuneStop == null) return; tuneStop.Cancel(); tuneEnded.WaitOne(9000); }; // the original values go back first
    }

    // Straight to the drive, so it survives a crash one moment later.
    void KeepTuner()
    {
        Directory.CreateDirectory(UserDir);
        lock (cpuTuner)
        {
            byte[] b = Encoding.ASCII.GetBytes(cpuTuner.Save());
            using (var s = new FileStream(TuneFile, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough)) s.Write(b, 0, b.Length);
        }
    }

    void TuneShow()
    {
        bool on = tuneStop != null, half = cpuTuner != null && !cpuTuner.Finished;
        tuneButton.Text = on ? "Stop" : half ? "Continue" : "Start auto tune";
        tuneButton.Enabled = on || (link != null && !uvBusy);
        tunePick.Enabled = !on && !half;
        if (on) return;
        tuneStatus.Text = cpuTuner == null ? (link == null ? "Choose " + (Sys.IsAdmin() ? "Read my CPU" : "Unlock") + " above first." : "Ready.")
            : cpuTuner.GaveUp ? cpuTuner.Say() : cpuTuner.Finished ? "Finished. " + ForBios(cpuTuner.Good) : cpuTuner.Running ? "The PC stopped while " + (cpuTuner.Core < 0 ? "all cores were" : "core " + (cpuTuner.Core + 1) + " was") + " tested. Continue counts that as a failure and goes on." : "Stopped halfway: " + cpuTuner.Say() + ". Continue goes on from there.";
    }

    static string ForBios(int[] v)
    {
        return "To keep it, set this in the BIOS under Precision Boost Overdrive, Curve Optimizer, Per Core (the BIOS counts from 0):\n" +
            string.Join("   ", v.Select((x, i) => "Core " + i + ": " + (x == 0 ? "0" : (x < 0 ? "Negative " : "Positive ") + Math.Abs(x))));
    }

    void TuneClick()
    {
        if (tuneStop != null) { tuneStop.Cancel(); tuneStatus.Text = "Stopping..."; return; }
        if (link == null) throw new Exception("Choose Read my CPU first.");
        if (stressOn) throw new Exception("Stop the stress test first.");
        int[] now = link.Read();
        bool go = cpuTuner != null && !cpuTuner.Finished;
        string boot = Boot();
        if (go && cpuTuner.Boot != boot && !cpuTuner.Start.SequenceEqual(now)) { Dialog.Show(this, "The levels in your BIOS are not the same as when auto tune began, so it has to start over.", false); go = false; }
        if (!Ask((go ? "Continue auto tune?" : "Start auto tune?") + "\n\nSave your work and close your games first. The PC can freeze or restart by itself while it looks for the limit. That clears the undervolt, and you can continue afterwards.\n\nAMD treats this as overclocking, which can affect the warranty.")) return;
        if (!go) cpuTuner = new Tuner(now, TuneSeconds[tunePick.SelectedIndex]);
        else if (cpuTuner.Running && cpuTuner.Boot != boot) cpuTuner.Failed(cpuTuner.Core); // the PC stopped in the middle of that core
        cpuTuner.Running = false;
        cpuTuner.Boot = boot;
        KeepTuner();
        uvOriginal = cpuTuner.Start;
        tuneHot = ""; tuneHotCount = 0;
        var stop = tuneStop = new CancellationTokenSource();
        tuneEnded.Reset();
        UvJob("Auto tune is running. Leave the PC alone.", delegate { try { return Tune(stop.Token); } finally { tuneEnded.Set(); OnWindow(delegate { tuneStop = null; uvStop = null; TuneShow(); }); } });
        TuneShow();
    }

    // Heat is not the undervolt's fault, so it stops the tuning instead of counting as a failure.
    void TuneTick(Readings r)
    {
        if (tuneStop == null) return;
        tuneHotCount = r.CpuTemp >= CpuLimit ? tuneHotCount + 1 : 0;
        if (tuneHotCount < 2) return;
        tuneHot = "the CPU reached " + Degrees(r.CpuTemp);
        tuneStop.Cancel();
    }

    string Tune(CancellationToken stop)
    {
        Tuner t = cpuTuner;
        try
        {
            while (!t.Finished)
            {
                int[] values = t.Try;
                TuneNote(values);
                t.Running = true;
                KeepTuner();
                link.Write(values);
                string say = "Round " + (t.Rounds + 1) + ". " + t.Say();
                int bad = TuneRound(t, say, stop);
                t.Running = false;
                if (bad == -2) t.Passed(); else t.Failed(bad);
                KeepTuner();
            }
            TuneNote(t.Good);
            link.Write(t.Good);
            History("Auto tune finished: " + string.Join(" ", t.Good));
            return t.GaveUp ? t.Say() : "Auto tune is done and its levels are on until you restart. Use the PC for a few days before you put them in the BIOS.";
        }
        catch (Exception ex)
        {
            t.Running = false;
            KeepTuner();
            string back = "Your original values are back.";
            try { TuneNote(t.Start); link.Write(t.Start); } catch (Exception) { back = "Restart the PC to clear the undervolt."; }
            if (ex is OperationCanceledException) return "Auto tune stopped" + (tuneHot == "" ? "" : ": " + tuneHot) + ". " + back;
            throw new Exception(ex.Message + " " + back);
        }
    }

    void TuneNote(int[] values)
    {
        File.WriteAllLines(UvFile, new[] { Boot(), DateTime.Now.ToString("s"), string.Join(",", uvOriginal), string.Join(",", values) });
    }

    static void History(string text) { try { File.AppendAllText(Path.Combine(UserDir, "history.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + text + Environment.NewLine); } catch (IOException) { } }

    // One round over all cores. -2 when all is well, -1 for an error without a core, else the core that failed.
    int TuneRound(Tuner t, string say, CancellationToken stop)
    {
        int cores = t.Try.Length, secs = t.Seconds * cores * (t.Final ? 3 : 1), bad = -2;
        DateTime started = DateTime.Now, coreSince = started;
        string cannot = "", done = "";
        using (var p = new Process { StartInfo = new ProcessStartInfo(Application.ExecutablePath, "--stress cpu " + secs + " " + (t.Final ? 0 : 2)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true } })
        {
            p.Start();
            using (stop.Register(delegate { try { p.StandardInput.Close(); } catch (Exception) { } }))
            {
                string l;
                while ((l = p.StandardOutput.ReadLine()) != null)
                {
                    int i = l.IndexOf('|');
                    if (i < 0) continue;
                    string kind = l.Substring(0, i), text = l.Substring(i + 1);
                    Match m = Regex.Match(text, "^Core (\\d+)");
                    if (kind == "now")
                    {
                        // Windows notices some mistakes that the sums do not.
                        if (coreSince != started && Whea(coreSince) > 0) { bad = t.Core; try { p.StandardInput.Close(); } catch (Exception) { } break; }
                        coreSince = DateTime.Now;
                        if (m.Success && t.Core != int.Parse(m.Groups[1].Value) - 1) { t.Core = int.Parse(m.Groups[1].Value) - 1; KeepTuner(); }
                        if (!m.Success && t.Core != -1) { t.Core = -1; KeepTuner(); }
                        string left = Session.Span(TimeSpan.FromSeconds(Math.Max(0, secs - (DateTime.Now - started).TotalSeconds) + 59));
                        OnWindow(delegate { if (tuneStop != null) tuneStatus.Text = say + "\n" + text + ". This round takes " + left + " more."; });
                    }
                    if (kind == "bad") bad = m.Success ? int.Parse(m.Groups[1].Value) - 1 : -1;
                    if (kind == "cannot") cannot = text;
                    if (kind == "done") done = text;
                }
            }
            if (!p.WaitForExit(6000)) p.Kill();
        }
        stop.ThrowIfCancellationRequested();
        if (bad == -2 && Whea(started) > 0) bad = -1;
        if (bad == -2 && cannot != "") throw new Exception(cannot);
        if (bad == -2 && done == "") bad = t.Core; // it fell over, which a healthy core does not make happen
        return bad;
    }

    static int Whea(DateTime since) { try { return CoreCheck.Events("Microsoft-Windows-WHEA-Logger", 0, since); } catch (Exception) { return 0; } }

    void TestTune(string dir, Action<string, bool> check)
    {
        Tabs.SelectedTab = uvTab; SetTab(3, 1);
        check("auto tune waits for the CPU to be read", !tuneButton.Enabled && tuneStatus.Text.Contains("above first"));
        var t = new Tuner(new int[8], 1) { Boot = "x" };
        cpuTuner = t;
        KeepTuner();
        Func<CancellationToken, int> round = delegate(CancellationToken c) { Task<int> job = Task.Run(() => TuneRound(t, "", c)); while (!job.IsCompleted) { Application.DoEvents(); Thread.Sleep(5); } return job.GetAwaiter().GetResult(); };
        int r = round(CancellationToken.None);
        check("a round runs over every core with the real test: " + r + ", last core " + (t.Core + 1), r == -2 && Tuner.Load(File.ReadAllText(TuneFile)).Core == t.Core && t.Core > 3);
        var stop = new CancellationTokenSource(700);
        t.Seconds = 5;
        bool stopped = false;
        var w = Stopwatch.StartNew();
        try { round(stop.Token); } catch (OperationCanceledException) { stopped = true; }
        check("stopping it is quick: " + w.ElapsedMilliseconds + " ms", stopped && w.ElapsedMilliseconds < 6000);
        t.Running = true; t.Core = 4; TuneShow();
        check("after a crash it says so: " + tuneStatus.Text, tuneButton.Text == "Continue" && tuneStatus.Text.Contains("core 5"));
        for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
        Shot(this, Path.Combine(dir, "tune.png"));
        while (!t.Finished) t.Passed();
        t.Running = false; TuneShow();
        check("the result is told in the BIOS's own words", tuneStatus.Text.Contains("Core 0: Negative 17") && tuneButton.Text == "Start auto tune");
        cpuTuner = null; File.Delete(TuneFile); TuneShow();
    }
}
