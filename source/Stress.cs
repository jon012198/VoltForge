// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// The Stress test page: starts the helper in StressWork.cs, watches the temperatures and stops it when something gets too hot.

class StressKind
{
    public string Key, Name, About, Row, Pass;
    public static readonly StressKind[] All =
    {
        new StressKind { Key = "cpu", Name = "CPU", Row = "CPU temperature", About = "Every core does sums with a known answer. A wrong answer means that core is not stable, and the page tells you which one.", Pass = "The cores made no mistake." },
        new StressKind { Key = "memory", Name = "Memory", Row = "PC memory used", About = "Fills the free memory with numbers and reads them back. A changed number means EXPO or XMP is too fast, or a stick is bad.", Pass = "Every number came back right." },
        new StressKind { Key = "gpu", Name = "Graphics card", Row = "GPU temperature", About = "Draws the same pictures over and over, as heavy as the card can, and compares every pixel. For an overclock, an undervolt, cooling and the power cable.", Pass = "Every pixel was right." },
        new StressKind { Key = "vram", Name = "Graphics memory", Row = "GPU memory", About = "Fills the card's own memory with numbers and has the card look for any that changed. For a memory overclock, or colored squares and lines in games.", Pass = "Every number stayed right." }
    };
}

class StressResult
{
    public DateTime At;
    public string Test = "", Time = "", Mark = "-", Result = "", Highest = ""; // Mark: + passed, ! failed, - stopped or not finished

    static string Flat(string s) { return s.Replace('\t', ' ').Replace("\r", "").Replace('\n', ' '); }
    public string Line() { return string.Join("\t", new[] { At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Flat(Test), Flat(Time), Mark, Flat(Result), Flat(Highest) }); }

    public static StressResult Read(string line)
    {
        string[] p = line.Split('\t');
        var r = new StressResult();
        if (p.Length != 6 || line.Length > 2000 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out r.At)) return null;
        r.Test = p[1]; r.Time = p[2]; r.Mark = p[3] == "+" || p[3] == "!" ? p[3] : "-"; r.Result = p[4]; r.Highest = p[5];
        return r;
    }
}

// The highest of what was measured during a test.
class StressPeaks
{
    float? cpu, gpu, memory, water, watts, pin, cpuWatts;
    static float? Top(float? a, float? b) { return a == null ? b : b == null ? a : Math.Max(a.Value, b.Value); }
    public void Add(Readings r, float? w)
    {
        cpu = Top(cpu, r.CpuTemp); gpu = Top(gpu, r.GpuTemp); memory = Top(memory, r.GpuMemoryTemp); water = Top(water, w); watts = Top(watts, r.GpuPower); cpuWatts = Top(cpuWatts, r.CpuPower);
        if (r.Pins != null && r.Pins.Length > 0) pin = Top(pin, r.Pins.Max(x => x.Amps));
    }
    public string Say(bool card)
    {
        var l = new List<string>();
        Action<string, float?, string, string> one = delegate(string name, float? v, string format, string unit) { if (v != null) l.Add(name + " " + v.Value.ToString(format) + unit); };
        if (!card) { one("CPU", cpu, "0", "°"); one("CPU", cpuWatts, "0", " W"); }
        if (card) { one("GPU", gpu, "0", "°"); one("memory", memory, "0", "°"); one("GPU", watts, "0", " W"); one("pin", pin, "0.0", " A"); }
        one("water", water, "0", "°");
        return l.Count == 0 ? "no temperature to see" : string.Join(", ", l);
    }
}

partial class MainForm
{
    const int StressIndex = 18;
    static readonly int[] StressMinutes = { 1, 5, 10, 30, 60 };
    static readonly string[] CpuWays = { "One by one, then all together", "All cores together", "One core at a time" }, GpuWays = { "Steady", "Up and down" };
    static readonly int[] StressShares = { 95, 50, 25 };
    static readonly string[] ShareNames = { "Most of what is free", "Half of what is free", "A quarter of what is free" };

    TabPage stressTab;
    ThemedButton[] stressKinds;
    Label stressAbout, stressStatus, stressNow;
    Button stressGo;
    ComboBox stressTime, stressCpuWay, stressGpuWay, stressShare;
    ReadingGraph stressGraph = new ReadingGraph();
    ListView stressList = new ListView();
    Control[] stressDeep;
    readonly System.Windows.Forms.Timer stressTimer = new System.Windows.Forms.Timer { Interval = 500 };

