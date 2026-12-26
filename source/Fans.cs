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
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

// Fan speeds, and curves that decide them. The setting itself happens in FanEngine.cs.

class FanNow { public float? Rpm, Percent; }

// Notices trouble with the graphics card from the readings alone. It never sets anything.
class CardWatch
{
    public const int Near = 5, Slow = 40; // degrees below the heat limit, and percent
    public string Now = "", Title = "", Advice = "";
    DateTime? slowSince;
    bool answered;
    int silent;

    // The fastest of the card's fans: when that one is slow, all are.
    public static float? Fan(Readings r, Func<FanNow, float?> what) { return r.Fans.Where(x => x.Key.StartsWith("gpu/")).Select(x => what(x.Value)).DefaultIfEmpty(null).Max(); }

    public void Next(Readings r, DateTime t, float limit)
    {
        bool speaks = r.GpuVolts != null || r.GpuMemoryTemp != null; // a card that is gone still repeats its last temperature
        answered |= speaks;
        silent = speaks || !answered || r.GpuTemp == null ? 0 : silent + 1;
        float? fan = Fan(r, x => x.Percent);
        if (speaks && r.GpuTemp >= limit - Near && fan < Slow) slowSince = slowSince ?? t; else slowSince = null;
        Now = silent >= 3 ? "lost" : slowSince != null && t - slowSince.Value >= TimeSpan.FromSeconds(30) ? "slow" : "";
        if (Now == "lost") { Title = "The graphics card stopped answering"; Advice = "Save your work, shut the PC down fully and switch the power supply off for half a minute. Only updating its driver? Then just restart this app."; }
        if (Now == "slow") { Title = "The graphics card is hot, but its fans are slow"; Advice = "It is " + r.GpuTemp.Value.ToString("0") + "° with fans at " + fan.Value.ToString("0") + "%. If FanControl or another program runs its fans, open it. If not, stop your game and restart the PC."; }
    }
}

class FanCurve
{
    public string Id, Name, Sensor; // Sensor is water, gpu or cpu
    public int Coolest, Hottest;    // the ends of the graph
    public List<PointF> Points = new List<PointF>(); // temperature, percent

    public float At(float t)
    {
        if (t <= Points[0].X) return Points[0].Y;
        for (int i = 1; i < Points.Count; i++)
            if (t <= Points[i].X) return Points[i - 1].Y + (Points[i].Y - Points[i - 1].Y) * (t - Points[i - 1].X) / Math.Max(0.1f, Points[i].X - Points[i - 1].X);
        return Points[Points.Count - 1].Y;
    }

    public string Write() { return string.Join(" ", Points.Select(p => p.X.ToString("0", CultureInfo.InvariantCulture) + ":" + p.Y.ToString("0", CultureInfo.InvariantCulture))); }

    // Points must go up in temperature and never down in speed, otherwise the usual curve stays.
    public bool Read(string s)
    {
        var l = new List<PointF>();
        foreach (string x in s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] p = x.Split(':');
            int t, v;
            if (p.Length != 2 || !int.TryParse(p[0], out t) || !int.TryParse(p[1], out v) || t < Coolest || t > Hottest || v < 0 || v > 100) return false;
            if (l.Count > 0 && (t <= l[l.Count - 1].X || v < l[l.Count - 1].Y)) return false;
            l.Add(new PointF(t, v));
        }
        if (l.Count < 2 || l.Count > 12) return false;
        Points = l;
        return true;
    }

    static FanCurve Make(string id, string name, string sensor, int low, int high, string points)
    {
        var c = new FanCurve { Id = id, Name = name, Sensor = sensor, Coolest = low, Hottest = high };
        c.Read(points);
        return c;
    }

    // The same smooth curves as the FanControl setup this app helped make.
    public static List<FanCurve> Usual()
    {
        return new List<FanCurve>
        {
            Make("water", "Water", "water", 20, 60, "30:30 34:35 37:42 40:55 43:70 46:85 50:100"),
            Make("case", "Case fans, by GPU", "gpu", 30, 95, "45:30 55:40 62:48 70:58 78:72 84:90 88:100"),
            Make("cpu", "CPU", "cpu", 30, 100, "45:30 60:40 70:50 80:68 87:85 92:100"),
            Make("card", "Graphics card fans", "gpu", 30, 95, "45:30 55:38 60:45 65:53 70:63 75:76 80:90 84:100")
        };
    }
}

// Least: the user's own lowest speed, 0 for the usual one. Boost: a bit more or less than the curve says.
class FanRule
{
    public string Follows = "bios";
    public int Fixed = 50, Least, Boost;
    public bool Pump;
    public FanRule Copy() { return (FanRule)MemberwiseClone(); }
}

class FanChoice
{
    public string Id, Text;
    public override string ToString() { return Text; }

    public static List<FanChoice> For(string key)
    {
        bool card = key.StartsWith("gpu/");
        var l = new List<FanChoice> { new FanChoice { Id = "bios", Text = card ? "The card itself" : "The BIOS" }, new FanChoice { Id = "fixed", Text = "One steady speed" } };
        if (card) { l.Add(new FanChoice { Id = "card", Text = "Graphics card curve" }); return l; }
        l.Add(new FanChoice { Id = "water", Text = "Water curve" });
        l.Add(new FanChoice { Id = "case", Text = "GPU curve" });
        l.Add(new FanChoice { Id = "cpu", Text = "CPU curve" });
        l.Add(new FanChoice { Id = "water+case", Text = "Water or GPU, the higher" });
        l.Add(new FanChoice { Id = "cpu+case", Text = "CPU or GPU, the higher" });
        l.Add(new FanChoice { Id = "water+case+cpu", Text = "The highest of all three" });
        return l;
    }
}

class FanPlan
{
    public const int PumpFloor = 60;
    public string Board = "", Mode = "normal", React = "normal", GameMode = ""; // GameMode: another mode while a game runs, or empty
    public bool Playing;
    public string ModeNow { get { return Playing && GameMode != "" ? GameMode : Mode; } }
    public bool Unread; // the file is there, but something held it
    // Seconds of more heat before speeding up, of less heat before slowing down, then percent per second up and down.
    public static readonly string[] Reacts = { "calm", "normal", "quick", "own" }, ReactNames = { "Calm", "Normal", "Quick", "My own" };
    static readonly float[][] Timing = { new float[] { 8, 30, 3, 1 }, new float[] { 4, 15, 4, 2 }, new float[] { 2, 6, 8, 4 } };
    public static readonly int[][] TimeChoices = { new[] { 0, 1, 2, 3, 4, 6, 8, 12, 20 }, new[] { 0, 3, 6, 10, 15, 20, 30, 45, 60 }, new[] { 1, 2, 3, 4, 6, 8, 12, 20 }, new[] { 1, 2, 3, 4, 6, 8, 12, 20 } };
    public readonly float[] Own = { 4, 15, 4, 2 };
    public float[] Times { get { return React == "own" ? Own : Timing[Array.IndexOf(Reacts, React)]; } }
    public readonly Dictionary<string, string> Names = new Dictionary<string, string>();
    public static readonly string[] Modes = { "quiet", "normal", "cool", "full" }, ModeNames = { "Quiet", "Normal", "Cool", "Full speed" };

    // Quiet and Cool move the lower part of a curve. Near full speed all of them are the same, so heat always wins.
    public float Shift(float v) { return Shift(v, ModeNow); }
    public static float Shift(float v, string mode) { return mode == "full" ? 100 : Push(v, mode == "quiet" ? -12 : mode == "cool" ? 15 : 0); }
    static float Push(float v, int by) { return Math.Max(0, Math.Min(100, v + by * (100 - v) / 70)); }

    static string Degrees(FanCurve c) { return c.Sensor == "water" ? "Water" : c.Sensor.ToUpperInvariant(); }

    // The speed a fan should have at these temperatures. The words, if asked for, tell how it came to be.
    public float Want(string key, string mode, Func<FanCurve, float?> warm, out string lost, List<string> words)
    {
        FanRule r = Rule(key);
        float want = 0;
        lost = "";
        if (r.Follows == "fixed") want = mode == "full" ? 100 : r.Fixed;
        else
        {
            string[] ids = r.Follows.Split('+');
            foreach (string id in ids)
            {
                FanCurve c = Curves.First(k => k.Id == id);
                float? t = warm(c);
                if (t == null) { want = 100; lost = c.Sensor; } // no temperature is no reason to be quiet
                else want = Math.Max(want, c.At(t.Value));
                if (words != null) words.Add(Degrees(c) + (t == null ? " gives no temperature, so 100%" : " at " + t.Value.ToString("0") + "° asks for " + c.At(t.Value).ToString("0") + "%"));
            }
            if (words != null && ids.Length > 1) words.Add("the highest counts: " + want.ToString("0") + "%");
            float before = want;
            want = Shift(want, mode);
            if (words != null && Math.Round(want) != Math.Round(before)) words.Add(ModeNames[Array.IndexOf(Modes, mode)] + " makes it " + want.ToString("0") + "%");
            before = want;
            want = Push(want, r.Boost);
            if (words != null && Math.Round(want) != Math.Round(before)) words.Add("its own boost makes it " + want.ToString("0") + "%");
        }
        int floor = Floor(key);
        if (want >= floor) return want;
        if (words != null) words.Add("it never goes below " + floor + "%");
        return floor;
    }

    // Sensible choices for case fans that have none yet, or for all of them. Fans that already follow something are known not to be pumps.
    public const int PumpLike = 2400;
    public Dictionary<string, FanRule> Easy(IEnumerable<string> seen, Dictionary<string, FanNow> fans, Dictionary<string, float?> temps, bool all)
    {
        Func<string, bool> has = delegate(string s) { float? t; return temps.TryGetValue(s, out t) && t != null; };
        string best = string.Join("+", new[] { has("water") ? "water" : has("cpu") ? "cpu" : "", has("gpu") ? "case" : "" }.Where(x => x != ""));
        var result = new Dictionary<string, FanRule>();
        foreach (string k in seen.Where(k => !k.StartsWith("gpu/")))
        {
            FanRule old = Rule(k);
            if (old.Follows != "bios" && (!all || old.Pump)) continue;
            FanNow f;
            var r = new FanRule();
            if (old.Pump) { r.Pump = true; r.Follows = "fixed"; r.Fixed = Math.Max(80, old.Fixed); }
            else if (old.Follows == "bios" && fans.TryGetValue(k, out f) && f.Rpm >= PumpLike) { r.Pump = true; r.Follows = "fixed"; r.Fixed = 100; }
            else if (best == "") { r.Follows = "fixed"; r.Fixed = 60; }
            else r.Follows = best;
            result[k] = r;
        }
        return result;
    }

    int savedAt;

