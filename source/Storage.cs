// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Drive health and space, and a cleanup that only touches files Windows, drivers and games make again.

class DriveView
{
    public string Letter, Label = "", Model = "", Firmware = "", Kind = "";
    public int[] Link; // PCIe generation and lanes, now and at best
    public long Size, Free;
    public int Health = -1; // 0 is healthy, 1 a warning, 2 unhealthy, as Windows reports it
    public int? Wear, Temp, Hours;
    public string Number = "", Device = "";
    public Smart Smart; // null when the drive does not share it

    public void TakeSmart(Smart s)
    {
        if (s == null) return;
        Smart = s;
        Wear = s.Used ?? Wear;
        Temp = s.Temp ?? Temp;
        if (s.Hours != null) Hours = (int)Math.Min(int.MaxValue, s.Hours.Value);
    }
    bool Failing { get { return Health == 1 || Health == 2 || (Smart != null && Smart.Failing); } }
    public bool Damaged { get { return Smart != null && Smart.Damaged; } }
    public bool TooHot { get { return Smart != null && Smart.Hot; } }
    public string Why { get { return Failing ? (Smart != null && Smart.Failing ? "The drive itself" : "Windows") + " reports a problem with " + (Model == "" ? "it" : "the " + Model) + ". Copy your important files off it now." : Damaged ? "It has spots it cannot read any more. Copy your important files, then watch the number on the Storage page." : Wear >= 90 ? "Plan to replace it, and keep a copy of your files." : TooHot ? "It slows itself down to cool off. Check its heatsink and the air around it." : Low ? "Only " + DriveView.Bytes(Free) + " free. Games and Windows need room to work." : ""; } }

    public bool OldFirmware { get { return DriveLink.BadFirmware(Model, Firmware) != ""; } }
    public string About { get { return string.Join("  ·  ", new[] { Link != null ? DriveLink.Text(Link) : Kind, Firmware == "" ? "" : "Firmware " + Firmware }.Where(t => t != "")); } }
    public bool Low { get { return Size > 0 && Free < Size / 10 && Free < 100L << 30; } }
    public State Now { get { return Failing ? State.Hot : OldFirmware || Damaged || Low || TooHot || Wear >= 90 ? State.Warm : Health == 0 ? State.Good : State.None; } }
    public string Word { get { return Failing ? "Failing" : OldFirmware ? "Update its firmware" : Damaged ? "Damaged" : Wear >= 90 ? "Nearly worn out" : TooHot ? "Too hot" : Low ? "Almost full" : Health == 0 ? "Healthy" : ""; } }

    static int Int(object o) { return o == null ? -1 : Convert.ToInt32(o); }

