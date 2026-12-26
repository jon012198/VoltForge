// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Graphics card tuning through NVIDIA's own driver library (NVML), which works for every card brand.
// Nothing is written to the card's BIOS and no voltage is ever set directly, so a restart returns it to standard.

class GpuSettings
{
    public int Core, Memory; // added to the standard speeds, in MHz
    public int Power;        // watts, 0 when this card does not allow changing it
    public int Cap;          // highest core speed in MHz, 0 for none

    public GpuSettings Copy() { return (GpuSettings)MemberwiseClone(); }
    public bool Same(GpuSettings o) { return SameReadable(o) && Cap == o.Cap; }
    // The driver cannot report the speed limit, so a check after writing covers the other three.
    public bool SameReadable(GpuSettings o) { return Core == o.Core && Memory == o.Memory && Power == o.Power; }
    public string Save() { return Core + "," + Memory + "," + Power + "," + Cap; }

    public static GpuSettings Load(string s)
    {
        int[] v = s.Split(',').Select(x => int.Parse(x)).ToArray();
        if (v.Length != 4) throw new FormatException();
        return new GpuSettings { Core = v[0], Memory = v[1], Power = v[2], Cap = v[3] };
    }

    public override string ToString()
    {
        return "core " + Signed(Core) + " MHz, memory " + Signed(Memory) + " MHz" + (Power > 0 ? ", power limit " + Power + " W" : "") + (Cap > 0 ? ", top speed " + Cap + " MHz" : "");
    }

    public static string Signed(int v) { return (v > 0 ? "+" : "") + v; }
}

// What a card allows, and how to change it. Separate from the driver so the rules can be tested without touching a card.
abstract class GpuTuner
{
    public string Name = "", Bios = "";
    public uint Model; // the card maker's own number for it
    public int CoreMin, CoreMax, MemoryMin, MemoryMax, PowerMin, PowerMax, PowerUsual, TopClock;

    protected abstract void SetCore(int mhz);
    protected abstract void SetMemory(int mhz);
    protected abstract void SetPower(int watts);
    protected abstract void SetCap(int mhz);
    // The speed limit comes back as 0 because the driver cannot report it.
    public abstract GpuSettings Read();

    public GpuSettings Standard { get { return new GpuSettings { Power = PowerUsual }; } }

    // Kept well inside what the driver would accept: its own limits go far past what any card can run.
    protected void Narrow(int coreMin, int coreMax, int memMin, int memMax, int topMemory)
    {
        int core = TopClock * 13 / 100 / 5 * 5, mem = topMemory * 2 * 13 / 100 / 100 * 100;
        CoreMin = Math.Min(0, Math.Max(coreMin, -core)); CoreMax = Math.Max(0, Math.Min(coreMax, core));
        MemoryMin = Math.Min(0, Math.Max(memMin, -1000)); MemoryMax = Math.Max(0, Math.Min(memMax, mem));
    }

    static int Within(int v, int low, int high) { return Math.Max(low, Math.Min(high, v)); }

    public int LowestCap { get { return TopClock * 55 / 100 / 15 * 15; } }

    public GpuSettings Fit(GpuSettings s)
    {
        return new GpuSettings
        {
            Core = Within(s.Core, CoreMin, CoreMax), Memory = Within(s.Memory, MemoryMin, MemoryMax),
            Power = PowerUsual == 0 ? 0 : Within(s.Power, PowerMin, PowerMax),
            Cap = s.Cap <= 0 || s.Cap >= TopClock ? 0 : Math.Max(LowestCap, s.Cap)
        };
    }

    // Goes from one state to another, checks it, and goes back if anything is refused.
    public void Write(GpuSettings from, GpuSettings wanted)
    {
        if (!Fit(wanted).Same(wanted)) throw new Exception("Those values are outside what this card allows. Nothing was changed.");
        try
        {
            Send(from, wanted);
            if (!Read().SameReadable(wanted)) throw new Exception("The driver did not keep the new values.");
        }
        catch (Exception ex)
        {
            try { Send(new GpuSettings { Core = CoreMax, Memory = MemoryMax, Power = PowerMax, Cap = 0 }, from); }
            catch (Exception) { throw new Exception(ex.Message + " Going back also failed: restart the PC now to clear it."); }
            throw new Exception(ex.Message + " The previous settings were put back.");
        }
    }

    // The limit on top speed is what keeps an undervolt stable. So the core offset is lowered before
    // the limit is moved, and raised only after it.
    void Send(GpuSettings from, GpuSettings to)
    {
        if (to.Core < from.Core) SetCore(to.Core);
        if (to.Memory < from.Memory) SetMemory(to.Memory);
        SetCap(to.Cap);
        if (PowerUsual > 0) SetPower(to.Power);
        if (to.Core >= from.Core) SetCore(to.Core);
        if (to.Memory >= from.Memory) SetMemory(to.Memory);
    }
}