    public string Called(string key) { string n; return Names.TryGetValue(key, out n) ? n : MainForm.FanName(key); }
    public void Rename(string key, string name)
    {
        name = System.Text.RegularExpressions.Regex.Replace(name ?? "", "\\s+", " ").Replace(" (pump)", "").Trim();
        if (name.Length > 30) name = name.Substring(0, 30).Trim();
        if (name == "" || name == MainForm.FanName(key)) Names.Remove(key); else Names[key] = name;
    }
    public List<FanCurve> Curves = FanCurve.Usual();
    public Dictionary<string, FanRule> Rules = new Dictionary<string, FanRule>();

    public FanRule Rule(string key)
    {
        FanRule r;
        if (!Rules.TryGetValue(key, out r)) Rules[key] = r = new FanRule();
        return r;
    }

    public int Floor(string key) { return Math.Max(FanEngine.Floor(key), Math.Max(Rule(key).Least, Rule(key).Pump ? PumpFloor : 0)); }

    // What each header does on the one board where that is known. Elsewhere nothing is taken over until it is chosen.
    public static FanPlan Usual(string board)
    {
        var p = new FanPlan { Board = board };
        if (board != MainForm.MyBoard) return p;
        foreach (string k in new[] { "it8696e/0", "it8696e/1", "it8696e/2", "it8696e/3", "it8696e/4", "it8696e/5", "it87952e/0", "it87952e/2" }) p.Rule(k).Follows = "water+case";
        FanRule pump = p.Rule("it87952e/1");
        pump.Follows = "fixed"; pump.Fixed = 80; pump.Pump = true;
        return p;
    }

    public static FanPlan Load(string file, string board)
    {
        FanPlan p = Usual(board);
        try
        {
            string text = Disk.Read(file);
            if (text == null) return p;
            string[] lines = Disk.Lines(text);
            if (!lines.Contains("board=" + board)) return p; // made on another PC
            foreach (string l in lines)
            {
                int i = l.IndexOf('=');
                if (i < 0) continue;
                string k = l.Substring(0, i), v = l.Substring(i + 1);
                if (k.StartsWith("curve ")) { FanCurve c = p.Curves.FirstOrDefault(x => x.Id == k.Substring(6)); if (c != null) c.Read(v); }
                if (k == "mode" && Modes.Contains(v)) p.Mode = v;
                if (k == "game" && Modes.Contains(v)) p.GameMode = v;
                if (k == "react" && Reacts.Contains(v)) p.React = v;
                if (k == "own")
                {
                    string[] o = v.Split(';');
                    int s;
                    for (int n = 0; n < p.Own.Length && o.Length == p.Own.Length; n++) if (int.TryParse(o[n], out s) && s >= TimeChoices[n].First() && s <= TimeChoices[n].Last()) p.Own[n] = s;
                }
                if (k.StartsWith("name ")) p.Rename(k.Substring(5), v);
                if (!k.StartsWith("fan ")) continue;
                string[] f = v.Split(';');
                int speed, least = 0, boost = 0;
                string key = k.Substring(4);
                if (f.Length < 3 || f.Length > 5 || !int.TryParse(f[1], out speed) || !FanChoice.For(key).Any(x => x.Id == f[0])) continue;
                if (f.Length >= 4) int.TryParse(f[3], out least);
                if (f.Length == 5) int.TryParse(f[4], out boost);
                p.Rules[key] = new FanRule { Follows = f[0], Fixed = Math.Max(0, Math.Min(100, speed)), Pump = f[2] == "pump", Least = Math.Max(0, Math.Min(100, least)), Boost = Math.Max(-20, Math.Min(20, boost)) };
            }
        }
        catch (IOException) { p.Unread = true; }
        return p;
    }

    public void Save(string file)
    {
        if (Unread) throw new IOException("Another program held your saved fan curves when the app started, so the usual ones are shown. To keep yours safe, nothing is saved now. Close the app and open it again.");
        string text = string.Join(Environment.NewLine, new[] { "board=" + Board, "mode=" + Mode, "game=" + GameMode, "react=" + React, "own=" + string.Join(";", Own) }.Concat(Names.Select(n => "name " + n.Key + "=" + n.Value)).Concat(Curves.Select(c => "curve " + c.Id + "=" + c.Write()))
            .Concat(Rules.OrderBy(r => r.Key).Select(r => "fan " + r.Key + "=" + r.Value.Follows + ";" + r.Value.Fixed + ";" + (r.Value.Pump ? "pump" : "") + ";" + r.Value.Least + ";" + r.Value.Boost))) + Environment.NewLine;
        // Dragging changes it many times a second. The next reading saves the last of those.
        if (unchecked(Environment.TickCount - savedAt) < 400 && savedAt != 0) { Disk.Soon(file, text); return; }
        Disk.Save(file, text);
        savedAt = Environment.TickCount;
    }
}

// Turns temperatures into speeds. Waits before it reacts and moves in small steps, so fans do not go up and down all the time.
class FanBrain
{
    public const float CpuMax = 95, GpuMax = 87, WaterMax = 50;
    readonly FanPlan plan;
    readonly Dictionary<string, float> held = new Dictionary<string, float>(), speed = new Dictionary<string, float>();
    readonly Dictionary<string, DateTime> since = new Dictionary<string, DateTime>();
    readonly Dictionary<string, int> missing = new Dictionary<string, int>(), still = new Dictionary<string, int>();
    readonly HashSet<string> spun = new HashSet<string>();
    public readonly List<string> Stopped = new List<string>(); // stay at full speed until fan control is started again
    public readonly Dictionary<string, DateTime> Full = new Dictionary<string, DateTime>(); // "Find this fan"
    public bool TooHot;
    public string Lost = ""; // a sensor a curve needs but that gives nothing
    public bool Jump;        // the user changed something: go to the new speed at once, without waiting or small steps
    public int? Speed(string key) { float v; return speed.TryGetValue(key, out v) ? (int)Math.Round(v) : (int?)null; }
    DateTime last = DateTime.MinValue;

    public FanBrain(FanPlan p) { plan = p; }

    static float? Of(Dictionary<string, float?> t, string sensor) { float? v; return t.TryGetValue(sensor, out v) ? v : null; }

    // The temperature a curve works with: waits before it follows a rise or a fall, but takes a big jump at once.
    float? Held(FanCurve c, float? t, DateTime now, bool fresh)
    {
        int n;
        if (t == null)
        {
            missing.TryGetValue(c.Id, out n);
            if (fresh) missing[c.Id] = ++n;
            return n >= 4 || !held.ContainsKey(c.Id) ? (float?)null : held[c.Id];
        }
        missing[c.Id] = 0;
        float h;
        if (!held.TryGetValue(c.Id, out h) || t >= h + 10 || Jump) { held[c.Id] = t.Value; since.Remove(c.Id + "+"); since.Remove(c.Id + "-"); return t; }
        bool up = t >= h + 1, down = t <= h - 2;
        float[] wait = plan.Times;
        if (Wait(c.Id + "+", up, wait[0], now) || Wait(c.Id + "-", down, wait[1], now)) held[c.Id] = h = t.Value;
        return h;
    }

    bool Wait(string key, bool wanted, double seconds, DateTime now)
    {
        DateTime s;
        if (!wanted) { since.Remove(key); return false; }
        if (!since.TryGetValue(key, out s)) { since[key] = now; return false; }
        if ((now - s).TotalSeconds < seconds) return false;
        since.Remove(key);
        return true;
    }

    // Not fresh means the same readings once more, after a change by the user: those say nothing new about stopped fans or lost sensors.
    public Dictionary<string, int> Next(Dictionary<string, float?> temps, Dictionary<string, FanNow> fans, DateTime now, bool fresh = true)
    {
        float dt = last == DateTime.MinValue ? 1.5f : (float)Math.Max(0, Math.Min(5, (now - last).TotalSeconds));
        if (now < last) since.Clear(); // the clock was set back, for example at the end of summer time
        last = now;
        float back = TooHot ? 3 : 0; // comes down again only when it is clearly over
        TooHot = Of(temps, "cpu") >= CpuMax - back || Of(temps, "gpu") >= GpuMax - back || Of(temps, "water") >= WaterMax - back;
        var warm = plan.Curves.ToDictionary(c => c.Id, c => Held(c, Of(temps, c.Sensor), now, fresh));
        Lost = "";
        var result = new Dictionary<string, int>();
        foreach (var x in plan.Rules.Where(r => r.Value.Follows != "bios"))
        {
            string key = x.Key;
            FanNow f;
            if (!fans.TryGetValue(key, out f)) f = new FanNow();
            string lost;
            float want = plan.Want(key, plan.ModeNow, c => warm[c.Id], out lost, null);
            if (lost != "") Lost = lost;
            // A fan that ran and now stands still although it is told to turn.
            if (f.Rpm > 200) { spun.Add(key); still[key] = 0; }
            else if (fresh && spun.Contains(key)) { int n; still.TryGetValue(key, out n); still[key] = ++n; if (n >= 4 && !Stopped.Contains(key)) Stopped.Add(key); }
            float s;
            if (!speed.TryGetValue(key, out s)) s = f.Percent ?? Math.Max(50, want); // the BIOS does not say how fast it had them
            DateTime until;
            if (TooHot || Stopped.Contains(key) || Full.TryGetValue(key, out until) && now < until) s = 100;
            else s = Jump ? want : want > s ? Math.Min(want, s + plan.Times[2] * dt) : Math.Max(want, s - plan.Times[3] * dt);
            s = Math.Max(plan.Floor(key), Math.Min(100, s));
            speed[key] = s;
            result[key] = (int)Math.Round(s);
        }
        Jump = false;
        return result;
    }
}

// Drag the points. Double-click adds one, right-click removes one. The keyboard works too.
class FanGraph : Card
{
    public FanCurve Curve;
    public float? Live;
    public Func<float, float> Shift = v => v; // what the fan mode makes of it
    public event Action Changed;
    int pick = -1;
    bool drag;

    public FanGraph() { SetStyle(ControlStyles.Selectable, true); TabStop = true; MinimumSize = new Size(0, Ui.S(170)); AccessibleRole = AccessibleRole.Chart; }

    Rectangle Plot { get { return new Rectangle(Ui.S(46), Ui.S(14), Math.Max(20, Width - Ui.S(66)), Math.Max(20, Height - Ui.S(46))); } }
    PointF Spot(PointF p) { Rectangle r = Plot; return new PointF(r.X + r.Width * (p.X - Curve.Coolest) / (Curve.Hottest - Curve.Coolest), r.Bottom - r.Height * p.Y / 100f); }
    int Near(Point at)
    {
        for (int i = 0; Curve != null && i < Curve.Points.Count; i++) { PointF s = Spot(Curve.Points[i]); if (Math.Abs(s.X - at.X) <= Ui.S(11) && Math.Abs(s.Y - at.Y) <= Ui.S(11)) return i; }
        return -1;
    }
    PointF Value(Point at) { Rectangle r = Plot; return new PointF(Curve.Coolest + (float)(at.X - r.X) / r.Width * (Curve.Hottest - Curve.Coolest), (float)(r.Bottom - at.Y) / r.Height * 100); }

