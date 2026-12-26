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
using System.Text;
using System.Threading;
using System.Windows.Forms;

// The work of the stress test. It runs in a second copy of the program without a window, so a crash of the
// graphics driver ends only that copy. It stops by itself when its time is over or when the app is gone.
// It answers with lines: go|what is tested, now|progress, bad|a mistake, done|summary, cannot|why not.
static class StressWork
{
    public const string Fault = "fault", Gentle = "gentle"; // for the self-test: a planted mistake, and hardly any load
    static volatile bool stop;
    static int mistakes;
    static readonly object gate = new object();
    static Stopwatch clock;
    static double seconds;

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    static void Say(string kind, string text)
    {
        lock (gate)
            try { Console.Out.WriteLine(kind + "|" + text.Replace("\r", "").Replace("\n", " ")); Console.Out.Flush(); }
            catch (IOException) { stop = true; }
    }

    static bool Over { get { return stop || clock.Elapsed.TotalSeconds >= seconds; } }

    static void Bad(string text) { if (Interlocked.Increment(ref mistakes) == 1) Say("bad", text); stop = true; }

    // --stress <cpu|memory|gpu|vram> <seconds> <choice> [fault] [gentle]
    public static int Main_(string[] a)
    {
        var watch = new Thread(delegate()
        {
            try { while (Console.In.ReadLine() != null) { } } catch (Exception) { }
            stop = true; // the app closed the line
            Thread.Sleep(4000);
            Environment.Exit(3);
        });
        watch.IsBackground = true;
        watch.Start();
        try
        {
            int choice;
            if (a.Length < 4 || !double.TryParse(a[2], out seconds) || seconds < 1 || seconds > 4 * 3600 || !int.TryParse(a[3], out choice)) return 2;
            bool fault = a.Contains(Fault), gentle = a.Contains(Gentle);
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; // the app and its safety limits come first
            SetThreadExecutionState(0x80000001); // no sleep while it runs
            clock = Stopwatch.StartNew();
            string sum = a[1] == "cpu" ? Cpu(choice, fault) : a[1] == "memory" ? Memory(choice, fault) : a[1] == "gpu" ? Gl.Chip(choice, fault, gentle) : a[1] == "vram" ? Gl.Video(choice, fault, gentle) : null;
            if (sum == null) return 2;
            if (mistakes == 0) Say("done", sum);
            return mistakes == 0 ? 0 : 1;
        }
        catch (Exception ex) { Say("cannot", ex.Message); return 2; }
    }

    // ---------- processor ----------
    // Multiplying, dividing, roots and whole numbers over a piece of memory that fits in the core's own cache.
    // The same sum gives the same answer on every healthy core.
    static ulong Sum(ulong[] buf)
    {
        double a = 1.1, b = 1.2, c = 1.3, d = 1.4, e = 1.5, f = 1.6, g = 1.7, h = 1.8;
        ulong x = 88172645463325252UL;
        for (int i = 0; i < buf.Length; i++) buf[i] = (ulong)i * 0x9E3779B97F4A7C15UL;
        int mask = buf.Length - 1;
        for (int i = 0; i < 400000; i++)
        {
            a = a * 0.99991 + 0.7; b = b * 0.99992 + 0.6; c = c * 0.99993 + 0.5; d = d * 0.99994 + 0.4;
            e = e * 0.99995 + 0.3; f = f * 0.99996 + 0.2; g = g * 0.99997 + 0.1; h = h * 0.99998 + 0.8;
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;
            int at = (int)x & mask;
            buf[at] = buf[at] * 0xD6E8FEB86659FD93UL + x;
            if ((i & 15) == 0) { a += Math.Sqrt(b + c); d += e / (f + 1); }
        }
        ulong r = x;
        foreach (double v in new[] { a, b, c, d, e, f, g, h }) r = (r ^ (ulong)BitConverter.DoubleToInt64Bits(v)) * 0x100000001B3UL;
        foreach (ulong v in buf) r = (r ^ v) * 0x100000001B3UL;
        return r;
    }