class NvidiaTuner : GpuTuner
{
    [StructLayout(LayoutKind.Sequential)] struct Offset { public uint Version; public int Type, State, Mhz, Min, Max; }
    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int Init();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int GetDevice(uint i, out IntPtr d);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi)] static extern int GetName(IntPtr d, System.Text.StringBuilder s, uint size);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMaxClockInfo")] static extern int GetMaxClock(IntPtr d, int type, out uint mhz);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockOffsets")] static extern int GetOffset(IntPtr d, ref Offset o);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetClockOffsets")] static extern int SetOffset(IntPtr d, ref Offset o);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementLimitConstraints")] static extern int GetPowerRange(IntPtr d, out uint min, out uint max);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementDefaultLimit")] static extern int GetPowerUsual(IntPtr d, out uint mw);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementLimit")] static extern int GetPowerLimit(IntPtr d, out uint mw);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetPowerManagementLimit")] static extern int SetPowerLimit(IntPtr d, uint mw);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetGpuLockedClocks")] static extern int LockClocks(IntPtr d, uint min, uint max);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceResetGpuLockedClocks")] static extern int UnlockClocks(IntPtr d);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetSupportedMemoryClocks")] static extern int GetMemoryClocks(IntPtr d, ref uint count, [Out] uint[] mhz);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetSupportedGraphicsClocks")] static extern int GetCoreClocks(IntPtr d, uint memory, ref uint count, [Out] uint[] mhz);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetVbiosVersion", CharSet = CharSet.Ansi)] static extern int GetBios(IntPtr d, System.Text.StringBuilder s, uint size);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPciInfo_v3")] static extern int GetPci(IntPtr d, [Out] byte[] info);

    const int CoreType = 0, MemoryType = 2;
    readonly IntPtr device;
    readonly uint idle; // slowest speed the card can rest at, so a speed limit never stops it from idling

    public NvidiaTuner()
    {
        try
        {
            if (Init() != 0 || GetDevice(0, out device) != 0) throw new Exception("NVIDIA's driver did not answer.");
            var name = new System.Text.StringBuilder(96);
            if (GetName(device, name, 96) == 0) Name = name.ToString();
            var bios = new System.Text.StringBuilder(64);
            if (GetBios(device, bios, 64) == 0) Bios = bios.ToString().ToUpperInvariant();
            var pci = new byte[128];
            if (GetPci(device, pci) == 0) Model = BitConverter.ToUInt32(pci, 32);
            uint top, memory, low, high, usual;
            Need(GetMaxClock(device, CoreType, out top), "read the top speed");
            Need(GetMaxClock(device, MemoryType, out memory), "read the memory speed");
            Offset c = Get(CoreType), m = Get(MemoryType);
            TopClock = StandardTop((int)top, c.Mhz);
            Narrow(c.Min, c.Max, m.Min, m.Max, (int)memory);
            // Laptops usually do not allow this one.
            if (GetPowerRange(device, out low, out high) == 0 && GetPowerUsual(device, out usual) == 0 && low < high)
            {
                PowerMin = (int)((low + 999) / 1000); PowerMax = (int)(high / 1000); PowerUsual = (int)(usual / 1000);
            }
            idle = SlowestSpeed();
        }
        catch (DllNotFoundException) { throw new Exception("There is no NVIDIA driver on this PC."); }
        catch (EntryPointNotFoundException) { throw new Exception("This NVIDIA driver is too old for tuning. Update it first."); }
    }

    // The reported top speed may include an offset that is already on, so it is remembered from when there was none.
    int StandardTop(int reported, int offset)
    {
        string file = Path.Combine(MainForm.UserDir, "gpu-top-speed.txt");
        try
        {
            string[] f = File.Exists(file) ? File.ReadAllLines(file) : new string[0];
            int known;
            bool ours = f.Length == 2 && f[0] == Name && int.TryParse(f[1], out known) && known > 0;
            if (offset != 0) return ours ? int.Parse(f[1]) : reported;
            if (!ours || int.Parse(f[1]) != reported)
            {
                Directory.CreateDirectory(MainForm.UserDir);
                File.WriteAllLines(file, new[] { Name, reported.ToString() });
            }
        }
        catch (Exception) { }
        return reported;
    }

    uint SlowestSpeed()
    {
        uint n = 256;
        var mem = new uint[256];
        if (GetMemoryClocks(device, ref n, mem) != 0 || n == 0) return 210;
        uint slow = mem.Take((int)n).Min(), k = 1024;
        var core = new uint[1024];
        return GetCoreClocks(device, slow, ref k, core) == 0 && k > 0 ? core.Take((int)k).Min() : 210;
    }

    static void Need(int code, string what)
    {
        if (code == 0) return;
        throw new Exception(code == 4 ? "Windows needs administrator permission to " + what + "."
            : code == 3 ? "This card does not let the app " + what + "." : "The driver refused to " + what + " (code " + code + ").");
    }

    Offset Get(int type)
    {
        var o = new Offset { Version = (uint)Marshal.SizeOf(typeof(Offset)) | (1u << 24), Type = type, State = 0 };
        Need(GetOffset(device, ref o), "read the speed settings");
        return o;
    }

    void Set(int type, int mhz, string what)
    {
        var o = new Offset { Version = (uint)Marshal.SizeOf(typeof(Offset)) | (1u << 24), Type = type, State = 0, Mhz = mhz };
        Need(SetOffset(device, ref o), what);
    }

    public override GpuSettings Read()
    {
        uint mw = 0;
        if (PowerUsual > 0) Need(GetPowerLimit(device, out mw), "read the power limit");
        return new GpuSettings { Core = Get(CoreType).Mhz, Memory = Get(MemoryType).Mhz, Power = (int)(mw / 1000) };
    }

    protected override void SetCore(int mhz) { Set(CoreType, mhz, "change the core speed"); }
    protected override void SetMemory(int mhz) { Set(MemoryType, mhz, "change the memory speed"); }
    protected override void SetPower(int watts) { Need(SetPowerLimit(device, (uint)watts * 1000), "change the power limit"); }
    protected override void SetCap(int mhz) { Need(mhz == 0 ? UnlockClocks(device) : LockClocks(device, idle, (uint)mhz), "limit the top speed"); }
}

