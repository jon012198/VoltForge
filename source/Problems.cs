// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

// What went wrong and when. Windows' own error records are matched with the readings this app saved just before.
// Everything stays on this PC.

class LogRow
{
    public const int Cpu = 0, Gpu = 1, Memory = 2, Water = 3, CpuPower = 4, GpuPower = 5, PinHigh = 6, PinLow = 7, Speed = 8, Volts = 9, GpuLoad = 10, CpuLoad = 11, MemoryUsed = 12, Fan = 13, FanRpm = 14, Count = 15, Old = 13;
    public const string Header = "time,cpu C,gpu C,gpu memory C,water C,cpu W,gpu W,highest pin A,lowest pin A,gpu MHz,gpu V,gpu load %,cpu load %,gpu memory GB,game,gpu fan %,gpu fan RPM";
    public DateTime Time;
    public float?[] Values;
    public string Game = "";

    public static LogRow From(DateTime t, Readings r, float? water, string game)
    {
        return new LogRow
        {
            Time = t,
            Game = game ?? "",
            Values = new[] { r.CpuTemp, r.GpuTemp, r.GpuMemoryTemp, water, r.CpuPower, r.GpuPower, r.Pins == null ? (float?)null : r.Pins.Max(p => p.Amps), r.Pins == null ? (float?)null : r.Pins.Min(p => p.Amps), r.GpuClock, r.GpuVolts, r.GpuLoad, r.CpuLoad, r.GpuMemory, CardWatch.Fan(r, x => x.Percent), CardWatch.Fan(r, x => x.Rpm) }
        };
    }

    // The fans come after the game, so files from before they were logged can still be read and added to.
    public string Line()
    {
        string[] v = Values.Select(x => x == null ? "" : x.Value.ToString("0.###", CultureInfo.InvariantCulture)).ToArray();
        return Time.ToString(BlackBox.Stamp, CultureInfo.InvariantCulture) + "," + string.Join(",", v.Take(Old)) + "," + Regex.Replace(Game, "[,\"]", " ").TrimStart(' ', '=', '+', '-', '@') + "," + string.Join(",", v.Skip(Old));
    }

