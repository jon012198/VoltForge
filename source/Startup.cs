// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

// Programs that start with Windows. Turning one off sets the same mark Task Manager uses, so nothing is removed.

class StartItem
{
    public string Name, Target = "", Maker = "", Where, Approved; // Approved: where Windows keeps on and off
    public bool Everyone, On, Missing;

    // Friendlier names for the ones Windows lists in code.
    public string Title
    {
        get
        {
            string n = Regex.Replace(Name, "\\.lnk$|_[0-9A-F]{16,}$|^electron\\.app\\.", "");
            return n == "SecurityHealth" ? "Windows Security" : n == "RtkAudUService" ? "Realtek audio" : n == "MicrosoftEdgeAutoLaunch" ? "Microsoft Edge" : n;
        }
    }

    public string Advice
    {
        get
        {
            string all = (Name + " " + Target).ToLowerInvariant();
            if (Name == Startup.Own) return "This app";
            if (all.Contains("securityhealth")) return "Keep. It is Windows Security";
            if (all.Contains("rtkaud") || all.Contains("volt")) return "Keep. It belongs to your sound device";
            if (all.Contains("fancontrol")) return "Keep. It runs your fans";
            if (Missing) return "Its program is gone. Turn it off";
            return "Your choice. You can still open it yourself";
        }
    }
}

static class Startup
{
    public const string Own = "VoltForge", OldOwn = "BIOS Companion", OtherOwn = "RigPilot"; // the app's names up to 1.6 and in 1.7
    const string Windows = "Software\\Microsoft\\Windows\\CurrentVersion\\", Marks = Windows + "Explorer\\StartupApproved\\";
    public const string RunKey = Windows + "Run";

    static RegistryKey Root(bool everyone) { return RegistryKey.OpenBaseKey(everyone ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64); }