    // Drives that do not share their SMART details still tell Windows some of it, with administrator rights.
    public static List<DriveView> All(bool details)
    {
        const string storage = "root\\Microsoft\\Windows\\Storage";
        var list = new List<DriveView>();
        var parts = Sys.Wmi(storage, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition");
        var disks = Sys.Wmi(storage, "SELECT DeviceId, FriendlyName, HealthStatus, FirmwareVersion, BusType, MediaType FROM MSFT_PhysicalDisk");
        var ids = Sys.Wmi("root\\cimv2", "SELECT Index, PNPDeviceID FROM Win32_DiskDrive");
        var counters = details ? Sys.Wmi(storage, "SELECT DeviceId, Wear, Temperature, PowerOnHours FROM MSFT_StorageReliabilityCounter") : new List<Dictionary<string, object>>();
        var health = new Dictionary<string, Smart>(); // two letters can share one drive
        foreach (DriveInfo d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                var v = new DriveView { Letter = d.Name.Substring(0, 2), Label = d.VolumeLabel, Size = d.TotalSize, Free = d.TotalFreeSpace };
                var part = parts.FirstOrDefault(x => x["DriveLetter"] != null && Convert.ToChar(x["DriveLetter"]) == d.Name[0]);
                string number = part == null ? "" : Convert.ToString(part["DiskNumber"]);
                var disk = disks.FirstOrDefault(x => Convert.ToString(x["DeviceId"]) == number);
                if (disk != null)
                {
                    v.Model = Convert.ToString(disk["FriendlyName"]).Trim();
                    v.Health = Int(disk["HealthStatus"]);
                    v.Firmware = Convert.ToString(disk["FirmwareVersion"]).Trim();
                    int bus = Int(disk["BusType"]);
                    v.Kind = (Int(disk["MediaType"]) == 3 ? "Hard drive" : Int(disk["MediaType"]) == 4 ? "SSD" : "Drive") + (bus == 7 ? " on USB" : bus == 11 ? " on SATA" : "");
                    var id = ids.FirstOrDefault(x => Convert.ToString(x["Index"]) == number);
                    v.Number = number;
                    v.Device = id == null ? "" : Convert.ToString(id["PNPDeviceID"]);
                    if (bus == 17 && id != null) v.Link = DriveLink.Read(Convert.ToString(id["PNPDeviceID"]));
                }
                var c = counters.FirstOrDefault(x => Convert.ToString(x["DeviceId"]) == number);
                if (c != null)
                {
                    int wear = Int(c["Wear"]), temp = Int(c["Temperature"]), hours = Int(c["PowerOnHours"]);
                    if (wear >= 0) v.Wear = wear;
                    if (temp > 0) v.Temp = temp;
                    if (hours > 0) v.Hours = hours;
                }
                if (v.Number != "" && !health.ContainsKey(number)) try { health[number] = Smart.Of(number, v.Device); } catch (Exception) { health[number] = null; }
                if (v.Number != "") v.TakeSmart(health[number]);
                list.Add(v);
            }
            catch (IOException) { } // unplugged while looking
        return list;
    }

    public static string Bytes(long b) { return b >= 1L << 40 ? (b / (double)(1L << 40)).ToString("0.0") + " TB" : b >= 1L << 30 ? (b / (double)(1L << 30)).ToString(b < 10L << 30 ? "0.0" : "0") + " GB" : (b >> 20) + " MB"; }
}

class DriveCard : Card
{
    readonly DriveView v;
    public DriveCard(DriveView view)
    {
        v = view;
        Height = Ui.S(142);
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = v.Letter + " " + v.Label + ". " + v.Word + ". " + DriveView.Bytes(v.Free) + " free of " + DriveView.Bytes(v.Size) + ". " + v.Model + ". " + v.About;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Frame(g);
        int pad = Ui.S(14), wide = Width - 2 * pad, line = Ui.S(22);
        Font small = Ui.F("Segoe UI", 9f);
        int w = v.Word == "" ? 0 : TextRenderer.MeasureText(g, v.Word, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + Ui.S(4), x = Width - w - pad;
        TextRenderer.DrawText(g, v.Letter + "  " + v.Label, Font, new Rectangle(pad, Ui.S(10), wide - w - Ui.S(24), line), Theme.For(this).A, Plain);
        if (w > 0)
        {
            TextRenderer.DrawText(g, v.Word, Font, new Rectangle(x, Ui.S(10), w, line), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            StateLook.Mark(g, v.Now, x - Ui.S(17), Ui.S(14), Ui.S(11));
        }
        TextRenderer.DrawText(g, DriveView.Bytes(v.Free) + " free of " + DriveView.Bytes(v.Size), Ui.F("Segoe UI Semibold", 12f), new Rectangle(pad, Ui.S(34), wide, Ui.S(26)), Theme.Text, Plain);
        var bar = new Rectangle(pad, Ui.S(66), wide, Ui.S(9));
        using (var b = new SolidBrush(Theme.Disabled)) g.FillRectangle(b, bar);
        bar.Width = Math.Max(2, (int)(wide * (1 - (double)v.Free / Math.Max(1, v.Size))));
        if (v.Low) using (var b = new SolidBrush(StateLook.Of(State.Warm))) g.FillRectangle(b, bar); else Theme.Bar(g, Theme.For(this), bar, false);
        TextRenderer.DrawText(g, v.Model, small, new Rectangle(pad, Ui.S(80), wide, Ui.S(20)), Theme.Text, Plain);
        TextRenderer.DrawText(g, v.About, small, new Rectangle(pad, Ui.S(98), wide, Ui.S(20)), Theme.Muted, Plain);
        string more = string.Join("  ·  ", new[] { v.Wear == null ? "" : "Life used " + v.Wear + "%", v.Temp == null ? "" : v.Temp + "°", v.Hours == null ? "" : v.Hours.Value.ToString("N0") + " hours" }.Where(t => t != ""));
        TextRenderer.DrawText(g, more != "" ? more : Sys.IsAdmin() ? "No wear details from this drive" : "Unlock for wear and temperature", small, new Rectangle(pad, Ui.S(116), wide, Ui.S(20)), Theme.Muted, Plain);
    }
}

class CleanSpot
{
    public string Name, Note;
    public string[] Folders = new string[0];
    public int Days; // only files untouched for this long
    public bool Bin, Tick;
    public long Size;

    public static CleanSpot[] All()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), low = Path.Combine(Path.GetDirectoryName(local), "LocalLow");
        string temp = Path.GetTempPath().TrimEnd('\\');
        return new[]
        {
            new CleanSpot { Name = "Temporary files", Note = "Left behind by programs. Only files older than 7 days", Folders = new[] { temp }, Days = 7, Tick = true },
            new CleanSpot { Name = "Crash reports", Note = "Copies of programs that crashed. Keep them if you are chasing a crash", Folders = new[] { Path.Combine(local, "CrashDumps") } },
            new CleanSpot { Name = "Graphics cache", Note = "Games make it again, so the next start is slower and may stutter at first", Folders = new[] { Path.Combine(local, "NVIDIA\\DXCache"), Path.Combine(local, "NVIDIA\\GLCache"), Path.Combine(low, "NVIDIA\\PerDriverVersion\\DXCache"), Path.Combine(local, "AMD\\DxCache"), Path.Combine(local, "AMD\\DxcCache"), Path.Combine(local, "D3DSCache") } },
            new CleanSpot { Name = "Driver setup files", Note = "Unpacked by AMD and NVIDIA installers. Your drivers keep working without them", Folders = new[] { "C:\\AMD", "C:\\NVIDIA" } },
            new CleanSpot { Name = "Recycle Bin", Note = "Things you deleted yourself, on all drives. Look inside first", Bin = true }
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BinInfo { public int Size; public long Bytes, Items; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBinW(string root, ref BinInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBinW(IntPtr owner, string root, uint flags);

    // Every matching file. Links to other folders are never followed, so nothing outside is ever listed.
    public static IEnumerable<FileInfo> Files(string folder, int days)
    {
        var todo = new Stack<DirectoryInfo>();
        var top = new DirectoryInfo(folder);
        // Never a whole drive, and never a folder that is only a link to somewhere else.
        if (!top.Exists || top.Parent == null || (top.Attributes & FileAttributes.ReparsePoint) != 0) yield break;
        DateTime limit = DateTime.UtcNow.AddDays(-days);
        todo.Push(top);
        while (todo.Count > 0)
        {
            FileSystemInfo[] inside;
            try { inside = todo.Pop().GetFileSystemInfos(); } catch (Exception) { continue; } // no access, or just removed
            foreach (FileSystemInfo i in inside)
            {
                if ((i.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var d = i as DirectoryInfo;
                if (d != null) { todo.Push(d); continue; }
                if (days == 0 || (i.LastWriteTimeUtc < limit && i.CreationTimeUtc < limit)) yield return (FileInfo)i;
            }
        }
    }

    public void Measure()
    {
        if (Bin)
        {
            Size = MainForm.OnShellThread(delegate { var b = new BinInfo { Size = Marshal.SizeOf(typeof(BinInfo)) }; return SHQueryRecycleBinW(null, ref b) == 0 ? b.Bytes : 0L; }).Result;
        }
        else Size = Folders.Sum(f => Files(f, Days).Sum(x => { try { return x.Length; } catch (IOException) { return 0L; } }));
    }

    // Returns how much was freed. Files in use are skipped.
    public long Clean()
    {
        Measure();
        long before = Size;
        if (Bin)
        {
            if (before > 0) MainForm.OnShellThread(delegate { return SHEmptyRecycleBinW(IntPtr.Zero, null, 7); }).Wait(); // the app has already asked
        }
        else
            foreach (string folder in Folders)
                foreach (FileInfo f in Files(folder, Days))
                    try { if (f.IsReadOnly) f.IsReadOnly = false; f.Delete(); } catch (Exception) { }
        Measure();
        return Math.Max(0, before - Size);
    }
}

class CleanRow : ListViewItem
{
    public CleanSpot Spot;
    public CleanRow(string[] text) : base(text) { }
}

partial class MainForm
{
    TabPage storageTab;
    TableLayoutPanel driveCards = new TableLayoutPanel();
    ListView cleanList = new ListView();
    Label cleanStatus;
    Button cleanButton;
    bool cleanBusy, cleanMeasured;
    List<DriveView> diskViews = new List<DriveView>();

    TabPage StoragePage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Storage", out g);
        g.AutoScroll = true;
        Add(g, Heading("Your drives"), false);
        driveCards.AutoSize = true;
        driveCards.Dock = DockStyle.Fill;
        driveCards.ColumnCount = 2;
        driveCards.Margin = new Padding(0);
        for (int i = 0; i < 2; i++) driveCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Add(g, driveCards, false);
        SmartControls(g);
        Add(g, Heading("Clean up"), false);
        cleanStatus = Text_("Measuring...");
        cleanStatus.Tag = "accent";
        Add(g, cleanStatus, false);
        cleanList.View = View.Details;
        cleanList.FullRowSelect = true;
        cleanList.CheckBoxes = true;
        cleanList.ShowItemToolTips = true;
        cleanList.Columns.Add("What", Ui.Z(240));
        cleanList.Columns.Add("Size", Ui.Z(110));
        cleanList.Columns.Add("What happens", Ui.Z(560));
        foreach (CleanSpot s in CleanSpot.All())
        {
            var i = new CleanRow(new[] { s.Name, "...", s.Note }) { Spot = s, ToolTipText = s.Bin ? s.Note : string.Join("\n", s.Folders), Checked = s.Tick };
            Theme.Paint(i);
            cleanList.Items.Add(i);
        }
        Add(g, cleanList, false);
        cleanButton = Btn("Clean ticked", CleanTicked, true);
        FlowLayoutPanel row = Row(cleanButton, Btn("Measure again", MeasureClean, false), Btn("Open Recycle Bin", delegate { Open("shell:RecycleBinFolder"); }, false), Btn("More in Windows settings", delegate { Open("ms-settings:storagesense"); }, false));
        Add(g, row, false);
        SpaceControls(g);
        return p;
    }

    void ShowDriveCards()
    {
        driveCards.SuspendLayout();
        foreach (Control c in driveCards.Controls.Cast<Control>().ToArray()) c.Dispose();
        driveCards.Controls.Clear();
        driveCards.RowStyles.Clear();
        driveCards.RowCount = 0;
        for (int i = 0; i < diskViews.Count; i++)
        {
            if (i % 2 == 0) { driveCards.RowCount++; driveCards.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(154))); }
            driveCards.Controls.Add(new DriveCard(diskViews[i]), i % 2, i / 2);
        }
        driveCards.ResumeLayout();
        Theme.Apply(driveCards);
        FillSizeDrives();
        FillSmart();
    }

    void MeasureClean() { RunClean(new CleanSpot[0]); }

    void CleanTicked()
    {
        CleanSpot[] pick = cleanList.CheckedItems.Cast<CleanRow>().Select(x => x.Spot).ToArray();
        if (pick.Length == 0) throw new Exception("Tick at least one line first.");
        if (cleanBusy) throw new Exception("Wait until the sizes are measured.");
        if (!Ask("Delete these for good?\n\n" + string.Join("\n", pick.Select(x => "-  " + x.Name + ", " + DriveView.Bytes(x.Size))) + "\n\nThis cannot be undone. Close your games first. Files that are in use are skipped.")) return;
        RunClean(pick);
    }

    async void RunClean(CleanSpot[] pick)
    {
        if (cleanBusy) return;
        cleanBusy = true;
        cleanButton.Enabled = false;
        cleanStatus.Text = pick.Length > 0 ? "Cleaning..." : "Measuring...";
        CleanSpot[] all = cleanList.Items.Cast<CleanRow>().Select(x => x.Spot).ToArray();
        try
        {
            long freed = await Task.Run(delegate
            {
                long sum = pick.Sum(x => x.Clean());
                Parallel.ForEach(all.Except(pick), x => x.Measure());
                return sum;
            });
            if (IsDisposed) return;
            foreach (CleanRow i in cleanList.Items) i.SubItems[1].Text = DriveView.Bytes(i.Spot.Size);
            cleanStatus.Text = pick.Length > 0 ? "Freed " + DriveView.Bytes(freed) + "." : "Up to " + DriveView.Bytes(all.Sum(x => x.Size)) + " can be freed. Tick what you want to clean.";
            if (pick.Length > 0) Load_(true); // the free space changed
        }
        catch (Exception ex) { if (!IsDisposed) cleanStatus.Text = ex.Message; }
        finally { cleanBusy = false; if (!IsDisposed) cleanButton.Enabled = true; }
    }

    // Works only on files it makes itself.
    static void TestStorage(string dir, Action<string, bool> check)
    {
        string top = Path.Combine(dir, "clean-" + DateTime.Now.Ticks), inside = Path.Combine(top, "cache", "sub"), outside = Path.Combine(top, "outside");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(outside);
        string old = Path.Combine(inside, "old.tmp"), fresh = Path.Combine(inside, "fresh.tmp"), busy = Path.Combine(inside, "busy.tmp"), other = Path.Combine(outside, "keep.txt");
        foreach (string f in new[] { old, fresh, busy, other }) File.WriteAllBytes(f, new byte[3 << 20]);
        foreach (string f in new[] { old, busy, other }) { File.SetCreationTime(f, DateTime.Now.AddDays(-30)); File.SetLastWriteTime(f, DateTime.Now.AddDays(-30)); }
        Sys.Run("cmd.exe", "/c mklink /J \"" + Path.Combine(inside, "link") + "\" \"" + outside + "\"");
        var spot = new CleanSpot { Folders = new[] { Path.Combine(top, "cache") }, Days = 7 };
        spot.Measure();
        check("cleanup counts only old files", spot.Size == 6 << 20);
        long freed;
        using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None)) freed = spot.Clean();
        check("cleanup removes old files, keeps new and busy ones", freed == 3 << 20 && !File.Exists(old) && File.Exists(fresh) && File.Exists(busy));
        check("cleanup never follows a link out", File.Exists(other) && !CleanSpot.Files(Path.Combine(inside, "link"), 0).Any());
        check("cleanup never takes a whole drive", !CleanSpot.Files("C:\\", 0).Any());
        check("sizes in words", DriveView.Bytes(5L << 20) == "5 MB" && DriveView.Bytes(20L << 30) == "20 GB" && DriveView.Bytes(3L << 39) == "1.5 TB");
        check("drive states", new DriveView { Size = 1000L << 30, Free = 20L << 30, Health = 0 }.Now == State.Warm && new DriveView { Size = 1000L << 30, Free = 500L << 30, Health = 2 }.Now == State.Hot && new DriveView { Size = 1000L << 30, Free = 500L << 30, Health = 0 }.Now == State.Good && new DriveView { Size = 4000L << 30, Free = 300L << 30, Health = 0 }.Now == State.Good);
    }
}
