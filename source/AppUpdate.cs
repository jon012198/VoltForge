// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// New versions of this app, from its own GitHub page and nowhere else. It asks before it downloads.
class NewVersion
{
    public Version Version;
    public string Url, Sha, Notes = "";
    public long Size;
}

static class AppUpdate
{
    public const string Home = App.Page, Asset = App.Name + ".zip";
    const string Latest = "https://api.github.com/repos/" + App.Owner + "/" + App.Name + "/releases/latest";
    const long Biggest = 64L * 1024 * 1024;
    public const string OldEnd = ".before-update";

    static WebClient Client()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var w = new WebClient { Encoding = Encoding.UTF8 };
        w.Headers[HttpRequestHeader.UserAgent] = App.Name; // GitHub wants a name; nothing about the PC is sent
        return w;
    }

    // Null when there is no release yet.
    public static NewVersion Check()
    {
        try { using (WebClient w = Client()) return Parse(w.DownloadString(Latest)); }
        catch (WebException ex)
        {
            var r = ex.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound) return null;
            throw new Exception("GitHub could not be reached: " + ex.Message);
        }
    }

    public static NewVersion Parse(string json)
    {
        var d = new JavaScriptSerializer { MaxJsonLength = 4 << 20 }.DeserializeObject(json) as Dictionary<string, object>;
        object tag, list, notes;
        var n = new NewVersion();
        if (d == null || !d.TryGetValue("tag_name", out tag) || !Version.TryParse(Convert.ToString(tag).TrimStart('v'), out n.Version) || !d.TryGetValue("assets", out list)) throw new Exception("GitHub did not answer as expected.");
        if (d.TryGetValue("body", out notes)) n.Notes = Convert.ToString(notes);
        foreach (object o in (IEnumerable)list)
        {
            var a = o as Dictionary<string, object>;
            if (a == null || !a.ContainsKey("name") || Convert.ToString(a["name"]) != Asset) continue;
            n.Url = Convert.ToString(a["browser_download_url"]);
            n.Size = Convert.ToInt64(a["size"], CultureInfo.InvariantCulture);
            string sha = a.ContainsKey("digest") ? Convert.ToString(a["digest"]) : "";
            n.Sha = Regex.IsMatch(sha, "^sha256:[0-9a-fA-F]{64}$") ? sha.Substring(7).ToUpperInvariant() : null;
        }
        if (n.Url == null || n.Sha == null || !n.Url.StartsWith(Home + "/releases/download/", StringComparison.Ordinal) || n.Size <= 0 || n.Size > Biggest) throw new Exception("The newest version has no file this app can use yet. See " + Home);
        return n;
    }

    public static bool Newer(NewVersion n) { return n != null && n.Version > new Version(About.Version); }

    public static byte[] Download(NewVersion n)
    {
        byte[] b;
        try { using (WebClient w = Client()) b = w.DownloadData(n.Url); }
        catch (WebException ex) { throw new Exception("The download did not work: " + ex.Message); }
        Genuine(b, n);
        return b;
    }

    public static void Genuine(byte[] b, NewVersion n)
    {
        using (SHA256 sha = SHA256.Create())
            if (b.Length != n.Size || BitConverter.ToString(sha.ComputeHash(b)).Replace("-", "") != n.Sha) throw new Exception("The download is not the file it should be, so it was not used. Try again later.");
    }

    // The files in the ZIP by their place in the app's folder. Anything odd refuses all of it.
    public static Dictionary<string, byte[]> Open(byte[] zip)
    {
        var all = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        using (var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            foreach (ZipArchiveEntry e in z.Entries)
            {
                string n = e.FullName.Replace('\\', '/');
                if (n.EndsWith("/")) continue;
                if (!Regex.IsMatch(n, "^" + App.Name + "/(licenses/|source/)?[A-Za-z0-9][A-Za-z0-9 ._-]*$") || n.Contains("..") || n.EndsWith(".")) throw new Exception("The download holds a file that does not belong in it, so it was not used.");
                total += e.Length;
                if (e.Length > Biggest || total > Biggest) throw new Exception("The download is far too big, so it was not used.");
                var m = new MemoryStream();
                using (Stream s = e.Open()) s.CopyTo(m);
                all[n.Substring(App.Name.Length + 1).Replace('/', '\\')] = m.ToArray();
            }
        if (!all.ContainsKey(App.Name + ".exe") || !all.ContainsKey("ZenStates-Core.dll")) throw new Exception("The download is not complete, so it was not used.");
        return all;
    }

    // Puts the new files in place. A program that is running can be renamed but not replaced. If one step fails, all go back.
    public static void Swap(string folder, string exe, Dictionary<string, byte[]> files)
    {
        var moved = new List<string[]>(); // where it was, and where it waits
        var made = new List<string>();
        try
        {
            foreach (var f in files)
            {
                string at = Path.Combine(folder, f.Key.Equals(App.Exe, StringComparison.OrdinalIgnoreCase) ? exe : f.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(at));
                if (File.Exists(at))
                {
                    string aside = Aside(at);
                    File.Move(at, aside);
                    moved.Add(new[] { at, aside });
                }
                made.Add(at);
                File.WriteAllBytes(at, f.Value);
            }
        }
        catch (Exception ex)
        {
            foreach (string at in made) try { File.Delete(at); } catch (Exception) { }
            foreach (string[] m in moved) try { File.Move(m[1], m[0]); } catch (Exception) { }
            throw new Exception("The new version could not be put in place: " + ex.Message + "\n\nThe version you have is still there. You can also get the ZIP yourself from " + Home + "/releases");
        }
    }

    // A free name for the file that makes room. One from an earlier update can still be the program that is running, so it may not go away yet.
    static string Aside(string at)
    {
        for (int i = 1; ; i++)
        {
            string s = at + OldEnd + (i == 1 ? "" : i.ToString());
            try { if (File.Exists(s)) File.Delete(s); return s; }
            catch (IOException) { if (i > 20) throw; }
            catch (UnauthorizedAccessException) { if (i > 20) throw; }
        }
    }

    // The version of the program file, which is newer than the running one when it was already replaced.
    public static bool InPlace(string exe, Version wanted)
    {
        try { Version v; return Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out v) && new Version(v.Major, v.Minor) >= new Version(wanted.Major, wanted.Minor); }
        catch (Exception) { return false; }
    }

    // The files from before the last update go away at the next start.
    public static void Clean(string folder)
    {
        try
        {
            File.Delete(Path.Combine(folder, "source", "Phone.cs")); // went away in 2.5, and an update only adds and replaces
        }
        catch (Exception) { }
        try
        {
            foreach (string d in new[] { folder, Path.Combine(folder, "source"), Path.Combine(folder, "licenses") })
                if (Directory.Exists(d))
                    foreach (string f in Directory.GetFiles(d, "*" + OldEnd + "*"))
                        for (int i = 0; i < 10; i++)
                            try { File.Delete(f); break; } catch (Exception) { Thread.Sleep(300); } // the old one is still closing
        }
        catch (Exception) { }
    }

    public static void Test(string dir, Action<string, bool> check)
    {
        string hash = new string('a', 64);
        Func<string, string, string, string> json = (tag, url, digest) => "{\"tag_name\":\"" + tag + "\",\"body\":\"- One\",\"assets\":[{\"name\":\"other.txt\"},{\"name\":\"" + App.Name + ".zip\",\"size\":100,\"digest\":\"" + digest + "\",\"browser_download_url\":\"" + url + "\"}]}";
        NewVersion n = Parse(json("v99.5", Home + "/releases/download/v99.5/" + App.Name + ".zip", "sha256:" + hash));
        check("a newer version is seen", Newer(n) && n.Version.ToString() == "99.5" && n.Notes == "- One" && !Newer(new NewVersion { Version = new Version(About.Version) }) && !Newer(null));
        Func<Action, bool> refuses = delegate(Action a) { try { a(); return false; } catch (Exception) { return true; } };
        check("only this app's own page counts, with its fingerprint", refuses(() => Parse(json("v99.5", "https://example.com/" + App.Name + ".zip", "sha256:" + hash))) && refuses(() => Parse(json("v99.5", Home + "/releases/download/v99.5/" + App.Name + ".zip", ""))) && refuses(() => Parse("{}")) && refuses(() => Parse("<html>")));
        Func<Dictionary<string, string>, byte[]> zip = delegate(Dictionary<string, string> f)
        {
            var m = new MemoryStream();
            using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var x in f) using (var w = new StreamWriter(z.CreateEntry(x.Key).Open())) w.Write(x.Value);
            return m.ToArray();
        };
        var good = new Dictionary<string, string> { { App.Name + "/" + App.Exe, "new exe" }, { App.Name + "/ZenStates-Core.dll", "new dll" }, { App.Name + "/source/A.cs", "new" }, { App.Name + "/licenses/x.txt", "l" } };
        byte[] b = zip(good);
        n = new NewVersion { Size = b.Length, Sha = "00" };
        check("a changed download is refused", refuses(() => Genuine(b, n)));
        check("files that do not belong are refused", new[] { App.Name + "/../evil.exe", "evil.exe", App.Name + "/source/../../x", App.Name + "/sub/x.dll" }.All(x => refuses(() => Open(zip(good.Concat(new Dictionary<string, string> { { x, "x" } }).ToDictionary(y => y.Key, y => y.Value))))) && refuses(() => Open(zip(new Dictionary<string, string> { { App.Name + "/" + App.Name + ".exe", "x" } }))));
        string at = Path.Combine(dir, "update-" + DateTime.Now.Ticks);
        Directory.CreateDirectory(at);
        File.WriteAllText(Path.Combine(at, "Mine.exe"), "old exe"); File.WriteAllText(Path.Combine(at, "ZenStates-Core.dll"), "old dll"); File.WriteAllText(Path.Combine(at, "my file.txt"), "keep");
        using (new FileStream(Path.Combine(at, "ZenStates-Core.dll"), FileMode.Open, FileAccess.Read, FileShare.None)) check("one file that is locked puts everything back", refuses(() => Swap(at, "Mine.exe", Open(b))));
        check("the version you had still works", File.ReadAllText(Path.Combine(at, "Mine.exe")) == "old exe" && File.ReadAllText(Path.Combine(at, "ZenStates-Core.dll")) == "old dll");
        File.WriteAllText(Path.Combine(at, "Mine.exe") + OldEnd, "still running");
        using (new FileStream(Path.Combine(at, "Mine.exe") + OldEnd, FileMode.Open, FileAccess.Read, FileShare.Read)) Swap(at, "Mine.exe", Open(b));
        check("an update works while the one before is still open", File.ReadAllText(Path.Combine(at, "Mine.exe")) == "new exe" && File.ReadAllText(Path.Combine(at, "Mine.exe") + OldEnd) == "still running" && File.ReadAllText(Path.Combine(at, "Mine.exe") + OldEnd + "2") == "old exe");
        check("a version that is already in place is seen", InPlace(Application.ExecutablePath, new Version(About.Version)) && !InPlace(Application.ExecutablePath, new Version(99, 5)) && !InPlace(Path.Combine(at, "Mine.exe"), new Version(1, 0)));
        Clean(at);
        check("new files in place, old ones gone, yours untouched", File.ReadAllText(Path.Combine(at, "Mine.exe")) == "new exe" && File.Exists(Path.Combine(at, "source\\A.cs")) && File.ReadAllText(Path.Combine(at, "my file.txt")) == "keep" && Directory.GetFiles(at, "*" + OldEnd + "*").Length == 0);
    }
}

