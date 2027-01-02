// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Keeps copies of the profile files the BIOS itself saves to USB, and puts them back on USB.
// The files are never opened or edited: their format is Gigabyte's own.
class BiosProfile
{
    public string Folder, FileName, Version;
    // The board it came from, noted beside the folder. Older backups have no note and came from the first board.
    public string Board { get { string f = Folder + ".txt"; return File.Exists(f) ? File.ReadAllText(f).Trim() : MainForm.MyBoard; } }
    public override string ToString() { return "BIOS " + Version + "   " + Path.GetFileName(Folder).Substring(Version.Length).Trim() + "   " + FileName; }

    static string Root { get { return Path.Combine(MainForm.UserDir, "profiles"); } }

    // Newest first. Each profile has its own folder, so the file keeps the name the BIOS gave it.
    public static List<BiosProfile> All()
    {
        var found = new List<BiosProfile>();
        if (!Directory.Exists(Root)) return found;
        foreach (DirectoryInfo d in new DirectoryInfo(Root).GetDirectories().OrderByDescending(x => x.CreationTimeUtc))
        {
            FileInfo[] f = d.GetFiles();
            int space = d.Name.IndexOf(' ');
            if (f.Length == 1 && space > 0)
                found.Add(new BiosProfile { Folder = d.FullName, FileName = f[0].Name, Version = d.Name.Substring(0, space) });
        }
        return found;
    }

    public static string Problem(string file)
    {
        long size = new FileInfo(file).Length;
        if (BiosFile.LooksRight(file, size)) return "That is a BIOS update, not a settings profile.";
        if (size == 0) return "That file is empty.";
        if (size > 64 * 1024 * 1024 || Regex.IsMatch(Path.GetExtension(file), "^\\.(exe|zip|cap|png|bmp|jpg|bat|dll|iso)$", RegexOptions.IgnoreCase))
            return "That does not look like a BIOS profile. Pick the file you saved in the BIOS.";
        return "";
    }

    public static void Backup(string file, string version)
    {
        string p = Problem(file);
        if (p != "") throw new Exception(p);
        string name = Regex.Replace(version, "[^\\w.-]", "_") + " " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
        string folder = Path.Combine(Root, name);
        Directory.CreateDirectory(folder);
        try { BiosFile.CopyVerified(delegate { return File.OpenRead(file); }, Path.Combine(folder, Path.GetFileName(file))); File.WriteAllText(folder + ".txt", Pc.Board); }
        catch (Exception)
        {
            Directory.Delete(folder, true); // only the folder made two lines up
            throw;
        }
    }

    public void CopyTo(string drive)
    {
        string source = Path.Combine(Folder, FileName);
        BiosFile.CopyVerified(delegate { return File.OpenRead(source); }, Path.Combine(drive, FileName));
    }
}

partial class MainForm
{
    ListBox profiles = new ListBox();
    ComboBox profileDrives = new ThemedCombo();
    Label profileStatus;

    string BestSettings { get { return "\r\n\r\nBEST SETTINGS TO START WITH\r\nFor the " + cpuName + ". Names can differ between BIOS versions.\r\n" +
        "Update the BIOS first. Change one thing at a time and use the PC a while in between.\r\n\r\n" +
        "[ ] " + MemoryProfile + " memory profile: on" + (ramSlow ? ". The biggest gain: RAM goes from " + ramNow + " to " + ramRated : "") + "\r\n" +
        "[ ] Resizable BAR: On\r\n" +
        "[ ] Virtualization (" + (Pc.Amd ? "SVM Mode" : "Intel VT-x") + "): leave as it is\r\n" +
        "[ ] Secure Boot: leave On\r\n" +
        (Pc.Brand == Brand.Gigabyte && Regex.IsMatch(cpuName, "[79]\\d{3}X3D") ? "[ ] X3D Turbo Mode: Off. It can help some games but slows down multitasking\r\n" : "") +
        (Pc.UndervoltProblem(cpuName) == "" ? "[ ] Curve Optimizer: All Cores, Negative, 10. Only after it passes under CPU tuning, Undervolt\r\n" : "") +
        "[ ] Pump header, if you have a pump: full speed\r\n" +
        "[ ] Last: Save Profiles, to a USB drive. Then choose Back up from USB in this app\r\n"; } }