    int stressKind;
    Process stressProcess;
    bool stressOn, stressEnding;
    DateTime stressStart, stressSeen;
    int stressSeconds, stressHot;
    string stressSaid = "", stressBad = "", stressDone = "", stressCannot = "", stressWhy = "";
    StressPeaks stressPeaks;

    static string StressFile { get { return Path.Combine(UserDir, "stress.txt"); } }
    static string StressMarker { get { return Path.Combine(UserDir, "stress-now.txt"); } } // there while a test runs

    TabPage StressPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Stress test", out g);
        Add(g, Heading("Is your PC stable?"), false);
        Add(g, Text_("Makes one part work as hard as it can and checks every answer. Save your work first: an unstable PC can freeze or restart."), false);
        stressKinds = StressKind.All.Select((k, i) =>
        {
            var b = (ThemedButton)Btn(k.Name, delegate { PickStress(i); }, i == 0);
            b.MinimumSize = new Size(Ui.Z(140), Ui.S(46));
            b.Font = Ui.F("Segoe UI Semibold", 11f);
            return b;
        }).ToArray();
        Add(g, Row(stressKinds), false);
        stressAbout = Text_("");
        stressAbout.Tag = "muted";
        Add(g, stressAbout, false);

        Label l = Text_("How long:");
        l.Margin = new Padding(3, 11, 3, 3);
        stressTime = Pick("How long the stress test runs", StressMinutes.Select(m => (object)(m == 1 ? "1 minute, a quick look" : m == 10 ? "10 minutes, usual" : m + " minutes")).ToArray(), 2, delegate { });
        stressTime.Width = Ui.Z(230);
        stressTime.Margin = new Padding(3, 8, 12, 3);
        stressGo = Btn("Start", StressClick, true);
        FlowLayoutPanel run = Row(l, stressTime, stressGo);
        if (!Sys.IsAdmin() && Pc.Amd) run.Controls.Add(Btn("Unlock CPU temperature", delegate { Unlock("--stress-test"); }, false));
        Add(g, run, false);

        stressCpuWay = Pick("How the CPU is tested", CpuWays, 0, delegate { });
        stressCpuWay.Width = Ui.Z(320);
        tips.SetToolTip(stressCpuWay, "One core at a time reaches the highest speed and finds a bad undervolt. All together makes the most heat.");
        stressGpuWay = Pick("How the graphics card is tested", GpuWays, 0, delegate { });
        tips.SetToolTip(stressGpuWay, "Steady makes the most heat. Up and down jumps between full work and rest, which is harder on the power supply and an undervolt.");
        stressShare = Pick("How much memory is tested", ShareNames, 0, delegate { });
        stressShare.Width = Ui.Z(230);
        Func<string, Label> name = delegate(string s) { Label n = Text_(s); n.Margin = new Padding(3, 8, 3, 3); return n; };
        Add(g, Row(name("CPU:"), stressCpuWay, name("Card:"), stressGpuWay), false);
        Control ways = LastRow(g);
        Add(g, Row(name("Memory:"), stressShare, Btn("Change the heat limits", delegate { SetTab(SettingsIndex, 0); Tabs.SelectedIndex = SettingsIndex; }, false)), false);
        stressDeep = new[] { ways, LastRow(g) };

        stressStatus = Text_("");
        stressStatus.Tag = "accent";
        Add(g, stressStatus, false);
        stressNow = Text_("");
        Add(g, stressNow, false);
        Add(g, stressGraph, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 60);
        Add(g, Heading("Earlier tests"), false);
        stressList.View = View.Details;
        stressList.FullRowSelect = true;
        stressList.ShowItemToolTips = true;
        stressList.Columns.Add("When", Ui.Z(125));
        stressList.Columns.Add("Test", Ui.Z(165));
        stressList.Columns.Add("Time", Ui.Z(85));
        stressList.Columns.Add("Result", Ui.Z(390));
        stressList.Columns.Add("Highest", Ui.Z(300));
        stressList.MinimumSize = new Size(0, Ui.S(130));
        Add(g, stressList, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 40);
        Add(g, Row(Btn("Clear the list", delegate { if (stressList.Items.Count == 0 || !Ask("Clear the list of earlier tests?")) return; Disk.Save(StressFile, ""); ListStress(); }, false)), false);

