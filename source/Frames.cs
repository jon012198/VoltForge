// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

// Counts the pictures a game hands to Windows, from Windows' own event log for graphics (ETW).
// Nothing is put inside the game and its memory is never touched. Windows only allows this for administrators.

class FpsNow
{
    public float Average, Low;
    public float[] Trace; // milliseconds per frame over the last ten seconds, the slowest of each tenth of a second
}

static class Frames
{
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong session, string name, IntPtr props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong session, string name, IntPtr props, uint code);
    [DllImport("advapi32.dll")] static extern int EnableTraceEx2(ulong session, ref Guid provider, uint code, byte level, ulong any, ulong all, uint timeout, IntPtr more);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ulong OpenTraceW(IntPtr log);
    [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] logs, uint count, IntPtr from, IntPtr to);
    [DllImport("advapi32.dll")] static extern int CloseTrace(ulong log);
    delegate void OnRecord(IntPtr record);

    const string Name = App.Name + "-Frames";
    const int PropSize = 120, LogSize = 448, Kept = 30; // seconds of frames
    static Guid Dxgi = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3D9 = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9"), Kernel = new Guid("802EC45A-1E99-4B83-9920-87C98277BA9D");
    static readonly object gate = new object();
    static readonly Queue<long>[] seen = { new Queue<long>(), new Queue<long>(), new Queue<long>() }; // by source, the best first
    static readonly OnRecord handler = Record;
    static ulong session, log;
    static volatile int target;
    public static bool On;
    public static string Problem = "";

    // The program whose pictures count.
    public static void Watch(int process)
    {
        if (process == target) return;
        lock (gate) { target = process; kept = null; foreach (Queue<long> q in seen) q.Clear(); }
    }

    static IntPtr Props()
    {
        int size = PropSize + 2 * 128;
        IntPtr p = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
        Marshal.WriteInt32(p, 0, size);
        Marshal.WriteInt32(p, 40, 1);         // the precise clock, the same one Stopwatch uses
        Marshal.WriteInt32(p, 44, 0x20000);
        Marshal.WriteInt32(p, 48, 64);        // KB per buffer
        Marshal.WriteInt32(p, 64, 0x100);     // live, no file
        Marshal.WriteInt32(p, 68, 1);         // hand over what there is every second
        Marshal.WriteInt32(p, 116, PropSize);
        return p;
    }

    public static bool Start()
    {
        if (On) return true;
        IntPtr p = Props();
        try
        {
            ControlTraceW(0, Name, p, 1); // one that was left behind by a crash
            Marshal.FreeHGlobal(p); p = Props();
            int e = StartTraceW(out session, Name, p);
            if (e != 0) { Problem = e == 5 ? "Windows only lets administrators count frames. Unlock to see them." : "Windows could not start counting frames (code " + e + ")."; return false; }
        }
        finally { Marshal.FreeHGlobal(p); }
        EnableTraceEx2(session, ref Dxgi, 1, 4, 0, 0, 0, IntPtr.Zero);
        EnableTraceEx2(session, ref D3D9, 1, 4, 0, 0, 0, IntPtr.Zero);
        EnableTraceEx2(session, ref Kernel, 1, 4, 0x8000000, 0, 0, IntPtr.Zero); // also covers Vulkan and OpenGL
        IntPtr l = Marshal.AllocHGlobal(LogSize), name = Marshal.StringToHGlobalUni(Name);
        try
        {
            for (int i = 0; i < LogSize; i++) Marshal.WriteByte(l, i, 0);
            Marshal.WriteIntPtr(l, 8, name);
            Marshal.WriteInt32(l, 28, unchecked((int)0x10001100)); // live, new record format, untouched clock
            Marshal.WriteIntPtr(l, 424, Marshal.GetFunctionPointerForDelegate(handler));
            log = OpenTraceW(l);
        }
        finally { Marshal.FreeHGlobal(l); Marshal.FreeHGlobal(name); }
        On = true;
        if (log == ulong.MaxValue) { Stop(); Problem = "Windows could not read the frame events."; return false; }
        ulong mine = log;
        new Thread(delegate() { try { ProcessTrace(new[] { mine }, 1, IntPtr.Zero, IntPtr.Zero); } catch (Exception) { } }) { IsBackground = true, Name = "frames" }.Start();
        Problem = "";
        return true;
    }

    public static void Stop()
    {
        if (!On) return;
        On = false;
        IntPtr p = Props();
        try { ControlTraceW(session, null, p, 1); } finally { Marshal.FreeHGlobal(p); }
        if (log != ulong.MaxValue) CloseTrace(log);
        lock (gate) { kept = null; foreach (Queue<long> q in seen) q.Clear(); }
    }

    // Runs for every event, so it does as little as possible.
    static void Record(IntPtr r)
    {
        try
        {
            if (Marshal.ReadInt32(r, 12) != target || target == 0) return;
            int first = Marshal.ReadInt32(r, 24), id = (ushort)Marshal.ReadInt16(r, 40), source;
            if (first == unchecked((int)0xCA11C036) && (id == 42 || id == 55)) source = 0;
            else if (first == 0x783ACA0A && id == 1) source = 1;
            else if (first == unchecked((int)0x802EC45A) && id == 184) source = 2;
            else return;
            long t = Marshal.ReadInt64(r, 16);
            lock (gate)
            {
                Queue<long> q = seen[source];
                q.Enqueue(t);
                while (q.Count > 0 && t - q.Peek() > Kept * Stopwatch.Frequency) q.Dequeue();
            }
        }
        catch (Exception) { } // must never reach Windows
    }

    static FpsNow kept;
    static long keptAt;

    // Several parts of the app ask in the same second, so one answer serves them all.
    public static FpsNow Now()
    {
        if (!On) return null;
        long now = Stopwatch.GetTimestamp();
        if (kept != null && now - keptAt < Stopwatch.Frequency / 2) return kept;
        long[][] all;
        lock (gate) all = seen.Select(q => q.Count < 10 ? new long[0] : q.ToArray()).ToArray(); // the counting itself does not hold up new frames
        kept = all.Select(t => Count(t, now, Stopwatch.Frequency)).FirstOrDefault(f => f != null);
        keptAt = now;
        return kept;
    }

    // Average over the last two seconds, and the slowest 1% of the last half minute.
    public static FpsNow Count(long[] t, long now, long second)
    {
        int n = t.Length;
        if (n < 10 || now - t[n - 1] > 3 * second) return null;
        long end = t[n - 1];
        int first = n - 1;
        while (first > 0 && t[first - 1] > end - 2 * second) first--;
        if (n - first < 3 || end <= t[first]) return null;
        var took = new float[n - 1];
        var trace = new float[100];
        for (int i = 1; i < n; i++)
        {
            float ms = took[i - 1] = (float)((t[i] - t[i - 1]) * 1000.0 / second);
            long ago = (end - t[i]) * 10 / second;
            if (ago < 100) trace[99 - ago] = Math.Max(trace[99 - ago], ms);
        }
        for (int i = 1; i < 100; i++) if (trace[i] == 0) trace[i] = trace[i - 1]; // nothing new in that tenth
        for (int i = 98; i >= 0; i--) if (trace[i] == 0) trace[i] = trace[i + 1];
        Array.Sort(took);
        int worst = Math.Max(1, took.Length / 100);
        double slow = 0;
        for (int i = took.Length - worst; i < took.Length; i++) slow += took[i];
        slow /= worst;
        return new FpsNow { Average = (float)((n - 1 - first) * (double)second / (end - t[first])), Low = slow <= 0 ? 0 : (float)(1000 / slow), Trace = trace };
    }

    public static void Test(Action<string, bool> check)
    {
        long[] even = Enumerable.Range(0, 1000).Select(i => (long)i * 10).ToArray(); // 100 a second when a second is 1000
        FpsNow a = Count(even, 10000, 1000);
        check("frames counted: " + a.Average + ", slowest " + a.Low, Math.Abs(a.Average - 100) < 0.5 && Math.Abs(a.Low - 100) < 0.5);
        var stutter = new List<long>(); long t = 0;
        for (int i = 0; i < 1000; i++) stutter.Add(t += i % 100 == 0 ? 50 : 10);
        a = Count(stutter.ToArray(), t, 1000);
        check("a stutter shows in the slowest 1%: " + a.Low, a.Average > 90 && Math.Abs(a.Low - 20) < 2.5);
        check("and as a spike in the frame graph", a.Trace.Length == 100 && a.Trace.Max() == 50 && a.Trace.Min() == 10);
        var many = new long[30 * 500]; for (int i = 0; i < many.Length; i++) many[i] = i * 20000L;
        var w = Stopwatch.StartNew(); for (int i = 0; i < 20; i++) Count(many, many[many.Length - 1], 10000000);
        check("counting half a minute at 500 FPS takes " + (w.Elapsed.TotalMilliseconds / 20).ToString("0.0") + " ms", w.ElapsedMilliseconds < 20 * 15);
        check("a paused game has no number", Count(even, 20000, 1000) == null && Count(new long[0], 0, 1000) == null);
    }

    // Tries the real counter on the program that is in front, used for testing: --probe-frames <file>
    public static int Probe(string file)
    {
        var s = new System.Text.StringBuilder();
        s.AppendLine("start: " + Start() + " " + Problem);
        for (int i = 0; i < 8 && On; i++) { Foreground.Game(); Watch(Foreground.Id); Thread.Sleep(1000); FpsNow f = Now(); s.AppendLine("pid " + Foreground.Id + ": " + (f == null ? "none" : f.Average.ToString("0.0") + " low " + f.Low.ToString("0.0")) + " events " + string.Join("/", seen.Select(q => q.Count))); }
        Stop();
        System.IO.File.WriteAllText(file, s.ToString());
        return 0;
    }
}