partial class MainForm
{
    NewVersion newApp;
    bool appBusy;
    Button appButton, appSelf;
    Label appStatus;
    readonly System.Windows.Forms.Timer appTimer = new System.Windows.Forms.Timer { Interval = 20000 };

    void UpdatePart(TableLayoutPanel g)
    {
        appButton = Btn("Check now", AppClick, false);
        Setting(g, "New versions", "From this app's page on GitHub. It shows what is new and asks before it downloads.", appButton);
        appStatus = Text_("");
        appStatus.Tag = "accent";
        appStatus.Margin = new Padding(15, 0, 9, 8);
        appStatus.Visible = false;
        Add(g, appStatus, false);
        appSelf = Btn("", delegate { Prefs.Set("app-check", !Prefs.On("app-check", true)); AppSelfShow(); }, false);
        Setting(g, "Look for new versions by itself", "Once a day. It only asks GitHub for the newest version number.", appSelf);
        Setting(g, "Source code and licenses", App.Name + " is free software under the GNU GPL, version 3 or later. It comes without any warranty.", Row(Btn("GitHub page", delegate { Open(AppUpdate.Home); }, false), Btn("Licenses", delegate { string f = Path.Combine(Application.StartupPath, "licenses"); if (!Directory.Exists(f)) throw new Exception("The licenses folder is not beside the app. You can read them on the GitHub page."); Open(f); }, false)));
        var both = (FlowLayoutPanel)((TableLayoutPanel)LastRow(g)).GetControlFromPosition(1, 0);
        both.Dock = DockStyle.None;
        both.WrapContents = false;
        AppSelfShow();
        appTimer.Tick += delegate
        {
            appTimer.Interval = 3600000;
            DateTime last;
            if (Testing || !Prefs.On("app-check", true) || (DateTime.TryParse(Prefs.Word("app-checked"), CultureInfo.InvariantCulture, DateTimeStyles.None, out last) && last <= DateTime.Now && DateTime.Now - last < TimeSpan.FromHours(20))) return;
            CheckApp(false);
        };
        if (!Testing) appTimer.Start();
        FormClosed += delegate { appTimer.Stop(); };
    }

