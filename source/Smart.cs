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
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

// One value a drive keeps about itself, with everything there is to say about it.
class SmartValue
{
    public string Id = "-";          // as CrystalDiskInfo numbers it
    public string Name, Value, Short, Official = "", Raw = "";
    public string What = "", Normal = "", Worry = "";
    public bool Fine = true;

    public string Explain()
    {
        return "WHAT IT IS\n" + What + "\n\nWHAT IS NORMAL\n" + Normal + "\n\nWHEN TO WORRY\n" + Worry
            + "\n\nTECHNICAL\n" + (Id == "-" ? "No ID: worked out by this app, or an extra that has no number" : "ID " + Id) + (Official == "" ? "" : "\nOfficial name: " + Official) + (Raw == "" ? "" : "\n" + Raw);
    }
}

// One line of a SATA drive's own table.
class SataValue
{
    public int Id, Now, Worst, Limit;
    public long Raw;                 // all six bytes
    public long Count { get { return Raw & 0xffffffff; } } // some makers keep other things in the upper part
}

// SMART: what a drive keeps about its own health. This only reads.
// NVMe drives answer without administrator rights. SATA drives need them.
class Smart
{
    public bool Nvme;
    public int Warn;                 // NVMe warning bits: 1 spare, 2 heat, 4 unreliable, 8 read only, 16 backup power
    public int? Temp, Spare, SpareLimit, Used, WarnMinutes, CriticalMinutes;
    public int? WarnTemp, CriticalTemp; // the drive's own limits
    public int[] Sensors = new int[0];
    public double? Written, Read;    // bytes
    public long? Hours, Starts, Sudden, Errors, Moved, Cable, ReadCommands, WriteCommands, Busy, LogEntries, SlowCount, SlowSeconds;
    public List<SataValue> Sata = new List<SataValue>();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int got, IntPtr overlapped);

    // One page from an NVMe drive, through Windows' own question for it. The handle has no read or write rights at all.
    // Kind 2 is a log page (number 2 is the health one), kind 1 is how the drive describes itself.
    static byte[] Page(string disk, int kind, int number, int size)
    {
        using (SafeFileHandle h = CreateFileW("\\\\.\\PhysicalDrive" + disk, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (h.IsInvalid) return null;
            var ask = new byte[48 + size];
            int at = 0, got;
            foreach (int x in new[] { kind == 1 ? 49 : 50, 0, 3, kind, number, 0, 40, size }) { BitConverter.GetBytes(x).CopyTo(ask, at); at += 4; }
            var answer = new byte[48 + size];
            if (!DeviceIoControl(h, 0x2D1400, ask, ask.Length, answer, answer.Length, out got, IntPtr.Zero) || got < 48 + size) return null;
            return answer.Skip(48).ToArray();
        }
    }

    // The hottest NVMe drive, for the live readings. Quick, and it does not wake a hard drive.
    public static float? Hottest()
    {
        float? most = null;
        for (int i = 0; i < 8; i++)
        {
            byte[] page = Page(i.ToString(), 2, 2, 512);
            int? t = page == null ? null : Celsius(BitConverter.ToUInt16(page, 1));
            if (t > 0 && t < 125) most = Math.Max(most ?? 0, t.Value);
        }
        return most;
    }

    static int? Celsius(int kelvin) { return kelvin > 0 ? kelvin - 273 : (int?)null; }

    // "Self" is how the drive describes itself, or null.
    public static Smart FromNvme(byte[] b, byte[] self)
    {
        Func<int, long> n = i => (long)Math.Min(BitConverter.ToUInt64(b, i), long.MaxValue);
        int kelvin = BitConverter.ToUInt16(b, 1);
        if (kelvin == 0 && n(128) == 0) return null; // an empty page
        Func<int, int> small = i => (int)Math.Min(int.MaxValue, BitConverter.ToUInt32(b, i));
        return new Smart
        {
            Nvme = true, Warn = b[0], Temp = Celsius(kelvin), Spare = b[3], SpareLimit = b[4], Used = b[5],
            Read = n(32) * 512000.0, Written = n(48) * 512000.0, ReadCommands = n(64), WriteCommands = n(80), Busy = n(96),
            Starts = n(112), Hours = n(128), Sudden = n(144), Errors = n(160), LogEntries = n(176),
            WarnMinutes = small(192), CriticalMinutes = small(196),
            Sensors = Enumerable.Range(0, 8).Select(i => (int)BitConverter.ToUInt16(b, 200 + 2 * i)).Where(x => x > 0).Select(x => x - 273).ToArray(),
            SlowCount = (long)small(216) + small(220), SlowSeconds = (long)small(224) + small(228),
            WarnTemp = self == null ? null : Celsius(BitConverter.ToUInt16(self, 266)), CriticalTemp = self == null ? null : Celsius(BitConverter.ToUInt16(self, 268))
        };
    }

    // The table of a SATA drive: from byte 2 on, 12 bytes each. The limits come in a table of their own.
    public static Smart FromSata(byte[] b, byte[] limits)
    {
        var l = new List<SataValue>();
        for (int i = 2; i + 12 <= b.Length && i < 362; i += 12)
            if (b[i] != 0) l.Add(new SataValue { Id = b[i], Now = b[i + 3], Worst = b[i + 4], Raw = BitConverter.ToUInt32(b, i + 5) + ((long)BitConverter.ToUInt16(b, i + 9) << 32) });
        if (l.Count == 0) return null;
        for (int i = 2; limits != null && i + 12 <= limits.Length && i < 362; i += 12)
            foreach (SataValue v in l) if (v.Id == limits[i]) v.Limit = limits[i + 1];
        Func<int, long?> n = id => l.Where(x => x.Id == id).Select(x => (long?)x.Count).FirstOrDefault();
        long? heat = n(194) ?? n(190);
        return new Smart
        {
            Sata = l, Temp = heat == null || (heat & 0xff) == 0 ? (int?)null : (int)(heat & 0xff), Hours = n(9), Starts = n(12), Moved = n(5), Cable = n(199),
            Errors = n(197) == null && n(198) == null ? (long?)null : Math.Max(n(197) ?? 0, n(198) ?? 0)
        };
    }

    static byte[] SataTable(string name, string device)
    {
        var row = Sys.Wmi("root\\wmi", "SELECT InstanceName, VendorSpecific FROM " + name).FirstOrDefault(x => Convert.ToString(x["InstanceName"]).StartsWith(device, StringComparison.OrdinalIgnoreCase));
        return row == null ? null : row["VendorSpecific"] as byte[];
    }

    // Null when the drive keeps it to itself, which is usual on USB.
    public static Smart Of(string disk, string device)
    {
        byte[] page = Page(disk, 2, 2, 512);
        Smart s = page == null ? null : FromNvme(page, Page(disk, 1, 1, 4096));
        if (s != null || !Sys.IsAdmin() || string.IsNullOrEmpty(device)) return s;
        byte[] table = SataTable("MSStorageDriver_ATAPISmartData", device);
        return table == null ? null : FromSata(table, SataTable("MSStorageDriver_FailurePredictThresholds", device));
    }

    // A SATA value at or below the maker's limit means the drive itself expects to fail.
    static bool Below(SataValue v) { return v.Limit > 0 && v.Limit < 254 && v.Now > 0 && v.Now <= v.Limit; }
    static readonly int[] Vital = { 1, 3, 5, 7, 10, 184, 187, 196, 197, 198, 231, 232, 233, 177, 173, 202 };

    public bool Failing { get { return (Warn & (1 | 4 | 8)) != 0 || (Spare != null && Spare < SpareLimit) || Sata.Any(x => Below(x) && Vital.Contains(x.Id)); } }
    public bool Damaged { get { return Errors > 0 || Moved >= 10; } }
    // Five degrees before the drive's own limit, which is where it starts to slow down.
    int HotFrom { get { return !Nvme ? 60 : WarnTemp > 50 ? WarnTemp.Value - 5 : 75; } }
    public bool Hot { get { return (Warn & 2) != 0 || Temp >= HotFrom; } }
    public State Now { get { return Failing ? State.Hot : Damaged || Hot || Used >= 90 ? State.Warm : State.Good; } }

    static string Size(double bytes) { return bytes >= 1e12 ? (bytes / 1e12).ToString("0.0") + " TB" : bytes >= 1e9 ? (bytes / 1e9).ToString("0") + " GB" : bytes >= 1e6 ? (bytes / 1e6).ToString("0") + " MB" : (bytes / 1e3).ToString("0") + " KB"; }
    static string N(long? n) { return n.Value.ToString("N0"); }

    // Years of being switched on that are left at the pace so far, or null when it is too early to tell.
    public double? Left { get { return Used >= 2 && Used < 100 && Hours > 1000 ? (100.0 - Used) / Used * Hours / 8766.0 : null; } }

    public static string Years(double y) { return y > 20 ? "More than 20 years" : y < 1 ? "Less than a year" : "About " + y.ToString("0") + (Math.Round(y) == 1 ? " year" : " years"); }

    // One plain sentence for the whole drive.
    public string Verdict()
    {
        if ((Warn & 8) != 0) return "The drive has locked itself so nothing can be saved any more. Copy your files off it now and replace it.";
        if (Failing) return "The drive itself says it is failing. Copy your important files off it now and replace it.";
        if (Damaged) return "The drive has damaged spots. Copy your important files now, and look here again in a week. If the number grows, replace it.";
        if (Used >= 90) return "The drive is close to the wear its maker planned for. It often runs on for a long time, but keep a copy of your files.";
        if (Hot) return "The drive is too hot and slows itself down. Check its heatsink and the air around it.";
        return "Healthy. No damage, no warnings" + (Used != null ? ", and " + (100 - Used) + "% of its planned life is left." : ".");
    }

    public string Flags()
    {
        var l = new List<string>();
        if ((Warn & 1) != 0) l.Add("spare room is low");
        if ((Warn & 2) != 0) l.Add("temperature out of range");
        if ((Warn & 4) != 0) l.Add("no longer reliable");
        if ((Warn & 8) != 0) l.Add("locked, read only");
        if ((Warn & 16) != 0) l.Add("backup power failed");
        if (l.Count == 0 && Warn != 0) l.Add("code " + Warn);
        return l.Count == 0 ? "None" : char.ToUpper(l[0][0]) + string.Join(", ", l).Substring(1);
    }

    public List<SmartValue> Values() { return Nvme ? NvmeValues() : SataValues(); }

    static string Bytes(int from, int to) { return "Where: NVMe health page 02h, " + (from == to ? "byte " + from : "bytes " + from + " to " + to); }

    List<SmartValue> NvmeValues()
    {
        var l = new List<SmartValue>();
        l.Add(new SmartValue
        {
            Id = "01", Name = "Warning flags", Value = Flags(), Short = "The drive's own alarm. Must be None", Fine = Warn == 0, Official = "Critical Warning", Raw = Bytes(0, 0) + "\nRaw value: 0x" + Warn.ToString("X2") + ". Bits: 0 spare room low, 1 temperature, 2 no longer reliable, 3 read only, 4 backup power failed",
            What = "Five alarms the drive can raise itself: too little spare room, temperature out of range, no longer reliable, locked to read only, and backup power failed. The last one only exists in server drives.",
            Normal = "None, for the whole life of the drive.",
            Worry = "Always, except for temperature. For any other flag, copy your files off the drive the same day. A locked drive can still be read, but nothing can be saved on it any more."
        });
        l.Add(new SmartValue
        {
            Id = "0E", Name = "Damaged data", Value = N(Errors), Short = "Must be 0. Anything else means files can get lost", Fine = Errors == 0, Official = "Media and Data Integrity Errors", Raw = Bytes(160, 175),
            What = "How often the drive read something back, found it was wrong, and could not repair it with its own error correction. That piece of a file was lost at that moment.",
            Normal = "0. The drive repairs small errors all the time, and those are not counted here.",
            Worry = "At 1 or more. Copy your important files, then look again after a week. If it stays the same, it was one bad spot. If it grows, replace the drive. On SATA drives the closest IDs are C5 (197), C6 (198) and BB (187)."
        });
        l.Add(new SmartValue
        {
            Id = "0F", Name = "Error log entries", Value = N(LogEntries), Short = LogEntries == 0 ? "The drive never had to complain" : "Often harmless. Only a fast growing number matters", Official = "Number of Error Information Log Entries", Raw = Bytes(176, 191),
            What = "How many times the drive wrote something in its error log. That can be a real error, but also a program asking for something this drive does not know.",
            Normal = "0, or a number that slowly grows. On many drives monitoring programs and every start of the PC add to it.",
            Worry = "When it grows by hundreds a day, or together with Damaged data (0E). Alone it says nothing about your files."
        });
        l.Add(new SmartValue
        {
            Id = "05", Name = "Life used", Value = Used + "%", Short = "The drive's own estimate. At 100% the planned life is over, but it does not stop", Fine = Used < 90, Official = "Percentage Used", Raw = Bytes(5, 5) + ". Can go up to 255%" + (Used >= 5 && Written > 0 ? "\nAt this rate 100% comes at about " + Size(Written.Value / Used.Value * 100) + " written" : ""),
            What = "How much of the wear the maker planned for has been used. Memory cells wear a little each time something is written.",
            Normal = "A few percent a year for a gaming PC.",
            Worry = "From 90% on, plan a new drive. It will not stop at 100%, and many run far beyond it, but the warranty for wear ends there. Also look closer when it jumps by several percent in a month."
        });
        if (Left != null) l.Add(new SmartValue
        {
            Name = "Life left at this pace", Value = Years(Left.Value), Short = "Time switched on. Other parts of a drive can still fail earlier", Raw = "Worked out from Life used (05) and Hours switched on (0C)",
            What = "How long the drive can go on if you keep writing as much as you did so far. Counted in time switched on, so for a PC that is off at night it takes longer.",
            Normal = "Many years. Wear is rarely what ends a drive in a home PC.",
            Worry = "Below 2 years. Whatever it says, keep a copy of what you cannot lose: electronics can fail without any warning."
        });
        l.Add(new SmartValue
        {
            Id = "03", Name = "Spare room", Value = Spare + "%", Short = "Used to replace worn spots", Fine = Spare > SpareLimit + 10, Official = "Available Spare", Raw = Bytes(3, 3),
            What = "Every SSD has extra memory you cannot see. When a spot wears out, a spare one takes its place. This shows how much of that is left.",
            Normal = "100% for years.",
            Worry = "When it starts to drop, because then spots are really failing. Below the limit in the next row the drive must be replaced."
        });
        l.Add(new SmartValue
        {
            Id = "04", Name = "Spare room limit", Value = SpareLimit + "%", Short = "Set by the maker. It never changes", Official = "Available Spare Threshold", Raw = Bytes(4, 4),
            What = "The point where the maker says there is too little spare room left. Below it the drive raises its warning flag (01).",
            Normal = "Often 5% or 10%.",
            Worry = "Never about this number itself. Compare it with Spare room (03)."
        });
        if (Temp != null) l.Add(new SmartValue
        {
            Id = "02", Name = "Temperature", Value = Temp + "°", Short = WarnTemp > 50 ? "The drive slows down from " + WarnTemp + "°" : "Up to 70° is normal while it works hard", Fine = !Hot, Official = "Composite Temperature", Raw = Bytes(1, 2) + "\nRaw value: " + (Temp + 273) + " kelvin",
            What = "The one temperature the drive wants you to look at. It is made up from the sensors inside, so it is not exactly any one of them.",
            Normal = "35 to 55° when it has little to do, and up to 70° during a big download or copy.",
            Worry = "When it is above " + (HotFrom - 5) + "° for a long time. The drive then slows itself down to stay safe. Check that its heatsink touches it, that the plastic film was removed, and that air can reach it."
        });
        for (int i = 0; i < Sensors.Length; i++) l.Add(new SmartValue
        {
            Name = "Sensor " + (i + 1), Value = Sensors[i] + "°", Short = "One spot inside the drive", Official = "Temperature Sensor " + (i + 1), Raw = Bytes(200 + 2 * i, 201 + 2 * i),
            What = "A single sensor. The maker does not have to say where it sits. Usually one is near the memory and one is in the controller, the chip that does the work.",
            Normal = "The controller often runs 5 to 20° hotter than the memory.",
            Worry = "Look at Temperature (02) instead. One hot sensor alone is no problem."
        });
        if (WarnTemp != null) l.Add(new SmartValue
        {
            Name = "The drive's heat limits", Value = WarnTemp + "°" + (CriticalTemp == null ? "" : " and " + CriticalTemp + "°"), Short = "First it slows down, then it is in danger", Official = "Warning and Critical Composite Temperature Threshold", Raw = "Where: how the drive describes itself, bytes 266 to 269",
            What = "The two limits the maker built into this drive. From the first on it is too hot, and slows down. At the second it may stop to protect itself.",
            Normal = "Usually between 70 and 85°, and a few degrees apart.",
            Worry = "Never about these numbers. They only tell you what to compare the temperature with."
        });
        l.Add(new SmartValue
        {
            Id = "10", Name = "Time spent too hot", Value = Minutes(WarnMinutes), Short = "Above the first limit, where it slows down", Fine = WarnMinutes < 60, Official = "Warning Composite Temperature Time", Raw = Bytes(192, 195) + ". Counted in minutes",
            What = "All the minutes in the drive's life above its first heat limit.",
            Normal = "Never, or a few minutes.",
            Worry = "When it keeps growing. Then the drive needs a better heatsink or more air. Heat makes it slow first and wears it faster in the long run."
        });
        l.Add(new SmartValue
        {
            Id = "11", Name = "Time in the danger zone", Value = Minutes(CriticalMinutes), Short = "Above the second limit", Fine = CriticalMinutes == 0, Official = "Critical Composite Temperature Time", Raw = Bytes(196, 199) + ". Counted in minutes",
            What = "All the minutes above the second, dangerous limit.",
            Normal = "Never.",
            Worry = "At any number above 0. Fix the cooling before you use the drive for big copies again."
        });
        l.Add(new SmartValue
        {
            Name = "Slowed down by heat", Value = SlowCount == 0 ? "Never" : N(SlowCount) + (SlowCount == 1 ? " time" : " times"), Short = SlowCount == 0 ? "Not all drives count this" : "For " + N(SlowSeconds) + " seconds in total", Official = "Thermal Management Temperature 1 and 2 Transition Count, and Total Time", Raw = Bytes(216, 231),
            What = "How often the drive made itself slower on purpose to cool down. There is a light and a heavy step, and both are counted here.",
            Normal = "Never, or a few times during very big copies.",
            Worry = "When it goes up while you play or load games. You lose speed then, not files."
        });
        l.Add(new SmartValue
        {
            Id = "07", Name = "Written in total", Value = Size(Written.Value), Short = (Hours > 100 ? "About " + Size(Written.Value / Hours.Value * 24) + " for every 24 hours switched on. " : "") + "This is what wears an SSD", Official = "Data Units Written", Raw = Bytes(48, 63) + ". Counted in steps of 512,000 bytes",
            What = "Everything Windows and your programs ever wrote to the drive. Makers call the amount it is built for TBW. You find that number on the maker's page for your drive.",
            Normal = "10 to 60 GB a day for a gaming PC. Game downloads and updates are most of it.",
            Worry = "When it is hundreds of GB a day and you do not know why. Look for programs that record video or keep big logs."
        });
        l.Add(new SmartValue
        {
            Id = "06", Name = "Read in total", Value = Size(Read.Value), Short = "Reading does not wear a drive", Official = "Data Units Read", Raw = Bytes(32, 47) + ". Counted in steps of 512,000 bytes",
            What = "Everything that was ever read from the drive: starting Windows, loading games, copying files.",
            Normal = "Any number. Usually more than what was written on a drive with games.",
            Worry = "Never."
        });
        l.Add(new SmartValue
        {
            Id = "09", Name = "Write jobs", Value = Short_(WriteCommands.Value), Short = WriteCommands > 0 ? "On average " + Size(Written.Value / WriteCommands.Value) + " each" : "", Official = "Host Write Commands", Raw = Bytes(80, 95) + "\nExact: " + N(WriteCommands),
            What = "How many separate times the drive was asked to write something.",
            Normal = "Hundreds of millions on a Windows drive. Windows writes many small things.",
            Worry = "Not by itself. A very small average, below 10 KB, wears a drive faster than the total written suggests."
        });
        l.Add(new SmartValue
        {
            Id = "08", Name = "Read jobs", Value = Short_(ReadCommands.Value), Short = ReadCommands > 0 ? "On average " + Size(Read.Value / ReadCommands.Value) + " each" : "", Official = "Host Read Commands", Raw = Bytes(64, 79) + "\nExact: " + N(ReadCommands),
            What = "How many separate times the drive was asked to read something.",
            Normal = "Any number. A drive with only games has fewer, but bigger ones.",
            Worry = "Never."
        });
        l.Add(new SmartValue
        {
            Id = "0A", Name = "Time at work", Value = Busy < 120 ? N(Busy) + " minutes" : N(Busy / 60) + " hours", Short = Hours > 100 ? "Busy " + (Busy.Value / 60.0 / Hours.Value * 100).ToString("0.0") + "% of the time it was on" : "", Official = "Controller Busy Time", Raw = Bytes(96, 111) + "\nExact: " + N(Busy) + " minutes",
            What = "How long the drive was really doing something, with at least one job waiting.",
            Normal = "A few percent of the time it was switched on.",
            Worry = "Not a health value. A high share only means the drive is used heavily."
        });
        l.Add(new SmartValue
        {
            Id = "0C", Name = "Hours switched on", Value = N(Hours) + (Hours == 1 ? " hour" : " hours"), Short = Hours > 48 ? "That is " + N(Hours / 24) + " days in total" : "", Official = "Power On Hours", Raw = Bytes(128, 143) + ". Some drives leave out the time they sleep",
            What = "How long the drive has had power, in its whole life.",
            Normal = "About 8,800 hours for each year that a PC is never switched off.",
            Worry = "Not on an SSD. Hours do not wear it, writing does. If a drive you bought as new shows thousands of hours, it was not new."
        });
        l.Add(new SmartValue
        {
            Id = "0B", Name = "Times started", Value = N(Starts), Short = Starts > 0 && Hours > 0 ? "On for " + (Hours.Value / (double)Starts.Value).ToString("N0") + " hours at a time on average" : "", Official = "Power Cycles", Raw = Bytes(112, 127),
            What = "How many times the drive got power. A restart does not always count, because the power stays on.",
            Normal = "Any number.",
            Worry = "Only when it goes up while the PC stays on. Then the drive loses its power or its contact: put it in its slot again."
        });
        l.Add(new SmartValue
        {
            Id = "0D", Name = "Sudden power losses", Value = N(Sudden), Short = (Starts > 0 ? (100.0 * Sudden.Value / Starts.Value).ToString("0") + "% of all starts. " : "") + "Power cuts, hard crashes, the power button", Official = "Unsafe Shutdowns", Raw = Bytes(144, 159),
            What = "How often the power went away before Windows had told the drive to finish. That happens with a power cut, when you hold the power button, when you switch off at the wall, and in some hard crashes.",
            Normal = "Some, on any PC. Some boards also cause one during normal shutdowns.",
            Worry = "When it keeps growing without you cutting the power. Each time, whatever was being saved at that moment can be lost. If Windows acts strangely afterwards, check the drive for errors in Windows."
        });
        return l;
    }

    static string Minutes(int? m) { return m == 0 ? "Never" : m < 120 ? m + (m == 1 ? " minute" : " minutes") : N(m / 60) + " hours"; }
    static string Short_(long n) { return n >= 1000000000 ? (n / 1e9).ToString("0.0") + " billion" : n >= 1000000 ? (n / 1e6).ToString("0") + " million" : n.ToString("N0"); }

    // Official name, name here, what it is, when to worry. Makers may use the higher numbers in their own way.
    static readonly Dictionary<int, string[]> SataNames = new Dictionary<int, string[]>
    {
        { 1, new[] { "Raw Read Error Rate", "Read errors", "Errors while reading, before they are repaired.", "Only when the score drops to the limit. Seagate drives show a huge raw number here, and that is normal." } },
        { 3, new[] { "Spin-Up Time", "Time to spin up", "How long a hard drive needs to get up to speed.", "When it keeps getting worse. Then the motor or its power is getting weak." } },
        { 4, new[] { "Start/Stop Count", "Spin starts", "How often the disk inside started turning.", "Never. It only counts." } },
        { 5, new[] { "Reallocated Sectors Count", "Replaced spots", "Bad spots that were swapped for spare ones.", "When it grows. A few that stay the same for months are no problem." } },
        { 7, new[] { "Seek Error Rate", "Arm errors", "How often the arm of a hard drive missed its place.", "Only when the score drops to the limit. Seagate drives show a huge raw number here, and that is normal." } },
        { 9, new[] { "Power-On Hours", "Hours switched on", "How long the drive has had power. A few makers count minutes instead.", "On a hard drive, be more careful after 40,000 hours." } },
        { 10, new[] { "Spin Retry Count", "Failed spin starts", "How often a hard drive needed a second try to start turning.", "At any number above 0. The motor or the power supply may be failing." } },
        { 12, new[] { "Power Cycle Count", "Times started", "How often the drive got power.", "Only when it goes up while the PC stays on. Then check its cables." } },
        { 170, new[] { "Available Reserved Space", "Spare room", "Extra memory that is left to replace worn spots.", "When the score gets close to the limit." } },
        { 171, new[] { "Program Fail Count", "Failed writes", "How often writing to the memory failed.", "When it grows." } },
        { 172, new[] { "Erase Fail Count", "Failed erases", "How often clearing the memory failed.", "When it grows." } },
        { 173, new[] { "Wear Leveling Count", "Wear", "How often the memory cells were rewritten on average.", "When the score gets close to the limit." } },
        { 174, new[] { "Unexpected Power Loss Count", "Sudden power losses", "How often the power went away without warning.", "When it keeps growing without you cutting the power." } },
        { 177, new[] { "Wear Leveling Count", "Wear", "How often the memory cells were rewritten. On Samsung drives the score is the percentage of life left.", "When the score gets below 10." } },
        { 179, new[] { "Used Reserved Block Count", "Spare spots used", "Spare memory that already replaced worn spots.", "When it grows." } },
        { 181, new[] { "Program Fail Count", "Failed writes", "How often writing to the memory failed.", "When it grows." } },
        { 182, new[] { "Erase Fail Count", "Failed erases", "How often clearing the memory failed.", "When it grows." } },
        { 183, new[] { "Runtime Bad Block or SATA Downshift", "Bad spots or slower link", "Depends on the maker: new bad spots, or how often the cable connection fell back to a slower speed.", "When it grows. Try another SATA cable first." } },
        { 184, new[] { "End-to-End Error", "Errors inside the drive", "Data changed on its way through the drive's own memory.", "At any number above 0. Replace the drive." } },
        { 187, new[] { "Reported Uncorrectable Errors", "Damaged data", "Data the drive could not repair, so a piece of a file was lost. The same idea as 0E on an NVMe drive.", "At any number above 0. Copy your files first, then see whether it grows." } },
        { 188, new[] { "Command Timeout", "Jobs that took too long", "How often the drive did not answer in time.", "When it grows. Often a bad cable or weak power." } },
        { 190, new[] { "Airflow Temperature", "Temperature of the air", "The temperature around the drive.", "Above 50° for a hard drive." } },
        { 191, new[] { "G-Sense Error Rate", "Bumps", "How often the drive felt a bump or a shake.", "When it grows fast. Put the PC somewhere calmer." } },
        { 192, new[] { "Power-Off Retract Count", "Sudden power losses", "How often the arm had to be parked in a hurry because the power went away.", "When it keeps growing without you cutting the power." } },
        { 193, new[] { "Load Cycle Count", "Times parked", "How often the arm was parked. Most hard drives are built for 300,000 to 600,000.", "Beyond 600,000." } },
        { 194, new[] { "Temperature", "Temperature", "The temperature of the drive.", "Above 50° for a hard drive, or 60° for an SSD." } },
        { 195, new[] { "Hardware ECC Recovered", "Repaired errors", "Errors the drive repaired itself.", "Never on its own. High numbers are normal on many drives." } },
        { 196, new[] { "Reallocation Event Count", "Times a spot was replaced", "How often the drive tried to swap a bad spot, whether it worked or not.", "When it grows." } },
        { 197, new[] { "Current Pending Sector Count", "Spots waiting", "Spots that could not be read and wait for a decision. If writing there works again, the number goes down.", "At any number above 0. Copy your files first." } },
        { 198, new[] { "Offline Uncorrectable", "Unreadable spots", "Spots the drive could not read or repair, even in its own test.", "At any number above 0. Copy your files first, then replace the drive if it grows." } },
        { 199, new[] { "UltraDMA CRC Error Count", "Cable errors", "Data that got damaged between the drive and the board. It was sent again, so nothing is lost.", "When it grows: change the SATA cable. The drive itself is fine." } },
        { 200, new[] { "Write Error Rate", "Write errors", "Errors while writing, on hard drives.", "When it grows." } },
        { 202, new[] { "Percent Lifetime Remaining", "Life left", "On Crucial and Micron SSDs, how much of the planned life is left or used.", "When the score gets below 10." } },
        { 230, new[] { "Drive Life Protection Status", "Life protection", "Whether the SSD slows down writing to last longer.", "When the score gets close to the limit." } },
        { 231, new[] { "SSD Life Left", "Life left", "How much of the planned life is left.", "When the score gets below 10." } },
        { 232, new[] { "Available Reserved Space", "Spare room", "Extra memory that is left to replace worn spots.", "When the score gets close to the limit." } },
        { 233, new[] { "Media Wearout Indicator", "Wear", "How worn the memory is. The score counts down from 100.", "When the score gets below 10." } },
        { 235, new[] { "POR Recovery Count", "Sudden power losses", "How often a Samsung SSD had to recover after the power went away.", "When it keeps growing without you cutting the power." } },
        { 240, new[] { "Head Flying Hours", "Hours of the arm at work", "How long the arm of a hard drive was in place above the disk.", "Never. It only counts." } },
        { 241, new[] { "Total LBAs Written", "Written in total", "Everything that was written. The unit depends on the maker: often pieces of 512 bytes, sometimes GB.", "Never on its own." } },
        { 242, new[] { "Total LBAs Read", "Read in total", "Everything that was read. The unit depends on the maker: often pieces of 512 bytes, sometimes GB.", "Never." } }
    };

    static readonly int[] MustBeZero = { 10, 184, 187, 197, 198 };

    List<SmartValue> SataValues()
    {
        int[] first = { 187, 198, 197, 5, 196, 184, 10, 194, 190, 199, 9, 12 };
        return Sata.OrderBy(x => Array.IndexOf(first, x.Id) < 0 ? 99 : Array.IndexOf(first, x.Id)).ThenBy(x => x.Id).Select(delegate(SataValue v)
        {
            string[] t;
            bool known = SataNames.TryGetValue(v.Id, out t);
            if (!known) t = new[] { "Not in the general list", "Value of the maker", "This maker keeps something here that is not in the general list.", "Only when the score drops to the limit." };
            bool heat = v.Id == 194 || v.Id == 190, zero = MustBeZero.Contains(v.Id);
            bool bad = Below(v) || (zero && v.Count > 0) || (v.Id == 5 && v.Count >= 10) || (heat && (v.Count & 0xff) >= 60);
            return new SmartValue
            {
                Id = v.Id.ToString("X2") + " (" + v.Id + ")", Name = t[1], Value = heat ? (v.Count & 0xff) + "°" : N(v.Count) + (v.Id == 9 ? " hours" : ""), Official = t[0], Fine = !bad,
                Short = Below(v) ? "The score is at the maker's limit" : zero ? "Must be 0" : "Score " + v.Now + ", limit " + v.Limit,
                What = t[2], Worry = t[3],
                Normal = (zero ? "0. " : "") + "The drive also gives a score that counts down, usually from 100 or 200. As long as it stays above the limit, the maker calls it fine. Now it is " + v.Now + ", the worst so far was " + v.Worst + ", and the limit is " + (v.Limit == 0 ? "not set." : v.Limit + "."),
                Raw = "Raw value: " + v.Raw.ToString("N0") + " (0x" + v.Raw.ToString("X12") + ")"
            };
        }).ToList();
    }

    // Everything as text, to keep or to send to someone who helps. No serial number.
    public string Text(string drive)
    {
        var s = new StringBuilder(drive + "\r\n" + Verdict() + "\r\n\r\n");
        foreach (SmartValue v in Values()) s.Append(v.Id.PadRight(9) + (v.Name + (v.Official == "" ? "" : " [" + v.Official + "]") + ": ") + v.Value + (v.Fine ? "" : "  <- look at this") + "\r\n");
        return s.ToString();
    }
}

