// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZenStates.Core;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Smu.Settings;
using ZenStates.Core.PawnIo;

// Talks to the CPU through the signed PawnIO driver, using only three parts of ZenStates-Core.
// (Its main Cpu class is avoided on purpose: it wants the old InpOut driver.)
// Values live in the running CPU only. Nothing is written to the BIOS, so a restart returns to the BIOS values.
class CpuLink : IDisposable
{
    public const int Deepest = -20; // the app never goes lower than this
    readonly object gate = new object();
    readonly RyzenSmu driver;
    readonly AmdFamily17 sensors;
    readonly SMU smu;
    readonly uint[] map; // the address of each core that exists
    public int Cores { get { return map.Length; } }
    public readonly string Name;

    public CpuLink()
    {
        Name = Sys.Str(Sys.Wmi("root\\cimv2", "SELECT Name FROM Win32_Processor"), "Name");
        if (Pc.UndervoltProblem(Name) != "") throw new Exception(Pc.UndervoltProblem(Name));
        if (!PawnIo.IsInstalled) throw new Exception("The PawnIO driver is not installed, so undervolting is not available.");
        HardwareLock.Open(); // shared with other hardware tools so they do not talk over each other
        driver = new RyzenSmu();
        sensors = new AmdFamily17();
        if (!driver.IsLoaded || !sensors.IsLoaded || SettingsFor(driver.CpuCodeName) == null)
        {
            string found = driver.IsLoaded ? "CPU type reported: " + driver.CpuCodeName : "The PawnIO driver did not start";
            Dispose();
            throw new Exception("Could not connect to the CPU. " + found + ".");
        }
        smu = SettingsFor(driver.CpuCodeName);
        int cores = CoreCheck.CoreMasks().Length;
        map = CoreMap(driver.CpuCodeName.ToString(), ReadChip, cores);
        // These have all eight cores on one chiplet, so the numbers are known even if the chip does not say.
        if (map == null && cores == 8 && System.Text.RegularExpressions.Regex.IsMatch(Name, "7700X|7800X3D|9700X|9800X3D|9850X3D")) map = Enumerable.Range(0, 8).Select(i => Mask(0, (uint)i)).ToArray();
        if (map == null) { Dispose(); throw new Exception("The app could not tell which cores this chip has, so undervolting stays off. If cores are turned off in the BIOS, turn them back on."); }
        if (smu.Rsmu.SMU_MSG_GetDldoPsmMargin == 0 || smu.Mp1Smu.SMU_MSG_SetDldoPsmMargin == 0) { Dispose(); throw new Exception("Undervolting is not available for this CPU."); }
        SMU.SetRyzenSmu(driver);
    }

    static SMU SettingsFor(CpuCodeName c)
    {
        return c == CpuCodeName.Vermeer ? new Zen3Settings() : c == CpuCodeName.Cezanne ? new APUSettings1_Cezanne() : c == CpuCodeName.Raphael ? new Zen4Settings()
            : c == CpuCodeName.GraniteRidge ? (SMU)new Zen5Settings() : null;
    }

    uint ReadChip(uint address)
    {
        uint v;
        if (!Mutexes.WaitPciBus(2000)) return 0xFFFFFFFF;
        try { return sensors.ReadSmnNoLock(address, out v) ? v : 0xFFFFFFFF; }
        finally { Mutexes.ReleasePciBus(); }
    }

    public static uint Mask(uint chiplet, uint core) { return (chiplet << 28) | (core << 20); }

    // Chips with fewer than eight cores per chiplet have some switched off at the factory, and which ones differs
    // per chip. The chip itself records it. Addresses are from ZenStates-Core. Returns null unless the number of
    // cores found is exactly what Windows sees, so a wrong reading can never lead to a wrong core.
    public static uint[] CoreMap(string chip, Func<uint, uint> read, int cores)
    {
        uint cores0, chiplets, shift = 0;
        if (chip == "Cezanne") { cores0 = 0x5D448; chiplets = 1; shift = 11; }
        else if (chip == "Vermeer")
        {
            uint down = read(0x5D21C);
            if (down == 0xFFFFFFFF) return null;
            cores0 = 0x30081D98; chiplets = ~down & 0xFF;
        }
        else if (chip == "Raphael" || chip == "GraniteRidge")
        {
            uint present = read(0x5D3BC), down = read(0x5D3C0);
            if (present == 0xFFFFFFFF || down == 0xFFFFFFFF) return null;
            cores0 = chip == "Raphael" ? 0x30081CD0u : 0x304A03DCu; chiplets = (present >> 22) & 3 & ~down;
        }
        else return null;
        var found = new List<uint>();
        for (uint d = 0; d < 8; d++)
        {
            if ((chiplets >> (int)d & 1) == 0) continue;
            uint off = read(cores0 + (d << 25));
            if (off == 0xFFFFFFFF) return null;
            off = off >> (int)shift & 0xFF;
            for (uint c = 0; c < 8; c++) if ((off >> (int)c & 1) == 0) found.Add(Mask(d, c));
        }
        return found.Count == cores ? found.ToArray() : null;
    }

