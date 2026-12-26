// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

// Lays several crashes side by side and compares the last two minutes before each with normal heavy use.
// It points at what they share. It never claims to know the cause.

class CrashCase
{
    public Problem Problem;
    public List<LogRow> Rows = new List<LogRow>(); // the readings that lead up to it
}

static class Detective
{
    class Trait
    {
        public int What;
        public string Name, Unit, Format;
        public float Small;      // a difference below this says nothing
        public bool LowCounts;   // being lower than usual can be a clue too
        public string High, Low; // what to do about it
    }

    static readonly Trait[] Traits =
    {
        new Trait { What = LogRow.Gpu, Name = "GPU temperature", Unit = "°", Format = "0", Small = 4, High = "Give the card more air or faster fans, and see if the crashes stop." },
        new Trait { What = LogRow.Memory, Name = "GPU memory temperature", Unit = "°", Format = "0", Small = 4, High = "Cool the card better, or put its memory back to standard speed." },
        new Trait { What = LogRow.GpuPower, Name = "GPU power", Unit = " W", Format = "0", Small = 25, High = "Lower the card's power limit on the GPU tuning page and play the same game again." },
        new Trait { What = LogRow.Volts, Name = "GPU voltage", Unit = " V", Format = "0.000", Small = 0.02f, LowCounts = true, High = "Try a small undervolt with a lower top speed.", Low = "If the card is undervolted, give it back some voltage." },
        new Trait { What = LogRow.Speed, Name = "GPU speed", Unit = " MHz", Format = "0", Small = 45, High = "Lower the card's top speed a little on the GPU tuning page." },
        new Trait { What = LogRow.PinHigh, Name = "highest cable pin", Unit = " A", Format = "0.0", Small = 0.6f, High = "Turn the PC off and reseat the GPU power cable." },
        new Trait { What = LogRow.Fan, Name = "GPU fan speed", Unit = "%", Format = "0", Small = 10, LowCounts = true, Low = "The card's fans were slower than usual. Check what controls them." },
        new Trait { What = LogRow.Cpu, Name = "CPU temperature", Unit = "°", Format = "0", Small = 6, High = "Check the CPU cooling." },
        new Trait { What = LogRow.Water, Name = "water temperature", Unit = "°", Format = "0", Small = 4, High = "Check the pump and the radiator fans." },
        new Trait { What = LogRow.MemoryUsed, Name = "GPU memory in use", Unit = " GB", Format = "0.0", Small = 1.5f, High = "Lower the texture quality in the game." }
    };

    // The last two minutes, without the numbers a card keeps repeating after it is gone.
    static List<LogRow> End(CrashCase c)
    {
        DateTime? silent = Clues.Silent(c.Rows);
        List<LogRow> live = c.Rows.Where(x => silent == null || x.Time < silent).ToList();
        return live.Count == 0 ? live : live.Where(x => x.Time >= live[live.Count - 1].Time.AddMinutes(-2)).ToList();
    }

    static float? Mean(IEnumerable<LogRow> rows, int what) { return rows.Average(x => x.Values[what]); }

    static float At(float[] sorted, double part) { return sorted[(int)Math.Round((sorted.Length - 1) * part)]; }

    // Heavy use that did not end in a crash. Rows close to a crash are left out.
    public static List<LogRow> Usual(IEnumerable<LogRow> log, List<Problem> crashes)
    {
        DateTime[] bad = crashes.SelectMany(p => p.Alive == null ? new[] { p.Time } : new[] { p.Time, p.Alive.Value }).ToArray();
        return log.Where(x => (x.Values[LogRow.GpuLoad] >= 60 || x.Values[LogRow.GpuPower] >= 150) && !bad.Any(b => x.Time > b.AddMinutes(-12) && x.Time < b.AddMinutes(12))).ToList();
    }