class SmartItem : ListViewItem
{
    public SmartValue Is;
    public SmartItem(string[] text) : base(text) { }
}

partial class MainForm
{
    ComboBox smartPick = new ThemedCombo();
    ListView smartList = new ListView();
    StoryBox smartText = new StoryBox();
    Label smartStatus;
    Button smartUnlock;

    void SmartControls(TableLayoutPanel g)
    {
        Add(g, Heading("Drive health (SMART)"), false);
        smartStatus = Text_("Reading your drives...");
        smartStatus.Tag = "accent";
        Add(g, smartStatus, false);
        smartPick.DropDownStyle = ComboBoxStyle.DropDownList;
        smartPick.Width = Ui.Z(330);
        smartPick.Margin = new Padding(3, 8, 8, 3);
        smartPick.AccessibleName = "Drive to show the health of";
        smartPick.SelectedIndexChanged += delegate { ShowSmart(); };
        smartUnlock = Btn("Unlock drive details", delegate { Elevate("--storage"); }, false);
        smartUnlock.Visible = false;
        Add(g, Row(smartPick, Btn("Read again", delegate
        {
            DriveView d = SmartDrive();
            if (d == null) return;
            d.TakeSmart(Smart.Of(d.Number, d.Device));
            ShowSmart();
        }, false), Btn("Copy everything", delegate
        {
            DriveView d = SmartDrive();
            if (d == null || d.Smart == null) throw new Exception("There are no health details to copy for this drive.");
            Clipboard.SetText(d.Smart.Text(d.Letter + " " + d.Model + ", firmware " + d.Firmware));
            smartStatus.Text = "Copied. Paste it anywhere with Ctrl+V. The serial number is not in it.";
        }, false), smartUnlock), false);
        mostRows[smartList] = 8; // leaves room for the explanation below it
        smartList.View = View.Details;
        smartList.FullRowSelect = true;
        smartList.MultiSelect = false;
        smartList.HideSelection = false;
        smartList.ShowItemToolTips = true;
        smartList.Columns.Add("ID", Ui.Z(90));
        smartList.Columns.Add("What", Ui.Z(240));
        smartList.Columns.Add("Value", Ui.Z(190));
        smartList.Columns.Add("In short", Ui.Z(480));
        smartList.SelectedIndexChanged += delegate { ExplainSmart(); };
        Add(g, smartList, false);
        smartText.ReadOnly = true;
        smartText.BorderStyle = BorderStyle.None;
        smartText.Margin = new Padding(6, 10, 9, 10);
        smartText.Dock = DockStyle.Fill;
        smartText.MinimumSize = new Size(0, Ui.S(250));
        smartText.Height = Ui.S(250);
        Add(g, smartText, true);
    }

