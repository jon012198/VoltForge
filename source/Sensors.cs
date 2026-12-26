// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Motherboard.Lpc;
using ZenStates.Core.OHWM;
using ZenStates.Core.PawnIo;

// Live readings. Everything here only reads; nothing changes a fan, a clock or a voltage.

static class HardwareLock
{
    static bool open;
    // The same named locks HWiNFO and FanControl use, so the tools take turns.
    public static void Open() { if (!open) { Mutexes.Open(); open = true; } }
}

// NVIDIA's own driver libraries. No administrator rights needed.
class GpuReader
{
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct Load { public uint Gpu, Memory; }
    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int Init();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int GetDevice(uint i, out IntPtr d);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")] static extern int GetTemp(IntPtr d, int sensor, out uint c);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")] static extern int GetPower(IntPtr d, out uint mw);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockInfo")] static extern int GetClock(IntPtr d, int type, out uint mhz);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")] static extern int GetLoad(IntPtr d, out Load l);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementLimit")] static extern int GetPowerLimit(IntPtr d, out uint mw);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")] static extern int GetReasons(IntPtr d, out ulong bits);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi)] static extern int GetName(IntPtr d, StringBuilder s, uint size);
    [StructLayout(LayoutKind.Sequential)] struct FanSpeed { public uint Version, Fan, Rpm; }
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetNumFans")] static extern int GetFans(IntPtr d, out uint n);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetFanSpeed_v2")] static extern int GetFan(IntPtr d, uint fan, out uint percent);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetFanSpeedRPM")] static extern int GetFanRpm(IntPtr d, ref FanSpeed s);
    bool noRpm; // older drivers only know percent
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrPcieLinkGeneration")] static extern int GetLinkSpeed(IntPtr d, out uint v);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrPcieLinkWidth")] static extern int GetLinkWidth(IntPtr d, out uint v);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPcieReplayCounter")] static extern int GetReplays(IntPtr d, out uint v);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")] static extern int GetMemory(IntPtr d, out Memory m);

    // Memory temperature is not in the library above, so it comes from the driver call other monitoring tools use.
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct Thermal
    {
        public uint Version, Mask;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public int[] Temps;
    }
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumCall([Out] IntPtr[] gpus, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ThermalCall(IntPtr gpu, ref Thermal t);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int VoltageCall(IntPtr gpu, byte[] status);
    VoltageCall voltage;
    int memorySensor = 9; // position of the memory sensor on RTX 20 to 40 cards

    // ASUS ROG Astral cards measure each of the six 12 V pins of the power connector. This only ever reads
    // that sensor; the matching write call is deliberately not here. Same address as LibreHardwareMonitor.
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct I2C
    {
        public uint Version, DisplayMask;
        public byte IsDdc, Address;
        public IntPtr Register;
        public uint RegisterSize;
        public IntPtr Data;
        public uint Size, Speed, SpeedKhz;
        public byte Port;
        public uint PortSet;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int I2CReadCall(IntPtr gpu, ref I2C info, ref uint read);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPciInfo_v3")] static extern int GetPci(IntPtr d, [Out] byte[] info);
    static readonly uint[] Astral = { 0x89EA1043, 0x8A611043, 0x89EC1043, 0x89E31043, 0x89DE1043 };
    I2CReadCall pins;
    public string Card = "";

    void SetupPins()
    {
        var pci = new byte[128];
        if (apiGpu == IntPtr.Zero || GetPci(device, pci) != 0) return;
        uint card = BitConverter.ToUInt32(pci, 32); // after a 16-byte name and four numbers
        Card = card.ToString("X8");
        if (Astral.Contains(card)) pins = Call<I2CReadCall>(0x4D7B0709);
    }

    // Twelve big-endian numbers, last pin first: volts then amps, in thousandths.
    public static Pin[] DecodePins(byte[] b)
    {
        var p = new Pin[6];
        for (int i = 0; i < 6; i++)
        {
            int at = (11 - i * 2) * 2;
            p[i] = new Pin { Amps = ((b[at] << 8) | b[at + 1]) / 1000f, Volts = ((b[at - 2] << 8) | b[at - 1]) / 1000f };
            if (p[i].Volts < 6 || p[i].Volts > 13 || p[i].Amps > 60) return null; // a failed read must not look like a healthy 0 A
        }
        return p;
    }

    Pin[] ReadPins()
    {
        if (pins == null) return null;
        IntPtr data = Marshal.AllocHGlobal(32);
        try
        {
            var buffer = new byte[24];
            Marshal.Copy(buffer, 0, data, 24);
            Marshal.WriteByte(data, 24, 0x80); // the sensor's first register
            var q = new I2C { Version = (uint)Marshal.SizeOf(typeof(I2C)) | (3 << 16), Address = 0x2B << 1, Register = data + 24, RegisterSize = 1, Data = data, Size = 24, Speed = 0xFFFF, SpeedKhz = 4, Port = 1, PortSet = 1 };
            uint read = 0;
            if (pins(apiGpu, ref q, ref read) != 0) return null;
            Marshal.Copy(data, buffer, 0, 24);
            return DecodePins(buffer);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    readonly IntPtr device;
    readonly bool ready;
    IntPtr apiGpu;
    ThermalCall thermal;
    uint mask;

    public GpuReader()
    {
        try { ready = Init() == 0 && GetDevice(0, out device) == 0; }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        if (ready) try { SetupMemoryTemp(); } catch (Exception) { thermal = null; }
        if (ready) try { SetupPins(); } catch (Exception) { pins = null; }
    }

    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")] static extern int Shutdown();

    public void Close() { if (ready) try { Shutdown(); } catch (EntryPointNotFoundException) { } }

    static T Call<T>(uint id) where T : class
    {
        IntPtr p = Query(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }

    void SetupMemoryTemp()
    {
        var init = Call<InitCall>(0x0150E828);
        var list = Call<EnumCall>(0xE5AC921F);
        var call = Call<ThermalCall>(0x65FE3AAD);
        var gpus = new IntPtr[64];
        int n;
        if (init == null || list == null || call == null || init() != 0 || list(gpus, out n) != 0 || n < 1) return;
        apiGpu = gpus[0];
        voltage = Call<VoltageCall>(0x465F9BCF);
        var name = new StringBuilder(96);
        if (GetName(device, name, 96) == 0 && name.ToString().Contains("RTX 50")) memorySensor = 2;
        for (int bit = 0; bit < 32; bit++) // find how many sensors this card accepts
        {
            Thermal t = Ask(1u << bit);
            if (call(apiGpu, ref t) != 0) { mask = (1u << bit) - 1; break; }
        }
        if (mask != 0) thermal = call;
    }

    static Thermal Ask(uint mask)
    {
        return new Thermal { Version = (uint)Marshal.SizeOf(typeof(Thermal)) | (2 << 16), Mask = mask, Reserved = new int[8], Temps = new int[32] };
    }

    public bool Lost;

    public void Read(Readings r)
    {
        if (!ready || Lost) return;
        uint v; Load l; Memory m;
        if (GetTemp(device, 0, out v) == 0) r.GpuTemp = v;
        if (GetPower(device, out v) == 0) r.GpuPower = v / 1000f;
        if (GetClock(device, 0, out v) == 0) r.GpuClock = v;
        if (GetClock(device, 2, out v) == 0) r.GpuMemoryClock = v;
        if (GetLoad(device, out l) == 0) { r.GpuLoad = l.Gpu; r.GpuMemoryLoad = l.Memory; }
        uint wide;
        if (GetLinkSpeed(device, out v) == 0 && GetLinkWidth(device, out wide) == 0 && v > 0 && wide > 0) r.GpuSlot = v * 100 + wide;
        if (GetReplays(device, out v) == 0) r.GpuSlotErrors = v;
        if (GetMemory(device, out m) == 0) { r.GpuMemory = m.Used / 1073741824f; r.GpuMemoryTotal = m.Total / 1073741824f; }
        if (GetPowerLimit(device, out v) == 0) r.GpuPowerLimit = v / 1000f;
        uint fans = 0;
        try { if (GetFans(device, out fans) != 0) fans = 0; } catch (EntryPointNotFoundException) { }
        for (uint i = 0; i < fans; i++)
        {
            var f = new FanNow();
            if (GetFan(device, i, out v) == 0) f.Percent = v;
            var s = new FanSpeed { Version = 12u | (1u << 24), Fan = i };
            try { if (!noRpm && GetFanRpm(device, ref s) == 0) f.Rpm = s.Rpm; } catch (EntryPointNotFoundException) { noRpm = true; }
            r.Fans["gpu/" + i] = f;
            if (f.Percent != null) r.GpuFan = Math.Max(r.GpuFan ?? 0, f.Percent.Value);
        }
        ulong bits;
        if (GetReasons(device, out bits) == 0) r.GpuLimit = Limit(bits);
        if (voltage != null)
        {
            var b = new byte[76];
            BitConverter.GetBytes(76u | (1u << 16)).CopyTo(b, 0);
            uint uv = voltage(apiGpu, b) == 0 ? BitConverter.ToUInt32(b, 40) : 0;
            if (uv > 300000 && uv < 1500000) r.GpuVolts = uv / 1000000f;
        }
        r.HasPins = pins != null;
        r.Pins = ReadPins();
        if (thermal != null)
        {
            Thermal t = Ask(mask);
            if (thermal(apiGpu, ref t) == 0 && t.Temps[memorySensor] > 0) r.GpuMemoryTemp = Sane(t.Temps[memorySensor] / 256f);
        }
    }

    // Why the card is not running any faster, most important reason first.
    public static string Limit(ulong bits)
    {
        return (bits & 0x60) != 0 ? "heat" : (bits & 0x80) != 0 ? "the power supply asking it to slow down" : (bits & 0x4) != 0 ? "its power limit"
            : (bits & 0x8) != 0 ? "a safety slowdown" : (bits & 0x2) != 0 ? "a speed limit that was set" : (bits & 0x400) != 0 ? "its highest safe voltage, which is normal" : "";
    }

    static float? Sane(float c) { return c > 5 && c < 125 ? c : (float?)null; }
}

class Pin { public float Volts, Amps; }

class Readings
{
    public float? CpuTemp, CpuCoreTemp, CpuPower, CpuClock, CpuLoad;
    public float? GpuTemp, GpuMemoryTemp, GpuPower, GpuClock, GpuLoad, GpuMemory, GpuMemoryTotal, GpuPowerLimit, GpuVolts;
    public float? GpuMemoryClock, GpuMemoryLoad, GpuFan, GpuSlot, GpuSlotErrors; // the slot as generation * 100 + lanes
    public float? RamUsed, RamTotal, DriveTemp;

    // A sensor that answers nonsense counts as one that does not answer. Above all the fans must never follow it.
    static readonly System.Reflection.FieldInfo[] numbers = typeof(Readings).GetFields().Where(f => f.FieldType == typeof(float?)).ToArray();
    public void Clean()
    {
        if (CpuClock < 100) CpuClock = null; // a missed measurement
        foreach (var f in numbers) { var v = (float?)f.GetValue(this); if (v != null && (float.IsNaN(v.Value) || float.IsInfinity(v.Value))) f.SetValue(this, null); }
    }
    public string GpuLimit = "";
    public Dictionary<string, float> Board = new Dictionary<string, float>();
    public Dictionary<string, FanNow> Fans = new Dictionary<string, FanNow>();
    public Pin[] Pins;
    public bool HasPins;
}

class SensorHub
{
    // Names for the X870 AORUS ELITE WIFI7 ICE, as mapped by LibreHardwareMonitor.
    static readonly string[] Main = { "System #1", "Chipset", "CPU socket", "PCIe x16", "VRM", "External #1" };
    static readonly string[] Second = { "PCIe x4", "External #2", "System #2" };
    readonly object gate = new object();
    GpuReader gpu = new GpuReader();
    double gpuAt;
    readonly AmdFamily17 cpu;
    readonly ISuperIO[] chips = new ISuperIO[0];
    public readonly string Problem = "";
    readonly Stopwatch clock = Stopwatch.StartNew();
    double lastTime, joules;
    uint lastEnergy;
    bool haveEnergy;

    public SensorHub(bool admin)
    {
        if (!admin) return;
        try
        {
            if (!PawnIo.IsInstalled) throw new Exception("The PawnIO driver is not installed, so CPU and water cannot be read.");
            HardwareLock.Open();
            uint lo, hi;
            if (Pc.Amd)
            {
                var c = new AmdFamily17();
                if (!c.IsLoaded) throw new Exception(Pawn.Old ? "Your PawnIO driver is an old version and did not start. Choose Update the CPU driver below." : "The PawnIO driver is installed but did not start. Restart the PC. If that does not help, install it again from https://pawnio.eu");
                cpu = c;
            }
            if (cpu != null && cpu.ReadMsr(0xC0010299, out lo, out hi)) joules = Math.Pow(0.5, (lo >> 8) & 0x1F); // energy per count
            chips = new LpcIO(new SMBios()).SuperIO;
            if (chips.Length == 0) Problem = "The motherboard sensors did not answer.";
        }
        catch (Exception ex) { Problem = ex.Message; }
    }

    [StructLayout(LayoutKind.Sequential)] struct Memory { public uint Size, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
    volatile object drive;
    Task driveTask;
    double driveAt = -60;

    public void LoseCard() { gpu.Lost = true; gpuAt = -60; } // for the tests

    public Readings Read()
    {
        lock (gate)
        {
            var r = new Readings();
            gpu.Read(r);
            // After a driver crash, or when Windows started this app before the driver, the card has to be looked up again.
            if (r.GpuTemp == null && clock.Elapsed.TotalSeconds - gpuAt >= 30)
            {
                gpuAt = clock.Elapsed.TotalSeconds;
                gpu.Close();
                gpu = new GpuReader();
                gpu.Read(r);
            }
            var m = new Memory { Size = (uint)Marshal.SizeOf(typeof(Memory)) };
            if (GlobalMemoryStatusEx(ref m)) { r.RamTotal = m.Total / 1073741824f; r.RamUsed = (m.Total - m.Free) / 1073741824f; }
            // On the side: a drive that hangs must never hold up the fans.
            if (clock.Elapsed.TotalSeconds - driveAt >= 10 && (driveTask == null || driveTask.IsCompleted))
            {
                bool first = driveTask == null;
                driveAt = clock.Elapsed.TotalSeconds;
                driveTask = Task.Run(delegate { try { drive = Smart.Hottest(); } catch (Exception) { drive = null; } });
                if (first) driveTask.Wait(400);
            }
            r.DriveTemp = clock.Elapsed.TotalSeconds - driveAt > 60 ? null : (float?)drive;
            ReadCpu(r);
            foreach (ISuperIO chip in chips)
            {
                string[] names = Pc.Board != MainForm.MyBoard ? null : chip.Chip == Chip.IT8696E ? Main : chip.Chip == Chip.IT87952E ? Second : null;
                chip.Update();
                for (int i = 0; i < chip.Fans.Length; i++)
                    if (chip.Fans[i] != null) r.Fans[RealFans.Key(chip, i)] = new FanNow { Rpm = chip.Fans[i], Percent = i < chip.Controls.Length ? chip.Controls[i] : null };
                for (int i = 0; i < chip.Temperatures.Length; i++)
                {
                    float? t = chip.Temperatures[i];
                    if (!(t > 5 && t < 120)) continue; // also when it is not a number // an empty header reads as nonsense
                    r.Board[names != null && i < names.Length ? names[i] : chip.Chip + " #" + (i + 1)] = t.Value;
                }
            }
            r.Clean();
            return r;
        }
    }

    void ReadCpu(Readings r)
    {
        foreach (var row in Sys.Wmi("root\\cimv2", "SELECT Name, PercentProcessorPerformance, ProcessorFrequency, PercentProcessorUtility FROM Win32_PerfFormattedData_Counters_ProcessorInformation"))
        {
            string n = Convert.ToString(row["Name"]);
            if (n == "_Total") r.CpuLoad = Math.Min(100, Convert.ToSingle(row["PercentProcessorUtility"]));
            else if (!n.EndsWith("_Total"))
                r.CpuClock = Math.Max(r.CpuClock ?? 0, Convert.ToSingle(row["ProcessorFrequency"]) * Convert.ToSingle(row["PercentProcessorPerformance"]) / 100f);
        }
        if (cpu == null) return;
        r.CpuTemp = CpuLink.ReadTemp(cpu);
        uint raw, high;
        if (Mutexes.WaitPciBus(1000))
        {
            try
            {
                uint at = Pc.ChipletSensor(Pc.Family, Pc.CpuModel);
                for (uint i = 0; at != 0 && i < 2; i++) // the hotter of two chiplets
                {
                    if (!cpu.ReadSmnNoLock(at + 4 * i, out raw) || raw == 0xFFFFFFFF || (raw & 0x800) == 0) continue;
                    float t = (raw & 0x7FF) * 0.125f - 49f;
                    if (t > 0 && t < 125) r.CpuCoreTemp = Math.Max(r.CpuCoreTemp ?? 0, t);
                }
            }
            finally { Mutexes.ReleasePciBus(); }
        }
        if (joules > 0 && cpu.ReadMsr(0xC001029B, out raw, out high))
        {
            double now = clock.Elapsed.TotalSeconds;
            if (haveEnergy && now - lastTime > 0.2)
            {
                double w = unchecked(raw - lastEnergy) * joules / (now - lastTime); // the counter wraps; unchecked handles it
                if (w > 0 && w < 400) r.CpuPower = (float)w;
            }
            lastEnergy = raw; lastTime = now; haveEnergy = true;
        }
    }
}

partial class MainForm
{
    class Row_
    {
        public string Name, Unit, Normal, Format = "0", About = "";
        public float? Warn;
        public Func<Readings, float?> Get;
        public Func<float, string> Text; // for values that are not simply a number
        public float? Low, High;
        public double Sum;
        public int Count;
        public ListViewItem Item;
        public readonly List<KeyValuePair<DateTime, float>> Past = new List<KeyValuePair<DateTime, float>>();
    }

    class WaterChoice
    {
        public string Key, Text;
        public override string ToString() { return Text; }
    }

    TabPage tempsTab;
    ListView temps = new ListView();
    Label tempsNote;
    Tile cpuTile = new Tile("CPU", Theme.Gold), gpuTile = new Tile("GPU", Theme.Violet), waterTile = new Tile("Water loop", Theme.Blue);
    PinPanel tempsPins = new PinPanel();
    ComboBox waterPick = new ThemedCombo();
    SensorHub hub;
    List<Row_> rows;
    string waterKey;
    bool tempsBusy, tempsOpened, fillingWater;
    Timer tempsTimer = new Timer();
    static string WaterFile { get { return Path.Combine(UserDir, "water-sensor.txt"); } }

    float? Board(Readings r, string key)
    {
        float v;
        return key != null && r.Board.TryGetValue(key, out v) ? v : (float?)null;
    }

    TabPage TempsPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Temps and power", out g);
        rows = new List<Row_>
        {
            new Row_ { Name = "CPU temperature", Unit = " °C", Warn = 90, Normal = "40-85. It slows itself down at 95", Get = r => r.CpuTemp },
            new Row_ { Name = "CPU cores", Unit = " °C", Warn = 90, Normal = "Often 5-15 below CPU temperature", Get = r => r.CpuCoreTemp },
            new Row_ { Name = "GPU temperature", Unit = " °C", Warn = 83, Normal = "Under 75 in games", Get = r => r.GpuTemp },
            new Row_ { Name = "GPU memory", Unit = " °C", Warn = 95, Normal = "Under 90", Get = r => r.GpuMemoryTemp },
            new Row_ { Name = "Water", Unit = " °C", Warn = 50, Normal = "25-40. Keep it under 50", Get = r => Board(r, waterKey) },
            new Row_ { Name = "VRM (CPU power)", Unit = " °C", Warn = 95, Normal = "Under 80", Get = r => Board(r, "VRM") },
            new Row_ { Name = "Chipset", Unit = " °C", Warn = 90, Normal = "Under 75", Get = r => Board(r, "Chipset") },
            new Row_ { Name = "CPU power", Unit = " W", Normal = "Depends on the CPU", Get = r => r.CpuPower },
            new Row_ { Name = "CPU top speed", Unit = " MHz", Normal = "", Get = r => r.CpuClock },
            new Row_ { Name = "CPU load", Unit = " %", Normal = "", Get = r => r.CpuLoad },
            new Row_ { Name = "GPU power", Unit = " W", Normal = "", Get = r => r.GpuPower },
            new Row_ { Name = "GPU voltage", Unit = " V", Format = "0.000", Normal = "Lower at the same speed is cooler", Get = r => r.GpuVolts },
            new Row_ { Name = "GPU speed", Unit = " MHz", Normal = "", Get = r => r.GpuClock },
            new Row_ { Name = "GPU load", Unit = " %", Normal = "95-99 in games is good", Get = r => r.GpuLoad },
            new Row_ { Name = "GPU memory used", Unit = " GB", Format = "0.0", Normal = "", Get = r => r.GpuMemory },
            new Row_ { Name = "GPU memory speed", Unit = " MHz", Normal = "Full in games. Fast screens keep it high", Get = r => r.GpuMemoryClock, About = "How fast the graphics memory runs" },
            new Row_ { Name = "GPU memory load", Unit = " %", Normal = "", Get = r => r.GpuMemoryLoad, About = "How busy the graphics memory is, not how full" },
            new Row_ { Name = "GPU fans", Unit = " %", Normal = "0 when cool, on many cards", Get = r => r.GpuFan, About = "The fastest fan on the card" },
            new Row_ { Name = "GPU slot speed", Unit = "", Normal = "Gen 1 when idle, full in games", Get = r => r.GpuSlot, Text = v => "Gen " + (int)v / 100 + " x" + (int)v % 100, About = "The PCIe connection between card and motherboard" },
            new Row_ { Name = "GPU slot errors", Unit = "", Normal = "0. If it grows, check the riser", Get = r => r.GpuSlotErrors, Text = v => v.ToString("0"), About = "Data sent again over PCIe. A growing number points to the slot, a riser or how the card sits" },
            new Row_ { Name = "Hottest drive", Unit = " °C", Warn = 75, Normal = "35-70", Get = r => r.DriveTemp, About = "The warmest of your NVMe drives, read every 10 seconds" },
            new Row_ { Name = "PC memory used", Unit = " GB", Format = "0.0", Normal = "", Get = r => r.RamUsed, About = "RAM that Windows and your programs use" }
        };
        // Only the known board says which of its sensors is which.
        if (!IsMyBoard()) rows.RemoveAll(r => r.Name.StartsWith("VRM") || r.Name == "Chipset");
        if (!Pc.Amd) rows.RemoveAll(r => r.Name == "CPU cores" || r.Name == "CPU temperature" || r.Name == "CPU power");
        waterKey = Disk.Word(WaterFile);
        if (waterKey == "") waterKey = null;
        TableLayoutPanel top = tempsTop = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Height = Ui.S(130), Dock = DockStyle.Fill, Margin = new Padding(0) };
        top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (Tile t in new[] { cpuTile, gpuTile, waterTile }) { top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f)); top.Controls.Add(t); tips.SetToolTip(t, "The line shows the last few minutes."); }
        Add(g, top, false);
        tempsPins.Visible = false;
        Add(g, tempsPins, false);
        tempsNote = Text_("Reading sensors...");
        tempsNote.Tag = "accent";
        Add(g, tempsNote, false);
        temps.View = View.Details;
        temps.FullRowSelect = true;
        temps.BorderStyle = BorderStyle.FixedSingle;
        temps.Columns.Add("Sensor", Ui.Z(215));
        temps.Columns.Add("Now", Ui.Z(114));
        temps.Columns.Add("Lowest", Ui.Z(114));
        temps.Columns.Add("Highest", Ui.Z(114));
        temps.Columns.Add("Average", Ui.Z(114));
        temps.Columns.Add("What is normal", Ui.Z(320));
        UseLimits();
        foreach (Row_ r in rows)
        {
            r.Item = new ListViewItem(new[] { r.Name, "-", "-", "-", "-", r.Normal });
            Theme.Paint(r.Item);
            temps.Items.Add(r.Item);
        }
        Add(g, temps, true);
        GraphControls(g);
        waterPick.DropDownStyle = ComboBoxStyle.DropDownList;
        waterPick.Width = Ui.Z(280);
        waterPick.Margin = new Padding(3, 8, 8, 3);
        waterPick.DropDown += delegate { FillWater(lastReadings); };
        waterPick.SelectedIndexChanged += delegate
        {
            var c = waterPick.SelectedItem as WaterChoice;
            if (fillingWater || c == null) return;
            waterKey = c.Key;
            ResetRow(rows.First(x => x.Name == "Water"));
            Disk.Save(WaterFile, waterKey);
        };
        Label pick = Text_("Water sensor:");
        pick.Margin = new Padding(3, 11, 3, 3);
        FlowLayoutPanel bottom = Row(pick, waterPick, Btn("Choose readings", delegate { OpenLooks(RowsGroup); }, false), Btn("Reset lowest/highest", delegate { foreach (Row_ r in rows) ResetRow(r); Array.Clear(tempsPins.High, 0, 6); }, false));
        SetupAlerts();
        bottom.Controls.Add(alertButton);
        if (!Sys.IsAdmin()) bottom.Controls.Add(Btn("Unlock CPU and water", delegate { Unlock("--temps"); }, true));
        pawnButton = Btn(Pawn.Missing ? "Install the CPU driver" : "Update the CPU driver", delegate { GetPawn("--temps"); }, true);
        pawnButton.Visible = Sys.IsAdmin() && Pawn.Missing;
        bottom.Controls.Add(pawnButton);
        Add(g, bottom, false);
        waterPick.Enabled = Sys.IsAdmin();
        FormClosed += delegate { KeepTick(); };
        tempsTimer.Interval = 1500;
        tempsTimer.Tick += delegate
        {
            KeepTick();
            if (tempsBusy && DateTime.Now - tempsAsked > TimeSpan.FromSeconds(15)) { tempsNote.Tag = "warn"; tempsNote.ForeColor = Theme.WarnText; tempsNote.Text = "The sensors have not answered for a while, so these numbers are old. If this stays, close the app and open it again."; }
            UpdateTemps();
        };
        tempsTimer.Start();
        FormClosing += delegate(object o, FormClosingEventArgs e) { if (!e.Cancel) tempsTimer.Stop(); };
        return p;
    }

    Readings lastReadings;
    TableLayoutPanel tempsTop;

    void Normal(string row, string text) { ListViewItem i = rows.First(x => x.Name == row).Item; if (i.SubItems[5].Text != text) i.SubItems[5].Text = text; }

    static void ResetRow(Row_ r) { r.Low = r.High = null; r.Sum = r.Count = 0; }

    void FillWater(Readings r)
    {
        if (r == null) return;
        fillingWater = true;
        waterPick.Items.Clear();
        foreach (var b in r.Board)
            waterPick.Items.Add(new WaterChoice { Key = b.Key, Text = b.Key + "  (" + b.Value.ToString("0") + " °C now)" });
        for (int i = 0; i < waterPick.Items.Count; i++)
            if (((WaterChoice)waterPick.Items[i]).Key == waterKey) waterPick.SelectedIndex = i;
        fillingWater = false;
    }

    // Starts when the page is first opened, then keeps going so lowest and highest cover a whole gaming session.
    DateTime tempsAsked;

    async void UpdateTemps()
    {
        // Hidden, with alerts off and Temps never opened, nobody needs the readings.
        if (tempsBusy || (hub != null && !fansOn && !stressOn && trialNow == null && tuneStop == null && phone == null && !OverlayOn && !tempsOpened && !alerts && !Prefs.On("record", true) && !Logging && (!Visible || WindowState == FormWindowState.Minimized))) return;
        tempsBusy = true;
        tempsAsked = DateTime.Now;
        tempsTimer.Interval = Pace(Prefs.Number("pace", 1500, Paces), fansOn || stressOn, tempsOpened || inGame || trialNow != null || phone != null);
        try
        {
            Readings r = await Task.Run(delegate
            {
                if (hub == null) hub = new SensorHub(Sys.IsAdmin());
                return hub.Read();
            });
            if (!IsDisposed) ShowTemps(r);
        }
        catch (Exception ex) { if (!IsDisposed) tempsNote.Text = ex.Message; }
        finally { tempsBusy = false; }
    }

    // While the app runs the fans it must keep up with the heat, whatever was chosen.
    static int Pace(int chosen, bool fans, bool open) { return fans ? Math.Min(chosen, 1500) : open ? chosen : Math.Max(chosen, 3000); }

    void ShowTemps(Readings r)
    {
        r.Clean();
        bool first = lastReadings == null;
        lastReadings = r;
        // A plug-in probe goes on one of the two external headers, and an empty header gives no reading.
        if (waterKey == null) waterKey = new[] { "External #1", "External #2" }.FirstOrDefault(k => r.Board.ContainsKey(k));
        if (first) FillWater(r);
        {
            if (r.GpuPowerLimit != null) Normal("GPU power", "Up to " + r.GpuPowerLimit.Value.ToString("0"));
            if (r.RamTotal != null) Normal("PC memory used", "Out of " + r.RamTotal.Value.ToString("0"));
            if (r.GpuMemoryTotal != null) Normal("GPU memory used", "Out of " + r.GpuMemoryTotal.Value.ToString("0"));
        }
        var hot = new List<string>();
        DateTime now = DateTime.Now;
        foreach (Row_ x in rows)
        {
            float? v = x.Get(r);
            // nonsense was taken out by Clean
            if (v != null)
            {
                x.Low = Math.Min(x.Low ?? v.Value, v.Value);
                x.High = Math.Max(x.High ?? v.Value, v.Value);
                x.Sum += v.Value;
                x.Count++;
                Remember(x, v.Value, now);
            }
            string[] text = { Show(v, x), Show(x.Low, x), Show(x.High, x), x.Text != null || x.Count == 0 ? "-" : Show((float)(x.Sum / x.Count), x) };
            for (int i = 0; i < text.Length; i++)
                if (x.Item.SubItems[i + 1].Text != text[i]) x.Item.SubItems[i + 1].Text = text[i];
            string tag = v != null && x.Warn != null && v >= x.Warn ? "warn" : null;
            if (tag != null) hot.Add(x.Name);
            if ((x.Item.Tag as string) != tag) { x.Item.Tag = tag; Theme.Paint(x.Item); }
        }
        if (Tabs.SelectedTab == tempsTab && IsDeep(1)) ShowGraph();
        float? water = Board(r, waterKey);
        SetTile(cpuTile, r.CpuTemp, CpuLimit - 5, CpuLimit + 2, Join(Part(r.CpuPower, " W"), Part(r.CpuClock, " MHz"), Part(r.CpuLoad, "% load")));
        SetTile(gpuTile, r.GpuTemp, GpuLimit - 8, GpuLimit, Join(Part(r.GpuPower, " W"), Part(r.GpuClock, " MHz"), Part(r.GpuLoad, "% load")));
        SetTile(waterTile, water, WaterLimit - 8, WaterLimit, water == null ? (Sys.IsAdmin() ? "Pick its sensor below" : "Unlock to see this") : "Keep it under " + WaterLimit + "°");
        cpuTile.Add(r.CpuTemp);
        gpuTile.Add(r.GpuTemp);
        waterTile.Add(water);
        ShowStrip(r, water);
        FanTick(r); // first, so nothing that fails below can hold up the fans
        StressTick(r, water);
        TuneTick(r);
        if (phone != null) phone.Data = PhoneData(r);
        Record(r, water);
        if (tray != null && tray.Visible) tray.Text = "VoltForge" + (r.GpuTemp == null ? "" : "\nGPU " + Degrees(r.GpuTemp)) + (r.CpuTemp == null ? "" : "   CPU " + Degrees(r.CpuTemp)) + (water == null ? "" : "   Water " + Degrees(water));
        tempsPins.Visible = r.HasPins;
        if (r.HasPins) tempsPins.Set(r.Pins);
        if (r.HasPins && tempsPins.Now == State.Hot) hot.Insert(0, "GPU power cable");
        Alert(hot.Concat(r.Pins != null && tempsPins.Now == State.Warm && tempsPins.Word.StartsWith("Uneven") ? new[] { "Uneven GPU power cable" } : new string[0]).ToList());
        string why = Pawn.Why(Sys.IsAdmin(), Pc.Amd, r.CpuTemp != null, hub.Problem);
        if (Sys.IsAdmin() && hub.Problem != "" && Pawn.Old) pawnButton.Visible = true;
        tempsNote.Tag = hot.Count > 0 ? "warn" : "accent";
        tempsNote.ForeColor = hot.Count > 0 ? Theme.WarnText : Theme.For(tempsNote).A;
        tempsNote.Text = hot.Count > 0 ? "Too high: " + string.Join(", ", hot)
            : pawnBusy ? "Getting PawnIO... Windows may ask for permission." : why != "" ? why : "Everything is in a normal range.";
    }

    static void SetTile(Tile t, float? v, float warm, float hot, string detail)
    {
        State s = v == null ? State.None : v >= hot ? State.Hot : v >= warm ? State.Warm : State.Good;
        t.Set(Degrees(v), s, s == State.Hot ? "Too hot" : s == State.Warm ? "Warm" : s == State.Good ? "Normal" : "", detail);
    }

    static string Part(float? v, string unit) { return v == null || float.IsNaN(v.Value) ? "" : v.Value.ToString("0") + unit; }
    static string Join(params string[] parts) { return string.Join("  ·  ", parts.Where(x => x != "")); }
    static string Show(float? v, Row_ x) { return v == null ? "-" : x.Text != null ? x.Text(v.Value) : v.Value.ToString(x.Format) + x.Unit; }
    static string Degrees(float? v) { return v == null || float.IsNaN(v.Value) ? "--" : v.Value.ToString("0") + "°"; }

    // Read-only list of every sensor, used for testing: --probe-sensors <file>
    static int ProbeSensors(string file)
    {
        try
        {
            var h = new SensorHub(Sys.IsAdmin());
            h.Read();
            System.Threading.Thread.Sleep(1200);
            Readings r = h.Read();
            var sb = new StringBuilder();
            foreach (FieldInfo f in typeof(Readings).GetFields())
                if (f.FieldType == typeof(float?)) sb.AppendLine(f.Name + ": " + (f.GetValue(r) ?? "none"));
            foreach (var b in r.Board) sb.AppendLine("board " + b.Key + ": " + b.Value);
            sb.AppendLine("problem: " + h.Problem);
            sb.AppendLine("astral pins: supported " + r.HasPins + (r.Pins == null ? ", no reading" : ""));
            if (r.Pins != null) foreach (Pin x in r.Pins) sb.AppendLine("  " + x.Volts.ToString("0.000") + " V  " + x.Amps.ToString("0.000") + " A");
            if (r.Pins != null) sb.AppendLine("  total " + r.Pins.Sum(x => x.Volts * x.Amps).ToString("0.0") + " W");
            File.WriteAllText(file, sb.ToString());
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(file, "FAILED " + ex); return 1; }
    }
}