    public void Show_(FanCurve c) { Curve = c; pick = -1; drag = false; Describe(); }
    void Describe() { AccessibleName = Curve == null ? "" : Curve.Name + " curve: " + string.Join(", ", Curve.Points.Select(p => p.X.ToString("0") + " degrees " + p.Y.ToString("0") + " percent")); Invalidate(); }

    // A point stays between its neighbors, so more heat never means less air.
    public void Move_(int i, float t, float v)
    {
        List<PointF> p = Curve.Points;
        t = Math.Max(i == 0 ? Curve.Coolest : p[i - 1].X + 1, Math.Min(i == p.Count - 1 ? Curve.Hottest : p[i + 1].X - 1, (float)Math.Round(t)));
        v = Math.Max(i == 0 ? FanEngine.Lowest : p[i - 1].Y, Math.Min(i == p.Count - 1 ? 100 : p[i + 1].Y, (float)Math.Round(v)));
        p[i] = new PointF(t, v);
        Describe();
    }

    void Tell() { if (Changed != null) Changed(); }
    void Remove(int i) { if (i < 0 || Curve.Points.Count <= 2) return; Curve.Points.RemoveAt(i); pick = -1; Describe(); Tell(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (Curve == null) return;
        pick = Near(e.Location);
        if (e.Button == MouseButtons.Right) { Remove(pick); return; }
        drag = pick >= 0;
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Curve == null) return;
        if (drag && pick >= 0) { PointF v = Value(e.Location); Move_(pick, v.X, v.Y); }
        else Cursor = Near(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
    }
    protected override void OnMouseUp(MouseEventArgs e) { if (drag) { drag = false; Tell(); } }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (Curve == null || e.Button != MouseButtons.Left || Near(e.Location) >= 0 || Curve.Points.Count >= 12) return;
        PointF v = Value(e.Location);
        int t = (int)Math.Round(v.X), i = Curve.Points.Count(p => p.X < t);
        if (t < Curve.Coolest || t > Curve.Hottest || Curve.Points.Any(p => Math.Abs(p.X - t) < 1)) return;
        Curve.Points.Insert(i, new PointF(t, Curve.At(t)));
        pick = i;
        Move_(i, t, v.Y);
        Tell();
    }
    protected override bool IsInputKey(Keys k) { k &= Keys.KeyCode; return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Curve != null)
        {
            if (e.KeyCode == Keys.Right && !e.Shift) { pick = Math.Min(Curve.Points.Count - 1, pick + 1); Invalidate(); }
            else if (e.KeyCode == Keys.Left && !e.Shift) { pick = Math.Max(0, pick - 1); Invalidate(); }
            else if (pick >= 0 && e.KeyCode == Keys.Delete) Remove(pick);
            else if (pick >= 0 && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || e.KeyCode == Keys.Left || e.KeyCode == Keys.Right))
            {
                PointF p = Curve.Points[pick];
                Move_(pick, p.X + (e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Left ? -1 : 0), p.Y + (e.KeyCode == Keys.Up ? 1 : e.KeyCode == Keys.Down ? -1 : 0));
                Tell();
            }
        }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Frame(g);
        if (Curve == null) return;
        Rectangle r = Plot;
        Hue h = Theme.For(this);
        Font small = Ui.F("Segoe UI", 9f);
        int line = Ui.S(18);
        using (var grid = new Pen(Theme.Mix(Theme.Field, Theme.Border, 0.6f)))
        {
            for (int v = 0; v <= 100; v += 25)
            {
                int y = r.Bottom - r.Height * v / 100;
                g.DrawLine(grid, r.X, y, r.Right, y);
                TextRenderer.DrawText(g, v + "%", small, new Rectangle(0, y - line / 2, r.X - Ui.S(6), line), Theme.Muted, Plain | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            int step = Curve.Hottest - Curve.Coolest <= 45 ? 5 : 10;
            for (int t = (Curve.Coolest + step - 1) / step * step; t <= Curve.Hottest; t += step)
                TextRenderer.DrawText(g, t + "°", small, new Rectangle((int)Spot(new PointF(t, 0)).X - Ui.S(20), r.Bottom + Ui.S(6), Ui.S(40), line), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PointF[] s = Curve.Points.Select(Spot).ToArray();
        PointF[] path = new[] { new PointF(r.X, s[0].Y) }.Concat(s).Concat(new[] { new PointF(r.Right, s[s.Length - 1].Y) }).ToArray();
        using (var b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), Color.FromArgb(80, h.A), Color.FromArgb(5, h.A), 90f)) g.FillPolygon(b, path.Concat(new[] { new PointF(r.Right, r.Bottom), new PointF(r.X, r.Bottom) }).ToArray());
        using (var p = new Pen(h.A, Ui.S(2)) { LineJoin = LineJoin.Round }) g.DrawLines(p, path);
        var moved = new List<PointF>();
        for (int t = Curve.Coolest; t <= Curve.Hottest; t++) moved.Add(Spot(new PointF(t, Shift(Curve.At(t)))));
        if (Shift(50) != 50) using (var p = new Pen(h.B, Ui.S(2)) { DashStyle = DashStyle.Dash }) g.DrawLines(p, moved.ToArray());
        for (int i = 0; i < s.Length; i++)
        {
            int d = Ui.S(i == pick ? 7 : 5);
            using (var b = new SolidBrush(h.A)) g.FillEllipse(b, s[i].X - d, s[i].Y - d, 2 * d, 2 * d);
            if (i == pick) using (var p = new Pen(Theme.Text, 2)) g.DrawEllipse(p, s[i].X - d, s[i].Y - d, 2 * d, 2 * d);
        }
        if (Live != null)
        {
            float t = Math.Max(Curve.Coolest, Math.Min(Curve.Hottest, Live.Value));
            PointF at = Spot(new PointF(t, Shift(Curve.At(t))));
            using (var p = new Pen(Theme.Text, Ui.S(1)) { DashStyle = DashStyle.Dash }) g.DrawLine(p, at.X, r.Y, at.X, r.Bottom);
            using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, at.X - Ui.S(4), at.Y - Ui.S(4), Ui.S(8), Ui.S(8));
        }
        g.SmoothingMode = SmoothingMode.Default;
        string word = pick >= 0 ? Curve.Points[pick].X + "° gives " + Curve.Points[pick].Y + "%" : Live == null ? "No temperature yet" : "Now " + Live.Value.ToString("0") + "° gives " + Shift(Curve.At(Live.Value)).ToString("0") + "%";
        Font strong = Ui.F("Segoe UI Semibold", 10f);
        Size size = TextRenderer.MeasureText(g, word, strong, Size.Empty, TextFormatFlags.NoPadding);
        var box = new Rectangle(r.X + Ui.S(8), r.Y + Ui.S(4), size.Width + Ui.S(6), size.Height + Ui.S(2));
        using (var b = new SolidBrush(Theme.Field)) g.FillRectangle(b, box);
        TextRenderer.DrawText(g, word, strong, box, Theme.Text, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) using (var p = new Pen(h.A)) g.DrawRectangle(p, 2, 2, Width - 5, Height - 5);
    }
}

partial class MainForm
{
    TabPage fansTab;
    ListView fanList = new ListView();
    ComboBox fanFollow = new ThemedCombo(), curvePick = new ThemedCombo(), fanReact = new ThemedCombo(), fanLeast = new ThemedCombo(), fanBoost;
    ComboBox[] fanTimes;
    Button[] fanModes;
    Control[] fanDeep; // the rows of the in-depth view
    static readonly int[] Boosts = { -20, -15, -10, -5, 0, 5, 10, 15, 20 };
    static readonly int[] Leasts = { 0, 25, 30, 35, 40, 45, 50, 55, 60, 70, 80 };
    TuneSlider fanFixed = new TuneSlider();
    FanGraph fanGraph = new FanGraph();
    Label fanStatus, fanModeNote, fanWhy;
    Button fanTake, fanPump, fanFind, fanAuto, fanName, fanAll, fanSetup;
    ComboBox fanGame;
    FanPlan fanPlan;
    FanBrain fanBrain;
    Process fanProcess;
    bool fansOn, fanFilling, fanAutoTried, fanResume;
    int fanTicks, fanToldStopped;
    string fanNote = "";
    HashSet<string> fanKeys = new HashSet<string>(); // the fans being run right now
    readonly HashSet<string> fanSeen = new HashSet<string>();
    static string FanFile { get { return Path.Combine(UserDir, "fans.txt"); } }
    static string FanMarker { get { return Path.Combine(UserDir, "fans-in-use.txt"); } }

    public static string FanName(string key)
    {
        string[] p = key.Split('/');
        int n = int.Parse(p[1]);
        if (p[0] == "gpu") return "Graphics card fan " + (n + 1);
        string name = null;
        if (Pc.Board == MyBoard) name = p[0] == "it8696e" ? new[] { "CPU fan", "System fan 1", "System fan 2", "System fan 3", "CPU optional fan" }.ElementAtOrDefault(n)
            : p[0] == "it87952e" ? new[] { "System fan 5", "System fan 6", "System fan 4" }.ElementAtOrDefault(n) : null;
        return name ?? "Header " + (n + 1) + " on " + p[0].ToUpperInvariant();
    }

    TabPage FansPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Fans", out g);
        g.AutoScroll = true;
        fanPlan = FanPlan.Load(FanFile, Pc.Board);
        Add(g, Heading("Fan speeds and curves"), false);
        fanStatus = Text_("Reading your fans...");
        fanStatus.Tag = "accent";
        Add(g, fanStatus, false);
        fanTake = Btn("Run the fans from here", delegate { if (fansOn) StopFans("The BIOS and the graphics card run the fans again."); else AskFans(); }, true);
        fanAuto = Btn("", delegate { Prefs.Set("fans-auto", !Prefs.On("fans-auto", false)); FanButtons(); }, false);
        tips.SetToolTip(fanAuto, "Takes over by itself each time the app is unlocked.");