    uint? ReadCore(int core)
    {
        var a = new uint[6];
        a[0] = map[core];
        return smu.SendRsmuCommand(smu.Rsmu.SMU_MSG_GetDldoPsmMargin, ref a) == SMU.Status.OK ? a[0] : (uint?)null;
    }

    bool WriteCore(int core, int value)
    {
        var a = new uint[6];
        a[0] = Encode(map[core], value);
        return smu.SendMp1Command(smu.Mp1Smu.SMU_MSG_SetDldoPsmMargin, ref a) == SMU.Status.OK;
    }

    // Core number in bits 20-23, chiplet in 28-31, undervolt as a signed 16-bit number.
    public static uint Encode(uint core, int value)
    {
        if ((core & 0x0F8FFFFF) != 0 || value < -60 || value > 60) throw new ArgumentOutOfRangeException("value");
        return core | (unchecked((uint)value) & 0xffff);
    }
    public int[] Read()
    {
        lock (gate)
        {
            var v = new int[Cores];
            for (int c = 0; c < Cores; c++)
            {
                uint? raw = ReadCore(c);
                if (raw == null) throw new Exception("Core " + c + " did not answer, so undervolting is not available.");
                v[c] = Decode(raw.Value);
            }
            return v;
        }
    }

    public static int Decode(uint raw)
    {
        int v = unchecked((short)(raw & 0xffff));
        if (v < -60 || v > 60) throw new Exception("The CPU returned a value that makes no sense (" + v + "), so nothing was changed.");
        return v;
    }

    // Sets each core, reads everything back, and undoes the change if anything differs.
    public void Write(int[] wanted)
    {
        lock (gate)
        {
            int[] before = Read();
            try
            {
                Send(wanted);
                if (!Read().SequenceEqual(wanted)) throw new Exception("The CPU did not accept the new values.");
            }
            catch (Exception ex)
            {
                try { Send(before); }
                catch (Exception) { throw new Exception(ex.Message + " Undoing it also failed: restart your PC now to clear it."); }
                throw new Exception(ex.Message + " The previous values were put back.");
            }
        }
    }

    void Send(int[] values)
    {
        for (int c = 0; c < Cores; c++)
            if (!WriteCore(c, values[c])) throw new Exception("Core " + c + " refused the change.");
    }

    public float? Temperature()
    {
        lock (gate) return ReadTemp(sensors);
    }

    public static float? ReadTemp(AmdFamily17 sensors)
    {
        if (!Mutexes.WaitPciBus(2000)) return null;
        try
        {
            uint raw;
            if (!sensors.ReadSmnNoLock(0x00059800, out raw) || raw == 0 || raw == 0xFFFFFFFF) return null; // no answer, not 0 degrees
            float t = (raw >> 21) * 0.125f;
            if ((raw & 0x80000) != 0 || (raw & 0x30000) == 0x30000) t -= 49f; // same rule as the Linux k10temp driver
            return t - Pc.TempOffset(Pc.Cpu);
        }
        finally { Mutexes.ReleasePciBus(); }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (driver != null) driver.Dispose();
            if (sensors != null) sensors.Dispose();
        }
    }
}