    public static string Compare(List<CrashCase> cases, List<LogRow> usual, int total)
    {
        var s = new StringBuilder("WHAT THIS IS\nYour crashes laid side by side, compared with the times you played and nothing went wrong. It shows what they share, which is a direction to look in, not proof.\n\nTHE CRASHES\n");
        s.Append("- " + total + (total == 1 ? " crash or sudden stop" : " crashes and sudden stops") + " in the last 30 days. The app has readings from just before " + (cases.Count == 0 ? "none of them" : cases.Count == total ? "all of them" : cases.Count + " of them") + ".\n");
        foreach (CrashCase c in cases)
        {
            List<LogRow> e = End(c);
            var facts = new List<string>();
            foreach (Trait t in new[] { Traits[0], Traits[1], Traits[2], Traits[4], Traits[3] }) { float? v = Mean(e, t.What); if (v != null) facts.Add(v.Value.ToString(t.Format) + t.Unit); }
            s.Append("- " + c.Problem.Time.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture) + ": " + (Game(c.Rows) ?? "no game seen") + ", " + string.Join(", ", facts) + (Clues.Silent(c.Rows) != null ? ", then the card went silent" : "") + "\n");
        }
        if (cases.Count == 0) return s.Append("\nWHAT NOW\nKeep the app open while you play, minimized is fine. After the next crash there is something to compare.").ToString();

