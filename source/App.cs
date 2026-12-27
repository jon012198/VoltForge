// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Linq;

// The one place for the name of the app. Everything else asks here, build.ps1 too.
// For a new name: change Name, put the one before it first in OldNames, and rename the page on GitHub.
static class App
{
    public const string Name = "VoltForge";
    public const string Exe = Name + ".exe", Owner = "jon012198", Page = "https://github.com/" + Owner + "/" + Name;

    // Never shown. They are only here to find what an earlier version left behind.
    public static readonly string[] OldNames = { "RigPilot", "BIOS Companion", "BiosCompanion" };
    public static readonly string[] AllNames = new[] { Name }.Concat(OldNames).ToArray();

    // Something the person testing can set, such as VOLTFORGE_DATA.
    public static string Variable(string what) { return Environment.GetEnvironmentVariable(Name.ToUpperInvariant() + "_" + what); }

    public static bool IsOurs(string program) { return AllNames.Any(n => n.Replace(" ", "").Equals(program.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)); }

    // The app's folder inside another one. A folder with an old name counts until it could be renamed.
    public static string FolderIn(string where)
    {
        return AllNames.Select(n => Path.Combine(where, n)).FirstOrDefault(Directory.Exists) ?? Path.Combine(where, Name);
    }

    // Gives a folder with an old name the new one, with everything in it. Only for when no other copy is running.
    // Windows renames all of it or nothing. When a file in it is in use, it stays as it is and is tried again at the next start.
    public static string RenameIn(string where)
    {
        string to = Path.Combine(where, Name);
        try
        {
            string from = OldNames.Select(n => Path.Combine(where, n)).FirstOrDefault(Directory.Exists);
            if (from != null)
            {
                if (Directory.Exists(to) && !Directory.EnumerateFileSystemEntries(to).Any()) Directory.Delete(to);
                if (!Directory.Exists(to)) Directory.Move(from, to);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return FolderIn(where);
    }

    public static void Test(string dir, Action<string, bool> check)
    {
        string a = Path.Combine(dir, "names"), now = Path.Combine(a, Name);
        Func<string, string> old = delegate(string n) { string d = Path.Combine(a, n); Directory.CreateDirectory(Path.Combine(d, "sessions")); File.WriteAllText(Path.Combine(d, "settings.txt"), n); File.WriteAllText(Path.Combine(d, "sessions\\a.txt"), "a"); return d; };
        Action clean = delegate { if (Directory.Exists(a)) Directory.Delete(a, true); Directory.CreateDirectory(a); };
        clean();
        check("a new PC gets a folder with the new name", FolderIn(a) == now && RenameIn(a) == now && !Directory.Exists(now));
        foreach (string n in OldNames)
        {
            clean();
            string from = old(n);
            bool before = FolderIn(a) == from;
            check("the folder of " + n + " gets the new name", before && RenameIn(a) == now && !Directory.Exists(from) && File.ReadAllText(now + "\\settings.txt") == n && File.Exists(now + "\\sessions\\a.txt"));
        }
        clean();
        string busy = old(OldNames[0]);
        using (new FileStream(busy + "\\settings.txt", FileMode.Open, FileAccess.Read, FileShare.Read))
            check("a folder in use stays and goes on being used", RenameIn(a) == busy && !Directory.Exists(now) && File.Exists(busy + "\\sessions\\a.txt"));
        check("and gets the new name the next time", RenameIn(a) == now && !Directory.Exists(busy));
        busy = old(OldNames[0]);
        check("two folders are never mixed", RenameIn(a) == now && File.ReadAllText(busy + "\\settings.txt") == OldNames[0] && File.Exists(now + "\\settings.txt"));
        clean();
        old(OldNames[1]); Directory.CreateDirectory(now);
        check("an empty new folder does not hide the old one", RenameIn(a) == now && File.Exists(now + "\\settings.txt"));
        clean();
        check("the app knows itself", IsOurs("voltforge") && IsOurs("bioscompanion") && !IsOurs("explorer"));
    }
}