// Repeats a calculation with a known answer on one core at a time. A wrong answer means the core is unstable.
static class CoreCheck
{
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint size);

    // The threads of each real core, as Windows sees them.
    public static ulong[] CoreMasks()
    {
        uint size = 0;
        GetLogicalProcessorInformation(IntPtr.Zero, ref size);
        IntPtr b = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!GetLogicalProcessorInformation(b, ref size)) throw new Exception("Windows did not say how many cores there are.");
            var found = new List<ulong>();
            for (int at = 0; at + 32 <= size; at += 32) // 32 bytes each in a 64-bit program
                if (Marshal.ReadInt32(b, at + 8) == 0) found.Add(unchecked((ulong)Marshal.ReadInt64(b, at)));
            return found.OrderBy(m => m).ToArray();
        }
        finally { Marshal.FreeHGlobal(b); }
    }

    public static string Work()
    {
        var data = new byte[4096];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7);
        double x = 1.0;
        using (SHA256 sha = SHA256.Create())
            for (int round = 0; round < 400; round++)
            {
                for (int i = 1; i < 2000; i++) x = Math.Sqrt(x * 1.0000001 + i) + Math.Sin(x) * 0.5;
                byte[] h = sha.ComputeHash(data);
                byte[] d = BitConverter.GetBytes(x);
                for (int i = 0; i < data.Length; i++) data[i] = (byte)(data[i] ^ h[i % 32] ^ d[i % 8]);
            }
        return Convert.ToBase64String(data, 0, 48);
    }

    // Returns the first bad core, or -1 when every answer matched.
    public static int Run(int secondsPerCore, Action<int> progress, CancellationToken stop)
    {
        string expected = Work();
        int bad = -1;
        ulong[] masks = CoreMasks();
        for (int core = 0; core < masks.Length && bad < 0; core++)
        {
            progress(core);
            int c = core;
            Exception failure = null;
            var t = new Thread(delegate()
            {
                try
                {
                    Thread.BeginThreadAffinity();
                    if (SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(masks[c])) == UIntPtr.Zero)
                        throw new Exception("Windows would not run the check on core " + c + ".");
                    var w = Stopwatch.StartNew();
                    while (w.Elapsed.TotalSeconds < secondsPerCore && !stop.IsCancellationRequested)
                        if (Work() != expected) { bad = c; return; }
                }
                catch (Exception ex) { failure = ex; }
            });
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (failure != null) throw failure;
            stop.ThrowIfCancellationRequested();
        }
        return bad;
    }

    // When the graphics card stopped responding (Windows calls it LiveKernelEvent 141).
    // Windows logs each crash many times, so they are counted by the name of the crash file.
    public static List<DateTime> GpuCrashes(DateTime since)
    {
        var found = new SortedDictionary<string, DateTime>();
        string q = "*[System[Provider[@Name='Windows Error Reporting'] and (EventID=1001) and TimeCreated[@SystemTime>='" +
            since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z") + "']] and EventData[Data='LiveKernelEvent'] and EventData[Data='141']]";
        using (var r = new EventLogReader(new EventLogQuery("Application", PathType.LogName, q)))
            for (EventRecord e = r.ReadEvent(); e != null; e = r.ReadEvent())
                using (e)
                    foreach (EventProperty p in e.Properties)
                    {
                        Match m = Regex.Match(Convert.ToString(p.Value), @"WATCHDOG-(\d{8}-\d{4})[^\\]*\.dmp");
                        DateTime t;
                        if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) && t >= since)
                            found[m.Groups[1].Value] = t;
                    }
        return found.Values.ToList();
    }

    public static int Events(string provider, int id, DateTime since) { DateTime last; return Events(provider, id, since, out last); }

    public static int Events(string provider, int id, DateTime since, out DateTime last)
    {
        last = DateTime.MinValue;
        string q = "*[System[Provider[@Name='" + provider + "']" + (id > 0 ? " and (EventID=" + id + ")" : "") +
            " and TimeCreated[@SystemTime>='" + since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z") + "']]]";
        int n = 0;
        using (var r = new EventLogReader(new EventLogQuery("System", PathType.LogName, q)))
            for (EventRecord e = r.ReadEvent(); e != null; e = r.ReadEvent()) { n++; if (e.TimeCreated > last) last = e.TimeCreated.Value; e.Dispose(); }
        return n;
    }
}

partial class MainForm
{
    class Level
    {
        public int Value;
        public string Text;
        public override string ToString() { return Text; }
    }

    TabPage uvTab;
    CpuLink link;
    int[] uvOriginal;
    Label uvStatus, uvCores, uvTemp;
    ComboBox uvLevel = new ThemedCombo();
    Button uvRead, uvApply, uvUndo, uvCheck;
    System.Windows.Forms.Timer uvTimer = new System.Windows.Forms.Timer();
    CancellationTokenSource uvStop;
    bool uvBusy, uvTempBusy;
    string uvProblem;

    static string UvFile { get { return Path.Combine(UserDir, "undervolt-last.txt"); } }