class GpuPreset
{
    public string Name, About;
    public GpuSettings Values; // null for "your own"
    public override string ToString() { return Name; }

    static int Step(double v, int step) { return (int)Math.Round(v / step) * step; }

    // Worked out from the card's own top speed, so they fit a small card as well as a big one.
    public static List<GpuPreset> For(GpuTuner t, GpuSettings saved)
    {
        int top = t.TopClock, usual = t.PowerUsual;
        var l = new List<GpuPreset>
        {
            new GpuPreset { Name = "Standard", About = "How the card came. No changes.", Values = t.Standard },
            new GpuPreset { Name = "Undervolt: cool and quiet", About = "Less voltage and a lower top speed. The coolest choice, for a few percent less speed.",
                Values = new GpuSettings { Core = Step(top * 0.04, 5), Power = usual, Cap = Step(top * 0.87, 15) } },
            new GpuPreset { Name = "Undervolt: about the same speed", About = "Less voltage at close to normal gaming speed. Try this one first.",
                Values = new GpuSettings { Core = Step(top * 0.05, 5), Power = usual, Cap = Step(top * 0.91, 15) } },
            new GpuPreset { Name = "Overclock: gentle", About = "A little faster. Most cards can do this.",
                Values = new GpuSettings { Core = Step(top * 0.035, 5), Memory = t.MemoryMax / 4 / 100 * 100, Power = usual } },
            new GpuPreset { Name = "Overclock: strong", About = "Faster, with more heat, noise and power. Only if gentle is stable.",
                Values = new GpuSettings { Core = Step(top * 0.065, 5), Memory = t.MemoryMax / 2 / 100 * 100, Power = t.PowerMax } }
        };
        foreach (GpuPreset p in l) p.Values = t.Fit(p.Values);
        if (saved != null) l.Insert(1, new GpuPreset { Name = "My saved settings", About = "The last settings you chose to keep.", Values = t.Fit(saved) });
        l.Add(new GpuPreset { Name = "My own", About = "Move the sliders. Change one at a time, in small steps." });
        return l;
    }
}

// A slider with its name, value and a short explanation. Arrow keys work too.
class TuneSlider : Control
{
    public int Min, Max, Step = 5, Home;
    public string Title = "", Help = "";
    public Func<int, string> Format = v => v.ToString();
    public event Action Moved;
    int value;

