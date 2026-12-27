// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Where the app and its files live: on this PC only, never in a folder that OneDrive copies.
// Up to 2.3 the files were in Documents, which Windows often puts inside OneDrive.
static class Place
{
    const string Moving = "moving.txt", Moved = "moved-from.txt";
    static readonly string[] Parts = { "ZenStates-Core.dll", "READ ME FIRST.txt" }, Folders = { "licenses", "source" };

    static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
    static string Documents { get { return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); } }
    public static string Programs { get { return Path.Combine(Local, "Programs", App.Name); } }

    public static bool InCloud(string folder)
    {
        return MainForm.InCloud(folder, new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable));
    }

    // ---------- the user's files ----------
    public static string Data() { return Data(Local, Documents); }
    public static string MoveData() { return MoveData(Local, Documents); }

    // The new place counts once everything is in it. The log was always allowed there.
    static bool Live(string to)
    {
        return Directory.Exists(to) && !File.Exists(Path.Combine(to, Moving)) && Directory.EnumerateFileSystemEntries(to).Any(x => Path.GetFileName(x) != "log");
    }

    static string Before(string documents) { return App.AllNames.Select(n => Path.Combine(documents, n)).FirstOrDefault(d => Directory.Exists(d) && Mine(d).Any()); }

    static string Data(string local, string documents)
    {
        string to = App.FolderIn(local);
        return Live(to) ? to : Before(documents) ?? to;
    }

    // Everything in a folder except the program itself, which some people unpack into the same one.
    static IEnumerable<string> Mine(string folder)
    {
        bool program = File.Exists(Path.Combine(folder, App.Exe));
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => f.Substring(folder.Length + 1))
            .Where(f => !program || !(f.StartsWith(App.Exe, StringComparison.OrdinalIgnoreCase) || Parts.Any(p => f.StartsWith(p, StringComparison.OrdinalIgnoreCase)) || Folders.Any(d => f.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase))));
    }

    static bool Same(string a, string b)
    {
        using (var x = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (x.Length != y.Length) return false;
            var p = new BufferedStream(x, 1 << 16); var q = new BufferedStream(y, 1 << 16);
            for (int c; (c = p.ReadByte()) >= 0; ) if (c != q.ReadByte()) return false;
            return true;
        }
    }

    static void CopyChecked(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        File.Copy(from, to, true);
        if (!Same(from, to)) throw new IOException("A copy was not the same as the original: " + from);
    }

    static bool Drop(string file)
    {
        for (int i = 0; i < 5; i++)
            try { if (File.Exists(file)) { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); } return true; }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        return false;
    }

    static void DropEmpty(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (string d in Directory.GetDirectories(folder)) DropEmpty(d);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // At the start, before any file is open. Copies, compares, and only then removes the originals.
    // When anything fails, the old folder goes on being used and it is tried again at the next start.
    static string MoveData(string local, string documents)
    {
        try
        {
            string to = App.RenameIn(local), mark = Path.Combine(to, Moving);
            if (Live(to)) return to;
            string from = Before(documents);
            if (from == null) { if (File.Exists(mark)) File.Delete(mark); return to; }
            string[] files = Mine(from).ToArray();
            Directory.CreateDirectory(to);
            File.WriteAllText(mark, "The files from " + from + " are on their way here.");
            foreach (string f in files)
            {
                string at = Path.Combine(to, f);
                if (f.StartsWith("log\\", StringComparison.OrdinalIgnoreCase) && File.Exists(at) && !Same(Path.Combine(from, f), at)) at = Path.Combine(to, "log", Path.GetFileNameWithoutExtension(f) + " (2)" + Path.GetExtension(f)); // both are kept
                CopyChecked(Path.Combine(from, f), at);
            }
            File.Delete(mark); // from here on the new place counts
            foreach (string f in files) Drop(Path.Combine(from, f));
            DropEmpty(from);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return Data(local, documents);
    }

    // ---------- the program ----------
    static IEnumerable<string> Program(string folder)
    {
        return Parts.Where(p => File.Exists(Path.Combine(folder, p))).Concat(Folders.Where(d => Directory.Exists(Path.Combine(folder, d))).SelectMany(d => Directory.GetFiles(Path.Combine(folder, d)).Select(f => d + "\\" + Path.GetFileName(f))));
    }

    // Copies the program and leaves a note, so the copy clears the old place once it runs.
    public static void CopyProgram(string from, string exe, string to)
    {
        foreach (string f in Program(from).Where(f => !f.Contains(AppUpdate.OldEnd))) CopyChecked(Path.Combine(from, f), Path.Combine(to, f));
        CopyChecked(Path.Combine(from, exe), Path.Combine(to, App.Exe));
        File.WriteAllLines(Path.Combine(to, Moved), new[] { from, exe });
    }

    // Removes only what the program itself put in the old place. Anything else there stays.
    public static void ClearOld(string here)
    {
        try
        {
            string note = Path.Combine(here, Moved);
            if (!File.Exists(note)) return;
            string[] l = File.ReadAllLines(note);
            if (l.Length < 2 || !Path.IsPathRooted(l[0]) || l[1] != Path.GetFileName(l[1]) || !l[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || Path.GetFullPath(l[0]).TrimEnd('\\').Equals(Path.GetFullPath(here).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { File.Delete(note); return; }
            bool all = true;
            if (Directory.Exists(l[0]))
            {
                foreach (string f in Program(here).Concat(new[] { l[1] }).ToArray())
                {
                    string at = Path.Combine(l[0], f), d = Path.GetDirectoryName(at);
                    if (!Directory.Exists(d)) continue;
                    foreach (string x in new[] { at }.Concat(Directory.GetFiles(d, Path.GetFileName(f) + AppUpdate.OldEnd + "*"))) all &= Drop(x);
                }
                foreach (string d in Folders) DropEmpty(Path.Combine(l[0], d));
                if (!Directory.EnumerateFileSystemEntries(l[0]).Any()) DropEmpty(l[0]);
            }
            if (all) File.Delete(note);
        }
        catch (Exception) { } // tried again at the next start
    }

    // Shortcuts to the old place go to the new one. Returns how many there are now.
    public static int Shortcuts(IEnumerable<string> folders, string was, string now)
    {
        int n = 0;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        foreach (string d in folders.Where(x => !string.IsNullOrEmpty(x) && Directory.Exists(x)))
            foreach (string f in Directory.GetFiles(d, "*.lnk"))
                try
                {
                    dynamic s = shell.CreateShortcut(f);
                    if (!((string)s.TargetPath).Equals(was, StringComparison.OrdinalIgnoreCase)) continue;
                    s.TargetPath = now; s.WorkingDirectory = Path.GetDirectoryName(now); s.IconLocation = now + ",0";
                    s.Save();
                    n++;
                }
                catch (Exception) { }
        return n;
    }

    public static void NewShortcut(string folder, string now)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic s = shell.CreateShortcut(Path.Combine(folder, App.Name + ".lnk"));
        s.TargetPath = now; s.WorkingDirectory = Path.GetDirectoryName(now); s.IconLocation = now + ",0";
        s.Save();
    }

    public static void Test(string dir, Action<string, bool> check)
    {
        string a = Path.Combine(dir, "place"), local = a + "\\local", docs = a + "\\OneDrive\\Documents", to = Path.Combine(local, App.Name), old = Path.Combine(docs, App.OldNames[1]);
        Action<string, string> put = delegate(string f, string t) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, t); };
        Func<string, string> get = f => File.Exists(f) ? File.ReadAllText(f) : null;
        Action clean = delegate { if (Directory.Exists(a)) Directory.Delete(a, true); Directory.CreateDirectory(local); Directory.CreateDirectory(docs); };
        clean();
        check("a new PC keeps its files out of Documents", Data(local, docs) == to && MoveData(local, docs) == to);
        put(old + "\\settings.txt", "mine"); put(old + "\\sessions\\a.txt", "s"); put(old + "\\log\\2026-01-01.csv", "docs"); put(Path.Combine(local, App.OldNames[1]) + "\\log\\2026-01-01.csv", "local"); put(docs + "\\other.txt", "o");
        bool first = Data(local, docs) == old;
        check("files move from Documents to this PC, and both logs stay", first && MoveData(local, docs) == to && get(to + "\\settings.txt") == "mine" && get(to + "\\sessions\\a.txt") == "s" && get(to + "\\log\\2026-01-01.csv") == "local" && get(to + "\\log\\2026-01-01 (2).csv") == "docs" && !Directory.Exists(old) && get(docs + "\\other.txt") == "o" && !File.Exists(to + "\\" + Moving));
        put(old + "\\settings.txt", "from an older version");
        check("an older version cannot replace them later", MoveData(local, docs) == to && Data(local, docs) == to && get(to + "\\settings.txt") == "mine" && File.Exists(old + "\\settings.txt"));
        clean();
        put(old + "\\a.txt", "1"); put(old + "\\settings.txt", "2");
        using (new FileStream(old + "\\settings.txt", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            check("a file in use: nothing is lost and the old place goes on", MoveData(local, docs) == old && get(old + "\\a.txt") == "1");
        put(old + "\\a.txt", "newer");
        check("and it works the next time, with the newest files", MoveData(local, docs) == to && get(to + "\\a.txt") == "newer" && get(to + "\\settings.txt") == "2" && !Directory.Exists(old));
        clean();
        string mixed = Path.Combine(docs, App.Name);
        put(Path.Combine(mixed, App.Exe), "exe"); put(mixed + "\\ZenStates-Core.dll", "dll"); put(mixed + "\\source\\A.cs", "a"); put(mixed + "\\licenses\\l.txt", "l");
        check("the program's own folder is not taken for data", Data(local, docs) == to && MoveData(local, docs) == to);
        put(mixed + "\\settings.txt", "x");
        check("files beside the program move, the program stays", MoveData(local, docs) == to && get(to + "\\settings.txt") == "x" && !File.Exists(mixed + "\\settings.txt") && File.Exists(Path.Combine(mixed, App.Exe)) && File.Exists(mixed + "\\source\\A.cs") && !File.Exists(to + "\\ZenStates-Core.dll"));
        string home = a + "\\Programs\\" + App.Name;
        put(mixed + "\\my own.txt", "keep"); put(Path.Combine(mixed, App.Exe) + AppUpdate.OldEnd, "older"); put(mixed + "\\READ ME FIRST.txt", "r");
        CopyProgram(mixed, App.Exe, home);
        check("the program is copied whole", get(Path.Combine(home, App.Exe)) == "exe" && get(home + "\\source\\A.cs") == "a" && get(home + "\\licenses\\l.txt") == "l" && !File.Exists(Path.Combine(home, App.Exe) + AppUpdate.OldEnd) && File.Exists(Path.Combine(mixed, App.Exe)));
        using (new FileStream(Path.Combine(mixed, App.Exe), FileMode.Open, FileAccess.Read, FileShare.Read)) ClearOld(home);
        check("a file in use is cleared later", File.Exists(home + "\\" + Moved) && File.Exists(Path.Combine(mixed, App.Exe)));
        ClearOld(home);
        check("the old place is cleared, the user's own file stays", !File.Exists(home + "\\" + Moved) && Directory.GetFileSystemEntries(mixed).Select(Path.GetFileName).SequenceEqual(new[] { "my own.txt" }) && File.Exists(Path.Combine(home, App.Exe)));
        File.WriteAllLines(home + "\\" + Moved, new[] { home, App.Exe }); ClearOld(home);
        check("a note about itself clears nothing", File.Exists(Path.Combine(home, App.Exe)) && !File.Exists(home + "\\" + Moved));
        string desk = a + "\\desk"; Directory.CreateDirectory(desk);
        NewShortcut(desk, Application.ExecutablePath);
        string goal = Path.Combine(home, App.Exe);
        check("shortcuts follow", Shortcuts(new[] { desk }, "C:\\else.exe", goal) == 0 && Shortcuts(new[] { desk, null }, Application.ExecutablePath, goal) == 1 && Shortcuts(new[] { desk }, goal, goal) == 1);
        Directory.Delete(a, true);
    }
}

partial class MainForm
{
    string reopenExe; // the program to open again, when it is not this one

    void OfferMove()
    {
        if (Testing || !Place.InCloud(Application.StartupPath) || Prefs.On("cloud-stay", false)) return;
        if (Ask("Move " + App.Name + " out of OneDrive?\n\nThe app is in a folder that OneDrive copies. That can hold its files while it updates.\n\nIt moves to " + Place.Programs + ", your shortcuts follow, and the app opens again. Your settings stay as they are.")) MoveOut();
        else Prefs.Set("cloud-stay", true); // the Overview goes on offering it
    }

    async void MoveOut()
    {
        if (appBusy) return;
        if (stressOn || uvBusy || gpuBusy || copying || pawnBusy) throw new Exception("Wait until the current job has finished, or stop it.");
        appBusy = true;
        try
        {
            string was = Application.ExecutablePath, now = Path.Combine(Place.Programs, App.Exe);
            await Task.Run(delegate { Place.CopyProgram(Path.GetDirectoryName(was), Path.GetFileName(was), Place.Programs); });
            if (IsDisposed) return;
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), pins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft\\Internet Explorer\\Quick Launch\\User Pinned\\TaskBar");
            if (Place.Shortcuts(new[] { desk }, was, now) == 0) Place.NewShortcut(desk, now);
            Place.Shortcuts(new[] { pins, Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) }, was, now);
            if (Startup.OwnOn()) Startup.SetOwn(true, now);
            reopenExe = now;
            quitting = reopen = true;
            Close();
        }
        catch (Exception ex) { if (!IsDisposed) Dialog.Show(this, "The app could not be moved: " + ex.Message + "\n\nIt goes on working where it is.", false); }
        finally { appBusy = false; }
    }
}