    public static LogRow Parse(string line)
    {
        string[] p = line.Split(',');
        DateTime t;
        if ((p.Length != Count + 2 && p.Length != Old + 2) || !DateTime.TryParseExact(p[0], BlackBox.Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return null;
        return new LogRow { Time = t, Game = p[Old + 1], Values = p.Skip(1).Take(Old).Concat(p.Length > Old + 2 ? p.Skip(Old + 2) : new[] { "", "" }).Select(x => { float f; return float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : (float?)null; }).ToArray() };
    }
}

// One file of readings per day. Written straight to the drive, so the last line survives a freeze or a power cut.
class BlackBox
{
    public const string Stamp = "yyyy-MM-dd HH:mm:ss";
    public const int KeepDays = 14;
    readonly string folder;
    DateTime last, day;
    public BlackBox(string folder) { this.folder = folder; }

    string FileOf(DateTime d) { return Path.Combine(folder, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv"); }

    public void Add(LogRow r)
    {
        if (r.Time >= last && r.Time - last < TimeSpan.FromSeconds(1.2)) return;
        last = r.Time;
        if (day != r.Time.Date) { Directory.CreateDirectory(folder); Tidy(r.Time); day = r.Time.Date; }
        string f = FileOf(r.Time);
        Append(f, (File.Exists(f) ? "" : LogRow.Header + "\r\n") + r.Line() + "\r\n");
    }

    public static void Append(string file, string text)
    {
        byte[] b = new UTF8Encoding(false).GetBytes(text);
        using (var s = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough)) s.Write(b, 0, b.Length);
    }

    // Removes only this log's own files, by their date names.
    void Tidy(DateTime now)
    {
        foreach (string f in Directory.GetFiles(folder, "*.csv"))
        {
            DateTime d;
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d < now.Date.AddDays(-KeepDays))
                try { File.Delete(f); } catch (Exception) { }
        }
    }

    public List<LogRow> Read(DateTime from, DateTime to)
    {
        var l = new List<LogRow>();
        string a = from.ToString(Stamp, CultureInfo.InvariantCulture), b = to.ToString(Stamp, CultureInfo.InvariantCulture);
        for (DateTime d = from.Date; d <= to.Date; d = d.AddDays(1))
        {
            if (!File.Exists(FileOf(d))) continue;
            using (var s = new FileStream(FileOf(d), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var r = new StreamReader(s))
                for (string line = r.ReadLine(); line != null; line = r.ReadLine())
                {
                    if (line.Length < a.Length || string.CompareOrdinal(line, 0, a, 0, a.Length) < 0 || string.CompareOrdinal(line, 0, b, 0, b.Length) > 0) continue;
                    LogRow x = LogRow.Parse(line);
                    if (x != null) l.Add(x);
                }
        }
        return l;
    }
}

enum Kind { Graphics, Shutdown, BlueScreen, Hardware, Drive, Program, Windows }

class Problem
{
    public DateTime Time;
    public DateTime? Alive; // for a sudden shutdown: Windows was certainly still running here
    public Kind Kind;
    public bool Graphics;   // the graphics card or its driver is involved
    public bool Minor;      // known to be harmless, so it is kept out of the way
    public string Title, Means = "", Raw = "", Fix = "";
    public int Count = 1, Rank;
    public string Key { get { return Kind + Time.ToString("yyyyMMddHHmm") + Title; } }
    public bool Serious { get { return (Kind != Kind.Program && Kind != Kind.Windows) || Graphics; } }
    public string Type { get { return Kind == Kind.BlueScreen ? "Blue screen" : Kind == Kind.Shutdown ? "Sudden stop" : Kind == Kind.Program && Graphics ? "Program, graphics" : Kind.ToString(); } }
}

static class ProblemReader
{
    public static List<Problem> Read(DateTime since)
    {
        string time = "TimeCreated[@SystemTime>='" + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture) + "']";
        Func<string[], string> from = names => "Provider[" + string.Join(" or ", names.Select(n => "@Name='" + n + "'")) + "]";
        var found = new List<Problem>();
        var alive = new List<KeyValuePair<DateTime, DateTime>>();
        Action<string, string, Action<EventRecord>> go = delegate(string log, string q, Action<EventRecord> each)
        {
            using (var r = new EventLogReader(new EventLogQuery(log, PathType.LogName, q)))
                for (EventRecord e = r.ReadEvent(); e != null; e = r.ReadEvent()) using (e) if (e.TimeCreated != null) each(e);
        };
        Action<Problem> add = p => { if (p != null) lock (found) found.Add(p); };
        Task.WaitAll(
            Task.Run(() => go("System", "*[System[" + from(new[] { "nvlddmkm", "amdkmdag", "amdwddmg", "amduw23g", "Display", "Microsoft-Windows-WHEA-Logger", "disk", "stornvme", "storahci" }) + " and (Level=1 or Level=2 or Level=3) and " + time + "]]", e => add(Device(e.TimeCreated.Value, e.ProviderName, e.Id, Text(e))))),
            Task.Run(() => go("System", "*[System[(Level=1 or Level=2) and " + time + "]]", e => add(Other(e)))),
            Task.Run(() => go("System", "*[System[" + from(new[] { "Microsoft-Windows-Kernel-Power" }) + " and (EventID=41) and " + time + "]]", e => add(Stop(e.TimeCreated.Value, e.ToXml())))),
            Task.Run(() => go("System", "*[System[" + from(new[] { "Microsoft-Windows-WER-SystemErrorReporting" }) + " and (EventID=1001) and " + time + "]]", e => add(Blue(e.TimeCreated.Value, Text(e))))),
            Task.Run(() => go("System", "*[System[" + from(new[] { "EventLog" }) + " and (EventID=6008) and " + time + "]]", delegate(EventRecord e)
            {
                DateTime t;
                if (e.Properties.Count > 1 && DateTime.TryParse(Regex.Replace(e.Properties[1].Value + " " + e.Properties[0].Value, "\\p{Cf}", ""), out t)) lock (alive) alive.Add(new KeyValuePair<DateTime, DateTime>(e.TimeCreated.Value, t));
            })),
            Task.Run(() => go("Application", "*[System[" + from(new[] { "Application Error", "Application Hang" }) + " and (EventID=1000 or EventID=1002) and " + time + "]]", e => add(Program_(e.TimeCreated.Value, e.Id, e.Properties.Select(x => Convert.ToString(x.Value)).ToArray())))),
            Task.Run(() => go("Application", "*[System[" + from(new[] { "Windows Error Reporting" }) + " and (EventID=1001) and " + time + "] and EventData[Data='LiveKernelEvent']]", e => add(Report(e.TimeCreated.Value, e.Properties.Select(x => Convert.ToString(x.Value)).ToArray())))));
        foreach (Problem p in found.Where(x => x.Kind == Kind.Shutdown))
            foreach (var a in alive.Where(x => Math.Abs((x.Key - p.Time).TotalMinutes) < 3 && x.Value < p.Time)) p.Alive = a.Value;
        return Tidy(found.Where(x => x.Time >= since).ToList());
    }

    static readonly string[] Known = { "nvlddmkm", "amdkmdag", "amdwddmg", "amduw23g", "Display", "Microsoft-Windows-WHEA-Logger", "disk", "stornvme", "storahci", "Microsoft-Windows-WER-SystemErrorReporting", "EventLog" };

    // Every other error Windows itself wrote down, such as a service that did not start.
    static Problem Other(EventRecord e)
    {
        if (Known.Contains(e.ProviderName) || (e.ProviderName == "Microsoft-Windows-Kernel-Power" && e.Id == 41)) return null;
        string text = null;
        try { text = e.FormatDescription(); } catch (EventLogException) { } // some programs do not supply their text
        return Windows_(e.TimeCreated.Value, e.ProviderName, e.Id, text ?? Text(e));
    }

    public static Problem Windows_(DateTime t, string provider, int id, string text)
    {
        string who = Regex.Replace(provider, "^Microsoft-Windows-", "").Replace("-", " "), line = Regex.Replace(text, "\\s+", " ").Trim();
        string[] k = Known_(provider, id, line);
        if (k != null) return new Problem { Time = t, Kind = Kind.Windows, Minor = k[0] == "minor", Title = k[1], Means = k[2], Fix = k[3], Raw = provider + ", event " + id + ": " + line };
        return new Problem
        {
            Time = t, Kind = Kind.Windows, Title = who + ": " + (line == "" ? "error " + id : line.Length > 110 ? line.Substring(0, 110) + "..." : line),
            Means = "An error from a part of Windows. Most of these are harmless and happen on every PC. It matters if it comes back at the same time as a crash.",
            Raw = provider + ", event " + id + (line == "" ? "" : ": " + line)
        };
    }

    // Common ones in plain words: minor or not, title, what it means, what to do.
    static string[] Known_(string provider, int id, string line)
    {
        string who = provider.Replace("Microsoft-Windows-", "");
        if (who.StartsWith("Windows Firewall") && id == 2042) return new[] { "minor", "Windows Firewall wrote a false alarm", "A known fault in Windows 11 itself. Microsoft says the firewall works as it should.", "Nothing. Microsoft plans to fix it in a Windows update." };
        if (who == "WindowsUpdateClient" && id == 20)
        {
            string what = Regex.Match(line, "0x[0-9A-Fa-f]{8}: (.+?)\\.?$").Groups[1].Value;
            what = Regex.Replace(what, "^[0-9A-Z]{12}-", "");
            if (what == "") what = "an update";
            if (line.Contains("0x80073D02")) return new[] { "minor", "An app update had to wait: " + what, "The app was open while Windows wanted to update it. Windows tries again later.", "Nothing. If it keeps coming back, close the app and choose Get updates in the Microsoft Store." };
            if (line.Contains("0x80240016")) return new[] { "minor", "An update had to wait: " + what, "Another update was being installed, or the PC had to restart first. Windows tries again later.", "Nothing. Restart the PC if Windows Update asks for it." };
            return new[] { "", "An update did not install: " + what, "Windows Update could not install this. It often works the next time.", "Open Windows Update in Settings and choose Check for updates. If it is a driver that works, you can leave it." };
        }
        if (provider == "BTHUSB" && id == 17) return new[] { "", "Bluetooth stopped working", "The Bluetooth adapter failed, so Windows stopped using it. A wrong or missing driver is a common cause.", "1. Look at the Drivers page. If it lists Bluetooth, get the driver there.\n2. Shut the PC down, switch the power supply off for a minute and start again." };
        if (provider == "Service Control Manager" && (id == 7000 || id == 7009 || id == 7011))
        {
            Match m = Regex.Match(line, "^The (.+?) service failed to start");
            string name = m.Success ? Regex.Replace(m.Groups[1].Value, "_?\\{[0-9a-f-]+\\}$", "", RegexOptions.IgnoreCase) : "";
            return new[] { "", name == "" ? "A background program was too slow to start" : name + " did not start", "A helper that runs in the background did not start. It only matters if the program it belongs to does not work.", "Does that program work? Then nothing. Otherwise restart the PC, or reinstall the program." };
        }
        return null;
    }

    static string Text(EventRecord e) { return string.Join(" | ", e.Properties.Select(p => p.Value is byte[] ? "" : Convert.ToString(p.Value).Trim()).Where(x => x != "")); }

    public static Problem Device(DateTime t, string provider, int id, string text)
    {
        var p = new Problem { Time = t, Raw = provider + ", event " + id + (text == "" ? "" : ": " + text) };
        if (provider == "Microsoft-Windows-WHEA-Logger")
        {
            p.Kind = Kind.Hardware;
            bool bus = id == 17, memory = id == 47;
            p.Title = bus ? "Error on a PCIe connection, corrected" : memory ? "Memory error, corrected" : id == 18 ? "Serious hardware error" : id == 19 ? "CPU error, corrected" : "Hardware error";
            p.Means = "The hardware itself reported a mistake. " + (bus ? "PCIe is what connects the graphics card and the drives. One now and then is harmless, a stream of them is not." : memory ? "Memory speed that is too high is the usual cause." : "An undervolt that is too deep, or memory speed that is too high, is a common cause.");
            return p;
        }
        if (provider == "disk" || provider.StartsWith("stor"))
        {
            p.Kind = Kind.Drive;
            p.Title = id == 129 || id == 153 ? "A drive answered too slowly" : "A drive reported an error";
            p.Means = "Windows had trouble reading or writing. Copy your important files, then look at the Storage page.";
            return p;
        }
        p.Kind = Kind.Graphics;
        p.Graphics = true;
        bool reset = provider == "Display" || Regex.IsMatch(text, "\\bTDR\\b|reset", RegexOptions.IgnoreCase);
        p.Title = reset ? "The graphics driver was reset" : (provider == "nvlddmkm" ? "NVIDIA" : provider == "Display" ? "Graphics" : "AMD") + " driver error " + id;
        p.Rank = reset ? 3 : 2;
        p.Means = reset ? "The card took too long to answer, so Windows restarted its driver. The screen goes black for a moment, and a game often closes." : "The graphics driver wrote down an error. The text at the bottom is what it said.";
        return p;
    }

    public static Problem Stop(DateTime t, string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml(xml);
        Func<string, string> get = n => doc.GetElementsByTagName("Data").Cast<XmlElement>().Where(x => x.GetAttribute("Name") == n).Select(x => x.InnerText).FirstOrDefault() ?? "";
        uint code;
        uint.TryParse(get("BugcheckCode"), out code);
        if (code != 0) return Blue(t, "0x" + code.ToString("x8"));
        bool held = get("LongPowerButtonPressDetected") == "true" || (get("PowerButtonTimestamp") != "" && get("PowerButtonTimestamp") != "0");
        return new Problem
        {
            Time = t, Kind = Kind.Shutdown, Title = held ? "The PC was switched off with the power button" : "The PC stopped without shutting down",
            Means = held ? "Windows noticed the power button being held. That usually means the PC was frozen first, so look at what happened just before."
                : "Windows had no time to write down an error. That is a freeze, a reset or lost power. The time in the list is when the PC started again.",
            Raw = "Microsoft-Windows-Kernel-Power, event 41, no blue screen code"
        };
    }

    public static Problem Blue(DateTime t, string text)
    {
        Match m = Regex.Match(text, "0x0*([0-9a-fA-F]+)");
        string code = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "?";
        bool gpu = new[] { "113", "116", "117", "119", "141" }.Contains(code), hardware = code == "124" || code == "9C";
        return new Problem
        {
            Time = t, Kind = Kind.BlueScreen, Graphics = gpu, Rank = 5, Title = "Blue screen, code 0x" + code,
            Means = gpu ? "Windows stopped because the graphics card or its driver failed and could not be restarted." : hardware ? "The hardware reported an error Windows could not recover from. CPU, memory speed, undervolt and power are the usual suspects."
                : "Windows stopped to protect itself. Search the web for \"bug check 0x" + code + "\" to see what this code stands for.",
            Raw = "Stop code " + text
        };
    }

    static readonly Regex GraphicsFile = new Regex("^(nvwgf|nvogl|nvd3d|nvcuda|nvngx|nvgpu|sl\\.|d3d|dxgi|dxcore|dwmcore|amdxc|atidxx|igd|vulkan)", RegexOptions.IgnoreCase);

    public static Problem Program_(DateTime t, int id, string[] d)
    {
        if (d.Length == 0 || d[0] == "") return null;
        string name = Regex.Replace(d[0], "\\.exe$", "", RegexOptions.IgnoreCase), file = id == 1000 && d.Length > 6 ? d[3] : "";
        bool dlss = Regex.IsMatch(file, "^(nvngx|sl\\.)", RegexOptions.IgnoreCase), desk = name.Equals("dwm", StringComparison.OrdinalIgnoreCase);
        return new Problem
        {
            Time = t, Kind = Kind.Program, Graphics = desk || GraphicsFile.IsMatch(file),
            Title = desk ? "The Windows desktop crashed" : name + (id == 1002 ? " stopped responding" : " crashed"),
            Means = desk ? "This is the part of Windows that draws the screen. It often goes down together with the graphics card."
                : dlss ? "It crashed inside NVIDIA's DLSS files. Try the game with DLSS or frame generation off, or on another setting."
                : GraphicsFile.IsMatch(file) ? "It crashed inside a graphics file, " + file + ". Check the game's graphics settings and the graphics driver."
                : id == 1002 ? "It stopped answering and was closed." : "One program crashed" + (file == "" ? "" : ", in " + file) + ". On its own that is usually a bug in the program.",
            Raw = (id == 1002 ? "Application Hang: " : "Application Error: ") + string.Join(" | ", d.Where(x => x.Trim() != ""))
        };
    }

    // A report Windows makes while it keeps running. It is logged many times over, so the time in the report's file name counts.
    public static Problem Report(DateTime t, string[] d)
    {
        if (d.Length < 6 || d[2] != "LiveKernelEvent") return null;
        string code = d[5].ToLowerInvariant();
        Match m = Regex.Match(string.Join(" ", d), "\\\\([A-Za-z0-9]+)-(\\d{8}-\\d{4})[^\\\\]*\\.dmp");
        DateTime made;
        if (m.Success && DateTime.TryParseExact(m.Groups[2].Value, "yyyyMMdd-HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out made)) t = made;
        string[] codes = { "141", "117", "1b8", "1a8", "193", "1b0" };
        bool gpu = codes.Contains(code) || (m.Success && m.Groups[1].Value.StartsWith("WATCHDOG", StringComparison.OrdinalIgnoreCase));
        var p = new Problem { Time = t, Kind = gpu ? Kind.Graphics : Kind.Hardware, Graphics = gpu, Raw = "LiveKernelEvent " + code };
        if (code == "141") { p.Rank = 4; p.Title = "The graphics card stopped responding"; p.Means = "Part of the card hung and Windows had to reset it. A game's settings, the driver, an overclock or undervolt, or the card itself can all do this."; }
        else if (code == "117") { p.Rank = 3; p.Title = "The graphics driver was reset"; p.Means = "The card took too long to answer, so Windows restarted its driver."; }
        else if (code == "1b8" || code == "1a8") { p.Rank = 1; p.Title = "Black screen"; p.Means = "Windows made a black screen report." + (code == "1a8" ? " This kind is made when someone asks for it, for example with Win, Ctrl, Shift and B." : ""); }
        else { p.Title = gpu ? "Graphics problem report, code " + code : "Hardware problem report, code " + code; p.Means = "Windows made a report about " + (gpu ? "the graphics driver" : "a device") + " and kept running. Search the web for \"LiveKernelEvent " + code + "\" to see what this code stands for."; }
        return p;
    }

    // One line per incident: the same thing within a few minutes, and all graphics records of one crash, belong together.
    public static List<Problem> Tidy(List<Problem> all)
    {
        var l = new List<Problem>();
        foreach (Problem p in all.OrderBy(x => x.Time).ThenByDescending(x => x.Rank))
        {
            Problem near = l.LastOrDefault(x => x.Kind == p.Kind && (p.Time - x.Time).TotalMinutes <= (p.Kind == Kind.Graphics ? 2 : p.Kind == Kind.Hardware || p.Kind == Kind.Drive ? 10 : p.Kind == Kind.BlueScreen ? 5 : p.Kind == Kind.Windows ? 720 : 1) && (p.Kind == Kind.Graphics || x.Title == p.Title));
            if (near == null) { l.Add(p); continue; }
            if (p.Rank > near.Rank) { near.Rank = p.Rank; near.Title = p.Title; near.Means = p.Means; }
            near.Count++;
            if (!near.Raw.Split('\n').Contains(p.Raw)) near.Raw += "\n" + p.Raw;
        }
        return l.OrderByDescending(x => x.Time).ToList();
    }
}

// Turns one problem and the readings before it into something to act on.
static class Clues
{
    public static float? Max(List<LogRow> r, int what) { return r.Count == 0 ? null : r.Max(x => x.Values[what]); }

    // The ten minutes that lead up to a problem. After a sudden stop that is the end of the log, not the time of the restart.
    public static List<LogRow> Before(BlackBox box, Problem p)
    {
        if (p.Kind != Kind.Shutdown && p.Kind != Kind.BlueScreen) return box.Read(p.Time.AddMinutes(-10), p.Time.AddSeconds(59));
        DateTime from = p.Alive ?? p.Time.AddMinutes(-30);
        if (from < p.Time.AddHours(-24)) from = p.Time.AddHours(-24);
        List<LogRow> r = box.Read(from.AddMinutes(-10), p.Time);
        if (r.Count == 0 || r.Last().Time < from.AddMinutes(-2)) return new List<LogRow>(); // the app was closed long before
        return r.Where(x => x.Time >= r.Last().Time.AddMinutes(-10)).ToList();
    }

    public static string Explain(Problem p, List<LogRow> rows, string change, List<Problem> all, int cpuLimit, int gpuLimit, int waterLimit, List<LogRow> earlier = null)
    {
        DateTime? silent = Silent(rows);
        bool cooling = false;
        var s = new StringBuilder("WHAT IT MEANS\n" + p.Means + "\n\nCLUES\n");
        if (rows.Count == 0) s.Append("- No readings from before it. The app was not running, or this is from before it kept a log.\n");
        else
        {
            string game = rows.Where(x => x.Game != "").GroupBy(x => x.Game).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault();
            if (game != null) s.Append("- You were playing " + game + ".\n");
            var bad = new List<string>();
            Action<int, string, float> hot = delegate(int what, string name, float limit) { float? v = Max(rows, what); if (v >= limit) bad.Add(name + " reached " + v.Value.ToString("0") + "°, too hot."); };
            hot(LogRow.Gpu, "The GPU", gpuLimit); hot(LogRow.Memory, "The GPU's memory", 95); hot(LogRow.Cpu, "The CPU", cpuLimit); hot(LogRow.Water, "The water", waterLimit);
            if (Max(rows, LogRow.PinHigh) >= PinPanel.Limit) bad.Add("A pin in the GPU power cable carried " + Max(rows, LogRow.PinHigh).Value.ToString("0.0") + " A, over the 9.5 A limit. Check that cable first.");
            else if (rows.Count(x => x.Values[LogRow.PinHigh] >= 3 && x.Values[LogRow.PinLow] < x.Values[LogRow.PinHigh] / 3) >= 3) bad.Add("The GPU power cable was uneven. Turn the PC off and reseat it.");
            var live = rows.Where(x => silent == null || x.Time < silent).ToList(); // a card that is gone keeps repeating its last numbers
            float? fan = Max(live.Where(x => x.Values[LogRow.Gpu] >= gpuLimit - CardWatch.Near).ToList(), LogRow.Fan);
            if (p.Graphics && fan < CardWatch.Slow) { cooling = true; bad.Add("The card's fans ran at only " + fan.Value.ToString("0") + "% while it was hot."); }
            string warmer = p.Graphics ? Warmer(live, earlier) : "";
            if (warmer != "") { cooling = true; bad.Add(warmer + (Max(live, LogRow.Fan) == null ? " Its fan speed was not logged yet at that time." : "")); }
            if (silent != null) s.Append("- The card stopped answering at " + silent.Value.ToString("HH:mm:ss") + ".\n");
            foreach (string b in bad) s.Append("- " + b + "\n");
            if (bad.Count == 0) s.Append("- Temperatures" + (Max(rows, LogRow.PinHigh) == null ? "" : " and the GPU power cable") + " looked normal, so " + (Max(rows, LogRow.PinHigh) == null ? "heat is" : "those are") + " a less likely cause.\n");
            if (Max(rows, LogRow.Cpu) == null) s.Append("- CPU and water were not read. Unlock on the Temps page to include them.\n");
            LogRow e = live.Last();
            Func<int, string, string, string> now = (what, format, unit) => e.Values[what] == null ? "" : e.Values[what].Value.ToString(format) + unit;
            s.Append("- Last reading, " + e.Time.ToString("HH:mm:ss") + ": " + string.Join(", ", new[] { Named("GPU", now(LogRow.Gpu, "0", "°")), now(LogRow.GpuPower, "0", " W"), now(LogRow.Speed, "0", " MHz"), now(LogRow.Volts, "0.000", " V"), Named("card fans", now(LogRow.Fan, "0", "%")), Named("CPU", now(LogRow.Cpu, "0", "°")), Named("water", now(LogRow.Water, "0", "°")), Named("highest pin", now(LogRow.PinHigh, "0.0", " A")) }.Where(x => x != "")) + ".\n");
        }
        if (change != "") s.Append("- Last change before it: " + change + "\n");
        int same = all.Count(x => x.Title == p.Title);
        if (same > 1) s.Append("- The same thing is in the list " + same + " times.\n");
        Problem[] near = all.Where(x => x != p && Math.Abs((x.Time - p.Time).TotalMinutes) <= 10).OrderBy(x => x.Time).ToArray();
        if (near.Length > 0) s.Append("\nAROUND THE SAME TIME\n" + string.Join("", near.Select(x => x.Time.ToString("HH:mm") + "  " + x.Title + "\n")));
        return s.Append("\nWHAT TO TRY\n" + Try(p, cooling, silent != null) + "\n\nWINDOWS SAYS\n" + p.Raw).ToString();
    }

    static string Named(string name, string v) { return v == "" ? "" : name + " " + v; }

    // The first moment the card gave no voltage or memory temperature any more, if that lasted to the end.
    public static DateTime? Silent(List<LogRow> rows)
    {
        int last = rows.FindLastIndex(x => x.Values[LogRow.Volts] != null || x.Values[LogRow.Memory] != null);
        return last < 0 || rows.Count - last < 4 || (rows[rows.Count - 1].Time - rows[last].Time).TotalSeconds < 8 || rows[rows.Count - 1].Values[LogRow.Gpu] == null ? (DateTime?)null : rows[last + 1].Time;
    }

    // The last two minutes against earlier readings at the same power. Hotter at the same power means less cooling.
    public static string Warmer(List<LogRow> live, List<LogRow> earlier)
    {
        if (live.Count == 0 || earlier == null) return "";
        Func<LogRow, bool> both = x => x.Values[LogRow.Gpu] != null && x.Values[LogRow.GpuPower] >= 120;
        LogRow[] end = live.Where(x => both(x) && x.Time >= live[live.Count - 1].Time.AddMinutes(-2)).ToArray();
        if (end.Length < 10) return "";
        float watts = end.Average(x => x.Values[LogRow.GpuPower].Value), now = end.Average(x => x.Values[LogRow.Gpu].Value);
        float[] same = earlier.Where(x => both(x) && Math.Abs(x.Values[LogRow.GpuPower].Value - watts) <= watts * 0.1f).Select(x => x.Values[LogRow.Gpu].Value).OrderBy(x => x).ToArray();
        if (same.Length < 100 || now < same[same.Length / 2] + 10) return "";
        return "The card was " + now.ToString("0") + "° at " + watts.ToString("0") + " W. In the two days before it was usually " + same[same.Length / 2].ToString("0") + "° at that power, so it was cooled less than normal.";
    }

    static string Try(Problem p, bool cooling, bool silent)
    {
        string s = Try(p);
        if (!p.Graphics || (!cooling && !silent)) return s;
        var first = new List<string>();
        if (silent) first.Add("Card still gone? Shut the PC down fully and switch the power supply off for half a minute.");
        if (cooling) first.Add("Find out why the card ran hot. If a program such as FanControl runs its fans, make sure it is open before you play. Heat alone does not prove the cause.");
        int n = 0;
        return string.Join("\n", first.Concat(s.Split('\n').Select(x => Regex.Replace(x, "^\\d+\\. ", ""))).Select(x => ++n + ". " + x));
    }

    static string Try(Problem p)
    {
        if (p.Fix != "") return p.Fix;
        if (p.Kind == Kind.Windows) return "Nothing, unless something does not work. Then search the web for the text at the bottom.";
        if (p.Graphics) return "1. Only in one game? Change its graphics settings first: DLSS, frame generation, ray tracing.\n2. Put the card back to standard on the GPU tuning page.\n3. Started after a driver update? Go back to the one before. Otherwise try the newest.\n4. With the PC off, reseat the GPU power cable.";
        if (p.Kind == Kind.Shutdown) return "1. Cut the power yourself? Then ignore this one.\n2. Look for a graphics problem around the same time. That is then the real cause.\n3. Undo any undervolt, and turn EXPO off as a test.\n4. If it only happens under heavy load, suspect the power supply and its cables.";
        if (p.Kind == Kind.Hardware || p.Kind == Kind.BlueScreen) return "1. Undo any CPU undervolt and GPU tuning.\n2. Turn EXPO off as a test.\n3. Update the BIOS.";
        if (p.Kind == Kind.Drive) return "1. Copy your important files.\n2. Check the drive on the Storage page.\n3. For a drive on a cable, try another cable.";
        return "1. Update or reinstall the program.\n2. Many different programs crashing? Then suspect memory or an undervolt.";
    }
}

class ProblemRow : ListViewItem
{
    public Problem Problem;
    public string Say; // the one line that stands for all minor ones
    public ProblemRow(string[] text) : base(text) { }
}

partial class MainForm
{
    TabPage problemsTab;
    ListView problemList = new ListView();
    RichTextBox problemText = new RichTextBox();
    SessionChart problemChart = new SessionChart { Empty = "No readings from before this one." };
    ComboBox problemPick = new ThemedCombo();
    Label problemStatus;
    BlackBox box;
    List<Problem> problems = new List<Problem>();
    bool problemBusy, problemsRead;
    DateTime problemChecked = DateTime.MinValue, problemSeen;
    Timer problemTimer = new Timer();
    static string LogDir { get { return DataInCloud ? Path.Combine(Home(Environment.SpecialFolder.LocalApplicationData), "log") : Path.Combine(UserDir, "log"); } }
    static string SeenFile { get { return Path.Combine(UserDir, "problems-seen.txt"); } }
    static bool Logging { get { return Prefs.On("log", true); } }

    TabPage ProblemsPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Problem log", out g);
        try { MoveLog(Path.Combine(UserDir, "log"), LogDir); } catch (Exception) { } // tried again next time
        box = new BlackBox(LogDir);
        Add(g, Heading("What went wrong, and what happened just before"), false);
        problemStatus = Text_("Reading Windows' records...");
        problemStatus.Tag = "accent";
        Add(g, problemStatus, false);
        problemList.View = View.Details;
        problemList.FullRowSelect = true;
        problemList.MultiSelect = false;
        problemList.HideSelection = false;
        problemList.Columns.Add("When", Ui.Z(170));
        problemList.Columns.Add("Type", Ui.Z(190));
        problemList.Columns.Add("What happened", Ui.Z(500));
        problemList.SelectedIndexChanged += delegate { ShowProblem(); };
        Add(g, problemList, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 38);
        var both = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        both.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        both.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        both.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        problemText.ReadOnly = true;
        problemText.BorderStyle = BorderStyle.None;
        problemText.Dock = DockStyle.Fill;
        problemText.DetectUrls = false;
        problemText.Margin = new Padding(6, 10, 9, 3);
        both.Controls.Add(problemText, 0, 0);
        both.Controls.Add(problemChart, 1, 0);
        Add(g, both, true);
        g.RowStyles[g.RowCount - 1] = new RowStyle(SizeType.Percent, 62);
        problemPick.DropDownStyle = ComboBoxStyle.DropDownList;
        problemPick.Width = Ui.Z(230);
        problemPick.Margin = new Padding(3, 8, 8, 3);
        problemPick.AccessibleName = "Show";
        problemPick.Items.AddRange(new object[] { "Worth a look", "Everything", "Graphics only", "Important only" });
        problemPick.SelectedIndex = 0;
        problemPick.SelectedIndexChanged += delegate { ListProblems(); };
        Add(g, Row(problemPick, Btn("Crash detective", CompareCrashes, true), Btn("Save report", SaveReport, false), Btn("Check again", delegate { ReadProblems(true); }, false), Btn("Open log folder", delegate { Directory.CreateDirectory(LogDir); Open(LogDir); }, false)), false);
        try
        {
            if (!File.Exists(SeenFile) || !DateTime.TryParse(File.ReadAllText(SeenFile).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out problemSeen)) { problemSeen = DateTime.Now; SaveSeen(); }
        }
        catch (Exception) { problemSeen = DateTime.Now; }
        problemTimer.Interval = 60000;
        problemTimer.Tick += delegate { ReadProblems(false); };
        problemTimer.Start();
        FormClosed += delegate { problemTimer.Stop(); };
        return p;
    }

    void SaveSeen()
    {
        try { Directory.CreateDirectory(UserDir); File.WriteAllText(SeenFile, problemSeen.ToString("o")); } catch (Exception) { }
    }

    // Everything on the first go. After that only the last few minutes, which is quick, and everything again if there is news.
    async void ReadProblems(bool all)
    {
        if (problemBusy) return;
        problemBusy = true;
        all |= !problemsRead;
        DateTime started = DateTime.Now, since = all ? started.AddDays(-30) : problemChecked.AddMinutes(-3);
        try
        {
            List<Problem> found = await Task.Run(() => ProblemReader.Read(since));
            if (IsDisposed) return;
            var known = new HashSet<string>(problems.Select(x => x.Key));
            Problem[] news = found.Where(x => !known.Contains(x.Key)).ToArray();
            problemChecked = started;
            if (!all && news.Length == 0) return;
            if (!all) { found = await Task.Run(() => ProblemReader.Read(started.AddDays(-30))); if (IsDisposed) return; news = found.Where(x => !known.Contains(x.Key)).ToArray(); }
            bool first = !problemsRead;
            problems = found;
            problemsRead = true;
            ListProblems();
            Problem tell = news.FirstOrDefault(x => x.Serious && x.Kind != Kind.Shutdown);
            if (!first && tell != null && alerts && !Testing)
            {
                trayPage = problemsTab;
                Tray().Visible = true;
                tray.ShowBalloonTip(10000, "Problem logged", tell.Title + ". Open the Problem log to see what happened just before.", ToolTipIcon.Warning);
            }
        }
        catch (Exception ex) { if (!IsDisposed) problemStatus.Text = "Windows' records could not be read: " + ex.Message; }
        finally { problemBusy = false; }
    }

    async void CompareCrashes()
    {
        if (!problemsRead) throw new Exception("Wait until the records have been read.");
        if (problemBusy) return;
        problemBusy = true;
        problemChart.Set(null);
        Rich(problemText, "Comparing your crashes with normal play...");
        List<Problem> all = problems;
        string said;
        try { said = await Task.Run(() => Detective.Run(box, all)); }
        catch (Exception ex) { said = "The log could not be read: " + ex.Message; }
        problemBusy = false;
        if (!IsDisposed) Rich(problemText, said);
    }

    void ListProblems()
    {
        string picked = problemList.SelectedItems.Cast<ProblemRow>().Select(x => x.Problem == null ? "" : x.Problem.Key).FirstOrDefault();
        problemList.BeginUpdate();
        problemList.Items.Clear();
        foreach (Problem p in problems.Where(x => problemPick.SelectedIndex == 0 ? !x.Minor : problemPick.SelectedIndex == 1 || (problemPick.SelectedIndex == 2 ? x.Graphics : x.Serious)))
        {
            var i = new ProblemRow(new[] { p.Time.ToString("MMM d, HH:mm"), p.Minor ? "Minor" : p.Type, p.Title + (p.Kind == Kind.Windows && p.Count > 1 ? " (" + p.Count + " times)" : "") }) { Problem = p };
            if (p.Serious) i.Tag = "warn";
            Theme.Paint(i);
            problemList.Items.Add(i);
            if (p.Key == picked) i.Selected = true;
        }
        Problem[] minor = problems.Where(x => x.Minor).ToArray();
        if (problemPick.SelectedIndex == 0 && minor.Length > 0)
        {
            string say = "WHAT IT MEANS\nWindows writes these down as errors, but they are known to be harmless. They are only here so nothing is hidden.\n\nWHICH ONES\n" +
                string.Join("\n", minor.GroupBy(x => x.Title).Select(x => "- " + x.Key + ", " + (x.Sum(y => y.Count) == 1 ? "once" : x.Sum(y => y.Count) + " times") + ". " + x.First().Means)) + "\n\nWHAT TO TRY\nNothing. Choose Everything below to see each one with its time.";
            var i = new ProblemRow(new[] { "Last 30 days", "Minor", Many(minor.Sum(x => x.Count), "harmless Windows message", "harmless Windows messages") }) { Say = say };
            Theme.Paint(i);
            problemList.Items.Add(i);
            if (picked == "") i.Selected = true;
        }
        problemList.EndUpdate();
        Theme.FillLast(problemList);
        if (problemList.SelectedItems.Count == 0 && problemList.Items.Count > 0) problemList.Items[0].Selected = true;
        ShowProblem();
        Func<Func<Problem, bool>, int> n = f => problems.Count(f);
        problemStatus.Text = problems.Count == 0 ? "No problems in the last 30 days." : "Last 30 days: " + string.Join(", ", new[] { Many(n(x => x.Kind == Kind.Graphics), "graphics crash", "graphics crashes"), Many(n(x => x.Kind == Kind.Shutdown), "sudden stop", "sudden stops"),
            Many(n(x => x.Kind == Kind.BlueScreen), "blue screen", "blue screens"), Many(n(x => x.Kind == Kind.Hardware), "hardware error", "hardware errors"), Many(n(x => x.Kind == Kind.Drive), "drive error", "drive errors"), Many(n(x => x.Kind == Kind.Program), "program crash", "program crashes"), Many(n(x => x.Kind == Kind.Windows && !x.Minor), "other Windows error", "other Windows errors") }.Where(x => x != "")) + "." +
            (Logging ? "" : " The readings log is off, see Settings.");
        CountUnseen();
    }

    static string Many(int n, string one, string more) { return n == 0 ? "" : n + " " + (n == 1 ? one : more); }

    // The menu shows how many serious ones are new since the page was last open.
    void CountUnseen()
    {
        if (Tabs.SelectedTab == problemsTab && Visible && WindowState != FormWindowState.Minimized) { problemSeen = DateTime.Now; SaveSeen(); }
        int n = problems.Count(x => x.Serious && x.Time > problemSeen);
        problemsTab.Text = n == 0 ? "Problem log" : "Problem log (" + n + ")";
    }

    string LastChange(DateTime before)
    {
        try
        {
            string f = Path.Combine(UserDir, "history.txt"), last = "";
            DateTime t;
            if (File.Exists(f))
                foreach (string l in File.ReadAllLines(f))
                    if (l.Length > 18 && !l.Contains("First check") && DateTime.TryParseExact(l.Substring(0, 16), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) && t <= before && t > before.AddDays(-14)) last = l;
            return last;
        }
        catch (Exception) { return ""; }
    }

    string Describe(Problem p, List<LogRow> rows)
    {
        var earlier = new List<LogRow>();
        if (p.Graphics && rows.Count > 0) try { earlier = box.Read(rows[0].Time.AddDays(-2), rows[0].Time.AddMinutes(-5)); } catch (Exception) { }
        return Clues.Explain(p, rows, LastChange(p.Time), problems, CpuLimit, GpuLimit, WaterLimit, earlier);
    }

    void ShowProblem()
    {
        ProblemRow i = problemList.SelectedItems.Cast<ProblemRow>().FirstOrDefault();
        if (i == null) { Rich(problemText, problemList.Items.Count == 0 && problemsRead ? "Nothing here. If something crashes, it shows up within a minute." : ""); problemChart.Set(null); return; }
        if (i.Problem == null) { Rich(problemText, i.Say); problemChart.Set(null); return; }
        var rows = new List<LogRow>();
        try { rows = Clues.Before(box, i.Problem); } catch (Exception) { }
        Rich(problemText, Describe(i.Problem, rows));
        problemChart.Set(rows.Count < 2 ? null : ToSession(rows));
    }

    static Session ToSession(List<LogRow> rows)
    {
        var s = new Session { Start = rows[0].Time, Game = "before the problem" };
        foreach (LogRow r in rows)
        {
            float?[] v = r.Values, a = { v[LogRow.Cpu], v[LogRow.Gpu], v[LogRow.Memory], v[LogRow.Water], v[LogRow.CpuPower], v[LogRow.GpuPower], v[LogRow.PinHigh], v[LogRow.Speed], null, null, v[LogRow.GpuLoad], v[LogRow.CpuLoad] };
            s.Seconds.Add((int)(r.Time - s.Start).TotalSeconds);
            s.Average.Add(a);
            s.Highest.Add(a);
        }
        return s;
    }

    static void Rich(RichTextBox t, string text)
    {
        t.Text = text;
        t.SelectAll(); // new text would otherwise copy the heading style
        t.SelectionFont = t.Font;
        t.SelectionColor = Theme.Text;
        foreach (Match h in Regex.Matches(t.Text, "^[A-Z][A-Z ?]+$", RegexOptions.Multiline))
        {
            t.Select(h.Index, h.Length);
            t.SelectionFont = Ui.F("Segoe UI Semibold", 10f);
            t.SelectionColor = Theme.For(t).A;
        }
        t.Select(0, 0);
    }

    // Everything in one text file, to read later or to send to someone who helps. The user's name is left out of paths.
    string Report()
    {
        var s = new StringBuilder(App.Name + " " + About.Version + " problem report, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\n\r\nTHIS PC\r\n");
        foreach (ListViewItem i in info.Items) s.Append(i.Text + ": " + i.SubItems[1].Text + "\r\n");
        s.Append("\r\n" + problemStatus.Text + "\r\n");
        foreach (Problem p in problems.Where(x => !x.Minor))
        {
            var rows = new List<LogRow>();
            try { rows = Clues.Before(box, p); } catch (Exception) { }
            s.Append("\r\n" + new string('=', 70) + "\r\n" + p.Time.ToString("yyyy-MM-dd HH:mm") + "  " + p.Type + ": " + p.Title + "\r\n\r\n" + Describe(p, rows).Replace("\n", "\r\n") + "\r\n");
            if (rows.Count > 0) s.Append("\r\nREADINGS, THE LAST MINUTE\r\n" + LogRow.Header + "\r\n" + string.Join("\r\n", rows.Skip(Math.Max(0, rows.Count - 40)).Select(x => x.Line())) + "\r\n");
        }
        if (problems.Any(x => x.Minor)) s.Append("\r\n" + new string('=', 70) + "\r\nMINOR, KNOWN TO BE HARMLESS\r\n" + string.Join("", problems.Where(x => x.Minor).Select(x => x.Time.ToString("yyyy-MM-dd HH:mm") + "  " + x.Title + (x.Count > 1 ? " (" + x.Count + " times)" : "") + "\r\n")));
        return Hide_(s.ToString());
    }

    public static string Hide_(string s)
    {
        return Regex.Replace(s, "([A-Z]:\\\\Users\\\\)[^\\\\|\\r\\n]+", "$1...", RegexOptions.IgnoreCase);
    }

    void SaveReport()
    {
        if (!problemsRead) throw new Exception("Wait until the records have been read.");
        string dir = Path.Combine(UserDir, "reports"), f = Path.Combine(dir, "problems " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".txt");
        Directory.CreateDirectory(dir);
        File.WriteAllText(f, Report(), Encoding.UTF8);
        Open(f);
    }

    static void TestProblems(string dir, Action<string, bool> check)
    {
        DateTime t = new DateTime(2026, 1, 2, 23, 58, 0);
        Func<string, string, string[]> wer = (code, dump) => new[] { "", "0", "LiveKernelEvent", "Not available", "0", code, "\\\\?\\C:\\WINDOWS\\LiveKernelReports\\WATCHDOG\\" + dump + ".dmp" };
        List<Problem> l = ProblemReader.Tidy(new List<Problem> { ProblemReader.Report(t.AddDays(3), wer("1b8", "WATCHDOG4402-20260102-2359")), ProblemReader.Report(t.AddDays(3), wer("141", "WATCHDOG-20260102-2358")), ProblemReader.Report(t.AddDays(4), wer("141", "WATCHDOG-20260102-2358")),
            ProblemReader.Device(t.AddMinutes(1), "nvlddmkm", 153, "\\Device\\Video3 | Reset TDR occurred on GPUID:100"), ProblemReader.Device(t.AddHours(2), "Microsoft-Windows-WHEA-Logger", 19, "") });
        check("one crash is one line, at the time it happened", l.Count == 2 && l[1].Title == "The graphics card stopped responding" && l[1].Time == t && l[1].Raw.Contains("1b8") && l[1].Raw.Contains("TDR") && l[0].Kind == Kind.Hardware);
        Func<string, string, string> xml = (code, button) => "<Event><EventData><Data Name='BugcheckCode'>" + code + "</Data><Data Name='PowerButtonTimestamp'>" + button + "</Data><Data Name='LongPowerButtonPressDetected'>false</Data></EventData></Event>";
        check("sudden stop, power button and blue screen told apart", ProblemReader.Stop(t, xml("0", "0")).Title.Contains("without shutting down") && ProblemReader.Stop(t, xml("0", "134")).Title.Contains("power button") && ProblemReader.Stop(t, xml("278", "0")).Title.EndsWith("0x116") && ProblemReader.Stop(t, xml("278", "0")).Graphics);
        check("program crashes: DLSS, graphics, other", ProblemReader.Program_(t, 1000, new[] { "game.exe", "1", "2", "nvngx_dlss.dll", "3", "4", "c0000005" }).Means.Contains("DLSS") && ProblemReader.Program_(t, 1000, new[] { "dwm.exe", "1", "2", "dwmcore.dll", "3", "4", "5" }).Graphics && !ProblemReader.Program_(t, 1000, new[] { "a.exe", "1", "2", "ntdll.dll", "3", "4", "5" }).Graphics);
        Problem wall = ProblemReader.Windows_(t, "Microsoft-Windows-Windows Firewall With Advanced Security", 2042, "Config Read Failed"), store = ProblemReader.Windows_(t, "Microsoft-Windows-WindowsUpdateClient", 20, "Installation Failure: Windows failed to install the following update with error 0x80073D02: 9MV0B5HZVK9Z-Microsoft.GamingApp."), update = ProblemReader.Windows_(t, "Microsoft-Windows-WindowsUpdateClient", 20, "Installation Failure: Windows failed to install the following update with error 0x8024200B: NVIDIA Display Driver Update (32.0.16.1088).");
        check("harmless messages told apart: " + store.Title + " / " + update.Title, wall.Minor && store.Minor && store.Title.EndsWith(": Microsoft.GamingApp") && !update.Minor && update.Title.EndsWith("NVIDIA Display Driver Update (32.0.16.1088)"));
        check("failures that matter are never called minor", !ProblemReader.Windows_(t, "BTHUSB", 17, "The local Bluetooth adapter has failed").Minor && !ProblemReader.Windows_(t, "Something new", 5, "x").Minor && ProblemReader.Windows_(t, "Service Control Manager", 7000, "The Steam Client Service service failed to start due to the following error: x").Title == "Steam Client Service did not start");
        string folder = Path.Combine(dir, "box-" + DateTime.Now.Ticks);
        Directory.CreateDirectory(folder);
        foreach (string f in new[] { "2025-12-01.csv", "2025-12-25.csv", "mine.csv" }) File.WriteAllText(Path.Combine(folder, f), "x");
        var b = new BlackBox(folder);
        for (int i = 0; i < 400; i++)
            b.Add(LogRow.From(t.AddMinutes(-10).AddSeconds(i * 1.5), new Readings { GpuTemp = 60 + i / 100f, GpuPower = 300, Pins = Enumerable.Range(0, 6).Select(k => new Pin { Volts = 12, Amps = k == 2 && i > 390 ? 10.1f : 7 }).ToArray() }, 33, "=Game, A"));
        for (int i = 1; i < 60; i++) b.Add(LogRow.From(t.AddSeconds(i * 3), new Readings { GpuTemp = 50 }, null, null));
        check("log keeps two weeks and leaves other files alone", !File.Exists(Path.Combine(folder, "2025-12-01.csv")) && File.Exists(Path.Combine(folder, "2025-12-25.csv")) && File.Exists(Path.Combine(folder, "mine.csv")));
        List<LogRow> all = b.Read(t.AddHours(-1), t.AddHours(1));
        check("readings come back, over midnight too: " + all.Count, all.Count > 440 && all.Count < 480 && all[0].Game == "Game  A" && all[0].Values[LogRow.Water] == 33 && all.Last().Time.Day == 3 && all.Last().Values[LogRow.Cpu] == null);
        List<LogRow> rows = Clues.Before(b, l[1]);
        string said = Clues.Explain(l[1], rows, "2026-01-02 20:00  Graphics card set to x", l, 90, 83, 50);
        check("clues name the game, the cable and the last change", said.Contains("playing Game  A") && said.Contains("10.1 A") && said.Contains("Graphics card set to") && !said.Contains("normal"));
        var stop = new Problem { Time = t.AddHours(1), Alive = t.AddMinutes(-20), Kind = Kind.Shutdown, Title = "x" };
        check("after a sudden stop the end of the log counts", Clues.Before(b, stop).Last().Time > t.AddMinutes(2) && Clues.Before(b, stop)[0].Time >= t.AddMinutes(-8));
        stop.Alive = t.AddMinutes(40);
        check("old readings are not passed off as the last ones", Clues.Before(b, stop).Count == 0);
        DateTime c = t.AddDays(20);
        Func<int, float, float?, float?, LogRow> card = (sec, temp, fan, volts) => { var r = new Readings { GpuTemp = temp, GpuPower = 245, GpuVolts = volts, GpuMemoryTemp = volts == null ? null : (float?)80 }; if (fan != null) r.Fans["gpu/0"] = new FanNow { Percent = fan, Rpm = fan * 20 }; return LogRow.From(c.AddSeconds(sec), r, 35, "Game"); };
        LogRow whole = LogRow.Parse(card(0, 85, 31, 1).Line()), old = LogRow.Parse("2026-01-22 23:58:00,50,85,80,35,60,245,3.4,3.1,2820,1.025,60,20,8,Game");
        check("card fans logged, older files still read", whole.Values[LogRow.Fan] == 31 && whole.Values[LogRow.FanRpm] == 620 && whole.Game == "Game" && old.Values[LogRow.Gpu] == 85 && old.Values[LogRow.Fan] == null && old.Game == "Game" && LogRow.Header.Split(',').Length == card(0, 85, 31, 1).Line().Split(',').Length);
        var hang = new Problem { Time = c, Kind = Kind.Graphics, Graphics = true, Title = "x" };
        List<LogRow> usual = Enumerable.Range(0, 300).Select(i => card(i * 3 - 9000, 66, null, 1)).ToList(), lead = Enumerable.Range(0, 100).Select(i => card(i * 3 - 300, 84, 31, 1)).ToList(), gone = lead.Concat(Enumerable.Range(0, 5).Select(i => card(i * 3, 84, 31, null))).ToList();
        said = Clues.Explain(hang, gone, "", new List<Problem> { hang }, 90, 83, 50, usual);
        check("hot card with slow fans that went silent is explained", said.Contains("stopped answering at " + c.ToString("HH:mm:ss")) && said.Contains("only 31%") && said.Contains("usually 66°") && said.Contains("1. Card still gone?") && said.Contains("2. Find out why") && said.Contains("3. Only in one game?"));
        List<LogRow> cool = Enumerable.Range(0, 100).Select(i => card(i * 3 - 300, 67, 45, 1)).ToList();
        said = Clues.Explain(hang, cool, "", new List<Problem> { hang }, 90, 83, 50, usual);
        check("a cool card is not blamed on its fans", said.Contains("looked normal") && !said.Contains("stopped answering") && said.Contains("1. Only in one game?"));
        var w = new CardWatch();
        Func<int, float, float?, float?, string> see = (sec, temp, fan, volts) => { var r = new Readings { GpuTemp = temp, GpuVolts = volts }; if (fan != null) r.Fans["gpu/0"] = new FanNow { Percent = fan }; w.Next(r, c.AddSeconds(sec), 83); return w.Now; };
        check("slow fans on a hot card: warned after half a minute, not before", see(0, 80, 30, 1) == "" && see(20, 82, 30, 1) == "" && see(31, 82, 30, 1) == "slow" && see(34, 82, 60, 1) == "" && see(80, 60, 0, 1) == "" && see(200, 60, 0, 1) == "" && see(300, 85, null, 1) == "" && see(400, 85, null, 1) == "");
        check("a silent card is noticed, and forgotten when it is back", see(410, 84, 30, null) == "" && see(413, 84, 30, null) == "" && see(416, 84, 30, null) == "lost" && see(419, 60, 30, 1) == "");
        w = new CardWatch(); see(0, 60, null, null); see(3, 60, null, null);
        check("a card that never told its voltage is not called lost", see(6, 60, null, null) == "" && see(9, 60, null, null) == "");
        check("user name kept out of reports", Hide_("a C:\\Users\\Some One\\AppData\\x.exe | b") == "a C:\\Users\\...\\AppData\\x.exe | b");
        File.AppendAllText(Path.Combine(folder, "2026-01-03.csv"), "2026-01-03 00:0");
        check("a line cut off by a crash is skipped", b.Read(t, t.AddHours(1)).Count > 50);
    }

    // For the test pictures: readings that lead up to the newest graphics problem.
    void SampleLog()
    {
        Problem p = problems.FirstOrDefault(x => x.Kind == Kind.Graphics);
        if (p == null) return;
        for (int i = 0; i < 200; i++)
            box.Add(LogRow.From(p.Time.AddSeconds(i * 3 - 600), new Readings { CpuTemp = 66 + 5 * (float)Math.Sin(i / 9.0), GpuTemp = 58 + i / 40f, GpuMemoryTemp = 70, GpuPower = 310, GpuClock = 2820, GpuVolts = 1.01f, GpuLoad = 98, Fans = new Dictionary<string, FanNow> { { "gpu/0", new FanNow { Percent = 52, Rpm = 1300 } } }, Pins = Enumerable.Range(0, 6).Select(k => new Pin { Volts = 12, Amps = 7 + k / 10f }).ToArray() }, 34, "Sample Game"));
    }
}