    public static List<StartItem> All()
    {
        var l = FromRegistry(false, RunKey, Marks + "Run");
        l.AddRange(FromRegistry(true, RunKey, Marks + "Run"));
        l.AddRange(FromRegistry(true, "Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Run", Marks + "Run32"));
        l.AddRange(FromFolder(false, Environment.GetFolderPath(Environment.SpecialFolder.Startup)));
        l.AddRange(FromFolder(true, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)));
        return l.OrderByDescending(x => x.On).ThenBy(x => x.Name).ToList();
    }

    public static List<StartItem> FromRegistry(bool everyone, string run, string approved)
    {
        var l = new List<StartItem>();
        using (RegistryKey root = Root(everyone))
        using (RegistryKey k = root.OpenSubKey(run))
            if (k != null)
                foreach (string n in k.GetValueNames().Where(x => x != ""))
                {
                    var i = new StartItem { Name = n, Everyone = everyone, Approved = approved, Where = "Registry", Target = Exe(Convert.ToString(k.GetValue(n))) };
                    if (i.Target != "" && Path.IsPathRooted(i.Target))
                        try { if (File.Exists(i.Target)) i.Maker = (FileVersionInfo.GetVersionInfo(i.Target).CompanyName ?? "").Trim(); else i.Missing = true; } catch (Exception) { }
                    i.On = IsOn(i);
                    l.Add(i);
                }
        return l;
    }

    static List<StartItem> FromFolder(bool everyone, string folder)
    {
        var l = new List<StartItem>();
        if (folder == "" || !Directory.Exists(folder)) return l;
        foreach (string f in Directory.GetFiles(folder).Where(x => !x.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            var i = new StartItem { Name = Path.GetFileName(f), Target = f, Everyone = everyone, Approved = Marks + "StartupFolder", Where = "Startup folder" };
            i.On = IsOn(i);
            l.Add(i);
        }
        return l;
    }

    // The program inside a start command, with or without quotes.
    public static string Exe(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command).Trim();
        Match m = Regex.Match(command, "^\"([^\"]+)\"|^(.+?\\.exe)(?=\\s|$)", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : command;
    }

    // The first byte is even for on and odd for off. No mark at all means on.
    static bool IsOn(StartItem i)
    {
        using (RegistryKey root = Root(i.Everyone))
        using (RegistryKey k = root.OpenSubKey(i.Approved))
        {
            var b = k == null ? null : k.GetValue(i.Name) as byte[];
            return b == null || b.Length == 0 || (b[0] & 1) == 0;
        }
    }

    public static void Set(StartItem i, bool on)
    {
        var b = new byte[12];
        b[0] = (byte)(on ? 2 : 3);
        if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(b, 4);
        using (RegistryKey root = Root(i.Everyone))
        using (RegistryKey k = root.CreateSubKey(i.Approved)) k.SetValue(i.Name, b, RegistryValueKind.Binary);
        i.On = IsOn(i);
        if (i.On != on) throw new Exception("Windows did not keep the change for " + i.Name + ".");
    }

    // This app's own entry.
    public static bool OwnOn()
    {
        StartItem i = FromRegistry(false, RunKey, Marks + "Run").FirstOrDefault(x => x.Name == Own);
        return i != null && i.On && string.Equals(i.Target, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
    }

    // An entry under the old name would start the old program. Its choice moves to the new name.
    public static void TakeOver(string run, string marks)
    {
        StartItem[] old = FromRegistry(false, run, marks).Where(x => x.Name == OldOwn || x.Name == OtherOwn).ToArray();
        if (old.Length == 0) return;
        using (RegistryKey root = Root(false))
        using (RegistryKey k = root.CreateSubKey(run))
        {
            if (old.Any(x => x.On)) k.SetValue(Own, "\"" + Application.ExecutablePath + "\" --tray");
            foreach (StartItem x in old) k.DeleteValue(x.Name, false);
        }
    }
    public static void TakeOver() { try { TakeOver(RunKey, Marks + "Run"); } catch (Exception) { } } // not worth keeping the app from starting

    public static void SetOwn(bool on)
    {
        using (RegistryKey root = Root(false))
        using (RegistryKey k = root.CreateSubKey(RunKey))
            if (on) k.SetValue(Own, "\"" + Application.ExecutablePath + "\" --tray"); else k.DeleteValue(Own, false);
        if (on) Set(new StartItem { Name = Own, Approved = Marks + "Run" }, true);
    }
}

class StartRow : ListViewItem
{
    public StartItem Item;
    public StartRow(string[] text) : base(text) { }
}

partial class MainForm
{
    TabPage startupTab;
    ListView startups = new ListView();
    Label startupStatus;

    TabPage StartupPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Startup apps", out g);
        Add(g, Heading("Programs that start with Windows"), false);
        startupStatus = Text_("");
        startupStatus.Tag = "accent";
        Add(g, startupStatus, false);
        startups.View = View.Details;
        startups.FullRowSelect = true;
        startups.HideSelection = false;
        startups.ShowItemToolTips = true;
        startups.Columns.Add("Program", Ui.Z(330));
        startups.Columns.Add("Now", Ui.Z(80));
        startups.Columns.Add("Made by", Ui.Z(250));
        startups.Columns.Add("Advice", Ui.Z(350));
        startups.DoubleClick += delegate { try { StartupSet(null); } catch (Exception ex) { Dialog.Show(this, ex.Message, false); } };
        Add(g, startups, true);
        Add(g, Text_("Turning one off removes nothing. Task Manager shows the same choice, and you can turn it back on at any time."), false);
        Add(g, Row(Btn("Turn off", delegate { StartupSet(false); }, true), Btn("Turn on", delegate { StartupSet(true); }, false), Btn("Open its folder", StartupFolder, false),
            Btn("Apps from the Microsoft Store", delegate { Open("ms-settings:startupapps"); }, false)), false);
        return p;
    }

    void ListStartup()
    {
        List<StartItem> all = Startup.All();
        startups.BeginUpdate();
        startups.Items.Clear();
        foreach (StartItem s in all)
        {
            var i = new StartRow(new[] { s.Title, s.On ? "On" : "Off", s.Maker != "" ? s.Maker : s.Where == "Startup folder" ? "A shortcut" : "Unknown", s.Advice }) { Item = s, ToolTipText = s.Target + (s.Everyone ? "\nFor everyone on this PC" : "") };
            if (s.Missing && s.On) i.Tag = "warn";
            Theme.Paint(i);
            startups.Items.Add(i);
        }
        startups.EndUpdate();
        Theme.FillLast(startups);
        int on = all.Count(x => x.On);
        startupStatus.Text = on + " of " + all.Count + " are on. Fewer means a quicker start and more memory for games.";
    }

    // null switches it to the other state.
    void StartupSet(bool? want)
    {
        StartRow[] pick = startups.SelectedItems.Cast<StartRow>().ToArray();
        if (pick.Length == 0) throw new Exception("Select a program in the list first.");
        if (!Sys.IsAdmin() && pick.Any(x => x.Item.Everyone))
        {
            if (Ask("This one starts for everyone on the PC, so Windows needs administrator permission to change it.\n\nOpen the app again as administrator?")) Elevate("--startup");
            return;
        }
        if (pick.Any(x => (want ?? !x.Item.On) == false && x.Item.On && x.Item.Advice.StartsWith("Keep")) && !Ask("The advice for this one is to keep it on.\n\nTurn it off anyway?")) return;
        try { foreach (StartRow x in pick) Startup.Set(x.Item, want ?? !x.Item.On); }
        finally { ListStartup(); ShowSettings(); }
        startupStatus.Text = "Saved. It counts from the next time Windows starts.";
    }

    void StartupFolder()
    {
        StartRow x = startups.SelectedItems.Cast<StartRow>().FirstOrDefault();
        if (x == null) throw new Exception("Select a program in the list first.");
        string dir = Path.IsPathRooted(x.Item.Target) ? Path.GetDirectoryName(x.Item.Target) : "";
        if (!Directory.Exists(dir)) throw new Exception("Its folder was not found.");
        Open(dir);
    }

    // Uses its own registry key, never the real list.
    static void TestStartup(Action<string, bool> check)
    {
        string key = "Software\\VoltForgeTest" + Process.GetCurrentProcess().Id;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key + "\\Run"))
            {
                k.SetValue("Real", "\"" + Application.ExecutablePath + "\" --x");
                k.SetValue("Gone", "C:\\No such folder\\gone.exe /quiet");
            }
            Func<string, StartItem> find = n => Startup.FromRegistry(false, key + "\\Run", key + "\\Marks").First(x => x.Name == n);
            check("startup apps are on without a mark", find("Real").On && !find("Real").Missing && find("Gone").Missing);
            Registry.SetValue("HKEY_CURRENT_USER\\" + key + "\\Run", Startup.OldOwn, "\"C:\\Old\\BiosCompanion.exe\" --tray");
            Startup.TakeOver(key + "\\Run", key + "\\Marks");
            check("starting with Windows moves to the new name", find(Startup.Own).On && find(Startup.Own).Target == Application.ExecutablePath && !Startup.FromRegistry(false, key + "\\Run", key + "\\Marks").Any(x => x.Name == Startup.OldOwn));
            Startup.Set(find("Real"), false);
            byte[] raw;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key + "\\Marks")) raw = (byte[])k.GetValue("Real");
            check("turned off the way Task Manager does it", !find("Real").On && raw.Length == 12 && raw[0] == 3 && find("Gone").On);
            Startup.Set(find("Real"), true);
            check("and on again", find("Real").On && Registry.GetValue("HKEY_CURRENT_USER\\" + key + "\\Run", "Real", null) != null);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
        check("program found in start commands", Startup.Exe("\"C:\\A b\\c.exe\" -x") == "C:\\A b\\c.exe" && Startup.Exe("C:\\A b\\c.exe -x") == "C:\\A b\\c.exe" && Startup.Exe("%windir%\\x.exe").EndsWith("\\x.exe") && !Startup.Exe("%windir%\\x.exe").Contains("%"));
    }
}