        var stand = new List<string>(); var same = new List<string>(); var tips = new List<string>();
        foreach (Trait t in Traits)
        {
            float[] now = cases.Select(c => Mean(End(c), t.What)).Where(v => v != null).Select(v => v.Value).ToArray();
            float[] normal = usual.Select(x => x.Values[t.What]).Where(v => v != null).Select(v => v.Value).OrderBy(v => v).ToArray();
            if (now.Length == 0 || normal.Length < 200) continue;
            float middle = At(normal, 0.5), low = Math.Min(At(normal, 0.1), middle - t.Small), high = Math.Max(At(normal, 0.9), middle + t.Small);
            int above = now.Count(v => v > high), below = now.Count(v => v < low);
            string normally = ", normally " + middle.ToString(t.Format, CultureInfo.InvariantCulture) + t.Unit;
            Func<string> values = () => string.Join(" / ", now.Take(6).Select(v => v.ToString(t.Format, CultureInfo.InvariantCulture))) + t.Unit;
            if (above * 3 >= now.Length * 2 && t.High != null) { stand.Add("Higher than usual in " + above + " of " + now.Length + ": " + t.Name + ", " + values() + normally + "."); tips.Add(t.High); }
            else if (below * 3 >= now.Length * 2 && t.LowCounts) { stand.Add("Lower than usual in " + below + " of " + now.Length + ": " + t.Name + ", " + values() + normally + "."); if (t.Low != null) tips.Add(t.Low); }
            else if (above == 0 && below == 0) same.Add(t.Name);
        }
        string[] games = cases.Select(c => Game(c.Rows)).Where(x => x != null).ToArray();
        IGrouping<string, string> most = games.GroupBy(x => x).OrderByDescending(x => x.Count()).FirstOrDefault();
        int silent = cases.Count(c => Clues.Silent(c.Rows) != null);
        s.Append("\nWHAT THEY SHARE\n");
        if (most != null && cases.Count > 1 && most.Count() * 3 >= cases.Count * 2)
        {
            int played = usual.Count(x => x.Game == most.Key), any = usual.Count(x => x.Game != "");
            bool mainly = any > 200 && played * 10 >= any * 8;
            s.Append("- " + most.Count() + " of " + cases.Count + " happened in " + most.Key + "." + (mainly ? " You also play it the most, so that alone says little." : " You play other things too, so its settings are worth a look.") + "\n");
            if (!mainly) tips.Insert(0, "In " + most.Key + ", turn off DLSS frame generation and ray tracing as a test.");
        }
        if (silent > 0) s.Append("- In " + silent + " of " + cases.Count + " the card stopped answering completely. That points to the card, its power or its slot, more than to a game.\n");
        foreach (string x in stand) s.Append("- " + x + "\n");
        if (stand.Count == 0 && silent == 0 && (most == null || cases.Count == 1)) s.Append(usual.Count < 200 ? "- There is not enough normal play in the log yet to compare with. Keep the app open while you play.\n" : "- Nothing in the readings stands out.\n");
        if (same.Count > 0) s.Append("\nLESS LIKELY\n- Same as in normal play: " + string.Join(", ", same) + ".\n");
        s.Append("\nHOW SURE IS THIS\n" + (cases.Count == 1 ? "One crash is a single case, so treat this as a first hint." : cases.Count < 4 ? "A few crashes give a hint, not more." : "Several crashes, so a clear difference here means something. It is still not proof.") +
            (cases.All(c => c.Rows.All(x => x.Values[LogRow.Cpu] == null)) ? " CPU and water were not read. Unlock on the Temps page to include them." : ""));
        if (silent > 0) tips.Add("Test the card without the riser cable or in another slot, if you can.");
        if (tips.Count == 0) tips.Add("Look at things the app cannot measure: the driver version, the power supply and the riser cable.");
        int n = 0;
        s.Append("\n\nWHAT TO TRY, ONE AT A TIME\n" + string.Join("\n", tips.Distinct().Take(5).Select(x => ++n + ". " + x)));
        return s.ToString();
    }

    static string Game(List<LogRow> rows) { return rows.Where(x => x.Game != "").GroupBy(x => x.Game).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault(); }

    // A graphics crash and the sudden stop that follows it are one event.
    public static List<Problem> Crashes(List<Problem> all)
    {
        var l = new List<Problem>();
        foreach (Problem p in all.Where(x => x.Kind == Kind.Graphics || x.Kind == Kind.Shutdown || x.Kind == Kind.BlueScreen).OrderBy(x => x.Kind == Kind.Graphics ? 0 : 1).ThenBy(x => x.Time))
            if (!l.Any(x => Math.Abs((x.Time - p.Time).TotalMinutes) < 15 || (p.Alive != null && Math.Abs((x.Time - p.Alive.Value).TotalMinutes) < 15))) l.Add(p);
        return l.OrderByDescending(x => x.Time).ToList();
    }

    public static string Run(BlackBox box, List<Problem> all)
    {
        List<Problem> crashes = Crashes(all);
        List<CrashCase> cases = crashes.Select(p => new CrashCase { Problem = p, Rows = Clues.Before(box, p) }).Where(c => End(c).Count >= 10).ToList();
        return Compare(cases, Usual(box.Read(DateTime.Now.AddDays(-BlackBox.KeepDays), DateTime.Now), crashes), crashes.Count);
    }

    public static void Test(Action<string, bool> check)
    {
        DateTime t = new DateTime(2026, 2, 1, 20, 0, 0);
        Func<DateTime, float, float, float, string, LogRow> row = delegate(DateTime at, float temp, float memory, float fan, string game)
        {
            var r = new Readings { GpuTemp = temp, GpuMemoryTemp = memory, GpuPower = 300, GpuVolts = 1, GpuClock = 2800, GpuLoad = 98 };
            r.Fans["gpu/0"] = new FanNow { Percent = fan };
            return LogRow.From(at, r, 34, game);
        };
        List<LogRow> usual = Enumerable.Range(0, 600).Select(i => row(t.AddSeconds(i * 3), 64 + i % 3, 74 + i % 3, 55, i % 2 == 0 ? "Game A" : "Game B")).ToList();
        Func<int, float, string, CrashCase> crash = (day, memory, game) => new CrashCase { Problem = new Problem { Time = t.AddDays(day), Kind = Kind.Graphics, Graphics = true, Title = "x" }, Rows = Enumerable.Range(0, 100).Select(i => row(t.AddDays(day).AddSeconds(i * 3 - 300), 65, memory, 55, game)).ToList() };
        string hot = Compare(new List<CrashCase> { crash(1, 92, "Game A"), crash(2, 94, "Game A"), crash(3, 91, "Game A"), crash(4, 75, "Game B") }, usual, 5);
        check("crash detective finds what the crashes share", hot.Contains("Higher than usual in 3 of 4: GPU memory temperature") && hot.Contains("normally 75°") && hot.Contains("3 of 4 happened in Game A") && hot.Contains("readings from just before 4 of them"));
        check("and what they do not share", hot.Contains("Same as in normal play: GPU temperature") && !hot.Contains("Higher than usual in 1") && hot.Contains("not proof"));
        string calm = Compare(new List<CrashCase> { crash(1, 75, "Game A") }, usual, 1);
        check("nothing is made up when nothing stands out", calm.Contains("Nothing in the readings stands out") && calm.Contains("One crash is a single case"));
        check("no readings, no guesses", !Compare(new List<CrashCase>(), usual, 3).Contains("WHAT THEY SHARE"));
        var a = new Problem { Time = t, Kind = Kind.Graphics }; var b = new Problem { Time = t.AddMinutes(9), Kind = Kind.Shutdown }; var c = new Problem { Time = t.AddHours(9), Alive = t.AddMinutes(3), Kind = Kind.Shutdown }; var d = new Problem { Time = t.AddDays(1), Kind = Kind.Program };
        check("a crash and the restart after it count once", Crashes(new List<Problem> { a, b, c, d }).Count == 1);
        check("time around a crash is not called normal", Usual(usual, new List<Problem> { new Problem { Time = t.AddMinutes(15) } }).Count < 200);
    }
}
