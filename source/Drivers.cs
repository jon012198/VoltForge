// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

class DriverPackage
{
    public string Inf, Original, Provider, Class, Why;
    public DateTime Date;
    public Version Version;
    public bool InUse;
    public long Size;
}

static class DriverStore
{
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupGetInfDriverStoreLocation(string file, IntPtr platform, string locale, StringBuilder path, int size, out int needed);

    // Never offered, whatever their state: a mistake here could stop Windows from starting.
    static readonly string[] Storage = { "SCSIAdapter", "HDC", "DiskDrive", "Volume" };

    public static List<DriverPackage> Read() { return Parse(Sys.Run("pnputil.exe", "/enum-drivers /devices /format xml")); }

    public static List<DriverPackage> Parse(string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml(xml.Substring(xml.IndexOf('<')));
        var list = new List<DriverPackage>();
        foreach (XmlElement d in doc.GetElementsByTagName("Driver"))
        {
            string[] v = Value(d, "DriverVersion").Split(' '); // "09/26/2025 1.0.0.12"
            DateTime date; Version version;
            if (v.Length != 2 || !DateTime.TryParseExact(v[0], "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                || !Version.TryParse(v[1], out version)) continue; // not understood, so never offered
            list.Add(new DriverPackage
            {
                Inf = d.GetAttribute("DriverName").ToLowerInvariant(), Original = Value(d, "OriginalName").ToLowerInvariant(), Provider = Value(d, "ProviderName"),
                Class = Value(d, "ClassName"), Date = date, Version = version, InUse = d.GetElementsByTagName("Device").Count > 0
            });
        }
        return list;
    }

    static string Value(XmlElement d, string name) { XmlElement e = d[name]; return e == null ? "" : e.InnerText.Trim(); }

    static bool Newer(DriverPackage a, DriverPackage b) { return a.Date != b.Date ? a.Date > b.Date : a.Version > b.Version; }

    // Old means: no device uses it, connected or not, and a newer one is here to take its place.
    public static List<DriverPackage> Old(List<DriverPackage> all)
    {
        var old = new List<DriverPackage>();
        foreach (DriverPackage p in all)
        {
            if (p.InUse || Storage.Contains(p.Class) || !Regex.IsMatch(p.Inf, "^oem\\d+\\.inf$")) continue;
            DriverPackage by = all.FirstOrDefault(n => n.Original == p.Original && n.Provider == p.Provider && Newer(n, p));
            // Graphics drivers change file names between releases, so for those the maker is enough, if the newer one is in use.
            if (by == null && p.Class == "Display") by = all.FirstOrDefault(n => n.Class == "Display" && n.InUse && n.Provider == p.Provider && Newer(n, p));
            if (by == null) continue;
            p.Why = "Replaced by " + by.Version;
            old.Add(p);
        }
        return old;
    }

    public static long Measure(string inf)
    {
        try
        {
            var b = new StringBuilder(600);
            int n;
            if (!SetupGetInfDriverStoreLocation(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf), IntPtr.Zero, null, b, b.Capacity, out n)) return 0;
            return new DirectoryInfo(Path.GetDirectoryName(b.ToString())).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception) { return 0; } // only the size is unknown
    }

    public static string SizeText(long b) { return b <= 0 ? "?" : b >= 1L << 30 ? (b / 1073741824.0).ToString("0.0") + " GB" : Math.Max(0.1, b / 1048576.0).ToString("0.0") + " MB"; }
}

class CatalogDriver
{
    public string Id, Title, Url, Sha256, Size;
    public Version Version;
    public DateTime Date;
}

// Microsoft Update Catalog: the same drivers Windows Update hands out.
static class Catalog
{
    const string Site = "https://www.catalog.update.microsoft.com/";

    static WebClient Client()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return new WebClient { Encoding = Encoding.UTF8 };
    }

