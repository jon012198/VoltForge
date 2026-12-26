// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

// More about each drive: how it is connected, known bad firmware, what fills it, and how fast it reads.
// Everything here only reads.

static class DriveLink
{
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public uint Id; }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dev, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint dev, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_PropertyW(uint dev, ref PropKey key, out uint type, out uint value, ref uint size, uint flags);

    static int Pci(uint dev, uint id)
    {
        var key = new PropKey { Set = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), Id = id };
        uint type, value, size = 4;
        return CM_Get_DevNode_PropertyW(dev, ref key, out type, out value, ref size, 0) == 0 ? (int)value : 0;
    }

    // Generation and lanes in use, then what the drive itself can do. Null when Windows does not say.
    public static int[] Read(string disk)
    {
        uint dev, controller;
        if (string.IsNullOrEmpty(disk) || CM_Locate_DevNodeW(out dev, disk, 0) != 0 || CM_Get_Parent(out controller, dev, 0) != 0) return null;
        int[] v = { Pci(controller, 9), Pci(controller, 10), Pci(controller, 11), Pci(controller, 12) };
        return v.Any(x => x <= 0) ? null : v;
    }

    public static string Text(int[] l)
    {
        string now = "PCIe " + l[0] + ".0 x" + l[1];
        return l[0] < l[2] || l[1] < l[3] ? now + ", it can do " + l[2] + ".0 x" + l[3] : now;
    }

    // What the connection leaves for files, in GB per second.
    public static double Best(int[] l) { return new[] { 0, 0.25, 0.5, 0.98, 1.97, 3.94, 7.88 }[Math.Min(6, l[0])] * l[1] * 0.9; }

    // Two well-known cases, both fixed by an update from Samsung: the 980 PRO that locks itself, the 990 PRO that wears too fast.
    public static string BadFirmware(string model, string firmware)
    {
        if (model.Contains("980 PRO") && firmware == "3B2QGXA7") return "This version can make the drive lock itself so nothing can be saved on it any more.";
        if (model.Contains("990 PRO") && firmware == "0B2QJXD7") return "This version makes the drive's health drop much too fast.";
        return "";
    }
}

class SizeNode
{
    public string Name;
    public long Size;
    public bool Folder;
    public SizeNode Parent;
    public List<SizeNode> Kids = new List<SizeNode>();
    public string FullPath { get { return Parent == null ? Name : Path.Combine(Parent.FullPath, Name); } }
}

// Adds up every folder on a drive. Only the big ones are kept.
class SizeScan
{
    public const long Keep = 50L << 20;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)] // Windows packs its dates in halves
    struct Found
    {
        public uint Attributes; public long Created, Used, Written; public uint SizeHigh, SizeLow, Tag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Short;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileExW(string name, int level, out Found f, int search, IntPtr filter, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool FindNextFileW(IntPtr h, out Found f);
    [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);

    public int Locked, Files;
    public volatile bool Stop;
    readonly long keep;
    public SizeScan(long keepFrom) { keep = keepFrom; }

    public SizeNode Run(string root)
    {
        var top = new SizeNode { Name = root, Folder = true };
        var jobs = new List<SizeNode>();
        Walk(top, root, 0, jobs);
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, j => Walk(j, j.FullPath, 99, null));
        Sum(top);
        return top;
    }

    // The first levels are only listed, which gives enough separate folders to share out.
    void Walk(SizeNode node, string path, int depth, List<SizeNode> jobs)
    {
        if (Stop) return;
        Found f;
        IntPtr h = FindFirstFileExW("\\\\?\\" + path.TrimEnd('\\') + "\\*", 1, out f, 0, IntPtr.Zero, 2);
        if (h == new IntPtr(-1)) { if (Marshal.GetLastWin32Error() == 5) Interlocked.Increment(ref Locked); return; }
        try
        {
            do
            {
                if (f.Name == "." || f.Name == "..") continue;
                bool link = (f.Attributes & 0x400) != 0 && (f.Tag == 0xA0000003 || f.Tag == 0xA000000C);
                if (link || (f.Attributes & 0x40000) != 0) continue; // a link to elsewhere, or a cloud folder that would be fetched
                if ((f.Attributes & 0x10) == 0)
                {
                    Interlocked.Increment(ref Files);
                    if ((f.Attributes & 0x401000) != 0) continue; // only in the cloud, takes no room here
                    long size = ((long)f.SizeHigh << 32) + f.SizeLow;
                    node.Size += size;
                    if (size >= keep) node.Kids.Add(new SizeNode { Name = f.Name, Size = size, Parent = node });
                    continue;
                }
                var kid = new SizeNode { Name = f.Name, Folder = true, Parent = node };
                node.Kids.Add(kid);
                if (depth == 3) jobs.Add(kid); else Walk(kid, Path.Combine(path, f.Name), depth + 1, jobs);
            } while (!Stop && FindNextFileW(h, out f));
        }
        finally { FindClose(h); }
    }

    void Sum(SizeNode n)
    {
        foreach (SizeNode k in n.Kids) if (k.Folder) { Sum(k); n.Size += k.Size; }
        n.Kids = n.Kids.Where(k => k.Size >= keep).OrderByDescending(k => k.Size).ToList();
    }

    public static string Hint(SizeNode n)
    {
        string name = n.Name.ToLowerInvariant();
        if (n.Parent != null && n.Parent.Parent == null)
            switch (name)
            {
                case "windows": return "Windows itself. Leave it alone";
                case "windows.old": return "Your previous Windows. Remove it in Windows settings";
                case "program files": case "program files (x86)": return "Programs. Remove them in Windows settings, Apps";
                case "programdata": return "Data your programs share. Leave it alone";
                case "users": return "Your files, and data of your programs";
                case "pagefile.sys": case "swapfile.sys": return "Extra memory for Windows. Leave it alone";
                case "hiberfil.sys": return "For fast startup. Leave it alone";
                case "$recycle.bin": return "The Recycle Bin. Empty it on the Clean up tab";
                case "system volume information": return "Restore points. Leave it alone";
            }
        if (name == "steamapps") return "Steam games. Remove them in Steam";
        if (name == "appdata") return "Data of your programs. Leave it alone";
        return n.Folder ? "" : "File";
    }

    public static IEnumerable<SizeNode> BigFiles(SizeNode n)
    {
        return n.Kids.SelectMany(k => k.Folder ? BigFiles(k) : new[] { k }).OrderByDescending(k => k.Size);
    }
}

