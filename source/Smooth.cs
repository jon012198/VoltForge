// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Controls move and draw one after another, which looks restless when a whole page changes.
// A picture of how the window looked lies on top until everything behind it is done, so the change is one step.
class Curtain : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr w);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr w, IntPtr dc);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr w, int which);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, int flags);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr w, IntPtr rect, IntPtr region, int flags);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr w, IntPtr screen, ref Point at, ref Size size, IntPtr from, ref Point start, int key, ref Blend blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr dc, int how);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr w, int attribute, ref int value, int size);

    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr w, int attribute, out int value, int size);
    public static bool Hidden(Form f) { int v; return DwmGetWindowAttribute(f.Handle, 14, out v, 4) == 0 && v != 0; }
    public bool Showing { get { IntPtr w = Handle; return w != IntPtr.Zero && IsWindowVisible(w); } }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out Rectangle edges);
    public Rectangle Place { get { Rectangle r; GetWindowRect(Handle, out r); return Rectangle.FromLTRB(r.X, r.Y, r.Width, r.Height); } }
    public string Keep;
    public volatile int Count;

    public bool Up;

    // False when there is nothing to cover or Windows refuses: the change is then simply seen.
    public bool Raise(Form f)
    {
        Size size = f.ClientSize;
        if (Up || size.Width < 1 || size.Height < 1) return false;
        if (Handle == IntPtr.Zero)
        {
            CreateHandle(new CreateParams { Style = unchecked((int)0x80000000), ExStyle = 0x80000 | 0x20 | 0x80 | 0x08000000, Parent = f.Handle }); // clicks go through it and it never takes the focus
            int yes = 1;
            DwmSetWindowAttribute(Handle, 3, ref yes, 4); // no fading in or out
        }
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), picture = CreateCompatibleBitmap(screen, size.Width, size.Height);
        try
        {
            IntPtr old = SelectObject(dc, picture);
            bool ok = PrintWindow(f.Handle, dc, 3); // its inside only, and right on a screen with another scale too, where a plain copy is not
            if (ok && Keep != null) using (Bitmap b = Image.FromHbitmap(picture)) b.Save(Keep); // for the test
            Point at = f.PointToScreen(Point.Empty), zero = Point.Empty;
            var blend = new Blend { Alpha = 255 };
            ok = ok && UpdateLayeredWindow(Handle, screen, ref at, ref size, dc, ref zero, 0, ref blend, 4);
            SelectObject(dc, old);
            if (!ok) return false;
        }
        finally
        {
            DeleteObject(picture);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
        // Right above the app's own window, so it never covers a question or another program.
        IntPtr above = GetWindow(f.Handle, 3);
        SetWindowPos(Handle, above == Handle ? IntPtr.Zero : above, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40 | (above == Handle ? 0x4 : 0));
        Count++;
        return Up = true;
    }

    public void Drop(Form f)
    {
        if (!Up) return;
        Up = false;
        Draw(f);
        if (Handle != IntPtr.Zero) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x80);
    }

    // Everything that still waits to be drawn, now, and until it is on the screen.
    public static void Draw(Form f) { RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x80 | 0x100); DwmFlush(); }

    // Windows keeps a cloaked window from the screen while it can already draw itself.
    public static void Cloak(Form f, bool on) { int v = on ? 1 : 0; DwmSetWindowAttribute(f.Handle, 13, ref v, 4); }
}

partial class MainForm
{
    readonly Curtain curtain = new Curtain();
    bool restless; // for the test: how it looks without any of this
    bool shownOnce;

    // Called right before something changes a lot of the window. It ends by itself when the change is done.
    void Smooth()
    {
        if (restless || curtain.Up || !shownOnce || !Visible || IsDisposed || WindowState == FormWindowState.Minimized) return;
        if (!curtain.Raise(this)) return;
        // Twice, because a page posts some last work of its own while it changes.
        BeginInvoke((Action)delegate { if (IsHandleCreated) BeginInvoke((Action)delegate { curtain.Drop(this); }); else curtain.Up = false; });
    }