    public static CatalogDriver Pick(string html, string windows)
    {
        CatalogDriver best = null;
        foreach (Match row in Regex.Matches(html, "<tr id=\"([0-9a-f-]{36})_R\\d+\".*?</tr>", RegexOptions.Singleline))
        {
            string[] c = Regex.Matches(row.Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline).Cast<Match>()
                .Select(m => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(m.Groups[1].Value, "<[^>]+>", " "), "\\s+", " ")).Trim()).ToArray();
            DateTime d;
            if (c.Length < 7 || !c[2].Contains(windows)
                || !DateTime.TryParse(c[4], CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) continue;
            Version v;
            if (!Version.TryParse(c[5], out v)) Version.TryParse(Regex.Match(c[1], "\\d+(\\.\\d+){2,3}").Value, out v); // older rows have it only in the title
            if (best == null || d > best.Date)
                best = new CatalogDriver { Version = v, Id = row.Groups[1].Value, Title = c[1], Date = d, Size = Regex.Match(c[6], "^[\\d.]+ [KMG]B").Value };
        }
        return best;
    }

    // The newest driver for this part and this Windows, or null. Asks one question and downloads nothing.
    public static CatalogDriver Search(string hardwareId)
    {
        int build = Environment.OSVersion.Version.Build;
        string windows = build < 22000 ? "Windows 10, Vibranium and later" : "Windows 11 Client, version " + (build >= 26200 ? "25H2" : build >= 26100 ? "24H2" : "22H2");
        using (WebClient w = Client()) return Pick(w.DownloadString(Site + "Search.aspx?q=" + Uri.EscapeDataString(hardwareId)), windows);
    }

    public static CatalogDriver Find(string hardwareId)
    {
        CatalogDriver d = Search(hardwareId);
        using (WebClient w = Client())
        {
            if (d == null) throw new Exception("Microsoft's catalog has no driver for this device and your version of Windows.");
            w.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
            string json = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + d.Id + "\",\"updateID\":\"" + d.Id + "\"}]";
            string page = w.UploadString(Site + "DownloadDialog.aspx", "updateIDs=" + Uri.EscapeDataString(json));
            d.Url = Regex.Match(page, "\\.url = '([^']+)'").Groups[1].Value;
            d.Sha256 = Regex.Match(page, "\\.sha256 = '([^']+)'").Groups[1].Value;
            if (!Trusted(d.Url) || d.Sha256 == "") throw new Exception("Microsoft's catalog did not give a download that can be checked.");
            return d;
        }
    }

    public static bool Trusted(string url)
    {
        Uri u;
        return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == "https" && u.AbsolutePath.EndsWith(".cab")
            && (u.Host.EndsWith(".windowsupdate.com") || u.Host.EndsWith(".microsoft.com"));
    }

    // Downloads, checks against Microsoft's fingerprint, unpacks, and makes sure the driver names this device.
    public static void Fetch(CatalogDriver d, string deviceKey, string folder)
    {
        string cab = folder + ".cab";
        using (WebClient w = Client()) w.DownloadFile(d.Url, cab);
        using (SHA256 sha = SHA256.Create())
        using (Stream s = File.OpenRead(cab))
            if (Convert.ToBase64String(sha.ComputeHash(s)) != d.Sha256) throw new Exception("The download does not match Microsoft's fingerprint, so it was not used. Try again.");
        Directory.CreateDirectory(folder);
        Sys.Run("expand.exe", "\"" + cab + "\" -F:* \"" + folder + "\"");
        File.Delete(cab);
        if (!Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).IndexOf(deviceKey, StringComparison.OrdinalIgnoreCase) >= 0))
            throw new Exception("That driver does not list your device, so it was not installed.");
    }
}

partial class MainForm
{
    ListView oldDrivers = new ListView();
    Label oldStatus, safeStatus;
    Button getDrivers, removeOld;
    List<Button> driverButtons = new List<Button>();
    List<string> missing = new List<string>(); // hardware IDs of MediaTek devices without a working driver
    bool oldBusy, oldRead;
    static string DriverBackup { get { return Path.Combine(UserDir, "driver-backup"); } }

