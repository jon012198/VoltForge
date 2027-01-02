// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// Before and after: measure a game, change one thing, measure again, and say in plain words what it did.

class TrialRun
{
    public const int Fps = 0, Low = 1, Gpu = 2, Memory = 3, Cpu = 4, Water = 5, GpuPower = 6, CpuPower = 7, Speed = 8, Count = 9;
    public DateTime At;
    public string Game = "";
    public int Seconds;
    public float?[] Values = new float?[Count];

    public string Line() { return At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + ";" + Seconds + ";" + Game.Replace(';', ' ').Replace('|', ' ') + ";" + string.Join(";", Values.Select(v => v == null ? "" : v.Value.ToString("0.##", CultureInfo.InvariantCulture))); }

    public static TrialRun Read(string s)
    {
        string[] p = s.Split(';');
        var r = new TrialRun();
        if (p.Length != 3 + Count || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out r.At) || !int.TryParse(p[1], out r.Seconds)) return null;
        r.Game = p[2];
        r.Values = p.Skip(3).Select(x => { float f; return float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && !float.IsNaN(f) && !float.IsInfinity(f) ? f : (float?)null; }).ToArray();
        return r;
    }
}

class Trial
{
    public string Name = "";
    public TrialRun Before, After;

    public string Line() { return Regex.Replace(Name, "[|\\r\\n]", " ") + "|" + Before.Line() + "|" + (After == null ? "" : After.Line()); }

    public static Trial Read(string line)
    {
        string[] p = line.Split('|');
        if (p.Length != 3 || line.Length > 2000) return null;
        var t = new Trial { Name = p[0], Before = TrialRun.Read(p[1]), After = p[2] == "" ? null : TrialRun.Read(p[2]) };
        return t.Before == null ? null : t;
    }

    class Kind_ { public int What; public string Name, Unit, Format, More, Less; public float Small; public bool Part; }
    // Small is what a second run of the very same thing can differ by. Part: a share of the value instead of a number.
    static readonly Kind_[] Kinds =
    {
        new Kind_ { What = TrialRun.Fps, Name = "Frames per second", Unit = "", Format = "0", More = "more", Less = "fewer", Small = 0.03f, Part = true },
        new Kind_ { What = TrialRun.Low, Name = "Slowest 1% of frames", Unit = " FPS", Format = "0", More = "smoother", Less = "less smooth", Small = 0.07f, Part = true },
        new Kind_ { What = TrialRun.Gpu, Name = "GPU temperature", Unit = "°", Format = "0", More = "warmer", Less = "cooler", Small = 1.5f },
        new Kind_ { What = TrialRun.Memory, Name = "GPU memory", Unit = "°", Format = "0", More = "warmer", Less = "cooler", Small = 1.5f },
        new Kind_ { What = TrialRun.Cpu, Name = "CPU temperature", Unit = "°", Format = "0", More = "warmer", Less = "cooler", Small = 2 },
        new Kind_ { What = TrialRun.Water, Name = "Water", Unit = "°", Format = "0.0", More = "warmer", Less = "cooler", Small = 1 },
        new Kind_ { What = TrialRun.GpuPower, Name = "GPU power", Unit = " W", Format = "0", More = "more", Less = "less", Small = 0.04f, Part = true },
        new Kind_ { What = TrialRun.CpuPower, Name = "CPU power", Unit = " W", Format = "0", More = "more", Less = "less", Small = 0.06f, Part = true },
        new Kind_ { What = TrialRun.Speed, Name = "GPU speed", Unit = " MHz", Format = "0", More = "faster", Less = "slower", Small = 20 }
    };

    // -1, 0 or 1: clearly lower, about the same, clearly higher. Null when one of the two was not measured.
    int? Way(int what)
    {
        float? a = Before.Values[what], b = After == null ? null : After.Values[what];
        if (a == null || b == null) return null;
        Kind_ k = Kinds.First(x => x.What == what);
        float d = b.Value - a.Value, small = k.Part ? Math.Abs(a.Value) * k.Small : k.Small;
        return Math.Abs(d) <= small ? 0 : d > 0 ? 1 : -1;
    }

    public List<string[]> Table()
    {
        var l = new List<string[]>();
        foreach (Kind_ k in Kinds)
        {
            float? a = Before.Values[k.What], b = After == null ? null : After.Values[k.What];
            if (a == null && b == null) continue;
            int? w = Way(k.What);
            string d = w == null ? "" : w == 0 ? "About the same" : Math.Abs(b.Value - a.Value).ToString(k.Format) + k.Unit + " " + (w > 0 ? k.More : k.Less) + (k.Part && a.Value > 0 ? " (" + Math.Abs((b.Value - a.Value) / a.Value * 100).ToString("0") + "%)" : "");
            l.Add(new[] { k.Name, a == null ? "not read" : a.Value.ToString(k.Format) + k.Unit, After == null ? "" : b == null ? "not read" : b.Value.ToString(k.Format) + k.Unit, d });
        }
        return l;
    }