    void AppSelfShow() { bool on = Prefs.On("app-check", true); appSelf.Text = on ? "On" : "Off"; ((ThemedButton)appSelf).Primary = on; appSelf.Invalidate(); }

    void AppSay(string s) { appStatus.Text = s; appStatus.Visible = s != ""; }

    void AppClick() { if (newApp == null) CheckApp(true); else InstallApp(); }

    async void CheckApp(bool asked)
    {
        if (appBusy) return;
        appBusy = true;
        if (asked) AppSay("Asking GitHub...");
        try
        {
            NewVersion n = await Task.Run(() => AppUpdate.Check());
            if (IsDisposed) return;
            Prefs.Set("app-checked", DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
            ShowNewApp(n, asked);
        }
        catch (Exception ex) { if (asked && !IsDisposed) AppSay(ex.Message); }
        finally { appBusy = false; }
    }

    void ShowNewApp(NewVersion n, bool asked)
    {
        newApp = AppUpdate.Newer(n) ? n : null;
        appButton.Text = newApp == null ? "Check now" : "Update to " + newApp.Version;
        ((ThemedButton)appButton).Primary = newApp != null;
        appButton.Invalidate();
        if (newApp != null) { AppSay("Version " + newApp.Version + " is out."); ShowFindings(); }
        else if (asked) AppSay("You have the newest version, " + About.Version + ".");
    }

    async void InstallApp()
    {
        if (appBusy) return;
        if (stressOn || uvBusy || gpuBusy || copying || pawnBusy) throw new Exception("Wait until the current job has finished, or stop it.");
        NewVersion n = newApp;
        string notes = n.Notes.Length > 900 ? n.Notes.Substring(0, 900) + "..." : n.Notes;
        if (!Ask("Update to version " + n.Version + "?\n\n" + (notes == "" ? "" : notes + "\n\n") + "File: " + AppUpdate.Asset + ", " + (n.Size / 1048576.0).ToString("0.0") + " MB\nFrom: github.com/" + App.Owner + "/" + App.Name + "\n\nThe app closes and opens again. If it runs your fans, the BIOS takes over for a moment.")) return;
        appBusy = true;
        AppSay("Downloading...");
        try
        {
            string exe = Application.ExecutablePath;
            if (!AppUpdate.InPlace(exe, n.Version)) await Task.Run(delegate { AppUpdate.Swap(Path.GetDirectoryName(exe), Path.GetFileName(exe), AppUpdate.Open(AppUpdate.Download(n))); });
            if (IsDisposed) return;
            quitting = reopen = true;
            Close();
        }
        catch (Exception ex) { if (!IsDisposed) { AppSay("The update did not work. You still have version " + About.Version + "."); Dialog.Show(this, ex.Message, false); } }
        finally { appBusy = false; }
    }

    void TestAppUpdate(string dir, Action<string, bool> check)
    {
        ShowNewApp(new NewVersion { Version = new Version(99, 1), Size = 1, Sha = "x", Url = "x" }, true);
        check("a new version shows on Overview and Settings", appButton.Text == "Update to 99.1" && Findings().Any(x => x.Title.Contains("99.1")));
        ShowNewApp(new NewVersion { Version = new Version(About.Version) }, true);
        check("the newest version is said to be the newest", appStatus.Text.Contains("newest version, " + About.Version) && !Findings().Any(x => x.Title.Contains(App.Name)));
        AppSay("");
        Tabs.SelectedIndex = 13; SetTab(13, 4); for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
        Shot(this, Path.Combine(dir, "about.png"));
        ShowFindings();
    }
}