    void OldDriverControls(TableLayoutPanel g)
    {
        Add(g, Heading("Safety copy of your drivers"), false);
        safeStatus = Text_("Handy before you reinstall Windows: Wi-Fi, sound and the rest work again without the internet.");
        Add(g, safeStatus, false);
        driverButtons.Add(Btn("Save all my drivers", SaveDrivers, false));
        driverButtons.Add(Btn("Install from a copy", InstallCopy, false));
        Add(g, Row(driverButtons.ToArray()), false);
        Add(g, Heading("Old drivers you can clear out"), false);
        oldStatus = Text_("Looking for old drivers...");
        Add(g, oldStatus, false);
        removeOld = Btn("Remove ticked drivers", RemoveOld, true);
        Button[] old = { removeOld, Btn("Look again", ReadOld, false), Btn("Put removed drivers back", PutBack, false) };
        driverButtons.AddRange(old);
        Add(g, Row(old), false);
        oldDrivers.View = View.Details;
        oldDrivers.CheckBoxes = true;
        oldDrivers.FullRowSelect = true;
        oldDrivers.MinimumSize = new Size(0, Ui.S(110));
        oldDrivers.Columns.Add("Driver", Ui.Z(270));
        oldDrivers.Columns.Add("Maker", Ui.Z(240));
        oldDrivers.Columns.Add("Old version", Ui.Z(170));
        oldDrivers.Columns.Add("Size", Ui.Z(90));
        oldDrivers.Columns.Add("Why it can go", Ui.Z(200));
        Add(g, oldDrivers, true);
        oldDrivers.Visible = removeOld.Visible = false; // until something is found
        driverButtons.Add(getDrivers);
    }

    static string PickFolder(string text)
    {
        using (var d = new FolderBrowserDialog { Description = text }) return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : null;
    }

    void SaveDrivers()
    {
        string at = PickFolder("Where should the copy go? A USB stick or a second drive is best. It can take several GB.");
        if (at == null) return;
        if (new DriveInfo(Path.GetPathRoot(at)).AvailableFreeSpace < 6L << 30) throw new Exception("Pick a place with at least 6 GB free.");
        DriverJob("export", Path.Combine(at, "Drivers " + DateTime.Now.ToString("yyyy-MM-dd HHmm")), safeStatus, null);
    }