        string[] modeHelp = { "Slower fans while it is cool. When it gets hot they still go up to full speed.", "The balance between noise and cooling.", "More air all the time. Good for long games and hot days.", "Everything at 100%, steady speeds too." };
        fanModes = FanPlan.Modes.Select((mode, i) =>
        {
            Button b = Btn(FanPlan.ModeNames[i], delegate { SetFanMode(mode); }, mode == fanPlan.Mode);
            b.MinimumSize = new Size(Ui.Z(140), Ui.S(46));
            b.Font = Ui.F("Segoe UI Semibold", 11f);
            tips.SetToolTip(b, modeHelp[i]);
            return b;
        }).ToArray();
        fanModeNote = Text_("");
        fanModeNote.Tag = "muted";
        Label rl = Text_("Reaction:"), ll = Text_("Never below:");
        rl.Margin = ll.Margin = new Padding(3, 11, 3, 3);
        fanReact.DropDownStyle = fanLeast.DropDownStyle = ComboBoxStyle.DropDownList;
        fanReact.Width = Ui.Z(110);
        fanLeast.Width = Ui.Z(150);
        fanReact.Margin = fanLeast.Margin = new Padding(3, 8, 14, 3);
        fanReact.AccessibleName = "How fast the fans react";
        fanLeast.AccessibleName = "Lowest speed of the selected fan";
        fanReact.Items.AddRange(FanPlan.ReactNames);
        fanReact.SelectedIndex = Array.IndexOf(FanPlan.Reacts, fanPlan.React);
        fanReact.SelectedIndexChanged += delegate
        {
            if (fanFilling) return;
            if (fanReact.SelectedIndex == FanPlan.Reacts.Length - 1) fanPlan.Times.CopyTo(fanPlan.Own, 0); // starts from what it was
            fanPlan.React = FanPlan.Reacts[fanReact.SelectedIndex];
            SaveFans(false);
            FillTimes();
        };
        string[] timeNames = { "Speed up after", "slow down after", "go up by", "go down by" };
        fanTimes = timeNames.Select((name, i) =>
        {
            int[] can = FanPlan.TimeChoices[i];
            ComboBox c0 = Pick(name, can.Select(v => (object)(i < 2 ? v + " s" : v + "% a second")).ToArray(), -1, delegate(int at)
            {
                if (fanFilling) return;
                fanPlan.Times.CopyTo(fanPlan.Own, 0);
                fanPlan.Own[i] = can[at];
                fanPlan.React = "own";
                SaveFans(false);
                FillTimes();
            });
            c0.Width = Ui.Z(i < 2 ? 80 : 155);
            c0.Margin = new Padding(3, 8, 12, 3);
            return c0;
        }).ToArray();
        tips.SetToolTip(fanTimes[0], "How long the extra heat has to last before the fans follow. Longer ignores short peaks.");
        tips.SetToolTip(fanTimes[1], "How long it has to stay cooler before the fans slow down.");
        tips.SetToolTip(fanTimes[2], "How fast they climb. A jump of 10° or more is followed without waiting.");
        tips.SetToolTip(fanTimes[3], "How fast they come down. Slower is less noticeable.");
        fanBoost = Pick("Boost of the selected fan", Boosts.Select(v => (object)(v == 0 ? "None" : (v > 0 ? "+" : "") + v + "%")).ToArray(), -1, delegate(int i) { string k = FanKey(); if (fanFilling || k == null) return; fanPlan.Rule(k).Boost = Boosts[i]; SaveFans(); if (lastReadings != null) FanRows(lastReadings); });
        fanBoost.Width = Ui.Z(100);
        fanBoost.Margin = new Padding(3, 8, 14, 3);
        tips.SetToolTip(fanBoost, "This fan runs a bit faster or slower than its curve says. Close to full speed the difference goes away.");
        tips.SetToolTip(fanReact, "Calm waits longer and changes slowly, so fans do not ramp up and down. Quick follows the heat closely. Too hot always means full speed at once.");
        tips.SetToolTip(fanLeast, "The selected fan never runs slower than this while the app runs it.");
        fanLeast.Items.AddRange(Leasts.Select(v => (object)(v == 0 ? "Usual lowest" : v + "%")).ToArray());
        fanLeast.SelectedIndexChanged += delegate { string k = FanKey(); if (fanFilling || k == null || fanLeast.SelectedIndex < 0) return; fanPlan.Rule(k).Least = Leasts[fanLeast.SelectedIndex]; SaveFans(); FanPicked(); };
        Add(g, Sys.IsAdmin() ? Row(fanTake, fanAuto) : Row(Btn("Unlock (run as administrator)", delegate { Unlock("--fans"); }, true)), false);
        Add(g, Row(fanModes), false);
        Add(g, fanModeNote, false);