    TabPage UndervoltPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("CPU undervolt", out g);
        Add(g, Heading("Run cooler with a little less voltage"), false);
        Add(g, Text_("This is Curve Optimizer. It can lower heat and may let the CPU boost a bit higher.\n" +
            "Going too low can crash the PC, so save your work first. AMD treats this as overclocking, which can affect the warranty."), false);
        uvProblem = Pc.UndervoltProblem(Pc.Cpu);
        uvStatus = Text_(uvProblem != "" ? uvProblem : Pawn.Missing ? "This page needs the free PawnIO driver, which is not installed. The app can get it for you." : Sys.IsAdmin() ? "Choose Read my CPU to begin. Reading changes nothing." : "Windows needs administrator permission for this page.");
        uvStatus.Tag = "accent";
        Add(g, uvStatus, false);
        uvTemp = Text_("");
        Add(g, uvTemp, false);
        uvCores = Text_("");
        uvCores.Font = Ui.F("Consolas", 11f);
        Add(g, uvCores, false);

        uvLevel.DropDownStyle = ComboBoxStyle.DropDownList;
        uvLevel.Width = Ui.Z(380);
        uvLevel.Margin = new Padding(3, 8, 8, 3);
        uvLevel.Items.Add(new Level { Value = -5, Text = "Very gentle (-5)" });
        uvLevel.Items.Add(new Level { Value = -10, Text = "Gentle (-10): start here" });
        uvLevel.Items.Add(new Level { Value = -15, Text = "Medium (-15): only if -10 is stable" });
        uvLevel.Items.Add(new Level { Value = CpuLink.Deepest, Text = "Strong (-20): only if -15 is stable" });
        uvLevel.SelectedIndex = 1;
        uvRead = Pawn.Missing ? Btn("Install the CPU driver", delegate { GetPawn("--undervolt"); }, true) : Btn("Read my CPU", UvConnect, true);
        uvApply = Btn("Try this level", UvApply, false);
        uvUndo = Btn("Undo", UvUndo, false);
        uvCheck = Btn("Run 3-minute check", UvCheckClick, false);
        FlowLayoutPanel first = Row(uvRead, uvCheck);
        if (!Sys.IsAdmin() && uvProblem == "") { first.Controls.Clear(); first.Controls.Add(Btn("Unlock (run as administrator)", delegate { Unlock("--undervolt"); }, true)); first.Controls.Add(uvCheck); }
        Add(g, first, false);
        Add(g, Row(uvLevel, uvApply, uvUndo), false);