// Reads part of a big file that is already there, past Windows' own cache. Writes nothing, so it causes no wear.
static class ReadSpeed
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, out int read, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool SetFilePointerEx(SafeFileHandle h, long to, IntPtr now, uint from);
    [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr at, IntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr at, IntPtr size, uint type);

    // GB per second, or 0 when the file cannot be used for this.
    public static double Of(string file, int ms)
    {
        const int block = 4 << 20;
        try
        {
            var info = new FileInfo(file);
            if (info.Length < 4 * block || ((int)info.Attributes & 0x4A00) != 0) return 0; // packed or encrypted files give a wrong answer
            long blocks = info.Length / block, next = -1, total = 0;
            var time = Stopwatch.StartNew();
            Task[] readers = Enumerable.Range(0, 4).Select(i => Task.Factory.StartNew(delegate
            {
                IntPtr buffer = VirtualAlloc(IntPtr.Zero, (IntPtr)block, 0x3000, 4);
                if (buffer == IntPtr.Zero) return;
                try
                {
                    using (SafeFileHandle h = CreateFileW(file, 0x80000000, 7, IntPtr.Zero, 3, 0x20000000, IntPtr.Zero))
                        while (!h.IsInvalid && time.ElapsedMilliseconds < ms)
                        {
                            int read;
                            SetFilePointerEx(h, Interlocked.Increment(ref next) % blocks * block, IntPtr.Zero, 0);
                            if (!ReadFile(h, buffer, block, out read, IntPtr.Zero) || read == 0) return;
                            Interlocked.Add(ref total, read);
                        }
                }
                finally { VirtualFree(buffer, IntPtr.Zero, 0x8000); }
            }, TaskCreationOptions.LongRunning)).ToArray();
            Task.WaitAll(readers);
            return total / 1e9 / time.Elapsed.TotalSeconds;
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }
}

class SizeRow : ListViewItem
{
    public SizeNode Node;
    public SizeRow(string[] text) : base(text) { }
}

partial class MainForm
{
    ListView sizeList = new ListView();
    ComboBox sizeDrive = new ThemedCombo();
    Label sizeStatus;
    Button sizeScan, sizeSpeed;
    SizeNode sizeTop, sizeHere;
    SizeScan sizeRun;