        fanList.View = View.Details;
        fanList.FullRowSelect = true;
        fanList.HideSelection = false;
        fanList.MultiSelect = false;
        fanList.LabelEdit = true;
        fanList.BeforeLabelEdit += delegate(object o, LabelEditEventArgs e) { e.CancelEdit = !fanNaming; }; // only from the button or F2, never by a slow click
        fanList.AfterLabelEdit += delegate(object o, LabelEditEventArgs e)
        {
            fanNaming = false;
            e.CancelEdit = true; // FanRows writes the text itself
            if (e.Label != null) NameFan(fanList.Items[e.Item].Name, e.Label);
        };
        fanList.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.F2) StartNaming(); };
        fanList.Columns.Add("Fan", Ui.Z(260));
        fanList.Columns.Add("Speed", Ui.Z(120));
        fanList.Columns.Add("Power", Ui.Z(110));
        fanList.Columns.Add("Follows", Ui.Z(300));
        fanList.Height = Ui.S(188);
        fanList.Dock = DockStyle.Fill;
        fanList.SelectedIndexChanged += delegate { FanPicked(); };
        Add(g, fanList, false);

        fanFollow.DropDownStyle = curvePick.DropDownStyle = ComboBoxStyle.DropDownList;
        fanFollow.Width = Ui.Z(270);
        curvePick.Width = Ui.Z(230);
        fanFollow.Margin = curvePick.Margin = new Padding(3, 8, 8, 3);
        fanFollow.AccessibleName = "What the selected fan follows";
        curvePick.AccessibleName = "Curve to show";
        fanFollow.SelectedIndexChanged += delegate { try { FanFollows(); } catch (Exception ex) { Dialog.Show(this, ex.Message, false); } };
        fanPump = Btn("Pump: No", FlipPump, false);
        tips.SetToolTip(fanPump, "Mark your water pump, or the pump header of an all-in-one cooler. A pump never goes below " + FanPlan.PumpFloor + "%.");
        fanSetup = Btn("Set up for me", SetupFans, false);
        tips.SetToolTip(fanSetup, "Picks what every case fan follows, by the sensors this PC has. Your pump and the graphics card stay as they are.");
        fanFind = Btn("Find this fan", FindFan, false);
        tips.SetToolTip(fanFind, "Runs it at full speed for 6 seconds, so you can hear and see which one it is.");
        fanName = Btn("Rename", StartNaming, false);
        fanAll = Btn("Use for all case fans", UseForAll, false);
        tips.SetToolTip(fanAll, "Gives every other case fan the same setting. Pumps and the graphics card stay as they are.");
        fanGraph.Shift = v => Math.Max(FanEngine.Lowest, fanPlan.Shift(v));
        Label f = Text_("Selected fan follows:"), c = Text_("Curve:"), bl = Text_("Boost:");
        f.Margin = c.Margin = bl.Margin = new Padding(3, 11, 3, 3);
        Add(g, Row(fanSetup, fanPump, fanFind, fanName), false);
        fanWhy = Text_("");
        Add(g, fanWhy, false);
        Control one = Row(f, fanFollow, ll, fanLeast, bl, fanBoost, fanAll);
        Add(g, one, false);
        fanFixed.Title = "Steady speed"; fanFixed.Help = ""; fanFixed.Max = 100; fanFixed.Min = FanEngine.Lowest; fanFixed.Home = 50; fanFixed.Step = 5; fanFixed.Format = v => v + "%";
        fanFixed.Visible = false;
        fanFixed.Moved += delegate { string k = FanKey(); if (k == null) return; fanPlan.Rule(k).Fixed = fanFixed.Value; SaveFans(); };
        Add(g, fanFixed, false);
        var pace = new List<Control> { rl, fanReact };
        for (int i = 0; i < fanTimes.Length; i++) { Label t = Text_(timeNames[i]); t.Margin = new Padding(3, 11, 3, 3); pace.Add(t); pace.Add(fanTimes[i]); }
        Control timing = Row(pace.ToArray());
        Add(g, timing, false);
        fanGame = Pick("Fan mode while a game runs", new object[] { "The same mode" }.Concat(FanPlan.ModeNames).ToArray(), Array.IndexOf(FanPlan.Modes, fanPlan.GameMode) + 1, delegate(int i) { fanPlan.GameMode = i == 0 ? "" : FanPlan.Modes[i - 1]; SaveFans(); FanText(); });
        fanGame.Margin = new Padding(3, 8, 12, 3);
        fanGame.Width = Ui.Z(190);
        Label gl = Text_("While a game runs:"), gh = Text_("Goes back by itself after the game. It needs Record games, on the Settings page.");
        gl.Margin = gh.Margin = new Padding(3, 11, 3, 3);
        gh.Tag = "muted";
        Control playing = Row(gl, fanGame, gh);
        Add(g, playing, false);
        Label how = Text_("Drag the points, or use the arrow keys. Double-click adds one, right-click removes one.");
        how.Tag = "muted";
        how.Margin = new Padding(3, 11, 3, 3);
        Add(g, Row(c, curvePick, Btn("Usual curve", UsualCurve, false), how), false);
        foreach (FanCurve x in fanPlan.Curves) curvePick.Items.Add(x.Name);
        curvePick.SelectedIndexChanged += delegate { fanGraph.Show_(fanPlan.Curves[curvePick.SelectedIndex]); FanLive(lastReadings); };
        curvePick.SelectedIndex = 0;
        fanGraph.Changed += delegate { SaveFans(); };
        Add(g, fanGraph, true);
        fanDeep = new Control[] { fanWhy, one, fanFixed, timing, playing, curvePick.Parent, fanGraph };
        FillTimes();
        FanButtons();
        PowerModeChangedEventHandler power = delegate(object o, PowerModeChangedEventArgs e) { FanSleep(e.Mode); };
        if (!Testing) SystemEvents.PowerModeChanged += power;
        FormClosed += delegate { SystemEvents.PowerModeChanged -= power; StopFans(""); };
        return p;
    }

    string FanKey() { return fanList.SelectedItems.Count == 0 ? null : fanList.SelectedItems[0].Name; }

    // Saves, and lets the fans follow the change right away instead of at the next reading.
    int fanSent;
    void SaveFans(bool now = true)
    {
        fanPlan.Board = Pc.Board;
        fanPlan.Save(FanFile);
        if (lastReadings != null) FanLive(lastReadings);
        if (!now || !fansOn || fanBrain == null) return;
        fanBrain.Jump = true;
        if (lastReadings == null || unchecked(Environment.TickCount - fanSent) < 300) return; // while dragging, the next reading takes the last of it
        SendFans(lastReadings, false);
    }

    void SendFans(Readings r, bool fresh)
    {
        fanSent = Environment.TickCount;
        Dictionary<string, int> next = fanBrain.Next(FanTemps(r), r.Fans, DateTime.Now, fresh);
        string line = "set " + string.Join(" ", next.Where(x => fanKeys.Contains(x.Key)).Select(x => x.Key + "=" + x.Value));
        try { fanProcess.StandardInput.WriteLine(line); fanProcess.StandardInput.Flush(); } catch (Exception) { } // it has ended, which is reported on its own
    }

    void FillTimes()
    {
        bool was = fanFilling;
        fanFilling = true;
        fanReact.SelectedIndex = Array.IndexOf(FanPlan.Reacts, fanPlan.React);
        for (int i = 0; i < fanTimes.Length; i++) fanTimes[i].SelectedIndex = Math.Max(0, FanPlan.TimeChoices[i].Count(v => v <= fanPlan.Times[i]) - 1);
        fanFilling = was;
    }

    static string RuleText(FanPlan plan, string k) { FanRule r = plan.Rule(k); return r.Follows == "fixed" ? "Steady at " + Math.Max(plan.Floor(k), r.Fixed) + "%" : FanChoice.For(k).First(c => c.Id == r.Follows).Text + (r.Boost == 0 || r.Follows == "bios" ? "" : r.Boost > 0 ? ", +" + r.Boost + "%" : ", " + r.Boost + "%"); }

    // Shows what the easy setup would do. The choices only stay when the user says yes.
    bool TryEasy(bool all, string question, string after)
    {
        Dictionary<string, FanRule> add = fanPlan.Easy(fanSeen, lastReadings.Fans, FanTemps(lastReadings), all);
        Dictionary<string, FanRule> old = add.Keys.ToDictionary(k => k, k => fanPlan.Rule(k).Copy());
        Dictionary<string, FanRule> before = fanPlan.Rules.ToDictionary(x => x.Key, x => x.Value.Copy());
        foreach (var x in add) fanPlan.Rules[x.Key] = x.Value;
        bool yes = false;
        try
        {
            string bad = FanProblem(fanPlan, fanSeen, Pc.Brand.Name == "Gigabyte", FanTemps(lastReadings));
            if (bad != "") throw new Exception(bad);
            string list = string.Join("\n", FanRules().OrderBy(k => k).Select(k => "- " + fanPlan.Called(k) + (add.ContainsKey(k) && fanPlan.Rule(k).Pump && !old[k].Pump ? ": looks like a pump (" + lastReadings.Fans[k].Rpm.Value.ToString("0") + " RPM), so always full speed" : (fanPlan.Rule(k).Pump ? " (pump)" : "") + ": " + RuleText(fanPlan, k))));
            string pump = add.Values.Any(r => !r.Pump) ? "\n\nIf one that is not marked here is a pump, choose No, select it and set Pump to Yes first." : "";
            yes = Ask(question + "\n\n" + list + pump + after);
        }
        finally { if (!yes) { fanPlan.Rules.Clear(); foreach (var x in before) fanPlan.Rules[x.Key] = x.Value; } }
        return yes;
    }

    void SetupFans()
    {
        if (lastReadings == null || !fanSeen.Any(k => !k.StartsWith("gpu/"))) throw new Exception(Sys.IsAdmin() ? "No case fans have been found yet. Try again in a few seconds." : "Choose Unlock first. Without it Windows does not let the app see your case fans.");
        if (fanPlan.Unread) FanCheck(); // tells why nothing can be saved
        if (!TryEasy(true, "Set your case fans up like this?", "")) return;
        RulesChanged(false);
    }

    void FanButtons()
    {
        fanTake.Text = fansOn ? "Give the fans back" : "Run the fans from here";
        ((ThemedButton)fanTake).Primary = !fansOn;
        fanAuto.Text = "Start with the app: " + (Prefs.On("fans-auto", false) ? "On" : "Off");
        string k = FanKey();
        for (int i = 0; i < fanModes.Length; i++)
        {
            var b = (ThemedButton)fanModes[i];
            bool on = FanPlan.Modes[i] == fanPlan.Mode;
            b.AccessibleName = "Fan mode " + FanPlan.ModeNames[i] + (on ? ", chosen" : "");
            if (b.Primary != on) { b.Primary = on; b.Invalidate(); }
        }
        fanFollow.Enabled = fanLeast.Enabled = k != null;
        fanBoost.Enabled = k != null && fanPlan.Rule(k).Follows != "bios" && fanPlan.Rule(k).Follows != "fixed";
        fanSetup.Enabled = fanSeen.Any(x => !x.StartsWith("gpu/"));
        fanPump.Enabled = k != null && !k.StartsWith("gpu/");
        fanPump.Text = "Pump: " + (k != null && fanPlan.Rule(k).Pump ? "Yes" : "No");
        fanName.Enabled = k != null;
        fanAll.Enabled = k != null && !k.StartsWith("gpu/") && !fanPlan.Rule(k).Pump;
        fanFind.Enabled = k != null && fansOn && fanKeys.Contains(k);
        fanFixed.Visible = k != null && fanPlan.Rule(k).Follows == "fixed";
        fanTake.Invalidate();
    }

    void FanPicked()
    {
        string k = FanKey();
        fanFilling = true;
        fanFollow.Items.Clear();
        if (k != null)
        {
            FanRule r = fanPlan.Rule(k);
            foreach (FanChoice x in FanChoice.For(k)) { fanFollow.Items.Add(x); if (x.Id == r.Follows) fanFollow.SelectedIndex = fanFollow.Items.Count - 1; }
            fanFixed.Min = fanPlan.Floor(k); fanFixed.Home = r.Pump ? 80 : 50;
            fanFixed.Value = r.Fixed;
            fanLeast.SelectedIndex = Leasts.Count(v => v <= r.Least) - 1;
            fanBoost.SelectedIndex = Math.Max(0, Boosts.Count(v => v <= r.Boost) - 1);
            int i = fanPlan.Curves.FindIndex(c => c.Id == r.Follows.Split('+')[0]);
            if (i >= 0) curvePick.SelectedIndex = i;
        }
        fanFilling = false;
        FanButtons();
        FanLive(lastReadings);
    }

    void FanFollows()
    {
        string k = FanKey();
        var c = fanFollow.SelectedItem as FanChoice;
        if (fanFilling || k == null || c == null) return;
        fanPlan.Rule(k).Follows = c.Id;
        RulesChanged(c.Id == "bios");
    }

    void RulesChanged(bool toBios)
    {
        SaveFans();
        FanPicked();
        if (lastReadings != null) FanRows(lastReadings);
        if (!fansOn) return;
        // A fan that goes back to the BIOS needs everything handed back first, then taken again.
        if (toBios) StopFans("");
        try { FanCheck(); } catch (Exception) { if (fansOn) StopFans("The BIOS and the graphics card run the fans again."); throw; }
        if (!fansOn) StartFans();
        else fanKeys = new HashSet<string>(FanRules());
    }

    void SetFanMode(string mode)
    {
        if (fanPlan.Mode == mode) return;
        fanPlan.Mode = mode;
        SaveFans();
        FanButtons(); // also when chosen by the clock
        fanGraph.Invalidate();
    }

    bool fanNaming;
    void StartNaming()
    {
        if (fanList.SelectedItems.Count == 0) return;
        fanNaming = true;
        fanList.Focus();
        fanList.SelectedItems[0].BeginEdit();
    }

    void NameFan(string key, string name)
    {
        fanPlan.Rename(key, name);
        SaveFans(false);
        if (lastReadings != null) OnWindow(delegate { FanRows(lastReadings); }); // after the list has closed its box
    }

    string[] OtherCaseFans(string key) { return fanSeen.Where(k => k != key && !k.StartsWith("gpu/") && !fanPlan.Rule(k).Pump).OrderBy(k => k).ToArray(); }

    void UseForAll()
    {
        string k = FanKey();
        if (k == null) return;
        string[] others = OtherCaseFans(k);
        if (others.Length == 0) throw new Exception("There are no other case fans.");
        if (!Ask("Let these follow the same as " + fanPlan.Called(k) + "?\n\n" + string.Join("\n", others.Select(x => "- " + fanPlan.Called(x))) + "\n\nIf one of them is a pump, choose No and set Pump to Yes for it first.")) return;
        CopyRule(k, others);
        RulesChanged(fanPlan.Rule(k).Follows == "bios");
    }

    void CopyRule(string from, string[] to) { foreach (string x in to) { fanPlan.Rule(x).Follows = fanPlan.Rule(from).Follows; fanPlan.Rule(x).Fixed = fanPlan.Rule(from).Fixed; fanPlan.Rule(x).Least = fanPlan.Rule(from).Least; fanPlan.Rule(x).Boost = fanPlan.Rule(from).Boost; } }

    // Watches a pump whoever runs it: the BIOS, FanControl or this app. Only one that was seen turning counts.
    string pumpDown = "";
    DateTime pumpTold = DateTime.MinValue;
    readonly HashSet<string> pumpRan = new HashSet<string>();
    readonly Dictionary<string, int> pumpStill = new Dictionary<string, int>();

    void WatchPump(Readings r)
    {
        foreach (string k in fanPlan.Rules.Where(x => x.Value.Pump).Select(x => x.Key))
        {
            FanNow f;
            if (!r.Fans.TryGetValue(k, out f) || f.Rpm == null) continue; // no answer is not the same as no speed
            int n;
            pumpStill.TryGetValue(k, out n);
            if (f.Rpm > 200) pumpRan.Add(k);
            pumpStill[k] = f.Rpm > 200 ? 0 : n + 1;
        }
        string now = string.Join(", ", pumpRan.Where(k => fanPlan.Rule(k).Pump && pumpStill[k] >= 4).Select(k => fanPlan.Called(k)));
        if (now == pumpDown) return;
        pumpDown = now;
        ShowFindings();
        if (now == "" || !alerts || fansOn || DateTime.Now - pumpTold < TimeSpan.FromMinutes(5)) return; // while the app runs the fans it tells this itself
        pumpTold = DateTime.Now;
        FanAlert("Your pump (" + now + ") shows no speed. Stop your game and check it.");
    }

    // The card itself: slow fans while it is hot, or no answer at all.
    readonly CardWatch cardWatch = new CardWatch();
    DateTime cardTold = DateTime.MinValue;

    void WatchCard(Readings r, DateTime now)
    {
        string before = cardWatch.Now;
        cardWatch.Next(r, now, GpuLimit);
        if (cardWatch.Now != before) { cardTold = DateTime.MinValue; ShowFindings(); }
        if (cardWatch.Now == "" || !alerts || Testing || now - cardTold < TimeSpan.FromMinutes(5)) return;
        cardTold = now;
        System.Media.SystemSounds.Exclamation.Play();
        trayPage = tempsTab;
        Tray().Visible = true;
        tray.ShowBalloonTip(10000, cardWatch.Title, cardWatch.Advice, ToolTipIcon.Warning);
    }

    // For the strip on the left.
    string PumpSpeed(Readings r)
    {
        FanNow f = null;
        string k = fanPlan.Rules.Where(x => x.Value.Pump && r.Fans.ContainsKey(x.Key)).Select(x => x.Key).FirstOrDefault();
        return k != null && r.Fans.TryGetValue(k, out f) && f.Rpm > 0 ? "  " + f.Rpm.Value.ToString("0") + " RPM" : "";
    }

    void FlipPump()
    {
        string k = FanKey();
        if (k == null) return;
        FanRule r = fanPlan.Rule(k);
        if (r.Pump && !Ask("Is this really not a pump?\n\nA pump that runs too slowly lets the CPU overheat. The app then only keeps it above " + FanEngine.Lowest + "%.")) return;
        r.Pump = !r.Pump;
        if (r.Pump) r.Fixed = Math.Max(r.Fixed, 80);
        SaveFans();
        FanPicked();
    }

    void FindFan() { string k = FanKey(); if (k != null && fanBrain != null) fanBrain.Full[k] = DateTime.Now.AddSeconds(6); }

    void UsualCurve()
    {
        FanCurve c = fanPlan.Curves[curvePick.SelectedIndex];
        if (!Ask("Put the usual " + c.Name + " curve back?")) return;
        c.Points = FanCurve.Usual().First(x => x.Id == c.Id).Points;
        fanGraph.Show_(c);
        SaveFans();
    }

    // Two programs setting the same fans fight each other, and each remembers the other's speed as normal.
    static string OtherFanTool()
    {
        foreach (string n in new[] { "FanControl", "ArgusMonitor", "SpeedFan", "SIV" })
        {
            Process[] p = Process.GetProcessesByName(n);
            foreach (Process x in p) x.Dispose();
            if (p.Length > 0) return n;
        }
        return "";
    }

    string[] FanRules() { return fanPlan.Rules.Where(r => r.Value.Follows != "bios" && fanSeen.Contains(r.Key)).Select(r => r.Key).ToArray(); }

    // Says why the fans cannot be taken over, if so.
    void FanCheck()
    {
        if (fanPlan.Unread) throw new Exception("Your saved fan curves could not be read, because another program held the file when the app started. Close the app and open it again.");
        string other = OtherFanTool();
        if (other != "") throw new Exception(other + " is running and only one program can run the fans.\n\nClose it from its icon by the clock (right-click, then Exit) and try again. If it starts with Windows, turn that off on the Startup apps page or in its own settings.");
        string bad = FanProblem(fanPlan, fanSeen, Pc.Brand.Name == "Gigabyte", lastReadings == null ? null : FanTemps(lastReadings));
        if (bad != "") throw new Exception(bad);
        if (FansLeftOver()) throw new Exception("Last time the fans were not given back properly. Restart the PC first, so the BIOS has them again.");
    }

    // The note is also there while the app runs the fans itself, which is how it should be.
    bool FansLeftOver() { return !fansOn && File.Exists(FanMarker) && File.ReadAllText(FanMarker).Trim() == Boot(); }

    public static string FanProblem(FanPlan plan, ICollection<string> seen, bool allOrNone, Dictionary<string, float?> temps)
    {
        string[] mine = plan.Rules.Where(r => r.Value.Follows != "bios" && seen.Contains(r.Key)).Select(r => r.Key).ToArray();
        if (temps == null || seen.Count == 0) return "The fans have not been read yet. Try again in a few seconds.";
        if (mine.Length == 0) return "Choose what at least one fan follows first.";
        // Gigabyte boards have one switch for all headers: when the app sets one, the BIOS lets go of the rest as well.
        string[] left = seen.Where(k => !k.StartsWith("gpu/") && plan.Rule(k).Follows == "bios").ToArray();
        if (allOrNone && left.Length > 0 && mine.Any(k => !k.StartsWith("gpu/"))) return "On this board it is all fans or none. Choose what these follow too: " + string.Join(", ", left.Select(k => plan.Called(k))) + ".";
        foreach (string id in mine.SelectMany(k => plan.Rules[k].Follows.Split('+')).Distinct())
        {
            FanCurve c = plan.Curves.FirstOrDefault(x => x.Id == id);
            float? t;
            if (c != null && (!temps.TryGetValue(c.Sensor, out t) || t == null)) return "The " + c.Name + " curve has no temperature to follow. " + (c.Sensor == "water" ? "Pick the water sensor on the Temps page, or choose Set up for me to use the sensors that work." : "Choose Set up for me to use the sensors that work.");
        }
        return "";
    }

    void AskFans()
    {
        const string watch = "\n\nWatch the speeds for the first minutes. When the app closes or hangs, the BIOS and the graphics card take over again.";
        // Nothing chosen yet, or not for every fan on a board that needs that: the app proposes the rest.
        string[] now = FanRules(), left = fanSeen.Where(k => !k.StartsWith("gpu/") && fanPlan.Rule(k).Follows == "bios").ToArray();
        if (lastReadings != null && !fanPlan.Unread && OtherFanTool() == "" && !FansLeftOver() && left.Length > 0 && (now.Length == 0 || Pc.Brand.Name == "Gigabyte" && now.Any(k => !k.StartsWith("gpu/"))))
        {
            if (!TryEasy(false, "Run your fans from the app, set up like this?", watch)) return;
            SaveFans();
            FanPicked();
            FanRows(lastReadings);
            FanCheck();
            StartFans();
            return;
        }
        FanCheck();
        string[] mine = FanRules();
        string list = string.Join("\n", mine.Select(k => "- " + fanPlan.Called(k) + (fanPlan.Rule(k).Pump ? " (pump)" : "") + ": " + FollowText(k)));
        if (!Ask("Run these fans from the app?\n\n" + list + watch)) return;
        StartFans();
    }

    string FollowText(string k) { return RuleText(fanPlan, k); }

    void StartFans()
    {
        if (fansOn || Testing) return;
        Directory.CreateDirectory(UserDir);
        fanBrain = new FanBrain(fanPlan);
        fanKeys = new HashSet<string>(FanRules());
        fanToldStopped = 0;
        var p = new Process { StartInfo = new ProcessStartInfo(Application.ExecutablePath, "--fan-engine \"" + FanMarker + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true }, EnableRaisingEvents = true };
        p.OutputDataReceived += delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) OnWindow(delegate { FanSaid(p, e.Data); }); };
        p.Exited += delegate { OnWindow(delegate { FanGone(p); }); };
        p.Start();
        p.BeginOutputReadLine();
        fanProcess = p;
        fansOn = true;
        fanNote = "";
        FanHistory("Fan control turned on");
        FanButtons();
        if (lastReadings != null) FanTick(lastReadings);
    }

    void OnWindow(Action a) { try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch (InvalidOperationException) { } }
    static void FanHistory(string s) { try { File.AppendAllText(Path.Combine(UserDir, "history.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + s + Environment.NewLine); } catch (Exception) { } }

    void FanSaid(Process from, string s)
    {
        if (from != fanProcess) return;
        if (s == "ok") fanNote = "";
        else if (s == "quiet") fanNote = "The app did not get readings for a while, so the BIOS has the fans for now.";
        else if (s.StartsWith("error ")) fanNote = s.Substring(6);
        else if (s == "stuck") fanNote = "The fans could not be given back. Restart the PC now.";
    }

    // The helper ended without being asked to.
    void FanGone(Process from)
    {
        if (from != fanProcess) return;
        fanProcess = null;
        fansOn = false;
        FanHistory("Fan control stopped by itself");
        if (fanNote == "") fanNote = File.Exists(FanMarker) ? "Fan control stopped without giving the fans back. Restart the PC now." : "Fan control stopped. The BIOS and the graphics card run the fans.";
        FanAlert(fanNote);
        FanButtons();
        FanText();
    }

    void StopFans(string why)
    {
        Process p = fanProcess;
        if (p == null) return;
        fanProcess = null; // from here on its messages are expected
        fansOn = false;
        bool back = false;
        try
        {
            try { p.StandardInput.WriteLine("end"); p.StandardInput.Close(); } catch (Exception) { }
            back = p.WaitForExit(9000) && p.ExitCode != 3;
        }
        catch (InvalidOperationException) { }
        FanHistory("Fan control turned off");
        fanNote = back ? why : "The fans may not have been given back. Restart the PC now.";
        if (!back && !IsDisposed) FanAlert(fanNote);
        if (IsDisposed || Disposing) return;
        FanButtons();
        FanText();
    }

    // Sleep resets the fan chips, so everything is handed back before and taken again after.
    void FanSleep(PowerModes mode)
    {
        if (InvokeRequired) { try { Invoke((Action)delegate { FanSleep(mode); }); } catch (InvalidOperationException) { } return; }
        if (mode == PowerModes.Suspend) { fanResume = fansOn; StopFans("The PC went to sleep."); }
        if (mode != PowerModes.Resume || !fanResume) return;
        fanResume = false;
        var t = new System.Windows.Forms.Timer { Interval = 10000 };
        t.Tick += delegate { t.Dispose(); if (!IsDisposed) FanTry(); };
        t.Start();
    }

    void FanTry() { try { FanCheck(); StartFans(); } catch (Exception ex) { fanNote = "Fan control did not start: " + ex.Message.Replace("\n\n", " "); FanText(); } }

    void FanAlert(string text)
    {
        if (Testing || text == "") return;
        System.Media.SystemSounds.Exclamation.Play();
        trayPage = fansTab;
        Tray().Visible = true;
        tray.ShowBalloonTip(10000, "Fans", text, ToolTipIcon.Warning);
    }

    Dictionary<string, float?> FanTemps(Readings r) { return new Dictionary<string, float?> { { "cpu", r.CpuTemp }, { "gpu", r.GpuTemp }, { "water", Board(r, waterKey) } }; }

    // With every reading: shows the speeds and, when the app runs the fans, sends the new ones.
    void FanTick(Readings r)
    {
        foreach (var f in r.Fans) if (f.Value.Rpm > 0 || f.Key.StartsWith("gpu/")) fanSeen.Add(f.Key);
        fanTicks++;
        bool playing = recorder != null && recorder.Active && Prefs.On("record", true);
        if (playing != fanPlan.Playing) { fanPlan.Playing = playing; if (fansOn && fanBrain != null && fanPlan.GameMode != "") fanBrain.Jump = true; }
        WatchPump(r);
        WatchCard(r, DateTime.Now);
        if (!fansOn && !fanAutoTried && fanTicks > 4 && !Testing && Sys.IsAdmin()) { fanAutoTried = true; if (Prefs.On("fans-auto", false)) FanTry(); }
        if (fansOn)
        {
            string other = fanTicks % 4 == 0 ? OtherFanTool() : "";
            if (other != "") { StopFans(other + " was opened, so the app let go of the fans. After you close " + other + " again, restart the PC once."); FanAlert(fanNote); }
            else
            {
                SendFans(r, true);
                if (fanBrain.Stopped.Count > fanToldStopped) { fanToldStopped = fanBrain.Stopped.Count; FanAlert(string.Join(", ", fanBrain.Stopped.Select(k => fanPlan.Called(k))) + " stopped turning and is now told to run at full speed. Check it."); }
            }
        }
        FanRows(r);
        FanLive(r);
        FanText();
    }

    void FanLive(Readings r)
    {
        if (r == null || fanGraph.Curve == null) return;
        Dictionary<string, float?> t = FanTemps(r);
        fanGraph.Live = t[fanGraph.Curve.Sensor];
        fanGraph.Invalidate();
        string key = FanKey(), note = ModeNote(fanPlan, fanSeen, t), why = key == null ? "Select a fan to see why it runs at its speed." : fanPlan.Called(key) + ": " + Why(fanPlan, key, t, fansOn && fanBrain != null ? fanBrain.Speed(key) : null, fansOn && fanBrain != null && fanBrain.TooHot);
        if (fanModeNote.Text != note) fanModeNote.Text = note;
        if (fanWhy.Text != why) fanWhy.Text = why;
    }

    // What each mode would mean right now, by the fastest case fan.
    static string ModeNote(FanPlan plan, IEnumerable<string> seen, Dictionary<string, float?> temps)
    {
        string[] mine = seen.Where(k => !k.StartsWith("gpu/") && !plan.Rule(k).Pump && plan.Rule(k).Follows != "bios" && plan.Rule(k).Follows != "fixed").ToArray();
        string lost;
        if (mine.Length == 0 || mine.SelectMany(k => plan.Rule(k).Follows.Split('+')).Any(id => temps[plan.Curves.First(c => c.Id == id).Sensor] == null)) return "Quiet and Cool move all curves a little. When it gets hot, every mode goes up to full speed.";
        return "At the temperatures now, your case fans get: " + string.Join(", ", FanPlan.Modes.Take(3).Select((m, i) => FanPlan.ModeNames[i] + " " + mine.Max(k => plan.Want(k, m, c => temps[c.Sensor], out lost, null)).ToString("0") + "%")) + ". When it gets hot, every mode goes up to full speed.";
    }

    static string Why(FanPlan plan, string key, Dictionary<string, float?> temps, int? speed, bool tooHot)
    {
        FanRule r = plan.Rule(key);
        if (r.Follows == "bios") return key.StartsWith("gpu/") ? "the card decides its speed itself." : "the BIOS decides its speed.";
        var words = new List<string>();
        string lost;
        float want = plan.Want(key, plan.ModeNow, c => temps[c.Sensor], out lost, words);
        string s = r.Follows == "fixed" ? "steady at " + want.ToString("0") + "%." : string.Join(", ", words) + ".";
        if (tooHot) return s + " Something is too hot, so it runs at full speed.";
        return speed == null ? s : Math.Abs(speed.Value - want) <= 1 ? s + " It is there now." : s + " It is at " + speed + "% now and " + (speed < want ? "goes up" : "comes down") + " when the change lasts.";
    }

    void FanRows(Readings r)
    {
        if (fanNaming) return; // new text would close the box
        int row = 0, had = fanList.Items.Count;
        foreach (string k in fanSeen.OrderBy(k => k.StartsWith("gpu/")).ThenBy(k => k))
        {
            row++;
            FanNow f;
            if (!r.Fans.TryGetValue(k, out f)) f = new FanNow();
            FanRule rule = fanPlan.Rule(k);
            string[] text = { fanPlan.Called(k) + (rule.Pump ? " (pump)" : ""), f.Rpm == null ? "-" : f.Rpm.Value.ToString("0") + " RPM", f.Percent == null ? (f.Rpm == null ? "-" : "Automatic") : f.Percent.Value.ToString("0") + "%", FollowText(k) };
            ListViewItem i = fanList.Items[k];
            if (i == null) { i = new ListViewItem(text) { Name = k }; Theme.Paint(i); fanList.Items.Insert(row - 1, i); Theme.FillLast(fanList); }
            string tag = fansOn && fanBrain.Stopped.Contains(k) ? "warn" : null;
            for (int n = 0; n < text.Length; n++) if (i.SubItems[n].Text != text[n]) i.SubItems[n].Text = text[n];
            if ((i.Tag as string) != tag) { i.Tag = tag; Theme.Paint(i); }
        }
        if (fanList.Items.Count != had) { FitRows(fanList); FanButtons(); }
        if (fanList.SelectedItems.Count == 0 && fanList.Items.Count > 0) fanList.Items[0].Selected = true;
    }

    void FanText()
    {
        bool bad = fansOn && (fanBrain.TooHot || fanBrain.Stopped.Count > 0 || fanBrain.Lost != "") || pumpDown != "" || fanNote.Contains("Restart the PC");
        string s = fansOn && fanBrain.Stopped.Count > 0 ? string.Join(", ", fanBrain.Stopped.Select(k => fanPlan.Called(k))) + " stopped turning. It is told to run at full speed. Check it."
            : pumpDown != "" ? "Your pump (" + pumpDown + ") shows no speed. Stop your game and check it."
            : fansOn && fanBrain.TooHot ? "Something is too hot, so all fans run at full speed."
            : fansOn && fanBrain.Lost != "" ? "The " + (fanBrain.Lost == "water" ? "water" : fanBrain.Lost.ToUpperInvariant()) + " temperature is missing, so its fans run at full speed."
            : fanNote != "" ? fanNote
            : fansOn && fanPlan.ModeNow != fanPlan.Mode ? "A game is running, so the fans are in " + FanPlan.ModeNames[Array.IndexOf(FanPlan.Modes, fanPlan.ModeNow)] + " mode until it ends."
            : fansOn ? "The app runs your fans. Keep it open, minimized is fine."
            : !Sys.IsAdmin() ? "Only the graphics card's fans show for now. Unlock to see the case fans and the pump."
            : fanSeen.Count == 0 ? "No turning fans found." : "The BIOS and the graphics card run your fans. Choose Run the fans from here to change that: the app shows what it will do first.";
        if (fanStatus.Text != s) fanStatus.Text = s;
        fanStatus.Tag = bad ? "warn" : "accent";
        fanStatus.ForeColor = bad ? Theme.WarnText : Theme.For(fanStatus).A;
    }

    // --fan-engine <marker file>, or for tests: --fan-engine <marker file> <log file> <quiet ms>
    static int FanEngineMain(string[] a)
    {
        var input = new StreamReader(Console.OpenStandardInput());
        var output = new StreamWriter(Console.OpenStandardOutput());
        bool pretend = a.Length == 4;
        return FanEngine.Run(input, output, pretend ? (IFanOutput)new PretendFans(a[2]) : new RealFans(), pretend ? int.Parse(a[3]) : 15000, a[1], Boot());
    }

    static void TestFans(string dir, Action<string, bool> check)
    {
        FanPlan p = FanPlan.Usual(MyBoard);
        FanCurve w = p.Curves[0];
        check("curve between and beyond its points", w.At(10) == 30 && Math.Abs(w.At(38.5f) - 48.5f) < 0.01 && w.At(99) == 100);
        check("a curve that goes down is refused", !w.Read("30:50 40:40") && !w.Read("30:50") && !w.Read("40:30 30:50") && !w.Read("x") && w.Points.Count == 7 && w.Read("30:30 34:35 37:42 40:55 43:70 46:85 50:100"));
        string file = Path.Combine(dir, "fans-test.txt");
        p.Rule("it8696e/0").Follows = "cpu"; p.Curves[2].Read("40:25 90:100"); p.Save(file);
        FanPlan q = FanPlan.Load(file, MyBoard);
        check("fan choices remembered", q.Rule("it8696e/0").Follows == "cpu" && q.Curves[2].Write() == "40:25 90:100" && q.Rule("it87952e/1").Pump && q.Rule("it87952e/1").Fixed == 80);
        check("fan choices of another board ignored", FanPlan.Load(file, "Other").Rules.Count == 0);
        p = FanPlan.Usual(MyBoard);
        var fans = new Dictionary<string, FanNow> { { "it8696e/0", new FanNow { Rpm = 900 } }, { "it87952e/1", new FanNow { Rpm = 3000 } } };
        Func<float?, float?, Dictionary<string, float?>> at = (water, gpu) => new Dictionary<string, float?> { { "water", water }, { "gpu", gpu }, { "cpu", 60 } };
        var b = new FanBrain(p);
        DateTime t = new DateTime(2026, 1, 1);
        Dictionary<string, int> o = null;
        Action<int, float?, float?> run = delegate(int seconds, float? water, float? gpu) { for (int i = 0; i < seconds; i++) { t = t.AddSeconds(1); o = b.Next(at(water, gpu), fans, t); } };
        run(60, 34, 45);
        int calm = o["it8696e/0"];
        check("settles on the curve: " + calm + "%", calm == 35 && o["it87952e/1"] == 80);
        var seen = new List<int>();
        for (int i = 0; i < 60; i++) { run(1, 34 + i % 2, 45 + 4 * (i % 2)); seen.Add(o["it8696e/0"]); }
        check("does not go up and down with every flicker: " + seen.Min() + "-" + seen.Max() + "%", seen.Max() - seen.Min() <= 3);
        int before = o["it8696e/0"]; run(1, 40, 70); int one = o["it8696e/0"]; run(30, 40, 70);
        check("rises in steps to the higher curve: " + before + " " + one + " " + o["it8696e/0"], one - before <= 4 && o["it8696e/0"] == 58);
        run(10, 34, 45); int slow = o["it8696e/0"]; run(60, 34, 45);
        check("waits before it slows down", slow == 58 && o["it8696e/0"] == 35);
        run(1, 51, 45); check("too hot means full speed at once, pump too", b.TooHot && o.Values.All(v => v == 100));
        run(1, 48, 45); check("still full until it is clearly over", b.TooHot); run(1, 46, 45); check("then normal again", !b.TooHot);
        run(60, 34, 45); run(3, null, 45); bool calmYet = o["it8696e/0"] == 35; run(40, null, 45);
        check("a lost sensor means full speed, one gap does not", calmYet && o["it8696e/0"] == 100 && b.Lost == "water");
        run(90, 34, 45); fans["it8696e/0"].Rpm = 0; run(3, 34, 45); bool early = b.Stopped.Count > 0; run(1, 34, 45);
        check("a stopped fan gets full speed", !early && b.Stopped.SequenceEqual(new[] { "it8696e/0" }) && o["it8696e/0"] == 100);
        p.Rule("it87952e/1").Fixed = 10; p.Curves[0].Read("30:0 50:100"); p.Curves[1].Read("40:0 95:100"); b = new FanBrain(p); fans["it8696e/0"].Rpm = 900; run(90, 25, 35);
        check("lowest speeds hold, pump " + o["it87952e/1"] + "%, fan " + o["it8696e/0"] + "%", o["it87952e/1"] == 60 && o["it8696e/0"] == 20);
        var there = new List<string> { "it8696e/0", "it87952e/1" };
        FanPlan other = FanPlan.Usual("Other"); other.Rule("it8696e/0").Follows = "case";
        check("all fans or none on Gigabyte boards", FanProblem(other, there, true, at(34, 45)).Contains("all fans or none") && FanProblem(other, there, false, at(34, 45)) == "" && FanProblem(FanPlan.Usual(MyBoard), there, true, at(34, 45)) == "");
        check("a curve without its sensor is refused", FanProblem(FanPlan.Usual(MyBoard), there, true, at(null, 45)).Contains("water sensor") && FanProblem(new FanPlan(), there, false, at(1, 1)).StartsWith("Choose what"));
        check("nonsense orders are ignored", FanEngine.Parse("set a/0=101") == null && FanEngine.Parse("set a/0") == null && FanEngine.Parse("x") == null && FanEngine.Parse("set a/0=5 gpu/0=5")["a/0"] == 20 && FanEngine.Parse("set gpu/0=5")["gpu/0"] == 30);
        p = FanPlan.Usual(MyBoard);
        p.Mode = "quiet"; float q1 = p.Shift(30), q2 = p.Shift(100); p.Mode = "cool"; float c1 = p.Shift(30), c2 = p.Shift(100); bool up = Enumerable.Range(1, 100).All(v => p.Shift(v) > p.Shift(v - 1) || p.Shift(v) == 100);
        check("quiet and cool differ when calm, not when hot", q1 == 18 && q2 == 100 && c1 == 45 && c2 == 100 && up);
        b = new FanBrain(p); fans["it8696e/0"].Rpm = 900; run(90, 34, 45); int cool = o["it8696e/0"], steady = o["it87952e/1"];
        p.Mode = "full"; run(60, 34, 45);
        check("mode moves curves, full means all: " + cool + "%", cool == 49 && steady == 80 && o.Values.All(v => v == 100));
        p.Mode = "quiet"; run(90, 34, 45); p.Rename("it8696e/0", "  Top  front=1 (pump)"); p.Rename("it8696e/1", ""); p.Save(file); q = FanPlan.Load(file, MyBoard);
        check("mode and names remembered: " + q.Called("it8696e/0"), o["it87952e/1"] == 80 && o["it8696e/0"] == 24 && q.Mode == "quiet" && q.Called("it8696e/0") == "Top front=1" && q.Called("it8696e/1") == "System fan 1");
        Func<string, int> climb = delegate(string react) { p = FanPlan.Usual(MyBoard); p.React = react; b = new FanBrain(p); run(60, 34, 45); run(8, 40, 45); return o["it8696e/0"]; };
        int calmly = climb("calm"), usually = climb("normal"), quickly = climb("quick");
        run(1, 51, 45); bool full = o.Values.All(v => v == 100);
        p.React = "calm"; b = new FanBrain(p); run(5, 34, 45); run(1, 51, 45);
        check("calm, normal, quick: " + calmly + " " + usually + " " + quickly + "%, and all go full when too hot", calmly < usually && usually < quickly && full && o.Values.All(v => v == 100));
        p = FanPlan.Usual(MyBoard); p.React = "calm"; p.Rule("it8696e/0").Least = 45; p.Save(file); q = FanPlan.Load(file, MyBoard); p = q; b = new FanBrain(p); run(60, 34, 45);
        check("own lowest speed holds and is remembered", o["it8696e/0"] == 45 && q.React == "calm" && q.Rule("it8696e/0").Least == 45);
        File.WriteAllLines(file, new[] { "board=" + MyBoard, "fan it8696e/0=water;40;" }); check("fan choices of older versions still read", FanPlan.Load(file, MyBoard).Rule("it8696e/0").Follows == "water" && FanPlan.Load(file, MyBoard).React == "normal");
        // A change by the user counts at once, and reading the same values twice says nothing new.
        p = FanPlan.Usual(MyBoard); b = new FanBrain(p); fans["it8696e/0"].Rpm = 900; run(60, 34, 45);
        p.Mode = "cool"; b.Jump = true; o = b.Next(at(34, 45), fans, t, false); int up1 = o["it8696e/0"];
        p.Mode = "quiet"; b.Jump = true; o = b.Next(at(34, 45), fans, t, false); int down1 = o["it8696e/0"], pumpNow = o["it87952e/1"];
        fans["it8696e/0"].Rpm = 0; for (int i = 0; i < 9; i++) { b.Jump = true; b.Next(at(null, 45), fans, t, false); }
        check("a new mode counts at once: " + up1 + "% and " + down1 + "%, repeats raise no alarm", up1 == 49 && down1 == 24 && pumpNow == 80 && b.Stopped.Count == 0 && b.Lost == "");
        fans["it8696e/0"].Rpm = 900; b.Jump = true; o = b.Next(at(51, 45), fans, t, false); check("too hot still beats a new choice", o.Values.All(v => v == 100));
        p = FanPlan.Usual(MyBoard); p.Rule("it8696e/0").Boost = 20; p.Rule("it8696e/1").Boost = -10; p.React = "own"; new float[] { 1, 45, 12, 3 }.CopyTo(p.Own, 0); p.Save(file); q = FanPlan.Load(file, MyBoard); b = new FanBrain(q);
        fans["it8696e/1"] = new FanNow { Rpm = 900 }; run(60, 34, 45); int more = o["it8696e/0"], less = o["it8696e/1"]; run(5, 40, 45); int soon = o["it8696e/0"]; run(1, 51, 45);
        check("boost and own times remembered and used: " + more + "% " + less + "%, then " + soon + "%", more == 54 && less == 26 && soon >= 67 && q.Times.SequenceEqual(new float[] { 1, 45, 12, 3 }) && o.Values.All(v => v == 100));
        q.GameMode = "cool"; q.Mode = "quiet"; string calmNow = q.ModeNow; q.Playing = true; string inGame = q.ModeNow; q.Save(file); check("another mode while a game runs", calmNow == "quiet" && inGame == "cool" && FanPlan.Load(file, MyBoard).GameMode == "cool" && FanPlan.Load(file, MyBoard).ModeNow == "quiet"); q.Playing = false;
        string lost1; var words1 = new List<string>(); q.Mode = "quiet"; q.Rule("it8696e/0").Least = 60; float told = q.Want("it8696e/0", "quiet", c => at(34, 45)[c.Sensor], out lost1, words1);
        string says = string.Join(", ", words1);
        check("tells why: " + says, told == 60 && says == "Water at 34° asks for 35%, GPU at 45° asks for 30%, the highest counts: 35%, Quiet makes it 24%, its own boost makes it 46%, it never goes below 60%" && Why(q, "gpu/0", at(1, 1), null, false).StartsWith("the card"));
        // The easy setup, on a PC the app knows nothing about.
        q = FanPlan.Usual("Other");
        var headers1 = new[] { "nct/0", "nct/1", "nct/2", "gpu/0" };
        var turning = new Dictionary<string, FanNow> { { "nct/0", new FanNow { Rpm = 900 } }, { "nct/1", new FanNow { Rpm = 2900 } }, { "nct/2", new FanNow() } };
        var easy = q.Easy(headers1, turning, at(null, 45), false);
        check("easy setup without a water sensor", easy.Count == 3 && easy["nct/0"].Follows == "cpu+case" && easy["nct/1"].Pump && easy["nct/1"].Follows == "fixed" && easy["nct/1"].Fixed == 100 && !easy["nct/2"].Pump && q.Easy(headers1, turning, at(34, 45), false)["nct/0"].Follows == "water+case" && q.Easy(headers1, turning, at(34, null), false)["nct/0"].Follows == "water" && q.Easy(headers1, turning, new Dictionary<string, float?>(), false)["nct/0"].Fixed == 60);
        q.Rule("nct/0").Follows = "fixed"; q.Rule("nct/0").Boost = 5; q.Rule("nct/2").Pump = true; q.Rule("nct/2").Follows = "fixed"; q.Rule("nct/2").Fixed = 70; turning["nct/0"].Rpm = 3000;
        easy = q.Easy(headers1, turning, at(34, 45), true);
        check("set up again leaves the pump alone and guesses no new one", easy.Count == 2 && easy["nct/0"].Follows == "water+case" && easy["nct/0"].Boost == 0 && !easy["nct/0"].Pump && !easy.ContainsKey("nct/2") && q.Easy(headers1, turning, at(34, 45), false).Keys.SequenceEqual(new[] { "nct/1" }));
        // The real helper process, with pretend fans.
        string log = Path.Combine(dir, "fan-engine.txt"), mark = Path.Combine(dir, "fan-marker.txt");
        Func<Action<Process>, string> helper = delegate(Action<Process> talk)
        {
            File.Delete(log); File.Delete(mark);
            using (Process h = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--fan-engine \"" + mark + "\" \"" + log + "\" 700") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true }))
            {
                talk(h);
                try { h.StandardInput.Close(); } catch (Exception) { }
                return (h.WaitForExit(9000) ? h.ExitCode.ToString() : "hangs") + " " + (File.Exists(log) ? File.ReadAllText(log).Replace("\n", " ") : "") + (File.Exists(mark) ? "marker" : "");
            }
        };
        bool marked = false;
        string end = helper(delegate(Process h) { h.StandardInput.WriteLine("set a/0=45"); h.StandardOutput.ReadLine(); marked = File.Exists(mark); h.StandardInput.WriteLine("end"); });
        check("helper sets and gives back: " + end, marked && end == "0 a/0=45 restored ");
        end = helper(delegate(Process h) { h.StandardInput.WriteLine("set a/0=45"); h.StandardOutput.ReadLine(); });
        check("app gone, fans given back: " + end, end == "0 a/0=45 restored ");
        string said = "";
        end = helper(delegate(Process h) { h.StandardInput.WriteLine("set a/0=45"); h.StandardOutput.ReadLine(); said = h.StandardOutput.ReadLine(); h.StandardInput.WriteLine("set a/0=50"); h.StandardOutput.ReadLine(); });
        check("app hangs, fans given back, then taken again: " + end, said == "quiet" && end == "0 a/0=45 restored a/0=50 restored ");
        end = helper(delegate(Process h) { h.StandardInput.WriteLine("set bad/0=45"); said = h.StandardOutput.ReadLine(); });
        check("a fan that refuses gives all back: " + end, said == "error refused" && end == "2 bad/0=45 restored ");
    }

    // A full page for pictures: made-up fans, nothing is set.
    void SampleFans(Readings r)
    {
        float[] rpm = { 742, 735, 728, 3010 };
        string[] key = { "it8696e/0", "it8696e/4", "it87952e/0", "it87952e/1" };
        for (int i = 0; i < key.Length; i++) r.Fans[key[i]] = new FanNow { Rpm = rpm[i], Percent = i == 3 ? 80 : 42 };
        r.Board["External #1"] = 36;
        waterKey = "External #1";
        lastReadings = r;
        FanTick(r);
    }
}