    public string Verdict()
    {
        if (After == null) return "Now change one thing, then choose Measure after.";
        if (Before.Game != After.Game) return "These are two different games, so a difference says nothing about the change.";
        var good = new List<string>(); var bad = new List<string>();
        Action<int, bool, string, string> look = delegate(int what, bool highIsGood, string high, string low)
        {
            int? w = Way(what);
            if (w == null || w == 0) return;
            (w > 0 == highIsGood ? good : bad).Add(w > 0 ? high : low);
        };
        look(TrialRun.Fps, true, "faster", "slower");
        look(TrialRun.Low, true, "smoother", "less smooth");
        look(TrialRun.Gpu, false, "a warmer graphics card", "a cooler graphics card");
        look(TrialRun.Memory, false, "warmer graphics memory", "cooler graphics memory");
        look(TrialRun.Cpu, false, "a warmer CPU", "a cooler CPU");
        look(TrialRun.GpuPower, false, "more GPU power", "less GPU power");
        string s = good.Count == 0 && bad.Count == 0 ? "No real difference. What is left is smaller than what two runs of the same thing differ by."
            : bad.Count == 0 ? "Better: " + string.Join(", ", good) + "." : good.Count == 0 ? "Worse: " + string.Join(", ", bad) + "." : "A trade: " + string.Join(", ", good) + ", but " + string.Join(", ", bad) + ".";
        if (Way(TrialRun.Fps) == null) s += " Frames per second were not measured in both, so this is only about heat and power.";
        return s + (Math.Min(Before.Seconds, After.Seconds) < 170 ? " One of the two was short, so do it again to be sure." : "");
    }

    public static void Test(Action<string, bool> check)
    {
        Func<float?, float, float, TrialRun> run = delegate(float? fps, float gpu, float watts) { var r = new TrialRun { At = new DateTime(2026, 1, 1, 20, 0, 0), Game = "Game", Seconds = 180 }; r.Values[TrialRun.Fps] = fps; r.Values[TrialRun.Gpu] = gpu; r.Values[TrialRun.GpuPower] = watts; return r; };
        check("before and after: cooler at the same speed is better", new Trial { Before = run(120, 70, 300), After = run(121, 62, 240) }.Verdict().StartsWith("Better: a cooler graphics card, less GPU power"));
        check("a trade is called a trade", new Trial { Before = run(120, 70, 300), After = run(100, 62, 240) }.Verdict().StartsWith("A trade: a cooler graphics card, less GPU power, but slower"));
        check("noise is not called a result", new Trial { Before = run(120, 70, 300), After = run(118, 71, 306) }.Verdict().StartsWith("No real difference"));
        check("says so when frames were not measured", new Trial { Before = run(null, 70, 300), After = run(100, 60, 300) }.Verdict().Contains("only about heat and power"));
        var t = new Trial { Name = "Fans | up", Before = run(120, 70, 300), After = run(null, 62, 240) };
        Trial b = Read(t.Line());
        check("saved and read back", b != null && b.Name == "Fans   up" && b.Before.Values[TrialRun.Fps] == 120 && b.After.Values[TrialRun.Fps] == null && Read("x") == null && Read("a|b|c") == null && Read("a|" + t.Before.Line() + "|").After == null);
    }
}

partial class MainForm
{
    const int TrialIndex = 19;
    static readonly int[] TrialMinutes = { 2, 3, 5, 10 };
    TabPage trialTab;
    TextBox trialName;
    ComboBox trialTime, trialPick;
    Button trialDelete;
    Button trialBefore, trialAfter;
    Label trialStatus, trialVerdict;
    ListView trialList = new ListView();
    List<Trial> trials = new List<Trial>();
    TrialRun trialNow;       // the one being measured
    bool trialIsAfter;
    double trialSeconds;
    Trial trialOf;
    DateTime trialLast, trialAsked;
    string trialGame;
    readonly List<float?[]> trialRows = new List<float?[]>();

    static string TrialFile { get { return Path.Combine(UserDir, "before-after.txt"); } }