    public TuneSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Dock = DockStyle.Fill;
        Height = Ui.S(62);
        Margin = new Padding(6, 2, 9, 4);
        AccessibleRole = AccessibleRole.Slider;
    }

    public int Value
    {
        get { return value; }
        set { this.value = Math.Max(Min, Math.Min(Max, value)); AccessibleName = Title + " " + Format(this.value); Invalidate(); }
    }

    int Pad { get { return Ui.S(9); } }
    int At(int v) { return Max <= Min ? Pad : Pad + (int)((long)(Width - 2 * Pad) * (v - Min) / (Max - Min)); }

    void Move_(int v)
    {
        v = Math.Max(Min, Math.Min(Max, v));
        if (v == value) return;
        Value = v;
        if (Moved != null) Moved();
    }

    void Follow(int x)
    {
        double raw = Min + (double)(x - Pad) / Math.Max(1, Width - 2 * Pad) * (Max - Min);
        // Steps count from the standard value, so it can always be hit exactly.
        int v = Home + (int)Math.Round((raw - Home) / Step) * Step;
        Move_(Math.Abs(At(Home) - x) <= Ui.S(4) ? Home : v);
    }

    protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Home || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Move_(value - Step);
        else if (e.KeyCode == Keys.Right) Move_(value + Step);
        else if (e.KeyCode == Keys.Home) Move_(Home);
        base.OnKeyDown(e);
    }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) Follow(e.X); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Follow(e.X); base.OnMouseMove(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Back);
        const TextFormatFlags flat = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        Color ink = Enabled ? Theme.Text : Theme.Muted;
        int name = Ui.S(150), number = Ui.S(170), line = Ui.S(22);
        TextRenderer.DrawText(g, Title, Font, new Rectangle(0, 0, name, line), ink, flat);
        TextRenderer.DrawText(g, Help, Ui.F("Segoe UI", 9f), new Rectangle(name, Ui.S(1), Math.Max(10, Width - name - number), line), Theme.Muted, flat);
        TextRenderer.DrawText(g, Format(value), Ui.F("Segoe UI Semibold", 10f), new Rectangle(Width - number, 0, number, line), ink, flat | TextFormatFlags.Right);
        int y = Ui.S(40), thick = Ui.S(5), r = Ui.S(8), a = At(Home), b = At(value);
        using (var back = new SolidBrush(Theme.Border)) g.FillRectangle(back, Pad, y - thick / 2, Math.Max(1, Width - 2 * Pad), thick);
        Hue h = Theme.For(this);
        using (var on = new SolidBrush(Enabled ? h.A : Theme.Muted))
        {
            var full = new Rectangle(Math.Min(a, b), y - thick / 2, Math.Abs(a - b), thick);
            if (Enabled) Theme.Bar(g, h, full, false); else g.FillRectangle(on, full);
            using (var p = new Pen(ink, 2)) g.DrawLine(p, a, y - Ui.S(8), a, y + Ui.S(8)); // the standard value
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(on, b - r, y - r, 2 * r, 2 * r);
        }
        if (Focused) using (var p = new Pen(ink, 2)) g.DrawEllipse(p, b - r, y - r, 2 * r, 2 * r);
    }
}

partial class MainForm
{
    TabPage gpuTab;
    GpuTuner tuner;
    GpuReader gpuReader;
    GpuSettings gpuNow;      // what is on the card, including the speed limit this app set
    DateTime gpuSince;       // when that was applied
    Label gpuStatus, gpuBios, gpuLive, gpuBefore, gpuAbout;
    ComboBox gpuPreset = new ThemedCombo();
    TuneSlider gpuCore = new TuneSlider(), gpuMemory = new TuneSlider(), gpuPower = new TuneSlider(), gpuCap = new TuneSlider();
    Button gpuApply, gpuReset, gpuFine;
    Label gpuHelp;
    System.Windows.Forms.Timer gpuTimer = new System.Windows.Forms.Timer();
    bool gpuOpened, gpuBusy, gpuReading;
    int gpuTicks;
    Readings gpuLast;

    static string GpuLastFile { get { return Path.Combine(UserDir, "gpu-last.txt"); } }
    static string GpuSavedFile { get { return Path.Combine(UserDir, "gpu-saved.txt"); } }