    // The window comes when its first page is drawn, not before: OnHandleCreated hides it, this shows it.
    protected override void OnShown(EventArgs e)
    {
        try { base.OnShown(e); }
        finally
        {
            shownOnce = true;
            try { Curtain.Draw(this); } finally { Curtain.Cloak(this, false); }
        }
    }

    // Films the app's own window while it changes, never the screen, which can show private things.
    // Counts the pictures that are neither the old look nor the new one while nothing covers them.
    class Film
    {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr w);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr w, IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int how);

        const int Step = 5;
        readonly List<int[]> shots = new List<int[]>();
        readonly List<bool> covered = new List<bool>();
        readonly Rectangle area;
        readonly IntPtr window;
        readonly Curtain curtain;
        readonly Thread thread;
        volatile bool stop;
        public int Seen; // percent of the window the camera reaches
        public string Where = ""; // which pictures, and the part of the window that differs from the new look

        public Film(MainForm f) { area = f.ClientRectangle; window = f.Handle; curtain = f.curtain; thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; thread.Start(); }

        void Run()
        {
            using (var b = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb))
                while (!stop && shots.Count < 400)
                {
                    DwmFlush();
                    bool under = curtain.Showing; int before = curtain.Count;
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        IntPtr to = g.GetHdc(), from = GetDC(window); // fast, and it does not wait for the app
                        BitBlt(to, 0, 0, area.Width, area.Height, from, 0, 0, 0xCC0020);
                        ReleaseDC(window, from);
                        g.ReleaseHdc(to);
                    }
                    BitmapData d = b.LockBits(new Rectangle(Point.Empty, b.Size), ImageLockMode.ReadOnly, b.PixelFormat);
                    int w = area.Width / Step, h = area.Height / Step;
                    var s = new int[w * h];
                    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) s[y * w + x] = Marshal.ReadInt32(d.Scan0, y * Step * d.Stride + x * Step * 4);
                    b.UnlockBits(d);
                    shots.Add(s);
                    covered.Add(under || curtain.Showing || before != curtain.Count); // it can come or go while the picture is taken
                }
        }

        static bool Same(int[] a, int[] b) { int off = 0; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) off++; return off < a.Length / 250; } // a clock or a reading may change

        // How many pictures were in between, and how many there are.
        public int[] End()
        {
            stop = true;
            thread.Join(3000);
            int[] first = shots[0], last = shots[shots.Count - 1];
            Seen = last.Count(c => (c & 0xFFFFFF) != 0xFFFFFF) * 100 / last.Length;
            int[] odd = Enumerable.Range(0, shots.Count).Where(i => !covered[i] && !Same(shots[i], first) && !Same(shots[i], last)).ToArray();
            if (odd.Length > 0)
            {
                int w = area.Width / Step;
                int[] off = Enumerable.Range(0, last.Length).Where(i => shots[odd[0]][i] != last[i]).ToArray(), shown = Enumerable.Range(0, shots.Count).Where(i => covered[i]).ToArray();
                Where = " (picture " + odd[0] + " to " + odd[odd.Length - 1] + " of " + shots.Count + ", covered " + (shown.Length == 0 ? "never" : shown[0] + " to " + shown[shown.Length - 1]) + ", " + off.Length * 100 / last.Length + "% differs at " + new Rectangle(off.Min(i => i % w) * Step, off[0] / w * Step, (off.Max(i => i % w) - off.Min(i => i % w) + 1) * Step, (off[off.Length - 1] / w - off[0] / w + 1) * Step) + ")";
            }
            return new[] { odd.Length, shots.Count, Same(first, last) ? 0 : 1 };
        }
    }

    void TestSmooth(string dir, Action<string, bool> check)
    {
        Action<int> rest = delegate(int ms) { var w = System.Diagnostics.Stopwatch.StartNew(); while (w.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(2); } };
        check("the window is really on the screen", shownOnce && Visible && !Curtain.Hidden(this));
        SetAllDeep(true);
        for (int i = 0; i < Tabs.TabCount; i++) { Tabs.SelectedIndex = i; rest(150); EachTab(delegate { rest(30); }); }
        var moves = new List<KeyValuePair<string, Action>>();
        Action<string, Action> add = (name, what) => moves.Add(new KeyValuePair<string, Action>(name, what));
        add("Storage", delegate { Tabs.SelectedTab = storageTab; });
        add("Drive health", delegate { SetTab(12, 1); });
        add("Clean up", delegate { SetTab(12, 2); });
        add("Drives", delegate { SetTab(12, 0); });
        add("Settings", delegate { Tabs.SelectedIndex = SettingsIndex; });
        add("Recording", delegate { SetTab(SettingsIndex, 1); });
        add("Alerts", delegate { SetTab(SettingsIndex, 0); });
        add("Alerts in Easy", delegate { SetDeep(SettingsIndex, false); });
        add("Alerts in Advanced", delegate { SetDeep(SettingsIndex, true); });
        add("Customize", delegate { Tabs.SelectedIndex = CustomizeIndex; });
        add("Start and colors", delegate { SetTab(CustomizeIndex, 1); });
        add("What you see", delegate { SetTab(CustomizeIndex, 0); });
        add("Stress test", delegate { Tabs.SelectedTab = stressTab; });
        add("Earlier tests", delegate { SetTab(StressIndex, 1); });
        add("Test", delegate { SetTab(StressIndex, 0); });
        add("Overview", delegate { Tabs.SelectedIndex = OverviewIndex; });
        add("Your PC", delegate { SetTab(OverviewIndex, 1); });
        add("To do", delegate { SetTab(OverviewIndex, 0); });
        rest(200);
        curtain.Keep = Path.Combine(dir, "curtain.png");
        Smooth();
        check("the picture lies exactly on the window: " + curtain.Place, curtain.Up && curtain.Showing && curtain.Place == RectangleToScreen(ClientRectangle));
        curtain.Keep = null;
        using (var b = new Bitmap(Path.Combine(dir, "curtain.png")))
        {
            int white = 0, side = 0;
            for (int x = 3; x < b.Width; x += 7) for (int y = 3; y < b.Height; y += 7) { int c = b.GetPixel(x, y).ToArgb(); if (c == -1) white++; }
            for (int y = 3; y < b.Height; y += 7) if (b.GetPixel(2, y).ToArgb() == Theme.Side.ToArgb()) side++;
            check("the picture is the whole window: " + white + " white dots, menu " + side + " of " + b.Height / 7, b.Size == ClientSize && white < 200 && side > b.Height / 7 * 8 / 10);
        }
        rest(100);
        check("and goes away", !curtain.Up && !curtain.Showing);
        Rectangle room = Screen.FromControl(this).WorkingArea;
        Location = new Point(room.Right - Width - 20, room.Top); // the camera is blind for part of a screen with another scale
        rest(100);
        int least = 100;
        int ticks = lookChanges;
        long worst = 0;
        foreach (bool without in new[] { true, false })
        {
            restless = without;
            int between = 0, seen = 0, changed = 0; long longest = 0;
            var bad = new List<string>(); var times = new List<string>();
            foreach (var m in moves)
            {
                rest(120);
                var film = new Film(this);
                rest(60);
                var w = System.Diagnostics.Stopwatch.StartNew();
                m.Value();
                while (curtain.Up) Application.DoEvents();
                Application.DoEvents();
                longest = Math.Max(longest, w.ElapsedMilliseconds); times.Add(m.Key + " " + w.ElapsedMilliseconds);
                rest(250);
                int[] r = film.End();
                least = Math.Min(least, film.Seen);
                between += r[0]; seen += r[1]; changed += r[2];
                if (r[0] > 0) bad.Add(m.Key + " " + r[0] + film.Where);
            }
            worst = Math.Max(worst, longest);
            string said = between + " half-drawn pictures of " + seen + ", " + changed + " of " + moves.Count + " changes seen, longest " + longest + " ms: " + string.Join(", ", bad) + ". Times: " + string.Join(", ", times);
            if (without) check("filmed the old way: " + said, changed == moves.Count);
            else check("filmed: every change is one step, " + said, changed == moves.Count && between == 0);
        }
        check("the camera saw " + least + "% of the window", least >= 60);
        check("none of it changed a setting: " + (lookChanges - ticks), lookChanges == ticks);
        check("and none of it is slow: " + worst + " ms", worst < 600);
        UseView("usual");
    }
}