    void ProfileControls(TableLayoutPanel g)
    {
        Add(g, Heading("Back up and restore your BIOS settings"), false);
        Add(g, Text_(Pc.Brand != Brand.Gigabyte ? "Once: in the BIOS, find where it saves a settings profile and save it to a FAT32 USB drive. Then back it up here.\n" +
            "To restore: choose Restore here. In the BIOS, go to the same place and load the profile from USB, then save and exit." :
            "Once: in the BIOS, open Save & Exit, choose Save Profiles and save to a file on a FAT32 USB drive. Then back it up here.\n" +
            "To restore: choose Restore here. In the BIOS, open Save & Exit, Load Profiles, pick the file on USB, then save and exit."), false);
        profiles.IntegralHeight = false;
        profiles.Height = Ui.Z(90);
        profiles.Dock = DockStyle.Fill;
        Add(g, profiles, false);
        profileDrives.DropDownStyle = ComboBoxStyle.DropDownList;
        profileDrives.Width = Ui.Z(230);
        profileDrives.Margin = new Padding(3, 8, 8, 3);
        Add(g, Row(profileDrives, Btn("Back up from USB", BackupProfile, false), Btn("Restore and open the BIOS", RestoreProfile, true)), false);
        profileStatus = Text_("");
        profileStatus.Tag = "accent";
        Add(g, profileStatus, false);
        ListProfiles();
    }

    void ListProfiles()
    {
        profiles.Items.Clear();
        foreach (BiosProfile p in BiosProfile.All()) profiles.Items.Add(p);
        if (profiles.Items.Count > 0) profiles.SelectedIndex = 0;
        profileStatus.Text = profiles.Items.Count > 0 ? "" : "No profile backed up yet.";
    }

    string ProfileDrive()
    {
        string pick = profileDrives.Text;
        if (pick.Length < 3 || pick[1] != ':') throw new Exception("Plug in a USB drive first. It shows up here by itself.");
        var d = new DriveInfo(pick.Substring(0, 3));
        if (!d.IsReady || d.DriveType != DriveType.Removable) throw new Exception("That USB drive is no longer available.");
        return d.RootDirectory.FullName;
    }

    void BackupProfile()
    {
        using (var d = new OpenFileDialog())
        {
            d.Title = "Pick the profile you saved in the BIOS";
            d.InitialDirectory = ProfileDrive();
            d.Filter = "All files|*.*";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            string p = BiosProfile.Problem(d.FileName);
            if (p != "") throw new Exception(p);
            if (!Ask("Did you save this profile with the BIOS you have now, " + biosVersion + "?\n\nA profile only fits the BIOS version it was made with.")) return;
            BiosProfile.Backup(d.FileName, biosVersion);
        }
        ListProfiles();
        profileStatus.Text = "Backed up and checked. It is in " + Path.Combine(UserDir, "profiles") + ".";
    }

    void RestoreProfile()
    {
        var p = profiles.SelectedItem as BiosProfile;
        if (p == null) throw new Exception("There is no profile to restore yet. Save one in the BIOS first, then choose Back up from USB.");
        if (p.Board != model) throw new Exception("This profile is from a different motherboard, " + p.Board + ", so it is not safe to use here.");
        if (p.Version != biosVersion)
            throw new Exception("This profile is from BIOS " + p.Version + ", but you now have " + biosVersion +
                ".\n\nLoading it could stop the PC from starting. Set your settings again using your notes, then save a new profile.");
        string drive = ProfileDrive();
        if (new DriveInfo(drive).DriveFormat != "FAT32") throw new Exception("The BIOS needs a FAT32 USB drive. This one is " + new DriveInfo(drive).DriveFormat + ".");
        if (File.Exists(Path.Combine(drive, p.FileName)) && !Ask(p.FileName + " is already on the USB drive. Replace it?")) return;
        p.CopyTo(drive);
        profileStatus.Text = p.FileName + " is on " + drive + (Pc.Brand == Brand.Gigabyte ? ". In the BIOS: Save & Exit, Load Profiles, pick it, then save and exit." : ". In the BIOS, load the profile from USB, then save and exit.");
        RestartToBios();
    }

    void AddBestSettings()
    {
        if (!notes.Text.Contains("BEST SETTINGS TO START WITH")) notes.AppendText(BestSettings);
        notes.SelectionStart = notes.Text.IndexOf("BEST SETTINGS TO START WITH");
        notes.ScrollToCaret();
        notes.Focus();
    }