    TabPage GpuPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("GPU tuning", out g);
        g.AutoScroll = true;
        Add(g, Heading("Tune your graphics card"), false);
        gpuStatus = Text_("Looking at your card...");
        gpuStatus.Tag = "accent";
        Add(g, gpuStatus, false);
        gpuBios = Text_("");
        gpuBios.Tag = "muted";
        Add(g, gpuBios, false);
        gpuLive = Text_("");
        Add(g, gpuLive, false);
        gpuBefore = Text_("");
        gpuBefore.Tag = "muted";
        gpuBefore.Visible = false;
        Add(g, gpuBefore, false);
        gpuPreset.DropDownStyle = ComboBoxStyle.DropDownList;
        gpuPreset.Width = Ui.Z(410);
        gpuPreset.Margin = new Padding(3, 8, 8, 3);
        gpuPreset.SelectedIndexChanged += delegate { GpuPick(); };
        gpuAbout = Text_("");
        gpuAbout.Margin = new Padding(3, 11, 3, 3);
        gpuFine = Btn("Fine steps: Off", delegate { Prefs.Set("gpu-fine", !Prefs.On("gpu-fine", false)); GpuSteps(); }, false);
        tips.SetToolTip(gpuFine, "On: 1 W and 50 MHz of memory per step instead of 5 W and 100 MHz. Click a slider, then use the arrow keys.");
        Add(g, Row(gpuPreset, gpuFine, gpuAbout), false);
        GpuSteps();
        foreach (TuneSlider s in new[] { gpuCore, gpuMemory, gpuPower, gpuCap })
        {
            s.Moved += delegate { if (gpuPreset.Items.Count > 0) gpuPreset.SelectedIndex = gpuPreset.Items.Count - 1; };
            Add(g, s, false);
        }
        gpuApply = Btn("Try these settings", GpuApply, true);
        gpuReset = Btn("Back to standard", GpuReset, false);
        FlowLayoutPanel row = Row(gpuApply, gpuReset);
        if (!Sys.IsAdmin()) { row.Controls.Clear(); row.Controls.Add(Btn("Unlock (run as administrator)", delegate { Elevate("--gpu"); }, true)); }
        Add(g, row, false);
        Add(g, gpuHelp = Text_("How the undervolt works: a higher core speed with a limit on top means the card reaches that speed with less voltage.\n" +
            "Try one, then play a demanding game for an hour. Flickering, odd colors or a crash means it is too much.\n" +
            "A restart always clears it. While this app is open, a graphics crash also puts the card back to standard.\n" +
            "Use only one tuning tool at a time. Overclocking can affect the warranty."), false);
        Add(g, new Label(), true);
        GpuButtons();
        gpuTimer.Interval = 1500;
        gpuTimer.Tick += delegate { GpuTick(); };
        FormClosing += delegate(object o, FormClosingEventArgs e) { if (!e.Cancel) gpuTimer.Stop(); };
        return p;
    }

    void GpuSteps()
    {
        bool fine = Prefs.On("gpu-fine", false);
        gpuPower.Step = fine ? 1 : 5;
        gpuMemory.Step = fine ? 50 : 100;
        gpuFine.Text = "Fine steps: " + (fine ? "On" : "Off");
    }

    void GpuButtons()
    {
        bool ready = tuner != null && !gpuBusy;
        gpuPreset.Enabled = gpuCore.Enabled = gpuMemory.Enabled = gpuCap.Enabled = ready;
        gpuPower.Enabled = ready && tuner.PowerUsual > 0;
        gpuApply.Enabled = gpuReset.Enabled = ready && Sys.IsAdmin();
    }

    // Reads the card the first time the page is opened.
    async void GpuOpen()
    {
        if (gpuOpened) return;
        gpuOpened = true;
        try
        {
            string note = "";
            GpuTuner t = await Task.Run(delegate { var n = new NvidiaTuner(); gpuNow = GpuRecall(n, out note); gpuReader = new GpuReader(); return n; });
            if (IsDisposed) return;
            GpuShow(t, note);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            gpuStatus.Text = ex.Message + (File.Exists(Sys.Tool("nvml.dll")) ? "" : " This page works with NVIDIA cards only. For AMD or Intel cards, use the tuning page in their own driver app.");
        }
    }

    void GpuShow(GpuTuner t, string note)
    {
        tuner = t;
        gpuBios.Text = BiosText(t);
        GpuSettings saved = null;
        try
        {
            if (File.Exists(GpuSavedFile)) { string[] f = File.ReadAllLines(GpuSavedFile); if (f.Length == 2 && f[0] == t.Name) saved = GpuSettings.Load(f[1]); }
        }
        catch (Exception) { } // a damaged file only means there is nothing saved
        Func<int, string> mhz = v => GpuSettings.Signed(v) + " MHz";
        Slider(gpuCore, "Core speed", "Higher is faster, but less stable", t.CoreMin, t.CoreMax, 0, 5, mhz);
        Slider(gpuMemory, "Memory speed", "Helps most at 4K. Too high can make it slower", t.MemoryMin, t.MemoryMax, 0, 100, mhz);
        Slider(gpuPower, "Power limit", t.PowerUsual > 0 ? "Lower means less heat and noise" : "This card does not allow changing it", t.PowerMin, t.PowerMax, t.PowerUsual, 5, v => v == 0 ? "-" : v + " W");
        Slider(gpuCap, "Top speed", "Lower this to undervolt", t.LowestCap, t.TopClock, t.TopClock, 15, v => v >= t.TopClock ? "No limit" : v + " MHz");
        GpuSteps();
        gpuPreset.Items.Clear();
        foreach (GpuPreset x in GpuPreset.For(t, saved)) gpuPreset.Items.Add(x);
        int on = -1;
        for (int i = 0; i < gpuPreset.Items.Count && on < 0; i++) { GpuPreset x = (GpuPreset)gpuPreset.Items[i]; if (x.Values != null && x.Values.Same(gpuNow)) on = i; }
        gpuPreset.SelectedIndex = on >= 0 ? on : gpuPreset.Items.Count - 1;
        if (on < 0) GpuFill(gpuNow);
        gpuStatus.Text = note != "" ? note : t.Name + (gpuNow.Same(t.Standard) ? " is at its standard settings." : " is at: " + gpuNow + ".");
        GpuButtons();
        gpuTimer.Start();
        GpuTick();
    }

    // Which position the card's BIOS switch is probably in. The driver does not say, so this goes by the standard
    // power limit: a review of the RTX 5080 Astral OC measured 400 W on Performance and 360 W on Quiet.
    public static string BiosSide(uint model, int usual)
    {
        return model != 0x89DE1043 ? "" : usual == 400 ? "probably the Performance side of the switch" : usual == 360 ? "probably the Quiet side of the switch" : "";
    }

    // Remembers each version seen on this card, so flipping the switch shows both.
    static string BiosText(GpuTuner t)
    {
        if (t.Bios == "") return "";
        string text = "Card BIOS:  " + Join(t.Bios, t.PowerUsual > 0 ? t.PowerUsual + " W standard, " + t.PowerMax + " W at most" : "", BiosSide(t.Model, t.PowerUsual));
        try
        {
            string file = Path.Combine(UserDir, "gpu-bios.txt"), mine = t.Name + "|" + t.Model.ToString("X8") + "|";
            string[] seen = File.Exists(file) ? File.ReadAllLines(file) : new string[0];
            if (!seen.Any(x => x.StartsWith(mine + t.Bios + "|"))) { Directory.CreateDirectory(UserDir); File.AppendAllText(file, mine + t.Bios + "|" + t.PowerUsual + Environment.NewLine); }
            string[] other = seen.Where(x => x.StartsWith(mine) && !x.StartsWith(mine + t.Bios + "|")).Select(x => x.Split('|')).Select(x => x[2] + " (" + x[3] + " W)").ToArray();
            if (other.Length > 0) text += "\nAlso seen on this card:  " + string.Join(", ", other);
        }
        catch (Exception) { } // the list is only a help
        return text;
    }

    static void Slider(TuneSlider s, string title, string help, int min, int max, int home, int step, Func<int, string> show)
    {
        s.Title = title; s.Help = help; s.Min = min; s.Max = max; s.Home = home; s.Step = step; s.Format = show;
        s.Value = home;
    }

    void GpuPick()
    {
        var p = gpuPreset.SelectedItem as GpuPreset;
        if (p == null) return;
        gpuAbout.Text = p.About;
        if (p.Values != null) GpuFill(p.Values);
    }

    void GpuFill(GpuSettings s)
    {
        gpuCore.Value = s.Core; gpuMemory.Value = s.Memory; gpuPower.Value = s.Power;
        gpuCap.Value = s.Cap == 0 ? tuner.TopClock : s.Cap;
    }

    GpuSettings GpuWanted()
    {
        return tuner.Fit(new GpuSettings { Core = gpuCore.Value, Memory = gpuMemory.Value, Power = gpuPower.Value, Cap = gpuCap.Value });
    }

    // File lines: boot id, time, card, applied values. Says what is on the card, and whether the last try ended badly.
    GpuSettings GpuRecall(GpuTuner t, out string note)
    {
        note = "";
        GpuSettings now = t.Read();
        try
        {
            if (!File.Exists(GpuLastFile)) return now;
            string[] f = File.ReadAllLines(GpuLastFile);
            if (f.Length != 4 || f[2] != t.Name) return now;
            GpuSettings last = GpuSettings.Load(f[3]);
            DateTime when = DateTime.Parse(f[1]);
            if (last.Same(t.Standard)) return now;
            if (f[0] == Boot() && last.SameReadable(now)) { gpuSince = when; note = "The settings you applied earlier are still on."; return last; }
            if (CoreCheck.GpuCrashes(when.AddSeconds(-when.Second)).Count > 0 || (f[0] != Boot() && CoreCheck.Events("Microsoft-Windows-Kernel-Power", 41, when) > 0))
                note = "Careful: the PC or the card crashed after you last tried " + last + ". Use gentler settings.";
        }
        catch (Exception) { } // the notes are a help, not something to depend on
        return now;
    }

    // Runs driver work off the window's thread. Settings are written down first, in case the PC crashes straight away.
    async Task<string> GpuSet(GpuSettings wanted)
    {
        GpuTuner t = tuner;
        GpuSettings from = gpuNow;
        gpuBusy = true;
        GpuButtons();
        try
        {
            await Task.Run(delegate
            {
                Directory.CreateDirectory(UserDir);
                File.WriteAllLines(GpuLastFile, new[] { Boot(), DateTime.Now.ToString("s"), t.Name, wanted.Save() });
                File.AppendAllText(Path.Combine(UserDir, "history.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  Graphics card set to " + wanted + Environment.NewLine);
                try { t.Write(from, wanted); }
                catch (Exception) { File.WriteAllLines(GpuLastFile, new[] { Boot(), DateTime.Now.ToString("s"), t.Name, from.Save() }); throw; }
            });
            gpuNow = wanted;
            gpuSince = DateTime.Now;
            return "";
        }
        catch (Exception ex) { return ex.Message; }
        finally { gpuBusy = false; if (!IsDisposed) GpuButtons(); }
    }

    async void GpuApply()
    {
        GpuSettings wanted = GpuWanted(), before = gpuNow;
        if (wanted.Same(before)) throw new Exception("Those settings are already on.");
        string word;
        if (wanted.Power > tuner.PowerUsual && gpuLast != null && gpuLast.HasPins && PinPanel.Judge(gpuLast.Pins, out word) != State.Good)
            throw new Exception("The app will not raise the power limit now, because of the power cable reading: " + word);
        string others = string.Join(", ", new[] { "MSIAfterburner", "GPUTweakIII", "GPU Tweak III", "PrecisionX_x64" }.Where(n => Process.GetProcessesByName(n).Length > 0));
        if (!Ask("Try this on your " + tuner.Name + "?\n\n" + wanted + "\n\nSave your work first: too much can crash the PC. A restart clears it." +
            (others == "" ? "" : "\n\nClose " + others + " first, or the two will fight over the card."))) return;
        string was = gpuLast == null ? "" : GpuText(gpuLast);
        gpuStatus.Text = "Applying...";
        string error = await GpuSet(wanted);
        if (IsDisposed) return;
        if (error != "") { gpuStatus.Text = error; return; }
        gpuBefore.Text = "Before:  " + was;
        gpuBefore.Visible = was != "";
        gpuStatus.Text = "Applied and checked.";
        // No answer counts as no, so an unreadable screen fixes itself.
        if (Dialog.Show(this, "Does the picture look normal?\n\nIf you do not answer, the previous settings come back.", true, 20) != DialogResult.Yes)
        {
            error = await GpuSet(before);
            if (!IsDisposed) gpuStatus.Text = error == "" ? "The previous settings are back." : error;
            return;
        }
        gpuStatus.Text = "On until you restart. Now test it in a demanding game.";
        try
        {
            if (!wanted.Same(tuner.Standard)) File.WriteAllLines(GpuSavedFile, new[] { tuner.Name, wanted.Save() });
        }
        catch (Exception) { }
    }

    async void GpuReset()
    {
        gpuStatus.Text = "Going back to standard...";
        string error = await GpuSet(tuner.Standard);
        if (IsDisposed) return;
        gpuBefore.Visible = false;
        if (error == "") gpuPreset.SelectedIndex = 0;
        gpuStatus.Text = error == "" ? "Your card is at its standard settings." : error;
    }

    static string GpuText(Readings r)
    {
        return Join(Part(r.GpuClock, " MHz"), r.GpuVolts == null ? "" : r.GpuVolts.Value.ToString("0.000") + " V", Part(r.GpuPower, " W"), Part(r.GpuTemp, " \u00B0C"), Part(r.GpuLoad, "% load"));
    }

    async void GpuTick()
    {
        if (gpuReading || gpuReader == null) return;
        // Every 15 seconds, and also while another page is open: did the card crash since the settings went on?
        bool watch = Sys.IsAdmin() && !gpuBusy && ++gpuTicks % 10 == 0 && !gpuNow.Same(tuner.Standard);
        bool visible = Tabs.SelectedTab == gpuTab && WindowState != FormWindowState.Minimized;
        if (!watch && !visible) return;
        gpuReading = true;
        try
        {
            DateTime since = gpuSince.AddSeconds(-gpuSince.Second); // crash times are only known to the minute
            bool crashed = false;
            var r = new Readings();
            await Task.Run(delegate { if (visible) gpuReader.Read(r); if (watch) crashed = CoreCheck.GpuCrashes(since).Count > 0; });
            if (IsDisposed) return;
            if (visible) { gpuLast = r; gpuLive.Text = "Right now:  " + GpuText(r) + (r.GpuLimit == "" ? "" : "\nHeld back by:  " + r.GpuLimit); }
            if (crashed && !gpuBusy)
            {
                string error = await GpuSet(tuner.Standard);
                if (!IsDisposed) gpuStatus.Text = "The graphics card crashed, so those settings are too much. " + (error == "" ? "It is back to standard." : error);
            }
        }
        catch (Exception ex) { if (!IsDisposed) gpuLive.Text = "The card could not be read: " + ex.Message; }
        finally { gpuReading = false; }
    }

    // A pretend card that behaves like the driver, for the self-test.
    class FakeTuner : GpuTuner
    {
        public GpuSettings On;
        public List<string> Calls = new List<string>();
        public string Refuse = "";
        public bool Forget;
        public FakeTuner(int top, int memory, int usual)
        {
            Name = "Test card"; TopClock = top; PowerUsual = usual; PowerMin = usual * 6 / 10; PowerMax = usual * 11 / 10;
            Narrow(-1000, 1000, -2000, 6000, memory);
            On = Standard;
        }
        void Do(string what, int v) { Calls.Add(what + v); if (Refuse == what + v) throw new Exception("Refused."); }
        protected override void SetCore(int v) { Do("core", v); if (!Forget) On.Core = v; }
        protected override void SetMemory(int v) { Do("memory", v); On.Memory = v; }
        protected override void SetPower(int v) { Do("power", v); On.Power = v; }
        protected override void SetCap(int v) { Do("cap", v); On.Cap = v; }
        public override GpuSettings Read() { GpuSettings s = On.Copy(); s.Cap = 0; return s; }
    }

    static void TestGpu(Action<string, bool> check)
    {
        foreach (FakeTuner t in new[] { new FakeTuner(3090, 15001, 400), new FakeTuner(1911, 4004, 120), new FakeTuner(2100, 7001, 0) })
        {
            List<GpuPreset> l = GpuPreset.For(t, null);
            check("GPU presets fit a " + t.TopClock + " MHz card: " + l[2].Values, l.Where(x => x.Values != null).All(x => t.Fit(x.Values).Same(x.Values)) && l[0].Values.Same(t.Standard) && l[1].Values.Cap > 0 && l[3].Values.Cap == 0);
        }
        var c = new FakeTuner(3090, 15001, 400);
        var uv = new GpuSettings { Core = 155, Power = 400, Cap = 2805 };
        c.Write(c.Standard, uv);
        check("undervolt: speed limit goes on before the core is raised", c.On.Same(uv) && c.Calls.IndexOf("cap2805") < c.Calls.IndexOf("core155"));
        c.Calls.Clear();
        c.Write(uv, c.Standard);
        check("going back: core is lowered before the limit comes off", c.On.Same(c.Standard) && c.Calls.IndexOf("core0") < c.Calls.IndexOf("cap0"));
        foreach (string step in new[] { "cap2805", "power440", "core155", "memory1000" })
        {
            var f = new FakeTuner(3090, 15001, 400) { Refuse = step };
            string said = "";
            try { f.Write(f.Standard, new GpuSettings { Core = 155, Memory = 1000, Power = 440, Cap = 2805 }); } catch (Exception ex) { said = ex.Message; }
            check("refused at " + step + ": everything put back", said.Contains("put back") && f.On.Same(f.Standard));
        }
        var lost = new FakeTuner(3090, 15001, 400) { Forget = true };
        bool threw = false;
        try { lost.Write(lost.Standard, uv); } catch (Exception) { threw = true; }
        check("a change the driver ignores is noticed", threw && lost.On.Same(lost.Standard));
        threw = false;
        c.Calls.Clear();
        try { c.Write(c.Standard, new GpuSettings { Core = 900, Power = 400 }); } catch (Exception) { threw = true; }
        check("values outside the limits never reach the card", threw && c.Calls.Count == 0);
        check("BIOS switch side", BiosSide(0x89DE1043, 400).Contains("Performance") && BiosSide(0x89DE1043, 360).Contains("Quiet") && BiosSide(0x12341043, 400) == "");
        var first = new FakeTuner(3090, 15001, 400) { Bios = "1.0", Model = 5 };
        string alone = BiosText(first), flipped = BiosText(new FakeTuner(3090, 15001, 360) { Bios = "2.0", Model = 5 });
        check("both BIOS versions remembered", !alone.Contains("Also") && flipped.Contains("Also seen on this card:  1.0 (400 W)"));
        check("GPU settings survive saving", GpuSettings.Load(uv.Save()).Same(uv));
    }
}