    DriveView SmartDrive() { return smartPick.SelectedIndex < 0 || smartPick.SelectedIndex >= diskViews.Count ? null : diskViews[smartPick.SelectedIndex]; }

    void FillSmart()
    {
        int had = smartPick.SelectedIndex;
        smartPick.Items.Clear();
        foreach (DriveView d in diskViews) smartPick.Items.Add((d.Letter + " " + d.Label).Trim() + (d.Model == "" ? "" : ", " + d.Model));
        smartUnlock.Visible = !Sys.IsAdmin() && diskViews.Any(x => x.Smart == null);
        if (smartPick.Items.Count == 0) { smartStatus.Text = "No drives found."; return; }
        smartPick.SelectedIndex = had < 0 || had >= smartPick.Items.Count ? 0 : had;
    }

    void ShowSmart()
    {
        DriveView d = SmartDrive();
        if (d == null) return;
        string had = smartList.SelectedItems.Count == 0 ? "" : smartList.SelectedItems[0].SubItems[1].Text;
        smartList.BeginUpdate();
        smartList.Items.Clear();
        smartList.Visible = smartText.Visible = d.Smart != null;
        if (d.Smart == null)
            smartStatus.Text = d.Letter + " " + (Sys.IsAdmin() ? "does not share its health details. That is usual for drives on USB." : "only shows its health details after Unlock.");
        else
        {
            smartStatus.Text = d.Letter + " " + d.Smart.Verdict() + " Select a row for the whole story.";
            foreach (SmartValue v in d.Smart.Values())
            {
                var i = new SmartItem(new[] { v.Id, v.Name, v.Value, v.Short }) { Is = v, ToolTipText = v.Short, Tag = v.Fine ? null : "warn" };
                Theme.Paint(i);
                smartList.Items.Add(i);
            }
        }
        smartList.EndUpdate();
        if (smartList.Items.Count == 0) return;
        if (Tabs.SelectedTab == storageTab) FitRows(smartList);
        (smartList.Items.Cast<SmartItem>().FirstOrDefault(x => x.Is.Name == had) ?? smartList.Items[0]).Selected = true;
    }

