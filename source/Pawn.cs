// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

// PawnIO is the signed driver that lets a program read the CPU and motherboard sensors. Its maker does not say that
// other apps may carry the installer, so this fetches the original and only runs it if every byte is as expected.
static class Pawn
{
    // For a newer version, change these three together. The fingerprint is the one in Microsoft's winget catalog.
    public const string Newest = "2.2.0", Url = "https://github.com/namazso/PawnIO.Setup/releases/download/" + Newest + "/PawnIO_setup.exe";
    public const string Sha256_ = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
    public static bool PretendMissing; // tests only

    public static Version Installed()
    {
        if (PretendMissing) return null;
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (RegistryKey k = root.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\PawnIO"))
            {
                Version v;
                if (k != null && Version.TryParse(Convert.ToString(k.GetValue("DisplayVersion")), out v)) return v;
            }
        return null;
    }

    public static bool Missing { get { return Installed() == null; } }
    public static bool Old { get { Version v = Installed(); return v != null && v < new Version(Newest); } }

    public static bool Genuine(Stream s)
    {
        using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "") == Sha256_;
    }

    // Returns the installer's own result code: 0 is done, 3010 is done after a restart.
    public static int Install(string folder)
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "PawnIO_setup.exe");
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        try { using (var w = new WebClient()) w.DownloadFile(Url, file); }
        catch (WebException ex) { throw new Exception("The download did not work: " + ex.Message + "\n\nYou can also get PawnIO yourself from https://pawnio.eu"); }
        // Stays open until the installer has finished, so nothing can swap the file after the check.
        using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (!Genuine(s)) throw new Exception("The download is not the file it should be, so it was not opened. Try again later, or get PawnIO from https://pawnio.eu");
            using (Process p = Process.Start(new ProcessStartInfo(file, "-install -silent") { UseShellExecute = true, Verb = "runas" }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }

    public static string Question()
    {
        return (Old ? "Update" : "Install") + " the PawnIO driver?\n\nThe app needs it to read CPU and water temperatures and to undervolt the CPU. It is free, and FanControl uses it too.\n\n" +
            "File: PawnIO_setup.exe, version " + Newest + ", 3.3 MB\nFrom: github.com/namazso/PawnIO.Setup, its maker's page\n\nThe app checks the file before it opens it. Windows then asks for permission.";
    }

    // What the Temps page says when the CPU stays empty. Empty text means all is well.
    public static string Why(bool admin, bool amd, bool gotCpu, string problem)
    {
        if (!admin) return Missing ? "CPU and water temps need the free PawnIO driver, which is not installed. Choose Unlock below and the app gets it for you."
            : "CPU, water and motherboard temps need administrator permission. Choose Unlock below.";
        if (Missing) return "The PawnIO driver is not installed, so CPU and water cannot be read. Choose Install the CPU driver below.";
        if (problem != "") return problem;
        return amd && !gotCpu ? "The CPU did not answer. If this stays, close other hardware tools, then restart the PC." : "";
    }
}

partial class MainForm
{
    bool pawnBusy;
    Button pawnButton;

    // Unlocking is no use without the driver, so that comes first when it is missing.
    void Unlock(string page)
    {
        if (Pawn.Missing) GetPawn(page); else Elevate(page);
    }

    async void GetPawn(string page)
    {
        if (pawnBusy || !Ask(Pawn.Question())) return;
        pawnBusy = true;
        Tabs.SelectedTab = page == "--undervolt" ? uvTab : page == "--fans" ? fansTab : tempsTab;
        tempsNote.Text = uvStatus.Text = "Getting PawnIO... Windows may ask for permission.";
        string folder = Path.Combine(Path.GetTempPath(), App.Name + "-" + Guid.NewGuid().ToString("N")), bad = "";
        try
        {
            int code = await Task.Run(() => Pawn.Install(folder));
            if (code == 3010) bad = "PawnIO is installed. Restart the PC to finish, then choose Unlock.";
            else if (code != 0 || Pawn.Missing) bad = "PawnIO was not installed (code " + code + "). You can also get it yourself from https://pawnio.eu";
        }
        catch (Win32Exception ex) { bad = ex.NativeErrorCode == 1223 ? "Windows did not get permission, so nothing was installed." : ex.Message; }
        catch (Exception ex) { bad = ex.Message; }
        CleanTemp(folder);
        if (IsDisposed) return;
        pawnBusy = false;
        uvStatus.Text = bad != "" ? bad : "PawnIO is installed.";
        if (bad != "") { Dialog.Show(this, bad, false); return; }
        // The app looks for the driver when it starts, so it opens again.
        try { Elevate(page); }
        catch (Win32Exception) { Dialog.Show(this, "PawnIO is installed. Close the app, open it again and choose Unlock to see the CPU.", false); }
    }

    static void TestPawn(Action<string, bool> check)
    {
        check("PawnIO found on this PC: " + Pawn.Installed(), !Pawn.Missing && !Pawn.Old);
        check("a wrong installer is refused", !Pawn.Genuine(new MemoryStream(new byte[] { 77, 90, 1, 2 })));
        string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO\\uninstall.exe"); // PawnIO keeps its installer under this name
        if (File.Exists(own)) using (Stream s = File.OpenRead(own)) check("the real installer is accepted", Pawn.Genuine(s));
        check("installer only from its maker's page", Pawn.Url.StartsWith("https://github.com/namazso/PawnIO.Setup/releases/download/"));
        check("an unread CPU is not called normal", Pawn.Why(true, true, true, "") == "" && Pawn.Why(true, true, false, "").StartsWith("The CPU did not answer") && Pawn.Why(true, false, false, "") == "" && Pawn.Why(true, true, false, "X") == "X");
        Pawn.PretendMissing = true;
        check("missing PawnIO is explained", Pawn.Why(false, true, false, "").Contains("Unlock") && Pawn.Why(true, true, false, "").Contains("Install the CPU driver"));
        Pawn.PretendMissing = false;
    }
}