    void SpaceControls(TableLayoutPanel g)
    {
        Add(g, Heading("What takes up space"), false);
        sizeStatus = Text_("Pick a drive and choose Look. Nothing is deleted here.");
        sizeStatus.Tag = "accent";
        Add(g, sizeStatus, false);
        sizeDrive.DropDownStyle = ComboBoxStyle.DropDownList;
        sizeDrive.Width = Ui.Z(170);
        sizeDrive.Margin = new Padding(3, 8, 8, 3);
        sizeDrive.AccessibleName = "Drive to look at";
        sizeScan = Btn("Look", async delegate { if (sizeRun != null) sizeRun.Stop = true; else await ScanDrive(); }, true);
        sizeSpeed = Btn("Test read speed", TestSpeed, false);
        tips.SetToolTip(sizeSpeed, "Reads a big file for 3 seconds. Writes nothing.");
        Add(g, Row(sizeDrive, sizeScan, Btn("Go back up", SizeUp, false), Btn("Show in Explorer", ShowInExplorer, false), sizeSpeed), false);
        sizeList.View = View.Details;
        sizeList.FullRowSelect = true;
        sizeList.MultiSelect = false;
        sizeList.HideSelection = false;
        sizeList.MinimumSize = new System.Drawing.Size(0, Ui.S(150));
        sizeList.Columns.Add("Folder or file", Ui.Z(360));
        sizeList.Columns.Add("Size", Ui.Z(110));
        sizeList.Columns.Add("Share", Ui.Z(90));
        sizeList.Columns.Add("What it is", Ui.Z(320));
        sizeList.ItemActivate += delegate { SizeNode n = SizePick(); if (n != null && n.Folder && n.Kids.Count > 0) ShowSizes(n, null); };
        sizeList.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Back) SizeUp(); };
        Add(g, sizeList, true);
        FormClosing += delegate(object o, FormClosingEventArgs e) { if (!e.Cancel && sizeRun != null) sizeRun.Stop = true; };
    }

    SizeNode SizePick() { return sizeList.SelectedItems.Count == 0 ? null : ((SizeRow)sizeList.SelectedItems[0]).Node; }

    void FillSizeDrives()
    {
        string had = sizeDrive.Text;
        sizeDrive.Items.Clear();
        foreach (DriveView d in diskViews) sizeDrive.Items.Add((d.Letter + " " + d.Label).Trim());
        if (sizeDrive.Items.Count > 0) sizeDrive.SelectedIndex = Math.Max(0, sizeDrive.Items.IndexOf(had));
    }

    async Task ScanDrive()
    {
        if (sizeRun != null) return;
        if (sizeDrive.Text.Length < 2) { sizeStatus.Text = "Your drives are still being read. Try again in a moment."; return; }
        string root = sizeDrive.Text.Substring(0, 2) + "\\";
        var run = sizeRun = new SizeScan(SizeScan.Keep);
        sizeScan.Text = "Stop";
        sizeSpeed.Enabled = false;
        try
        {
            Task<SizeNode> work = Task.Run(() => run.Run(root));
            while (await Task.WhenAny(work, Task.Delay(400)) != work) { if (IsDisposed) return; sizeStatus.Text = "Looking... " + run.Files.ToString("N0") + " files so far."; }
            SizeNode top = await work;
            if (IsDisposed) return;
            if (run.Stop) { sizeStatus.Text = "Stopped."; return; }
            sizeTop = top;
            ShowSizes(top, null);
            sizeStatus.Text = DriveView.Bytes(top.Size) + " in " + run.Files.ToString("N0") + " files. Double-click a folder to look inside."
                + (run.Locked == 0 ? "" : Sys.IsAdmin() ? " " + run.Locked + " folders belong to Windows and could not be counted." : " " + run.Locked + " folders need Unlock to be counted.");
        }
        catch (Exception ex) { if (!IsDisposed) sizeStatus.Text = ex.Message; }
        finally { sizeRun = null; if (!IsDisposed) { sizeScan.Text = "Look"; sizeSpeed.Enabled = true; } }
    }

    void ShowSizes(SizeNode n, SizeNode select)
    {
        sizeHere = n;
        sizeList.BeginUpdate();
        sizeList.Items.Clear();
        foreach (SizeNode k in n.Kids)
        {
            var i = new SizeRow(new[] { k.Name, DriveView.Bytes(k.Size), (100.0 * k.Size / Math.Max(1, sizeTop.Size)).ToString("0") + "%", SizeScan.Hint(k) }) { Node = k };
            Theme.Paint(i);
            sizeList.Items.Add(i);
            if (k == select) i.Selected = i.Focused = true;
        }
        sizeList.EndUpdate();
        Theme.FillLast(sizeList);
        sizeStatus.Text = n.FullPath + "  ·  " + DriveView.Bytes(n.Size) + ". Only what is over 50 MB is listed.";
    }

    void SizeUp() { if (sizeHere != null && sizeHere.Parent != null) ShowSizes(sizeHere.Parent, sizeHere); }

    void ShowInExplorer()
    {
        SizeNode n = SizePick() ?? sizeHere;
        if (n == null) throw new Exception("Choose Look first, then select a row.");
        Process.Start("explorer.exe", n.Parent == null ? "\"" + n.FullPath + "\"" : "/select,\"" + n.FullPath + "\"").Dispose();
    }

    async void TestSpeed()
    {
        try
        {
            if (sizeDrive.Text.Length < 2) return;
            string letter = sizeDrive.Text.Substring(0, 2);
            if (sizeTop == null || !sizeTop.Name.StartsWith(letter)) await ScanDrive(); // finds a file that is big enough
            if (IsDisposed || sizeTop == null || !sizeTop.Name.StartsWith(letter)) return;
            sizeSpeed.Enabled = sizeScan.Enabled = false;
            sizeStatus.Text = "Reading from " + letter + "...";
            string[] files = SizeScan.BigFiles(sizeTop).Take(12).Select(x => x.FullPath).ToArray();
            double speed = await Task.Run(() => files.Select(x => ReadSpeed.Of(x, 3000)).FirstOrDefault(x => x > 0));
            if (IsDisposed) return;
            DriveView d = diskViews.FirstOrDefault(x => x.Letter == letter);
            sizeStatus.Text = speed == 0 ? "No file on " + letter + " is big enough to test with."
                : letter + " reads " + speed.ToString("0.0") + " GB per second." + (d == null || d.Link == null ? "" : " Its connection allows about " + DriveLink.Best(d.Link).ToString("0") + ".") + " A running game or download makes it lower.";
        }
        catch (Exception ex) { if (!IsDisposed) sizeStatus.Text = ex.Message; }
        finally { if (!IsDisposed) sizeSpeed.Enabled = sizeScan.Enabled = true; }
    }

    static void TestDrives(string dir, Action<string, bool> check)
    {
        check("drive connection in words", DriveLink.Text(new[] { 4, 4, 4, 4 }) == "PCIe 4.0 x4" && DriveLink.Text(new[] { 3, 2, 4, 4 }) == "PCIe 3.0 x2, it can do 4.0 x4" && Math.Abs(DriveLink.Best(new[] { 4, 4, 4, 4 }) - 7.09) < 0.01);
        check("bad firmware told from good", DriveLink.BadFirmware("Samsung SSD 980 PRO 2TB", "3B2QGXA7") != "" && DriveLink.BadFirmware("Samsung SSD 980 PRO 2TB", "5B2QGXA7") == "" && DriveLink.BadFirmware("Samsung SSD 990 PRO 1TB", "0B2QJXD7") != "" && DriveLink.BadFirmware("Other", "3B2QGXA7") == "");
        var bad = new DriveView { Size = 1000L << 30, Free = 500L << 30, Health = 0, Model = "Samsung SSD 980 PRO 2TB", Firmware = "3B2QGXA7" };
        check("bad firmware is a warning", bad.Now == State.Warm && bad.Word == "Update its firmware");
        string top = Path.Combine(dir, "space-" + DateTime.Now.Ticks), deep = Path.Combine(top, "a", "b", "c", "d", "e", "f"), other = Path.Combine(top, "z");
        Directory.CreateDirectory(deep);
        Directory.CreateDirectory(other);
        var data = new byte[24 << 20];
        new Random(2).NextBytes(data);
        File.WriteAllBytes(Path.Combine(deep, "big.bin"), data);
        File.WriteAllBytes(Path.Combine(top, "a", "small.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(other, "tiny.bin"), new byte[10]);
        Sys.Run("cmd.exe", "/c mklink /J \"" + Path.Combine(other, "link") + "\" \"" + Path.Combine(top, "a") + "\"");
        var scan = new SizeScan(1 << 20);
        SizeNode n = scan.Run(top);
        SizeNode big = SizeScan.BigFiles(n).FirstOrDefault();
        check("sizes add up and links are not counted twice", n.Size == data.Length + 1010 && scan.Files == 3 && scan.Locked == 0);
        check("only big folders kept, paths right", n.Kids.Count == 1 && n.Kids[0].Name == "a" && big != null && big.FullPath == Path.Combine(deep, "big.bin"));
        double speed = ReadSpeed.Of(big.FullPath, 300);
        check("read speed measured: " + speed.ToString("0.0") + " GB/s", speed > 0.05 && speed < 60 && ReadSpeed.Of(Path.Combine(other, "tiny.bin"), 100) == 0);
        check("nothing deleted by looking", File.Exists(big.FullPath) && File.Exists(Path.Combine(other, "tiny.bin")));
    }
}