    // The folder must hold drivers and cannot be a whole drive, which would take every driver on it.
    public static string CopyProblem(string folder)
    {
        if (Path.GetPathRoot(folder).TrimEnd('\\') == folder.TrimEnd('\\')) return "Pick the folder of the copy itself, not a whole drive.";
        return Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories).Any() ? "" : "There are no drivers in that folder.";
    }

    void InstallCopy()
    {
        string from = PickFolder("Pick the folder of the copy. Its name starts with Drivers.");
        if (from == null) return;
        string bad = CopyProblem(from);
        if (bad != "") throw new Exception(bad);
        if (Ask("Install the drivers from this folder?\n\n" + from + "\n\nOnly do this with a copy you made on this PC. Windows keeps a driver it already has if that one fits better.")) DriverJob("install", from.TrimEnd('\\'), safeStatus, null);
    }

    static List<DriverPackage> FindOld()
    {
        List<DriverPackage> l = DriverStore.Old(DriverStore.Read());
        foreach (DriverPackage p in l) p.Size = DriverStore.Measure(p.Inf);
        return l;
    }

    async void ReadOld()
    {
        if (oldBusy) return;
        oldBusy = true;
        try
        {
            oldStatus.Text = "Looking for old drivers...";
            List<DriverPackage> old = await Task.Run(() => FindOld());
            if (!IsDisposed) ShowOld(old);
        }
        catch (Exception ex) { if (!IsDisposed) oldStatus.Text = ex.Message; }
        finally { oldBusy = false; }
    }

    void ShowOld(List<DriverPackage> old)
    {
        oldDrivers.BeginUpdate();
        oldDrivers.Items.Clear();
        foreach (DriverPackage p in old.OrderByDescending(x => x.Size))
        {
            var i = new ListViewItem(new[] { p.Original, p.Provider, p.Version.ToString(), DriverStore.SizeText(p.Size), p.Why }) { Checked = true, Name = p.Inf };
            Theme.Paint(i);
            oldDrivers.Items.Add(i);
        }
        oldDrivers.EndUpdate();
        oldDrivers.Visible = removeOld.Visible = old.Count > 0;
        Theme.FillLast(oldDrivers);
        oldStatus.Text = old.Count == 0 ? "Nothing to clear out. Only current drivers are left."
            : "No device uses these and a newer version is installed. Total: " + DriverStore.SizeText(old.Sum(x => x.Size)) + ".";
    }

    void RemoveOld()
    {
        string[] pick = oldDrivers.CheckedItems.Cast<ListViewItem>().Select(i => i.Name).ToArray();
        if (pick.Length == 0) throw new Exception("Tick at least one driver first.");
        if (!Ask("Remove " + pick.Length + (pick.Length == 1 ? " old driver?" : " old drivers?") +
            "\n\nA copy is kept in Documents\\" + FolderName + "\\driver-backup. Drivers over 300 MB, such as old graphics drivers, are too big to copy and are removed for good.")) return;
        DriverJob("remove", string.Join(",", pick), oldStatus, null);
    }

    void PutBack()
    {
        if (!Directory.Exists(DriverBackup)) throw new Exception("There is nothing to put back.");
        if (Ask("Put all removed drivers back?")) DriverJob("restore", "-", oldStatus, null);
    }

    void GetDrivers() { InstallFromCatalog(missing.ToArray(), deviceStatus); }

    async void InstallFromCatalog(string[] ids, Label status)
    {
        string temp = Path.Combine(Path.GetTempPath(), App.Name + "-" + Guid.NewGuid().ToString("N"));
        foreach (Button b in driverButtons) b.Enabled = false;
        bool handedOver = false;
        try
        {
            status.Text = "Asking Microsoft for the newest drivers...";
            var found = await Task.Run(() => ids.Select(id => new KeyValuePair<string, CatalogDriver>(id, Catalog.Find(id))).ToList());
            if (!Ask("Download and install these from Microsoft?\n\n" + string.Join("\n", found.Select(f => "- " + f.Value.Title + ", " + f.Value.Size)))) { status.Text = "Nothing was downloaded."; return; }
            status.Text = "Downloading and checking...";
            await Task.Run(delegate
            {
                Directory.CreateDirectory(temp);
                for (int i = 0; i < found.Count; i++)
                    Catalog.Fetch(found[i].Value, Regex.Match(found[i].Key, "(VEN|VID)_\\w+&(DEV|PID)_\\w+").Value, Path.Combine(temp, "d" + i));
            });
            handedOver = true;
            DriverJob("install", temp, status, temp);
        }
        catch (Exception ex) { status.Text = ""; Dialog.Show(this, ex.Message, false); }
        finally
        {
            if (!handedOver) { CleanTemp(temp); foreach (Button b in driverButtons) b.Enabled = true; }
        }
    }

    static void CleanTemp(string temp) { try { if (temp != null && Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception) { } }

    // Windows asks for permission once, for this one job; the app itself keeps running without it.
    async void DriverJob(string kind, string what, Label status, string temp)
    {
        string result = Path.Combine(Path.GetTempPath(), App.Name + "-" + Guid.NewGuid().ToString("N") + ".txt");
        foreach (Button b in driverButtons) b.Enabled = false;
        string message;
        try
        {
            status.Text = "Working... Windows may ask for permission.";
            var psi = new ProcessStartInfo(Application.ExecutablePath, "--driver-job " + kind + " \"" + what + "\" \"" + result + "\" \"" + UserDir + "\"") { UseShellExecute = true, Verb = "runas" };
            await Task.Run(delegate { using (Process p = Process.Start(psi)) p.WaitForExit(); });
            message = File.Exists(result) ? File.ReadAllText(result) : "Windows did not report a result.";
        }
        catch (Exception ex) { message = "Nothing was changed: " + ex.Message; }
        try { File.Delete(result); } catch (Exception) { }
        CleanTemp(temp);
        if (IsDisposed) return;
        foreach (Button b in driverButtons) b.Enabled = true;
        if (kind == "install") { Load_(false); await LoadTask; }
        if (kind == "remove" || kind == "restore") try { ShowOld(await Task.Run(() => FindOld())); } catch (Exception) { } // the job itself is done
        if (!IsDisposed) status.Text = message;
    }

    static int PnpUtil(string args)
    {
        var psi = new ProcessStartInfo(Sys.Tool("pnputil.exe"), args) { UseShellExecute = false, CreateNoWindow = true };
        using (Process p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; }
    }

    // Runs with administrator rights: --driver-job <remove|restore|install|export> <what> <result file> <user folder>
    static int RunDriverJob(string[] a)
    {
        UserDir = a[4]; // the same folder even if another account approved the prompt
        string text;
        try
        {
            if (a[1] == "remove") text = RemoveJob(a[2].Split(','));
            else if (a[1] == "export") text = ExportJob(a[2]);
            else
            {
                int code = PnpUtil("/add-driver \"" + Path.Combine(a[1] == "restore" ? DriverBackup : a[2], "*.inf") + "\" /subdirs" + (a[1] == "install" ? " /install" : ""));
                text = code == 0 ? (a[1] == "install" ? "Installed." : "Your removed drivers are back.")
                    : code == 3010 ? "Installed. Restart the PC to finish."
                    : code == 259 ? "The drivers were added, but Windows is already using ones it considers as good."
                    : "Windows refused the drivers (code " + code + ").";
            }
        }
        catch (Exception ex) { text = "Stopped: " + ex.Message; }
        File.WriteAllText(a[3], text);
        return 0;
    }

    static string ExportJob(string folder)
    {
        Directory.CreateDirectory(folder);
        int code = PnpUtil("/export-driver * \"" + folder + "\"");
        FileInfo[] files = new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories);
        int count = files.Count(f => f.Extension.Equals(".inf", StringComparison.OrdinalIgnoreCase));
        if (count == 0) return "Nothing was saved (code " + code + ").";
        return (code == 0 ? "Saved " : "Only some were saved (code " + code + "): ") + count + " drivers, " + DriverStore.SizeText(files.Sum(f => f.Length)) + ", in " + folder;
    }

    static string RemoveJob(string[] wanted)
    {
        int done = 0, kept = 0;
        long freed = 0;
        // Worked out again here, so only drivers that are old right now can ever be removed.
        foreach (DriverPackage p in DriverStore.Old(DriverStore.Read()).Where(x => wanted.Contains(x.Inf)))
        {
            p.Size = DriverStore.Measure(p.Inf);
            if (p.Size == 0) { kept++; continue; }
            if (p.Size <= 300L << 20)
            {
                string folder = Path.Combine(DriverBackup, Path.GetFileNameWithoutExtension(p.Original) + " " + p.Version);
                Directory.CreateDirectory(folder);
                if (PnpUtil("/export-driver " + p.Inf + " \"" + folder + "\"") != 0) { kept++; continue; } // no copy, no removal
            }
            int code = PnpUtil("/delete-driver " + p.Inf); // without /force, Windows refuses if anything uses it
            if (code == 0 || code == 3010) { done++; freed += p.Size; } else kept++;
        }
        return (done == 0 ? "Nothing was removed." : "Removed " + done + ", about " + DriverStore.SizeText(freed) + ".") + (kept > 0 ? " Kept " + kept + " that could not be copied or that Windows wanted to keep." : "");
    }

    // Looks only; downloads and changes nothing: --probe-drivers <file>
    static int ProbeDrivers(string file)
    {
        var sb = new StringBuilder();
        try
        {
            List<DriverPackage> all = DriverStore.Read();
            sb.AppendLine("packages " + all.Count + ", in use " + all.Count(x => x.InUse));
            foreach (DriverPackage p in DriverStore.Old(all)) sb.AppendLine("old: " + p.Inf + " " + p.Original + " " + p.Version + " " + DriverStore.SizeText(DriverStore.Measure(p.Inf)) + " " + p.Why);
            foreach (string id in new[] { "PCI\\VEN_14C3&DEV_7925&SUBSYS_E112105B", "USB\\VID_0489&PID_E124&MI_00" })
            {
                CatalogDriver d = Catalog.Find(id);
                sb.AppendLine("catalog: " + d.Title + " | " + d.Date.ToString("yyyy-MM-dd") + " | " + d.Size + " | " + d.Url);
            }
        }
        catch (Exception ex) { sb.AppendLine("FAILED " + ex); }
        File.WriteAllText(file, sb.ToString());
        return 0;
    }
}