    // ---------- loading without making the window wait ----------
    class Loaded
    {
        public List<Dictionary<string, object>> Ram, Pc, Virtual, Gpu, Devices;
        public string BitLocker;
        public List<DriveView> Disks = new List<DriveView>();
        public List<ScreenInfo> Screens;
        public int Shutdowns;
        public DateTime LastShutdown;
        public List<DateTime> Crashes = new List<DateTime>();
        public string[] Drives;
        public int[] Mode;
        public string ModeError;
        public string[] Download; // path, image name
        public List<string> Times = new List<string>();
        public void Time(string what, Stopwatch w) { lock (Times) Times.Add(what + " " + w.ElapsedMilliseconds + " ms"); }
    }

    bool loading, loadAgain, againInfo, firstLoad = true;
    long lastLoadMs; string LoadTimes = ""; // for the self-test
    public Task LoadTask = Task.FromResult(0);

    // Some Windows shell calls need this kind of thread.
    public static Task<T> OnShellThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        var t = new Thread(delegate() { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return done.Task;
    }

    void Load_(bool withInfo)
    {
        if (loading) { loadAgain = true; againInfo |= withInfo; return; }
        LoadTask = LoadAll(withInfo);
    }

    async Task LoadAll(bool withInfo)
    {
        loading = true;
        try
        {
            do
            {
                loadAgain = false;
                bool findFile = biosSource == null && withInfo;
                Loaded r = await Task.Run(() => Gather(withInfo, findFile));
                if (IsDisposed) return;
                if (withInfo) { ShowInfo(r); diskViews = r.Disks; ShowDriveCards(); }
                if (!copying) ShowDrives(r.Drives);
                ShowDevices(r.Devices);
                ShowFindings();
                if (withInfo) ShowCurrentMode(firstLoad, r.Mode, r.ModeError);
                if (r.Download != null && biosSource == null)
                {
                    biosSource = r.Download[0];
                    fileStatus.Text = "Found in Downloads: " + r.Download[1];
                }
                if (withInfo) firstLoad = false;
                withInfo = againInfo;
                againInfo = false;
            } while (loadAgain);
        }
        catch (Exception ex) { if (!IsDisposed) changes.Text = "Some details could not be read: " + ex.Message; }
        finally { loading = false; }
    }

    // Everything here is independent, so it all runs at the same time.
    Loaded Gather(bool withInfo, bool findFile)
    {
        const string cim = "root\\cimv2";
        var r = new Loaded();
        var jobs = new List<Task>();
        Action<string, Action> go = delegate(string n, Action a) { jobs.Add(Task.Run(delegate { var w = Stopwatch.StartNew(); a(); r.Time(n, w); })); };
        go("devices", delegate { r.Devices = Sys.Wmi(cim, "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"); });
        go("drives", delegate { r.Drives = UsbDrives(); });
        if (withInfo)
        {
            go("ram", delegate { r.Ram = Sys.Wmi(cim, "SELECT PartNumber, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory"); });
            go("pc", delegate { r.Pc = Sys.Wmi(cim, "SELECT HypervisorPresent FROM Win32_ComputerSystem"); });
            go("cpu", delegate { r.Virtual = Sys.Wmi(cim, "SELECT VirtualizationFirmwareEnabled FROM Win32_Processor"); });
            go("gpu", delegate { r.Gpu = Sys.Wmi(cim, "SELECT Name FROM Win32_VideoController"); });
            go("disks", delegate { r.Disks = DriveView.All(Sys.IsAdmin()); });
            go("screens", delegate { r.Screens = ScreenInfo.All(); });
            go("events", delegate { try { r.Shutdowns = Math.Max(0, CoreCheck.Events("Microsoft-Windows-Kernel-Power", 41, ProblemsSince(), out r.LastShutdown)); } catch (Exception) { } });
            go("crashes", delegate { try { r.Crashes = CoreCheck.GpuCrashes(ProblemsSince()); } catch (Exception) { } });
            go("power", delegate { try { r.Mode = Power.Read(Power.Active()); } catch (Exception ex) { r.ModeError = ex.Message; } });
            // One thread for both: they share a Windows component that breaks when two threads use it.
            var shell = Stopwatch.StartNew();
            jobs.Add(OnShellThread(delegate { r.BitLocker = Sys.BitLocker(); if (findFile) r.Download = FindDownload(); r.Time("shell", shell); return 0; }));
        }
        Task.WaitAll(jobs.ToArray());
        LoadTimes = string.Join(", ", r.Times);
        return r;
    }
}
