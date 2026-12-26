// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// The user's own choices, notes and sessions in one ZIP, for after a Windows reinstall.
// Restoring only puts files back. It never changes the CPU, the graphics card or the BIOS.

static class AppBackup
{
    const string Mark = "VoltForge backup.txt", OldMark = "BIOS Companion backup.txt", OtherMark = "RigPilot backup.txt"; // the app's names up to 1.6 and in 1.7
    const long Biggest = 64L * 1024 * 1024, BiggestAll = 512L * 1024 * 1024;
    // Files that describe this one Windows installation, such as undo lists and window places, stay out.
    static readonly string[] Files = { "settings.txt", "heat-alerts.txt", "text-size.txt", "color.txt", "water-sensor.txt", "my-bios-settings.txt", "gpu-saved.txt", "fans.txt", "games.txt", "history.txt", "stress.txt", "before-after.txt" };

    // The path inside the app's folder, or null for anything a backup should not hold.
    public static string Allowed(string name)
    {
        string n = name.Replace('/', '\\');
        if (n.Split('\\').Any(p => p == "" || p.Trim('.', ' ') == "" || p != p.TrimEnd('.', ' ') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;
        if (Files.Contains(n)) return n;
        return Regex.IsMatch(n, "^sessions\\\\[^\\\\]+\\.txt$") || Regex.IsMatch(n, "^profiles\\\\[^\\\\]+(\\.txt|\\\\[^\\\\]+)$") ? n : null;
    }

    // Returns how many files went in.
    public static int Save(string file, string from)
    {
        string part = file + ".part";
        int n = 0;
        try
        {
            using (var s = new FileStream(part, FileMode.Create))
            using (var z = new ZipArchive(s, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry(Mark).Open())) w.Write("Made by VoltForge on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ".\r\nTo use it: open the app, Settings, Restore.\r\n");
                if (Directory.Exists(from))
                    foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                    {
                        string name = Allowed(f.Substring(from.TrimEnd('\\').Length + 1));
                        if (name == null) continue;
                        using (var r = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (Stream w = z.CreateEntry(name.Replace('\\', '/')).Open()) r.CopyTo(w);
                        n++;
                    }
            }
            Load(part); // read it back before it counts as a backup
            if (File.Exists(file)) File.Delete(file);
            File.Move(part, file);
        }
        finally { if (File.Exists(part)) File.Delete(part); }
        return n;
    }

    // Reads all of it first, so a damaged file changes nothing.
    public static Dictionary<string, byte[]> Load(string file)
    {
        var all = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        bool ours = false;
        long total = 0;
        try
        {
            using (ZipArchive z = ZipFile.OpenRead(file))
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    if (e.FullName == Mark || e.FullName == OldMark || e.FullName == OtherMark) { ours = true; continue; }
                    string name = Allowed(e.FullName);
                    if (name == null) continue;
                    total += e.Length;
                    if (e.Length > Biggest || total > BiggestAll) throw new InvalidDataException();
                    var m = new MemoryStream();
                    using (Stream s = e.Open()) s.CopyTo(m);
                    if (m.Length != e.Length) throw new InvalidDataException();
                    all[name] = m.ToArray();
                }
        }
        catch (InvalidDataException) { throw new Exception("That file is damaged or is not a ZIP. Nothing was changed."); }
        if (!ours) throw new Exception("That ZIP was not made by Back up in this app. Nothing was changed.");
        return all;
    }

    // Files in the backup replace the ones here. Files that are only here stay. The two histories are joined.
    public static void Restore(Dictionary<string, byte[]> all, string to)
    {
        foreach (var x in all)
        {
            string f = Path.Combine(to, x.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            if (x.Key == "history.txt" && File.Exists(f))
            {
                string[] old = Encoding.UTF8.GetString(x.Value).Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                File.WriteAllLines(f, old.Union(File.ReadAllLines(f).Where(l => l != "")).OrderBy(l => l.Substring(0, Math.Min(16, l.Length)), StringComparer.Ordinal).ToArray());
            }
            else File.WriteAllBytes(f, x.Value);
        }
    }
}

partial class MainForm
{
    // The readings log grows all the time. In a folder that OneDrive copies it would be uploaded all day, so then it stays on the PC only.
    public static bool InCloud(string folder, IEnumerable<string> roots)
    {
        return roots.Any(r => !string.IsNullOrEmpty(r) && (folder + "\\").StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) || Regex.IsMatch(folder, "\\\\OneDrive( - [^\\\\]+)?\\\\", RegexOptions.IgnoreCase);
    }

    static bool DataInCloud { get { return InCloud(UserDir, new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable)); } }

    // Moves the daily files the app wrote there before. Anything else in the folder is left alone.
    static void MoveLog(string from, string to)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from, "*.csv"))
        {
            DateTime d;
            string goal = Path.Combine(to, Path.GetFileName(f));
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && !File.Exists(goal)) File.Move(f, goal);
        }
        if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
    }

    void BackUpApp()
    {
        if (notesDirty) SaveNotes();
        using (var d = new SaveFileDialog { Title = "Save the backup, best on a USB stick or another drive", Filter = "ZIP file|*.zip", FileName = "VoltForge backup " + DateTime.Now.ToString("yyyy-MM-dd") + ".zip" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            int n = AppBackup.Save(d.FileName, UserDir);
            Dialog.Show(this, "Backed up and checked: " + n + (n == 1 ? " file" : " files") + ".\n\nKeep a copy on a USB stick or another drive. Reinstalling Windows can erase this one.", false);
        }
    }

    void RestoreApp()
    {
        if (copying || uvBusy || gpuBusy || gamesBusy || driverButtons.Any(b => !b.Enabled)) throw new Exception("Wait until the current job has finished, then restore.");
        if (recorder.Active) throw new Exception("A game is being recorded. Close the game first, then restore.");
        using (var d = new OpenFileDialog { Title = "Choose your backup", Filter = "ZIP file|*.zip" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            Dictionary<string, byte[]> all = AppBackup.Load(d.FileName);
            if (all.Count == 0) throw new Exception("There is nothing in that backup.");
            if (!Ask("Put back " + all.Count + (all.Count == 1 ? " file" : " files") + " from this backup?\n\nYour app settings and notes are replaced. What you have now is saved first. The app then opens again.\n\nNothing is changed in the BIOS, the CPU or the graphics card.")) return;
            if (notesDirty) SaveNotes();
            string safe = Path.Combine(UserDir, "backups");
            Directory.CreateDirectory(safe);
            AppBackup.Save(Path.Combine(safe, "before restore " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".zip"), UserDir);
            Disk.Drop();
        AppBackup.Restore(all, UserDir);
        }
        notesDirty = false;
        Prefs.Forget();
        reopen = true;
        Close();
        reopen = IsDisposed || !Visible;
    }

    static void TestBackup(string dir, Action<string, bool> check)
    {
        string root = Path.Combine(dir, "backup-" + DateTime.Now.Ticks), a = Path.Combine(root, "a"), b = Path.Combine(root, "b"), zip = Path.Combine(root, "x.zip");
        Action<string, string> put = delegate(string f, string text) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, text); };
        put(a + "\\settings.txt", "tray=on"); put(a + "\\history.txt", "2026-01-01 10:00  old\r\n2026-01-02 10:00  both\r\n"); put(a + "\\sessions\\1.txt", "s"); put(a + "\\profiles\\F9 x\\MYPROFILE", "p"); put(a + "\\profiles\\F9 x.txt", "board");
        put(a + "\\log\\2026-01-01.csv", "no"); put(a + "\\window.txt", "no"); put(a + "\\driver-backup\\x\\y.inf", "no"); put(a + "\\undervolt-last.txt", "no");
        int n = AppBackup.Save(zip, a);
        check("backup holds the user's files and nothing else: " + n, n == 5 && !File.Exists(zip + ".part"));
        put(b + "\\settings.txt", "tray=off"); put(b + "\\mine.txt", "keep"); put(b + "\\history.txt", "2026-01-02 10:00  both\r\n2026-01-03 10:00  new\r\n");
        AppBackup.Restore(AppBackup.Load(zip), b);
        check("restore puts them back and keeps the rest", File.ReadAllText(b + "\\settings.txt") == "tray=on" && File.ReadAllText(b + "\\mine.txt") == "keep" && File.ReadAllText(b + "\\profiles\\F9 x\\MYPROFILE") == "p" && File.ReadAllLines(b + "\\history.txt").Select(l => l.Substring(18)).SequenceEqual(new[] { "old", "both", "new" }));
        check("a backup cannot write outside its folder", new[] { "..\\settings.txt", "sessions/../../x.txt", "C:\\x.txt", "\\settings.txt", "sessions\\..\\x.txt", "x.exe", "sessions\\a.exe", "profiles\\a\\b\\c" }.All(x => AppBackup.Allowed(x) == null) && AppBackup.Allowed("sessions/a.txt") == "sessions\\a.txt");
        Func<string, string> says = f => { try { AppBackup.Load(f); return ""; } catch (Exception ex) { return ex.Message; } };
        put(root + "\\broken.zip", "PK not really");
        using (ZipArchive z = ZipFile.Open(root + "\\other.zip", ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("settings.txt").Open())) w.Write("x");
        check("other files are refused", says(root + "\\broken.zip").Contains("damaged") && says(root + "\\other.zip").Contains("not made by"));
        string homes = Path.Combine(dir, "homes"); Directory.CreateDirectory(homes);
        bool fresh = HomeIn(homes) == Path.Combine(homes, "VoltForge"); Directory.CreateDirectory(Path.Combine(homes, "BIOS Companion"));
        check("the folder from before the new name goes on being used", fresh && HomeIn(homes) == Path.Combine(homes, "BIOS Companion"));
        string oldZip = Path.Combine(homes, "old.zip");
        using (ZipArchive z = ZipFile.Open(oldZip, ZipArchiveMode.Create)) z.CreateEntry("BIOS Companion backup.txt");
        string said = "";
        try { AppBackup.Load(oldZip); } catch (Exception ex) { said = ex.Message; }
        check("a backup from before the new name is recognised: " + said, said == "");
        check("OneDrive folders recognised", InCloud("C:\\Users\\a\\OneDrive\\Documents\\VoltForge", new string[0]) && InCloud("D:\\Cloud\\Documents\\x", new[] { null, "D:\\Cloud" }) && !InCloud("C:\\Users\\a\\Documents\\x", new[] { "C:\\Users\\a\\OneDrive", "" }) && !InCloud("D:\\Cloudy\\x", new[] { "D:\\Cloud" }));
        put(root + "\\old\\2026-01-01.csv", "1"); put(root + "\\old\\2026-01-02.csv", "2"); put(root + "\\old\\mine.csv", "3"); put(root + "\\new\\2026-01-02.csv", "kept");
        MoveLog(root + "\\old", root + "\\new");
        check("log moved, nothing overwritten", File.ReadAllText(root + "\\new\\2026-01-01.csv") == "1" && File.ReadAllText(root + "\\new\\2026-01-02.csv") == "kept" && File.Exists(root + "\\old\\2026-01-02.csv") && File.Exists(root + "\\old\\mine.csv") && !File.Exists(root + "\\old\\2026-01-01.csv"));
    }
}