    TabPage TrialPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Before and after", out g);
        Add(g, Heading("Did that change help?"), false);
        Add(g, Text_("1. Measure a game.   2. Change one thing.   3. Measure the same spot in the game again."), false);
        trialName = new HintBox { Hint = "What will you change? For example: fans on Cool", Width = Ui.Z(520), BorderStyle = BorderStyle.FixedSingle, Font = Ui.F("Segoe UI", 11f), Margin = new Padding(3, 7, 12, 3), MaxLength = 60, AccessibleName = "What are you changing?" };
        trialTime = Pick("How long to measure", TrialMinutes.Select(m => (object)(m + " minutes")).ToArray(), 1, delegate { });
        trialTime.Margin = new Padding(3, 8, 10, 3);
        Add(g, Row(trialName, trialTime), false);
        trialBefore = Btn("Measure before", delegate { TrialClick(false); }, true);
        trialAfter = Btn("Measure after", delegate { TrialClick(true); }, false);
        Add(g, Row(trialBefore, trialAfter), false);
        trialStatus = Text_("");
        trialStatus.Tag = "accent";
        Add(g, trialStatus, false);
        Add(g, Heading("Result"), false);
        trialPick = Pick("Earlier tests", new object[0], -1, delegate { ShowTrial(); });
        trialPick.Width = Ui.Z(420);
        trialDelete = Btn("Delete this one", delegate
        {
            if (trialNow != null) throw new Exception("Wait until the measuring is done, or stop it.");
            Trial t = ShownTrial();
            if (t == null || !Ask("Delete this test? This cannot be undone.")) return;
            trials.Remove(t); SaveTrials(); ListTrials(null);
        }, false);
        Add(g, Row(trialPick, trialDelete), false);
        trialVerdict = Text_("");
        trialVerdict.Font = Ui.F("Segoe UI Semibold", 11f);
        Add(g, trialVerdict, false);
        CleanList.Empty[trialList] = "Measure a game before and after a change, and the difference shows here.";
        trialList.View = View.Details;
        trialList.FullRowSelect = true;
        trialList.Columns.Add("On average", Ui.Z(240));
        trialList.Columns.Add("Before", Ui.Z(170));
        trialList.Columns.Add("After", Ui.Z(170));
        trialList.Columns.Add("Difference", Ui.Z(330));
        Add(g, trialList, true);
        try { trials = Disk.Lines(Disk.Read(TrialFile) ?? "").Select(l => Trial.Read(l)).Where(t => t != null).ToList(); } catch (IOException) { }
        ListTrials(null);
        TrialHint();
        return p;
    }

    Trial ShownTrial() { return trialPick.SelectedIndex < 0 || trialPick.SelectedIndex >= trials.Count ? null : trials[trials.Count - 1 - trialPick.SelectedIndex]; }
    void SaveTrials() { Disk.Save(TrialFile, string.Concat(trials.Skip(Math.Max(0, trials.Count - 50)).Select(t => t.Line() + Environment.NewLine))); }

    void ListTrials(Trial show)
    {
        trialPick.Items.Clear();
        trialPick.Items.AddRange(trials.AsEnumerable().Reverse().Select(t => (object)(t.Before.At.ToString("MMM d, HH:mm") + "  " + (t.Name == "" ? t.Before.Game : t.Name))).ToArray());
        if (trials.Count > 0) trialPick.SelectedIndex = show == null ? 0 : trials.Count - 1 - trials.IndexOf(show);
        ShowTrial();
    }

    void ShowTrial()
    {
        Trial t = ShownTrial();
        trialVerdict.Text = t == null ? "Nothing measured yet." : t.Verdict();
        trialList.Items.Clear();
        if (t != null) foreach (string[] r in t.Table()) { var i = new ListViewItem(r); Theme.Paint(i); trialList.Items.Add(i); }
        Theme.FillLast(trialList);
        TrialButtons();
    }

    void TrialButtons()
    {
        Trial t = ShownTrial();
        bool on = trialNow != null;
        trialDelete.Enabled = t != null;
        trialBefore.Text = on && !trialIsAfter ? "Stop" : "Measure before";
        trialAfter.Text = on && trialIsAfter ? "Stop" : "Measure after";
        trialBefore.Enabled = !on || !trialIsAfter;
        trialAfter.Enabled = on ? trialIsAfter : t != null;
        ((ThemedButton)trialBefore).Primary = t == null || t.After != null;
        ((ThemedButton)trialAfter).Primary = t != null && t.After == null;
        trialBefore.Invalidate(); trialAfter.Invalidate();
        trialPick.Enabled = trialName.Enabled = trialTime.Enabled = !on;
    }

    void TrialHint() { trialStatus.Text = "The game has to fill the screen: full screen or borderless." + (Sys.IsAdmin() ? "" : " Frames per second need Unlock, on the Overlay page."); }

    void TrialClick(bool after)
    {
        if (trialNow != null) { TrialEnd("Stopped. Nothing was saved."); return; }
        if (after && ShownTrial() == null) throw new Exception("Measure before first.");
        trialOf = after ? ShownTrial() : null;
        if (after && trialOf.After != null && !Ask("This test already has an after. Measure it again and replace it?")) return;
        trialIsAfter = after;
        trialNow = new TrialRun { At = DateTime.Now };
        trialRows.Clear();
        trialGame = null;
        trialAsked = trialLast = DateTime.Now;
        FpsNeeded();
        trialStatus.Text = "Go to your game now. Measuring starts 15 seconds after it fills the screen, and you hear a sound when it is done.";
        TrialButtons();
        UpdateTemps();
    }

    void TrialEnd(string say)
    {
        trialNow = null;
        trialStatus.Text = say;
        FpsNeeded();
        TrialButtons();
    }

    // Called with every reading. Only time inside the game counts, so looking at another window does no harm.
    void TrialTick(Readings r, float? water, string game, DateTime now)
    {
        if (trialNow == null) return;
        double step = (now - trialLast).TotalSeconds;
        trialLast = now;
        if (now - trialAsked > TimeSpan.FromMinutes(60)) { TrialEnd("Stopped: an hour went by without enough time in the game."); return; }
        if (game == null) { if (trialGame != null) trialStatus.Text = "Waiting for " + trialGame + "."; return; }
        if (trialGame == null) { trialGame = game; trialAsked = now; trialSeconds = -15; }
        if (game != trialGame) return;
        trialSeconds += Math.Min(step, 6);
        trialNow.Seconds = (int)trialSeconds;
        int want = TrialMinutes[trialTime.SelectedIndex] * 60;
        if (trialNow.Seconds >= 0)
        {
            FpsNow f = Frames.Now();
            trialRows.Add(new[] { f == null ? (float?)null : f.Average, f == null ? (float?)null : f.Low, r.GpuTemp, r.GpuMemoryTemp, r.CpuTemp, water, r.GpuPower, r.CpuPower, r.GpuClock });
        }
        trialStatus.Text = "Measuring " + game + ": " + Math.Max(0, trialNow.Seconds) + " of " + want + " seconds.";
        if (trialNow.Seconds < want) return;
        for (int i = 0; i < TrialRun.Count; i++)
        {
            float[] v = trialRows.Select(x => x[i]).Where(x => x != null).Select(x => x.Value).ToArray();
            trialNow.Values[i] = v.Length * 2 < trialRows.Count ? (float?)null : v.Average(); // half of it missing is not a measurement
        }
        trialNow.Game = trialGame;
        trialNow.At = now;
        Trial t = trialOf;
        if (trialIsAfter) t.After = trialNow;
        else { t = new Trial { Name = trialName.Text.Trim(), Before = trialNow }; trials.Add(t); }
        if (!Testing) System.Media.SystemSounds.Asterisk.Play();
        TrialEnd(trialIsAfter ? "Done. The answer is on the Result tab." : "Done. Now change one thing, then choose Measure after.");
        try { SaveTrials(); } catch (Exception ex) { trialStatus.Text = "Measured, but it could not be saved: " + ex.Message; }
        ListTrials(t);
        if (t.After != null) SetTab(TrialIndex, 1);
    }

    void TestTrials(string dir, Action<string, bool> check)
    {
        Tabs.SelectedTab = trialTab;
        trials.Clear();
        ListTrials(null);
        trialName.Text = "Fans on Cool";
        trialTime.SelectedIndex = 0;
        Action<float> play = delegate(float temp) { DateTime t = trialLast; for (int i = 0; i < 100 && trialNow != null; i++) TrialTick(new Readings { GpuTemp = temp, GpuPower = 300, GpuClock = 2800 }, 33, i == 10 ? null : "Game", t = t.AddSeconds(2)); };
        TrialClick(false);
        check("only one of the two can run", trialBefore.Text == "Stop" && !trialAfter.Enabled && !trialPick.Enabled);
        play(70);
        check("before is measured and kept: " + trialStatus.Text, trialNow == null && trials.Count == 1 && trials[0].Before.Seconds >= 120 && trials[0].Before.Values[TrialRun.Gpu] == 70 && trialAfter.Enabled);
        TrialClick(true);
        play(63);
        check("after gives a verdict: " + trialVerdict.Text, trials.Count == 1 && trialVerdict.Text.StartsWith("Better: a cooler graphics card") && trialList.Items.Count == 4 && File.ReadAllText(TrialFile).Contains("Fans on Cool"));
        Shot(this, Path.Combine(dir, "trial.png"));
        TrialClick(false); TrialClick(false);
        check("stopping saves nothing", trialNow == null && trials.Count == 1);
    }
}