    static ulong right;
    static long sums;

    // Runs the sum on one thread of the processor until the time is up.
    static Thread Worker(ulong mask, int core, double until, bool fault)
    {
        var t = new Thread(delegate()
        {
            try
            {
                Thread.BeginThreadAffinity();
                if (SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(mask)) == UIntPtr.Zero) throw new Exception("Windows would not run the test on core " + (core + 1) + ".");
                var buf = new ulong[32768];
                for (int n = 0; !Over && clock.Elapsed.TotalSeconds < until; n++)
                {
                    ulong got = Sum(buf);
                    if (fault && n == 2) got ^= 1;
                    if (got != right) { Bad("Core " + (core + 1) + " made a mistake"); return; }
                    Interlocked.Increment(ref sums);
                }
            }
            catch (Exception ex) { Say("cannot", ex.Message); Interlocked.Increment(ref mistakes); stop = true; }
        });
        t.IsBackground = true;
        t.Start();
        return t;
    }

    // 0: half the time one by one, then all together. 1: all together. 2: one by one.
    static string Cpu(int way, bool fault)
    {
        ulong[] cores = CoreCheck.CoreMasks();
        var first = new ulong[32768];
        right = Sum(first);
        if (Sum(first) != right || Sum(first) != right) { Bad("The CPU gave different answers to the same sum"); return ""; }
        Say("go", cores.Length + " cores");
        double alone = way == 0 ? seconds / 2 : way == 2 ? seconds : 0, turn = Math.Max(0.5, Math.Min(30, alone / cores.Length));
        for (int n = 0; !Over && clock.Elapsed.TotalSeconds < alone - 0.05; n++)
        {
            int core = n % cores.Length;
            Say("now", "Core " + (core + 1) + " of " + cores.Length + " by itself" + (n >= cores.Length ? ", round " + (n / cores.Length + 1) : ""));
            // One thread, so the core reaches its highest speed. That is where an undervolt fails first.
            Worker(cores[core] & (~cores[core] + 1), core, Math.Min(alone, clock.Elapsed.TotalSeconds + turn), fault && core == 2 % cores.Length).Join();
        }
        if (!Over)
        {
            Say("now", "All " + cores.Length + " cores together");
            var all = new List<Thread>();
            for (int c = 0; c < cores.Length; c++)
                for (int bit = 0; bit < 64; bit++)
                    if ((cores[c] >> bit & 1) != 0) all.Add(Worker(1UL << bit, c, seconds, fault && c == 0 && bit == 0));
            foreach (Thread t in all) t.Join();
        }
        return sums.ToString("N0") + " sums, all right";
    }

    // ---------- memory ----------
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryNow { public uint Size, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryNow m);
    [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);
    const int BlockMb = 64;

    // How much may be used: Windows and other programs keep a tenth, and never less than 2.5 GB.
    public static int MemoryBlocks(ulong total, ulong free, int percent)
    {
        double keep = Math.Max(2.5 * (1L << 30), total * 0.1), use = (free - keep) * percent / 100;
        return use <= 0 ? 0 : (int)(use / (BlockMb * 1024.0 * 1024));
    }

    static ulong Cell(int pattern, ulong place)
    {
        ulong x;
        switch (pattern % 6)
        {
            case 0: return place * 0x9E3779B97F4A7C15UL; // every cell its own number, which also finds wrong addresses
            case 1: return ~(place * 0x9E3779B97F4A7C15UL);
            case 2: return (place & 1) == 0 ? 0x5555555555555555UL : 0xAAAAAAAAAAAAAAAAUL;
            case 3: return (place & 1) == 0 ? 0xAAAAAAAAAAAAAAAAUL : 0x5555555555555555UL;
            default:
                x = (place + (ulong)pattern) * 0xBF58476D1CE4E5B9UL; x ^= x >> 31; x *= 0x94D049BB133111EBUL; x ^= x >> 29;
                return pattern % 6 == 4 ? x : ~x;
        }
    }

    static unsafe void Fill(IntPtr block, ulong start, int pattern)
    {
        var p = (ulong*)block;
        const int count = BlockMb * 131072;
        for (int i = 0; i < count; i++)
        {
            if ((i & 0x1FFFF) == 0 && Over) return;
            p[i] = Cell(pattern, start + (ulong)i);
        }
    }

    static long read;

    static unsafe void Verify(IntPtr block, ulong start, int pattern)
    {
        var p = (ulong*)block;
        const int count = BlockMb * 131072;
        for (int i = 0; i < count; i++)
        {
            if ((i & 0x1FFFF) == 0 && Over) return;
            ulong want = Cell(pattern, start + (ulong)i), got = p[i];
            if (got == want) continue;
            ulong wrong = got ^ want;
            int bits = 0;
            for (ulong w = wrong; w != 0; w &= w - 1) bits++;
            Bad("The memory gave back something else than was written (" + bits + (bits == 1 ? " bit" : " bits") + " wrong)");
            return;
        }
        Interlocked.Add(ref read, BlockMb);
    }

    static void Each(int blocks, Action<int> work)
    {
        int next = -1;
        var all = Enumerable.Range(0, Math.Min(blocks, Math.Max(1, CoreCheck.CoreMasks().Length))).Select(n =>
        {
            var t = new Thread(delegate() { for (int i = Interlocked.Increment(ref next); i < blocks && !Over; i = Interlocked.Increment(ref next)) work(i); });
            t.IsBackground = true;
            t.Start();
            return t;
        }).ToArray();
        foreach (Thread t in all) t.Join();
    }

    // The choice is how much of the free memory, in percent. Below zero it is an amount in MB, for the self-test.
    static unsafe string Memory(int choice, bool fault)
    {
        var m = new MemoryNow { Size = (uint)Marshal.SizeOf(typeof(MemoryNow)) };
        if (!GlobalMemoryStatusEx(ref m)) throw new Exception("Windows did not say how much memory is free.");
        int want = choice < 0 ? -choice / BlockMb : MemoryBlocks(m.Total, m.Free, choice);
        if (want < 1) throw new Exception("Too little memory is free. Close some programs and try again.");
        var blocks = new List<IntPtr>();
        try
        {
            for (int i = 0; i < want; i++)
            {
                IntPtr b = VirtualAlloc(IntPtr.Zero, new UIntPtr(BlockMb * 1024u * 1024u), 0x3000, 4);
                if (b == IntPtr.Zero) break;
                blocks.Add(b);
            }
            if (blocks.Count == 0) throw new Exception("Windows did not give any memory for the test.");
            string size = (blocks.Count * BlockMb / 1024.0).ToString("0.#") + " GB";
            Say("go", size + " of memory");
            int pattern = 0;
            for (; !Over; pattern++)
            {
                int now = pattern;
                Say("now", "Round " + (pattern + 1) + ", writing " + size);
                Each(blocks.Count, i => Fill(blocks[i], (ulong)i * BlockMb * 131072, now));
                if (Over) break;
                if (fault && pattern == 1) ((ulong*)blocks[0])[12345] ^= 4;
                Say("now", "Round " + (pattern + 1) + ", reading it back");
                Each(blocks.Count, i => Verify(blocks[i], (ulong)i * BlockMb * 131072, now));
            }
            if (mistakes == 0 && pattern == 0) throw new Exception("The time was too short to check " + size + " even once. Choose a longer time.");
            return size + " checked " + pattern + (pattern == 1 ? " time" : " times");
        }
        finally { foreach (IntPtr b in blocks) VirtualFree(b, UIntPtr.Zero, 0x8000); }
    }

    // ---------- graphics card ----------
    // OpenGL is part of every graphics driver, so this works for NVIDIA, AMD and Intel alike.
    static class Gl
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Format
        {
            public ushort Size, Version; public uint Flags; public byte Type, Color, R, RS, G, GS, B, BS, A, AS, Accum, AR, AG, AB, AA, Depth, Stencil, Aux, Layer, Reserved; public uint LayerMask, VisibleMask, DamageMask;
        }
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr w);
        [DllImport("gdi32.dll")] static extern int ChoosePixelFormat(IntPtr dc, ref Format f);
        [DllImport("gdi32.dll")] static extern bool SetPixelFormat(IntPtr dc, int n, ref Format f);
        [DllImport("opengl32.dll")] static extern IntPtr wglCreateContext(IntPtr dc);
        [DllImport("opengl32.dll")] static extern bool wglMakeCurrent(IntPtr dc, IntPtr c);
        [DllImport("opengl32.dll", CharSet = CharSet.Ansi)] static extern IntPtr wglGetProcAddress(string name);
        [DllImport("opengl32.dll")] static extern IntPtr glGetString(uint n);
        [DllImport("opengl32.dll")] static extern uint glGetError();
        [DllImport("opengl32.dll")] static extern void glFinish();
        [DllImport("opengl32.dll")] static extern void glViewport(int x, int y, int w, int h);
        [DllImport("opengl32.dll")] static extern void glGenTextures(int n, out uint t);
        [DllImport("opengl32.dll")] static extern void glBindTexture(uint target, uint t);
        [DllImport("opengl32.dll")] static extern void glTexParameteri(uint target, uint name, int v);
        [DllImport("opengl32.dll")] static extern void glTexImage2D(uint target, int level, int inside, int w, int h, int border, uint format, uint type, IntPtr data);
        [DllImport("opengl32.dll")] static extern void glDrawArrays(uint mode, int first, int count);
        [DllImport("opengl32.dll")] static extern void glGetIntegerv(uint name, int[] v);

        delegate uint Make(uint kind);
        delegate uint MakeNone();
        delegate void One(uint a);
        delegate void Two(uint a, uint b);
        delegate void SourceCall(uint shader, int count, string[] text, int[] lengths);
        delegate void GetCall(uint o, uint name, out int v);
        delegate void LogCall(uint o, int size, out int length, StringBuilder text);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate int PlaceCall(uint program, string name);
        delegate void Int1(int place, int v);
        delegate void UInt1(int place, uint v);
        delegate void GenCall(int n, out uint o);
        delegate void AttachCall(uint target, uint point, uint kind, uint texture, int level);
        delegate void ResultCall(uint query, uint name, out uint v);

        static T Get<T>(string name) where T : class
        {
            IntPtr p = wglGetProcAddress(name);
            if ((long)p >= -1 && (long)p <= 3) throw new Exception("The graphics driver is too old for this test. Install the newest one from the maker of the card.");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        const uint Tex = 0x0DE1, Frame = 0x8D40, Samples = 0x8914;
        static Form window;
        static Two useBuffer; static AttachCall attach; static One use, activeTexture, endQuery; static Two beginQuery; static ResultCall result; static PlaceCall place; static Int1 int1; static UInt1 uint1;
        static uint query;
        public static string Card;

        static void Open()
        {
            window = new Form { ShowInTaskbar = false, Width = 64, Height = 64 }; // never shown
            IntPtr dc = GetDC(window.Handle);
            var f = new Format { Size = 40, Version = 1, Flags = 4 | 0x20 | 1, Color = 32 };
            if (!SetPixelFormat(dc, ChoosePixelFormat(dc, ref f), ref f)) throw new Exception("The graphics card did not open for the test.");
            IntPtr c = wglCreateContext(dc);
            if (c == IntPtr.Zero || !wglMakeCurrent(dc, c)) throw new Exception("The graphics card did not open for the test.");
            Card = Marshal.PtrToStringAnsi(glGetString(0x1F01)) ?? "";
            Card = System.Text.RegularExpressions.Regex.Replace(Card, "/PCIe.*$|\\(TM\\)|\\(R\\)", "").Trim();
            if (Card == "" || Card.Contains("GDI Generic") || Card.Contains("llvmpipe") || Card.Contains("Basic Render")) throw new Exception("No graphics driver answers. This test does not work over Remote Desktop.");
            useBuffer = Get<Two>("glBindFramebuffer"); attach = Get<AttachCall>("glFramebufferTexture2D");
            use = Get<One>("glUseProgram"); activeTexture = Get<One>("glActiveTexture");
            beginQuery = Get<Two>("glBeginQuery"); endQuery = Get<One>("glEndQuery"); result = Get<ResultCall>("glGetQueryObjectuiv");
            place = Get<PlaceCall>("glGetUniformLocation"); int1 = Get<Int1>("glUniform1i"); uint1 = Get<UInt1>("glUniform1ui");
            uint buffer;
            Get<GenCall>("glGenFramebuffers")(1, out buffer);
            useBuffer(Frame, buffer);
            Get<GenCall>("glGenQueries")(1, out query);
        }

        static uint Program(string pixel)
        {
            Make create = Get<Make>("glCreateShader");
            uint program = Get<MakeNone>("glCreateProgram")();
            foreach (var x in new[] { new KeyValuePair<uint, string>(0x8B31, "#version 130\nvoid main(){ gl_Position = vec4(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0, 0.0, 1.0); }\n"), new KeyValuePair<uint, string>(0x8B30, "#version 130\n" + pixel) })
            {
                uint s = create(x.Key);
                Get<SourceCall>("glShaderSource")(s, 1, new[] { x.Value }, null);
                Get<One>("glCompileShader")(s);
                int ok, n;
                Get<GetCall>("glGetShaderiv")(s, 0x8B81, out ok);
                if (ok == 0) { var log = new StringBuilder(600); Get<LogCall>("glGetShaderInfoLog")(s, 600, out n, log); throw new Exception("The graphics driver refused the test program: " + log); }
                Get<Two>("glAttachShader")(program, s);
            }
            Get<One>("glLinkProgram")(program);
            int linked;
            Get<GetCall>("glGetProgramiv")(program, 0x8B82, out linked);
            if (linked == 0) throw new Exception("The graphics driver refused the test program.");
            return program;
        }

        // Four whole numbers per pixel, 16 bytes.
        static uint Texture(int w, int h)
        {
            uint t;
            glGenTextures(1, out t);
            glBindTexture(Tex, t);
            glTexParameteri(Tex, 0x2801, 0x2600); glTexParameteri(Tex, 0x2800, 0x2600); // no blending between pixels
            glTexParameteri(Tex, 0x2802, 0x812F); glTexParameteri(Tex, 0x2803, 0x812F);
            glTexImage2D(Tex, 0, 0x8D70, w, h, 0, 0x8D99, 0x1405, IntPtr.Zero);
            return t;
        }

        static void Into(uint texture, int w, int h) { attach(Frame, 0x8CE0, Tex, texture, 0); glViewport(0, 0, w, h); }
        static void From(uint unit, uint texture) { activeTexture(0x84C0 + unit); glBindTexture(Tex, texture); }
        static void Draw() { glDrawArrays(4, 0, 3); }

        // Draws only the pixels that are wrong, and has the card count them.
        static uint Wrong(Action draw)
        {
            beginQuery(Samples, query);
            draw();
            endQuery(Samples);
            uint n;
            result(query, 0x8866, out n);
            return n;
        }

        static bool Alive()
        {
            uint e = glGetError();
            if (e == 0) return true;
            if (e == 0x505) throw new Exception("The graphics card has too little free memory for this test. Close games and browsers and try again.");
            if (e != 0x507 && clock.Elapsed.TotalSeconds < 1) throw new Exception("The graphics driver does not support this test (code " + e.ToString("X") + ").");
            Bad("The graphics driver stopped and started again");
            return false;
        }

        // Each picture is worked out from the one before, so one wrong pixel anywhere is still wrong at the end.
        // 0: steady. 1: up and down, which is harder on the power supply and an undervolt.
        public static string Chip(int way, bool fault, bool gentle)
        {
            Open();
            Say("go", Card);
            int size = gentle ? 256 : 2048, steps = 16, loops = 16;
            uint work = Program("uniform usampler2D last; uniform int loops; uniform int stage; uniform int fault; out uvec4 color;\n" +
                "void main(){ ivec2 p = ivec2(gl_FragCoord.xy);\n" +
                " uvec4 s = stage == 0 ? uvec4(uint(p.x), uint(p.y), uint(p.x * 7 + p.y), 12345u) : texelFetch(last, p, 0);\n" +
                " vec4 f = vec4(s & 65535u) / 65536.0 * 0.5 + 0.25;\n" +
                " for (int i = 0; i < loops; i++) { f = 3.9 * f * (1.0 - f); s = s * 1664525u + 1013904223u; s ^= s >> 15u; f = 3.8 * f * (1.0 - f); s += uvec4(f * 65535.0); s = s.yzwx ^ (s << 7u); }\n" +
                " if (fault == 1 && p == ivec2(5, 5)) s.x ^= 1u;\n color = s; }\n");
            uint compare = Program("uniform usampler2D last; uniform usampler2D right; out uvec4 color;\n" +
                "void main(){ ivec2 p = ivec2(gl_FragCoord.xy); uvec4 a = texelFetch(last, p, 0); if (a == texelFetch(right, p, 0)) discard; color = a; }\n");
            use(compare); int1(place(compare, "last"), 0); int1(place(compare, "right"), 1);
            use(work); int1(place(work, "last"), 0);
            int pLoops = place(work, "loops"), pStep = place(work, "stage"), pFault = place(work, "fault");
            uint a = Texture(size, size), b = Texture(size, size), right = Texture(size, size);
            Into(a, size, size);
            if (Get<Make>("glCheckFramebufferStatus")(Frame) != 0x8CD5) throw new Exception("The graphics driver does not support this test.");
            if (!Alive()) return "";
            // Short pieces of work, about 12 ms each: Windows stays usable, and it resets a card that is silent for 2 seconds.
            double goal = gentle ? 0.5 : 12;
            glFinish();
            for (int n = 0; n < 60 && !Over; n++)
            {
                use(work); int1(pLoops, loops); int1(pStep, 0); int1(pFault, 0); From(0, b); Into(a, size, size);
                var w = Stopwatch.StartNew();
                Draw(); glFinish();
                double ms = w.Elapsed.TotalMilliseconds;
                if (ms >= goal || loops >= 200000) break;
                loops = (int)(loops * Math.Min(1.5, Math.Max(1.1, goal / Math.Max(ms, 0.01)))) + 1;
                if (gentle) Thread.Sleep(10);
            }
            // The last step always ends in b.
            Action<uint, bool> chain = delegate(uint end, bool wrong)
            {
                use(work);
                for (int i = 0; i < steps && !stop; i++)
                {
                    int1(pLoops, loops); int1(pStep, i); int1(pFault, wrong && i == 3 ? 1 : 0);
                    From(0, i % 2 == 0 ? b : a);
                    Into(i == steps - 1 ? end : i % 2 == 0 ? a : b, size, size);
                    Draw(); glFinish();
                    if (gentle) Thread.Sleep(10);
                }
            };
            chain(right, false);
            long pictures = 0;
            var random = new Random(3);
            double pauseAt = clock.Elapsed.TotalSeconds + 2;
            for (int n = 0; !Over; n++)
            {
                chain(b, fault && n == 2);
                if (stop) break;
                uint wrong = Wrong(delegate { use(compare); From(1, right); From(0, b); Into(a, size, size); Draw(); });
                if (!Alive()) break;
                if (wrong > 0) { Bad("The graphics card drew " + wrong.ToString("N0") + (wrong == 1 ? " wrong pixel" : " wrong pixels")); break; }
                pictures += steps;
                if (n % 5 == 0) Say("now", pictures.ToString("N0") + " pictures, all right");
                if (way == 1 && clock.Elapsed.TotalSeconds > pauseAt) { Thread.Sleep(random.Next(300, 1500)); pauseAt = clock.Elapsed.TotalSeconds + 0.5 + random.NextDouble() * 2.5; }
            }
            return pictures.ToString("N0") + " pictures, all right, on " + Card;
        }

        // Fills the card's own memory with numbers and has the card look for any that changed.
        public static string Video(int percent, bool fault, bool gentle)
        {
            Open();
            int w = gentle ? 256 : 4096, h = gentle ? 256 : 2048, mb = 128;
            int[] free = { 0, 0, 0, 0 };
            glGetIntegerv(0x9049, free); // NVIDIA, in KB
            if (glGetError() != 0 || free[0] <= 0) { glGetIntegerv(0x87FC, free); if (glGetError() != 0 || free[0] <= 0) free[0] = 2 * 1024 * 1024; } // AMD, else a careful guess
            int count = gentle ? 3 : (int)Math.Min(400, Math.Max(0, free[0] / 1024.0 - 700) * percent / 100 / mb);
            if (count < 1) throw new Exception("The graphics card has too little free memory for this test. Close games and browsers and try again.");
            const string number = "uniform int part; uniform int turn; out uvec4 color;\nuvec4 want(ivec2 p){ uvec4 v = uvec4(uint(p.x), uint(p.y), uint(part), uint(turn)) * uvec4(1664525u, 22695477u, 134775813u, 2654435769u); uint k = v.x ^ v.y ^ v.z ^ v.w; k ^= k >> 15u; k *= 2246822519u; k ^= k >> 13u; uvec4 r = uvec4(k, k * 3u + 1u, k * 5u + 2u, k * 7u + 3u); return (turn & 1) == 1 ? ~r : r; }\n";
            uint write = Program(number + "uniform int fault; void main(){ color = want(ivec2(gl_FragCoord.xy)); if (fault == 1 && ivec2(gl_FragCoord.xy) == ivec2(9, 9)) color.y ^= 8u; }\n");
            uint check = Program(number + "uniform usampler2D last; void main(){ uvec4 a = texelFetch(last, ivec2(gl_FragCoord.xy), 0); if (a == want(ivec2(gl_FragCoord.xy))) discard; color = a; }\n");
            use(check); int1(place(check, "last"), 0);
            uint scratch = Texture(w, h);
            var parts = new List<uint>();
            for (int i = 0; i < count; i++)
            {
                uint t = Texture(w, h);
                if (glGetError() != 0) break;
                parts.Add(t);
            }
            if (parts.Count == 0) throw new Exception("The graphics card has too little free memory for this test. Close games and browsers and try again.");
            string size = gentle ? "a little" : (parts.Count * mb / 1024.0).ToString("0.#") + " GB";
            Say("go", size + " of graphics memory on " + Card);
            int round = 0;
            for (; !Over; round++)
            {
                Say("now", "Round " + (round + 1) + ", " + size);
                use(write);
                for (int i = 0; i < parts.Count && !Over; i++)
                {
                    From(0, 0);
                    int1(place(write, "part"), i); int1(place(write, "turn"), round); int1(place(write, "fault"), fault && round == 1 && i == parts.Count - 1 ? 1 : 0);
                    Into(parts[i], w, h); Draw();
                    if (i % 4 == 3) glFinish();
                }
                glFinish();
                if (!Alive() || Over) break;
                bool whole = true;
                for (int again = 0; again < 4 && !stop; again++)
                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (Over) { whole = again > 0; break; }
                        uint wrong = Wrong(delegate { use(check); int1(place(check, "part"), i); int1(place(check, "turn"), round); From(0, parts[i]); Into(scratch, w, h); Draw(); });
                        if (!Alive()) break;
                        if (wrong > 0) { Bad("The graphics memory changed " + wrong.ToString("N0") + (wrong == 1 ? " number" : " numbers") + " by itself"); break; }
                        if (gentle) Thread.Sleep(10);
                    }
                if (!whole) break;
            }
            if (mistakes == 0 && round == 0) throw new Exception("The time was too short to check " + size + " even once. Choose a longer time.");
            return size + " checked " + round + (round == 1 ? " time" : " times") + ", on " + Card;
        }
    }
}