    void ExplainSmart()
    {
        SmartItem i = smartList.SelectedItems.Cast<SmartItem>().FirstOrDefault();
        if (i != null) Rich(smartText, i.Is.Explain());
    }

    static void TestSmart(Action<string, bool> check)
    {
        var b = new byte[512];
        var self = new byte[4096];
        Action<int, long> put = (at, v) => BitConverter.GetBytes(v).CopyTo(b, at);
        BitConverter.GetBytes((ushort)316).CopyTo(b, 1); b[3] = 100; b[4] = 10; b[5] = 11;
        put(32, 147460937); put(48, 151367187); put(64, 1040384240); put(80, 2088790794); put(96, 21095); put(112, 169); put(128, 35142); put(144, 60);
        BitConverter.GetBytes((ushort)317).CopyTo(b, 200); BitConverter.GetBytes((ushort)323).CopyTo(b, 202);
        BitConverter.GetBytes((ushort)355).CopyTo(self, 266); BitConverter.GetBytes((ushort)358).CopyTo(self, 268);
        Smart s = Smart.FromNvme(b, self);
        List<SmartValue> l = s.Values();
        Func<List<SmartValue>, string, SmartValue> id = (from, x) => from.First(v => v.Id == x);
        check("NVMe health decoded", s.Temp == 43 && s.Used == 11 && s.Spare == 100 && Math.Abs(s.Written.Value / 1e12 - 77.5) < 0.01 && Math.Abs(s.Read.Value / 1e12 - 75.5) < 0.01 && s.Hours == 35142 && s.Sudden == 60 && s.Now == State.Good && l.All(x => x.Fine) && s.Verdict().Contains("89%"));
        check("the rest of the NVMe page too", s.WarnTemp == 82 && s.CriticalTemp == 85 && s.Sensors.SequenceEqual(new[] { 44, 50 }) && id(l, "09").Value == "2.1 billion" && id(l, "09").Short == "On average 37 KB each" && id(l, "0A").Value == "351 hours" && id(l, "0A").Short.StartsWith("Busy 1.0%") && id(l, "0D").Short.StartsWith("36%"));
        check("all 17 NVMe IDs once, and every value explained", Enumerable.Range(1, 17).All(n => l.Count(x => x.Id == n.ToString("X2")) == 1) && l.Count == 22 && l.All(x => x.What != "" && x.Normal != "" && x.Worry != "" && x.Raw != "" && x.Short != ""));
        check("damaged data is 0E", id(l, "0E").Name == "Damaged data" && id(l, "0E").Explain().Contains("ID 0E\nOfficial name: Media and Data Integrity Errors"));
        check("time left estimated", Smart.Years(s.Left.Value) == "More than 20 years" && Math.Abs(s.Left.Value - 32.4) < 0.1 && Smart.Years(1.2) == "About 1 year" && Smart.Years(7.6) == "About 8 years" && new Smart { Used = 1, Hours = 5000 }.Left == null);
        check("heat judged by the drive's own limit", !new Smart { Nvme = true, Temp = 76, WarnTemp = 82 }.Hot && new Smart { Nvme = true, Temp = 77, WarnTemp = 82 }.Hot && new Smart { Nvme = true, Temp = 76 }.Hot);
        put(160, 3);
        check("damaged data is a warning", Smart.FromNvme(b, null).Now == State.Warm && Smart.FromNvme(b, null).Values().Where(x => !x.Fine).Select(x => x.Id).SequenceEqual(new[] { "0E" }) && Smart.FromNvme(b, null).Text("C:").Contains("<- look at this"));
        b[0] = 8;
        check("a locked drive is failing", Smart.FromNvme(b, null).Now == State.Hot && Smart.FromNvme(b, null).Verdict().Contains("locked itself") && Smart.FromNvme(b, null).Flags() == "Locked, read only");
        check("an empty page is not called healthy", Smart.FromNvme(new byte[512], null) == null && Smart.FromSata(new byte[512], null) == null);
        byte[] t = new byte[512], limits = new byte[512];
        int row = 2;
        foreach (long[] x in new[] { new long[] { 5, 2 }, new long[] { 9, 0x123400004E20 }, new long[] { 12, 800 }, new long[] { 194, 0x2D00140022 }, new long[] { 197, 0 }, new long[] { 198, 0 }, new long[] { 199, 7 }, new long[] { 222, 1 } })
        {
            t[row] = limits[row] = (byte)x[0]; t[row + 3] = 100; t[row + 4] = 98; limits[row + 1] = 36;
            BitConverter.GetBytes(x[1]).Take(6).ToArray().CopyTo(t, row + 5); row += 12;
        }
        Smart a = Smart.FromSata(t, limits);
        List<SmartValue> al = a.Values();
        check("SATA health decoded", a.Moved == 2 && a.Hours == 20000 && a.Starts == 800 && a.Temp == 34 && a.Errors == 0 && a.Cable == 7 && a.Now == State.Good && a.Used == null);
        check("SATA values listed with their IDs", al.Count == 8 && al.All(x => x.Fine) && id(al, "C5 (197)").Official == "Current Pending Sector Count" && id(al, "C2 (194)").Value == "34°" && id(al, "09 (9)").Value == "20,000 hours" && id(al, "DE (222)").Name == "Value of the maker" && id(al, "05 (5)").Short == "Score 100, limit 36" && al.All(x => x.What != "" && x.Worry != ""));
        t[2 + 4 * 12 + 5] = 9;
        check("unreadable spots are a warning", Smart.FromSata(t, limits).Now == State.Warm);
        t[2 + 3] = 30;
        check("a score below the maker's limit is failing", Smart.FromSata(t, limits).Now == State.Hot && Smart.FromSata(t, null).Now == State.Warm);
        var d = new DriveView { Size = 1000L << 30, Free = 500L << 30, Health = 0 };
        d.TakeSmart(Smart.FromNvme(b, null));
        check("a failing drive shows, even when Windows calls it healthy", d.Now == State.Hot && d.Word == "Failing" && d.Hours == 35142);
    }
}