        stressTimer.Tick += delegate { StressClock(); };
        FormClosing += delegate(object o, FormClosingEventArgs e) { if (!e.Cancel) StressClosing(); };
        StressLeftOver();
        ListStress();
        PickStress(0);
        return p;
    }

    void PickStress(int i)
    {
        if (stressOn) return;
        stressKind = i;
        for (int n = 0; n < stressKinds.Length; n++)
        {
            stressKinds[n].Primary = n == i;
            stressKinds[n].AccessibleName = "Test the " + StressKind.All[n].Name + (n == i ? ", chosen" : "");
            stressKinds[n].Invalidate();
        }
        stressAbout.Text = StressKind.All[i].About;
        stressStatus.Text = StressReady();
        stressNow.Text = "";
        StressShow();
    }

    // What it will stop at, or why it cannot see the heat.
    string StressReady()
    {
        bool card = stressKind >= 2;
        string blind = card ? (lastReadings != null && lastReadings.GpuTemp == null ? "The app cannot read this card's temperature, so it cannot stop the test when the card gets hot. The card slows itself down." : "")
            : lastReadings == null || lastReadings.CpuTemp == null ? "The app cannot see the CPU temperature now, so it cannot stop the test when it gets hot. The CPU slows itself down." + (Sys.IsAdmin() || !Pc.Amd ? "" : " Unlock to change that.") : "";
        return blind != "" ? blind : "Stops by itself when " + (card ? "the card reaches " + GpuLimit + "°, its memory " + MemoryLimit + "°" + (lastReadings != null && lastReadings.HasPins ? " or a pin of the power cable " + PinPanel.Limit.ToString("0.0") + " A" : "") : "the CPU reaches " + CpuLimit + "°") + ".";
    }

    void StressShow()
    {
        Row_ r = rows.FirstOrDefault(x => x.Name == StressKind.All[stressKind].Row);
        if (stressKind < 2 && (r == null || r.Past.Count == 0)) r = rows.FirstOrDefault(x => x.Name == (stressKind == 0 ? "CPU top speed" : "PC memory used")); // without permission the speed is what there is
        if (r == null) return;
        stressGraph.Name_ = r.Name;
        stressGraph.AccessibleName = r.Name + " during the test";
        stressGraph.Data = r.Past;
        stressGraph.Say = v => Show(v, r);
        stressGraph.Minutes = stressOn ? Math.Min(60, Math.Max(2, stressSeconds / 60 + 1)) : Math.Min(60, stressGraph.Minutes);
        stressGraph.Invalidate();
    }

    void StressButtons()
    {
        stressGo.Text = stressOn ? "Stop" : "Start";
        stressGo.Enabled = !stressEnding;
        foreach (Control c in stressKinds.Cast<Control>().Concat(new Control[] { stressTime, stressCpuWay, stressGpuWay, stressShare })) c.Enabled = !stressOn;
        foreach (ThemedButton b in stressKinds) b.Invalidate();
    }

    void StressClick()
    {
        if (stressOn) { StressStop("Stopped by you"); return; }
        if (uvBusy || gpuBusy) throw new Exception("Wait until the current job on the CPU or graphics card has finished.");
        if (stressKind >= 2 && !Ask(CardQuestion(crashes))) return;
        int choice = stressKind == 0 ? stressCpuWay.SelectedIndex : stressKind == 2 ? stressGpuWay.SelectedIndex : StressShares[stressShare.SelectedIndex];
        StressBegin(StressMinutes[stressTime.SelectedIndex] * 60, choice, "");
    }

    static string CardQuestion(List<DateTime> crashes)
    {
        string s = "Start the test of the graphics card?\n\nSave your work and close your games first. The card gets hot and loud. If it is not stable, the screen can go black for a moment or the PC can freeze.";
        if (crashes.Count > 0) s = "This card crashed " + crashes.Count + (crashes.Count == 1 ? " time" : " times") + " in the last 30 days, last on " + crashes.Max().ToString("MMM d") + ". This test can make it happen again.\n\n" + s;
        return s;
    }

    void StressBegin(int secs, int choice, string extra)
    {
        if (stressOn) return;
        StressKind k = StressKind.All[stressKind];
        stressSeconds = secs;
        stressSaid = stressBad = stressDone = stressCannot = stressWhy = "";
        stressHot = 0;
        stressPeaks = new StressPeaks();
        stressStart = stressSeen = DateTime.Now;
        // Written first, so there is a record even if the PC stops straight away.
        Directory.CreateDirectory(UserDir);
        File.WriteAllText(StressMarker, new StressResult { At = stressStart, Test = k.Name, Time = Span_(secs), Result = "x" }.Line());
        var p = new Process { StartInfo = new ProcessStartInfo(Application.ExecutablePath, "--stress " + k.Key + " " + secs + " " + choice + extra) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true }, EnableRaisingEvents = true };
        p.OutputDataReceived += delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) OnWindow(delegate { StressLine(p, e.Data); }); };
        p.Exited += delegate { try { p.WaitForExit(); } catch (Exception) { } OnWindow(delegate { StressGone(p); }); }; // all its lines first
        try { p.Start(); }
        catch (Exception) { File.Delete(StressMarker); throw; }
        p.BeginOutputReadLine();
        stressProcess = p;
        stressOn = true;
        stressStatus.Text = "Getting ready...";
        stressTimer.Start();
        StressButtons();
        StressShow();
        UpdateTemps();
    }

    static string Span_(int secs) { return secs < 60 ? secs + " s" : secs % 60 == 0 ? secs / 60 + " min" : secs / 60 + " min " + secs % 60 + " s"; }

    void StressLine(Process p, string line)
    {
        if (p != stressProcess) return;
        int i = line.IndexOf('|');
        if (i < 0) return;
        string kind = line.Substring(0, i), text = line.Substring(i + 1);
        if (kind == "go") stressStatus.Text = "Testing " + text + "...";
        if (kind == "now") stressSaid = text;
        if (kind == "bad") stressBad = text;
        if (kind == "done") stressDone = text;
        if (kind == "cannot") stressCannot = text;
        StressClock();
    }

    void StressClock()
    {
        if (!stressOn) return;
        int gone = (int)(DateTime.Now - stressStart).TotalSeconds, left = Math.Max(0, stressSeconds - gone);
        stressNow.Text = left / 60 + ":" + (left % 60).ToString("00") + " left" + (stressSaid == "" ? "" : "   ·   " + stressSaid) + "   ·   " + stressPeaks.Say(stressKind >= 2);
        if (stressEnding) return;
        if ((DateTime.Now - stressSeen).TotalSeconds > 25 && lastReadings != null) StressStop("Stopped: the sensors no longer answer, so the heat could not be watched");
        else if (gone > stressSeconds + 30) StressStop("Stopped: the test did not end by itself");
    }

    // Called with every reading. Anything too hot twice in a row ends the test; the power cable and the pump at once.
    void StressTick(Readings r, float? water)
    {
        if (!stressOn) { if (Tabs.SelectedTab == stressTab) StressShow(); return; }
        stressSeen = DateTime.Now;
        stressPeaks.Add(r, water);
        StressShow();
        string hot = StressHeat(r, water);
        stressHot = hot == "" ? 0 : stressHot + 1;
        if (hot != "" && (stressHot >= 2 || hot.StartsWith("!"))) StressStop("Stopped: " + hot.TrimStart('!'));
    }

    string StressHeat(Readings r, float? water)
    {
        if (pumpDown != "") return "!" + pumpDown + " shows no speed";
        if (r.HasPins && r.Pins != null && r.Pins.Any(x => x.Amps > PinPanel.Limit)) return "!too much current on one pin of the GPU power cable. Check the plug";
        if (r.CpuTemp >= CpuLimit) return "the CPU reached " + Degrees(r.CpuTemp);
        if (r.GpuTemp >= GpuLimit) return "the graphics card reached " + Degrees(r.GpuTemp);
        if (r.GpuMemoryTemp >= MemoryLimit) return "the graphics memory reached " + Degrees(r.GpuMemoryTemp);
        if (water >= WaterLimit) return "the water reached " + Degrees(water);
        float? vrm = Board(r, "VRM");
        if (vrm >= VrmLimit && IsMyBoard()) return "the VRM reached " + Degrees(vrm);
        return "";
    }

    async void StressStop(string why)
    {
        if (!stressOn || stressEnding) return;
        stressEnding = true;
        stressWhy = why;
        stressStatus.Text = "Stopping...";
        StressButtons();
        Process p = stressProcess;
        try { p.StandardInput.Close(); } catch (Exception) { } // the helper ends when this line closes
        await Task.Run(delegate { try { if (!p.WaitForExit(3000)) p.Kill(); } catch (Exception) { } });
    }

    async void StressGone(Process p)
    {
        if (p != stressProcess || !stressOn) return;
        stressEnding = true;
        StressKind k = StressKind.All[stressKind];
        DateTime from = stressStart;
        int ran = Math.Min(stressSeconds, (int)(DateTime.Now - stressStart).TotalSeconds), code = -1, errors = 0, driver = 0;
        try { code = p.ExitCode; } catch (Exception) { }
        stressStatus.Text = "Looking for errors Windows noticed...";
        bool died = stressBad == "" && stressDone == "" && stressCannot == "" && stressWhy == "";
        await Task.Run(delegate
        {
            if (died && stressKind >= 2) System.Threading.Thread.Sleep(2500); // Windows takes a moment to write down a driver crash
            try { errors = CoreCheck.Events("Microsoft-Windows-WHEA-Logger", 0, from); driver = CoreCheck.GpuCrashes(from.AddMinutes(-1)).Count(t => t >= from.AddMinutes(-1)); } catch (Exception) { }
        });
        if (IsDisposed) return;
        var r = new StressResult { At = from, Test = k.Name, Time = Span_(Math.Max(1, ran)), Highest = stressPeaks.Say(stressKind >= 2) };
        r.Mark = Verdict(stressKind, stressBad, stressDone, stressCannot, stressWhy, errors, driver, out r.Result);
        p.Dispose();
        stressProcess = null;
        stressOn = stressEnding = false;
        stressTimer.Stop();
        string undone = "";
        if (r.Mark == "!" && stressKind == 0) undone = StressUndo();
        try { File.Delete(StressMarker); SaveStress(r); } catch (Exception ex) { undone += " The result could not be saved: " + ex.Message; }
        stressStatus.Text = (r.Mark == "+" ? "Passed. " + k.Pass + (stressSeconds < 600 ? " A longer test says more." : " Real use over a few days is the last test.") : r.Mark == "!" ? "Failed. " + r.Result + ". " + Advice(stressKind) + undone : r.Result + "." + undone);
        stressNow.Text = "Highest: " + r.Highest;
        StressButtons();
        ListStress();
        if (r.Mark == "!" && !Testing && (WindowState == FormWindowState.Minimized || !Visible) && tray != null && tray.Visible) tray.ShowBalloonTip(10000, "Stress test failed", r.Result, ToolTipIcon.Warning);
    }

    // The mark and the words for a finished test.
    static string Verdict(int kind, string bad, string done, string cannot, string why, int errors, int driver, out string text)
    {
        if (bad != "") { text = bad; return "!"; }
        if (driver > 0) { text = "The graphics driver crashed during the test"; return "!"; }
        if (errors > 0) { text = "Windows logged " + (errors == 1 ? "a hardware error" : errors + " hardware errors") + " during the test"; return "!"; }
        if (why != "") { text = why; return "-"; }
        if (cannot != "") { text = "Could not run: " + cannot.TrimEnd('.'); return "-"; }
        if (done != "") { text = done; return "+"; }
        text = kind >= 2 ? "The graphics driver ended the test" : "The test ended by itself before it was done";
        return "!";
    }

    static string Advice(int kind)
    {
        return kind == 0 ? "Use a gentler undervolt or less overclock for the CPU." : kind == 1 ? "Turn EXPO or XMP one step down in the BIOS and test again. If it still fails, test one stick at a time."
            : kind == 2 ? "Put GPU tuning back to standard and test again. If it still fails, check the power cable and the driver." : "Lower the memory speed on the GPU tuning page and test again. If it fails at standard, ask the maker about the warranty.";
    }

    // An undervolt that this app turned on and that fails goes back to what it was.
    string StressUndo()
    {
        try
        {
            if (link == null || uvOriginal == null || uvBusy || link.Read().SequenceEqual(uvOriginal)) return "";
            UvUndo();
            return " The undervolt from this app was taken off.";
        }
        catch (Exception) { return ""; }
    }

    void StressClosing()
    {
        stressTimer.Stop();
        if (!stressOn) return;
        stressOn = false;
        Process p = stressProcess;
        stressProcess = null;
        try { p.StandardInput.Close(); } catch (Exception) { }
        try { if (!p.WaitForExit(1500)) p.Kill(); } catch (Exception) { }
        try
        {
            File.Delete(StressMarker);
            SaveStress(new StressResult { At = stressStart, Test = StressKind.All[stressKind].Name, Time = Span_(Math.Max(1, (int)(DateTime.Now - stressStart).TotalSeconds)), Result = "Stopped: the app was closed", Highest = stressPeaks.Say(stressKind >= 2) });
        }
        catch (Exception) { }
    }

    // A marker without a running test means the PC or the app stopped in the middle of it.
    static void StressLeftOver()
    {
        try
        {
            if (!File.Exists(StressMarker)) return;
            StressResult r = StressResult.Read(File.ReadAllText(StressMarker));
            File.Delete(StressMarker);
            if (r == null) return;
            r.Mark = "!";
            r.Result = "The PC or the app stopped during this test";
            r.Highest = "See the Problem log";
            SaveStress(r);
        }
        catch (Exception) { }
    }

    static List<StressResult> StressResults()
    {
        try { return Disk.Lines(Disk.Read(StressFile) ?? "").Select(l => StressResult.Read(l)).Where(x => x != null).ToList(); }
        catch (IOException) { return new List<StressResult>(); }
    }

    static void SaveStress(StressResult r)
    {
        List<StressResult> all = StressResults();
        all.Add(r);
        Disk.Save(StressFile, string.Concat(all.Skip(Math.Max(0, all.Count - 100)).Select(x => x.Line() + Environment.NewLine)));
    }

    void ListStress()
    {
        stressList.BeginUpdate();
        stressList.Items.Clear();
        foreach (StressResult r in StressResults().AsEnumerable().Reverse())
        {
            var i = new ListViewItem(new[] { r.At.ToString("MMM d, HH:mm"), r.Test, r.Time, (r.Mark == "+" ? "Passed: " : r.Mark == "!" ? "Failed: " : "") + r.Result, r.Highest }) { Tag = r.Mark == "!" ? "warn" : null, ToolTipText = r.Result };
            Theme.Paint(i);
            stressList.Items.Add(i);
        }
        stressList.EndUpdate();
        Theme.FillLast(stressList);
    }

    // ---------- tests ----------
    static void TestStress(Action<string, bool> check)
    {
        const ulong gb = 1UL << 30;
        check("memory test leaves room: " + StressWork.MemoryBlocks(32 * gb, 20 * gb, 95) / 16.0 + " GB of 20", StressWork.MemoryBlocks(32 * gb, 20 * gb, 95) == 255 && StressWork.MemoryBlocks(16 * gb, 2 * gb, 95) == 0 && StressWork.MemoryBlocks(16 * gb, 6 * gb, 50) == 28);
        var r = new StressResult { At = new DateTime(2026, 12, 26, 20, 15, 0), Test = "CPU", Time = "10 min", Mark = "!", Result = "Core 3\tmade\r\na mistake", Highest = "CPU 80°" };
        StressResult b = StressResult.Read(r.Line());
        check("a result is written and read back", b != null && b.At == r.At && b.Mark == "!" && b.Result == "Core 3 made a mistake" && b.Highest == r.Highest && StressResult.Read("x") == null && StressResult.Read(new string('\t', 5)) == null);
        string t;
        check("a mistake counts more than stopping", Verdict(0, "Core 3 made a mistake", "", "", "Stopped by you", 0, 0, out t) == "!" && t.StartsWith("Core 3"));
        check("a driver crash and a hardware error fail the test", Verdict(2, "", "", "", "", 0, 1, out t) == "!" && t.Contains("driver crashed") && Verdict(0, "", "fine", "", "", 2, 0, out t) == "!" && t.Contains("2 hardware errors"));
        check("a helper that vanishes is never a pass", Verdict(2, "", "", "", "", 0, 0, out t) == "!" && Verdict(0, "", "", "", "", 0, 0, out t) == "!" && Verdict(0, "", "fine", "", "", 0, 0, out t) == "+" && Verdict(1, "", "", "No room.", "", 0, 0, out t) == "-");
        check("a card that crashed before is warned about", CardQuestion(new List<DateTime> { DateTime.Now }).StartsWith("This card crashed 1 time") && CardQuestion(new List<DateTime>()).StartsWith("Start the test"));
    }

    // Real helpers with short and light work. The graphics card gets small pictures with pauses, never a real load.
    void TestStressRuns(string dir, Action<string, bool> check)
    {
        Tabs.SelectedTab = stressTab;
        SetDeep(StressIndex, true);
        Func<int, int, int, string, string> run = delegate(int kind, int secs, int choice, string extra)
        {
            PickStress(kind);
            StressBegin(secs, choice, extra);
            var w = Stopwatch.StartNew();
            while (stressOn && w.ElapsedMilliseconds < 40000) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            StressResult r = StressResults().LastOrDefault();
            string s = stressOn ? "still running" : r == null ? "nothing" : r.Mark + r.Result;
            Trail("stress " + kind + ": " + s);
            return s;
        };
        const string light = " " + StressWork.Gentle, planted = " " + StressWork.Fault;
        string a = run(0, 4, 0, "");
        check("CPU test: " + a + " | " + stressStatus.Text, a.StartsWith("+") && stressStatus.Text.StartsWith("Passed") && !File.Exists(StressMarker));
        a = run(0, 8, 2, planted); check("a planted CPU mistake is found: " + a, a.StartsWith("!Core "));
        a = run(0, 6, 1, planted); check("also with all cores together: " + a, a == "!Core 1 made a mistake");
        a = run(1, 4, -512, ""); check("memory test: " + a, a.StartsWith("+0.5 GB checked"));
        a = run(1, 6, -512, planted); check("one planted wrong bit is found: " + a, a.Contains("(1 bit wrong)"));
        a = run(2, 3, 0, light); check("graphics card test: " + a, a.StartsWith("+") && a.Contains("pictures, all right, on "));
        a = run(2, 8, 1, light + planted); check("one planted wrong pixel is found: " + a, a.StartsWith("!The graphics card drew ") && a.Contains("wrong pixel"));
        a = run(3, 3, 95, light); check("graphics memory test: " + a, a.StartsWith("+") && a.Contains("checked"));
        a = run(3, 8, 95, light + planted); check("one planted wrong number is found: " + a, a.StartsWith("!The graphics memory changed 1 number"));
        Shot(this, Path.Combine(dir, "stress.png"));

        PickStress(0);
        StressBegin(60, 2, "");
        Process p = stressProcess;
        for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 1500; ) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        check("nothing else can be picked while it runs", stressGo.Text == "Stop" && stressKinds.All(b => !b.Enabled) && !stressTime.Enabled && File.Exists(StressMarker));
        Shot(this, Path.Combine(dir, "stress-running.png"));
        StressTick(new Readings { CpuTemp = CpuLimit + 1 }, null);
        bool patient = !stressEnding;
        StressTick(new Readings { CpuTemp = CpuLimit + 1 }, null);
        for (var w = Stopwatch.StartNew(); stressOn && w.ElapsedMilliseconds < 9000; ) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        StressResult last = StressResults().Last();
        check("two hot readings stop it: " + last.Result, patient && !stressOn && last.Mark == "-" && last.Result == "Stopped: the CPU reached " + (CpuLimit + 1) + "°" && stressGo.Text == "Start");

        var pins = Enumerable.Range(0, 6).Select(i => new Pin { Volts = 12, Amps = i == 2 ? 9.9f : 8 }).ToArray();
        check("a pin with too much current stops it at once", StressHeat(new Readings { HasPins = true, Pins = pins }, null).StartsWith("!") && StressHeat(new Readings { GpuTemp = GpuLimit }, null) != "" && StressHeat(new Readings { GpuMemoryTemp = MemoryLimit }, null) != "" && StressHeat(new Readings(), WaterLimit) != "" && StressHeat(new Readings { CpuTemp = 60, GpuTemp = 60 }, 30) == "");

        File.WriteAllText(StressMarker, new StressResult { At = DateTime.Now, Test = "Graphics card", Time = "10 min", Result = "x" }.Line());
        StressLeftOver();
        ListStress();
        check("a PC that stopped during a test is remembered", !File.Exists(StressMarker) && stressList.Items[0].SubItems[3].Text == "Failed: The PC or the app stopped during this test");

        StressBegin(60, 1, "");
        p = stressProcess;
        int id = p.Id;
        StressClosing();
        bool ended = false;
        try { using (Process x = Process.GetProcessById(id)) ended = x.WaitForExit(5000); } catch (ArgumentException) { ended = true; }
        check("closing the app ends the test", ended && !File.Exists(StressMarker) && StressResults().Last().Result == "Stopped: the app was closed");
        StressButtons();
        SetDeep(StressIndex, false);
    }
}