        Add(g, Text_("1. Try -10.   2. Run the check.   3. Use the PC normally for a few days.   4. Only then go lower.\n" +
            "If anything crashes or acts oddly, choose Undo or restart, then use a gentler level.\n\n" +
            "Restarting clears it (use Restart, not Shut down). The app never turns it back on by itself.\n" +
            "To keep a level you trust, set it in the BIOS under Precision Boost Overdrive."), false);
        TuneControls(g);
        CoreControls(g);
        Add(g, new Label(), true);
        UvButtons();
        uvTimer.Interval = 2000;
        uvTimer.Tick += delegate { UvTemperature(); };
        uvTimer.Start();
        FormClosing += delegate(object o, FormClosingEventArgs e)
        {
            if (e.Cancel) return;
            if (uvStop != null) uvStop.Cancel();
            uvTimer.Stop();
        };
        return p;
    }

    void UvButtons()
    {
        bool ready = link != null && !uvBusy;
        uvApply.Enabled = uvUndo.Enabled = uvLevel.Enabled = uvSetEach.Enabled = ready;
        uvCheck.Enabled = link != null && (!uvBusy || uvStop != null);
        uvCheck.Text = uvStop != null ? "Stop the check" : "Run 3-minute check";
        uvRead.Enabled = !uvBusy && uvProblem == "";
        TuneShow();
    }

    // Runs hardware work off the window's thread, one job at a time.
    async void UvJob(string busyText, Func<string> job)
    {
        if (uvBusy) return;
        uvBusy = true;
        UvButtons();
        uvStatus.Text = busyText;
        string result;
        try { result = await Task.Run(job); }
        catch (OperationCanceledException) { result = "Check stopped before it finished."; }
        catch (Exception ex) { result = ex.Message; }
        if (IsDisposed) return;
        uvBusy = false;
        uvStop = null;
        uvStatus.Text = result;
        UvButtons();
        if (link != null)
        {
            try { int[] now = link.Read(); uvCores.Text = UvDescribe(now); ShowCores(now); }
            catch (Exception ex) { uvStatus.Text = ex.Message; }
        }
    }

    public static string UvDescribe(int[] v)
    {
        if (v.All(x => x == v[0])) return "Undervolt now, all cores: " + (v[0] == 0 ? "0 (none)" : v[0].ToString());
        return "Undervolt now, by core: " + string.Join("  ", v);
    }

    static string Boot()
    {
        return Sys.Str(Sys.Wmi("root\\cimv2", "SELECT LastBootUpTime FROM Win32_OperatingSystem"), "LastBootUpTime");
    }

    void UvConnect()
    {
        UvJob("Reading your CPU...", delegate
        {
            CpuLink l = link ?? new CpuLink();
            int[] now;
            try { now = l.Read(); }
            catch (Exception) { if (link == null) l.Dispose(); throw; }
            string note = "Your " + l.Name + " answered. Nothing has been changed.";
            int[] original = now;
            // File lines: boot id, time, original values, applied values.
            if (File.Exists(UvFile))
            {
                string[] f = File.ReadAllLines(UvFile);
                if (f.Length == 4)
                {
                    int[] was = f[2].Split(',').Select(x => int.Parse(x)).ToArray(), applied = f[3].Split(',').Select(x => int.Parse(x)).ToArray();
                    if (f[0] == Boot() && applied.SequenceEqual(now)) { original = was; note = "The level you applied earlier is still on."; }
                    else if (CoreCheck.Events("Microsoft-Windows-Kernel-Power", 41, DateTime.Parse(f[1])) > 0)
                        note = "Careful: after you last tried " + applied.Min() + ", the PC shut down unexpectedly. Use a gentler level.";
                }
            }
            uvOriginal = original;
            link = l;
            return note;
        });
    }

    void UvSet(int[] wanted)
    {
        Directory.CreateDirectory(UserDir);
        // Written first, so there is a record even if the PC crashes straight away.
        File.WriteAllLines(UvFile, new[] { Boot(), DateTime.Now.ToString("s"), string.Join(",", uvOriginal), string.Join(",", wanted) });
        File.AppendAllText(Path.Combine(UserDir, "history.txt"),
            DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  Undervolt set to " + string.Join(" ", wanted) + Environment.NewLine);
        link.Write(wanted);
    }

    void UvApply()
    {
        var level = (Level)uvLevel.SelectedItem;
        if (!Ask("Try an undervolt of " + level.Value + " on all cores?\n\nSave your work first: if it is too much for your chip, the PC can crash.\nA restart clears it.")) return;
        int v = Math.Max(CpuLink.Deepest, level.Value);
        UvJob("Applying " + v + "...", delegate
        {
            UvSet(Enumerable.Repeat(v, link.Cores).ToArray());
            return "Applied and confirmed. Now run the 3-minute check.";
        });
    }

    void UvUndo()
    {
        UvJob("Putting your original values back...", delegate { UvSet(uvOriginal); return "Your original values are back."; });
    }

    void UvCheckClick()
    {
        if (uvStop != null) { uvStop.Cancel(); return; }
        var stop = new CancellationTokenSource();
        uvStop = stop;
        UvJob("Starting the check...", delegate
        {
            DateTime start = DateTime.Now;
            int bad = CoreCheck.Run(Math.Max(12, 176 / link.Cores), delegate(int core)
            {
                BeginInvoke((Action)delegate { uvStatus.Text = "Checking core " + (core + 1) + " of " + link.Cores + "..."; });
            }, stop.Token);
            int errors = CoreCheck.Events("Microsoft-Windows-WHEA-Logger", 0, start);
            if (bad < 0 && errors == 0)
                return "Passed. That is a good first sign, not proof. Real use over a few days is the real test.";
            UvSet(uvOriginal);
            return (bad >= 0 ? "Core " + (bad + 1) + " made a mistake" : "Windows logged a hardware error") + ", so your original values were put back. Use a gentler level.";
        });
    }

    async void UvTemperature()
    {
        if (link == null || uvTempBusy || Tabs.SelectedTab != uvTab || WindowState == FormWindowState.Minimized) return;
        uvTempBusy = true;
        try
        {
            CpuLink l = link;
            float? t = await Task.Run(() => l.Temperature());
            if (!IsDisposed) uvTemp.Text = t == null ? "CPU temperature is not available" : "CPU temperature: " + t.Value.ToString("0") + " °C";
        }
        catch (Exception) { uvTemp.Text = "CPU temperature is not available"; }
        finally { uvTempBusy = false; }
    }

    // Read-only check of the CPU link, used for testing: --probe <file>
    static int Probe(string file)
    {
        try
        {
            using (var l = new CpuLink())
            {
                int[] a = l.Read(), b = l.Read();
                File.WriteAllText(file, "OK " + l.Name + "\r\n" + UvDescribe(a) + "\r\nsame twice: " + a.SequenceEqual(b) +
                    "\r\ntemperature: " + l.Temperature() + "\r\n");
            }
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(file, "FAILED " + ex + "\r\n"); return 1; }
    }
}
