// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Reads and writes the app's small files. Other programs, OneDrive above all, hold them now and then,
// and a PC that loses power while saving must not lose the file.
static class Disk
{
    static readonly Dictionary<string, string> waiting = new Dictionary<string, string>(); // could not be saved yet
    static readonly object gate = new object();
    static DateTime failing;
    static bool told;

    // Files worth a copy of the version before.
    static string Copy(string file) { string n = Path.GetFileName(file); return n == "settings.txt" || n == "fans.txt" ? file + ".bak" : null; }

    static bool Held(Exception ex) { return ex is IOException || ex is UnauthorizedAccessException; }

    // Null when there is no such file. IOException when something holds it, so nobody mistakes that for "nothing saved".
    public static string Read(string file)
    {
        lock (gate) { string w; if (waiting.TryGetValue(file, out w)) return w; }
        for (int i = 0; ; i++)
        {
            try
            {
                if (!File.Exists(file)) return null;
                string t = File.ReadAllText(file), copy = Copy(file);
                if (t != "" && t.IndexOf('\0') < 0) return t;
                return copy != null && File.Exists(copy) ? File.ReadAllText(copy) : t.Replace("\0", ""); // zeros are what a power loss leaves
            }
            catch (Exception ex)
            {
                if (!Held(ex)) throw;
                if (i == 4) throw new IOException(ex.Message, ex);
                Thread.Sleep(50);
            }
        }
    }

    // One word or line, for the smallest files. Then a problem only means the usual choice.
    public static string Word(string file) { try { return (Read(file) ?? "").Trim(); } catch (IOException) { return ""; } }

    public static string[] Lines(string text) { return text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None); }

    // Written next to the old file first, then swapped, so there is always a whole one.
    public static bool Try(string file, string text, int times)
    {
        for (int i = 0; i < times; i++)
        {
            if (i > 0) Thread.Sleep(40);
            string fresh = file + ".new";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                byte[] b = new UTF8Encoding(false).GetBytes(text);
                using (var s = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None)) { s.Write(b, 0, b.Length); s.Flush(true); }
                if (File.Exists(file)) File.Replace(fresh, file, Copy(file), true); else File.Move(fresh, file);
                return true;
            }
            catch (Exception ex) { if (!Held(ex)) throw; }
            try { File.Delete(fresh); } catch (Exception ex) { if (!Held(ex)) throw; }
        }
        return false;
    }

    // Saves now, or a little later when something is in the way.
    public static void Save(string file, string text)
    {
        lock (gate)
        {
            if (Try(file, text, 3)) { waiting.Remove(file); return; }
            waiting[file] = text;
            if (failing == default(DateTime)) failing = DateTime.Now;
        }
    }

    // For something that changes many times a second, such as a slider.
    public static void Soon(string file, string text) { lock (gate) waiting[file] = text; }

    // Tries again what is waiting. Says so, once, when it keeps failing.
    public static string Flush()
    {
        lock (gate)
        {
            if (waiting.Count == 0) return "";
            foreach (var w in waiting.ToArray()) if (Try(w.Key, w.Value, 1)) waiting.Remove(w.Key); else if (failing == default(DateTime)) failing = DateTime.Now;
            if (waiting.Count == 0) { failing = default(DateTime); return ""; }
            if (told || DateTime.Now - failing < TimeSpan.FromSeconds(30)) return "";
            told = true;
            return "Your choices cannot be saved: Windows does not let the app write to " + Path.GetDirectoryName(waiting.Keys.First()) + "\n\nThe app goes on and keeps trying. If you use Windows Security's ransomware protection, allow " + App.Name + ".exe under Controlled folder access.";
        }
    }

    // A restored backup must not be overwritten by something older.
    public static void Drop() { lock (gate) waiting.Clear(); }
}

partial class MainForm
{
    static readonly Dictionary<string, DateTime> oops = new Dictionary<string, DateTime>();
    static bool oopsOpen;

    // Anything unexpected is written down and told once, and the app goes on.
    static void Oops(Exception ex)
    {
        if (Testing) { caught.Add(FirstLines(ex)); return; }
        DateTime last;
        if (oops.TryGetValue(ex.Message, out last) && DateTime.Now - last < TimeSpan.FromMinutes(10)) return;
        oops[ex.Message] = DateTime.Now;
        WriteOops(ex);
        if (oopsOpen) return;
        oopsOpen = true;
        try { Dialog.Show(ActiveForm, "Something went wrong, but the app goes on.\n\n" + ex.Message + "\n\nThe details are in errors.txt in Documents\\" + FolderName + ".", false); }
        finally { oopsOpen = false; }
    }

    static void WriteOops(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(UserDir);
            string f = Path.Combine(UserDir, "errors.txt");
            if (File.Exists(f) && new FileInfo(f).Length > 200000) File.Delete(f);
            File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  version " + About.Version + "\r\n" + ex + "\r\n\r\n");
        }
        catch (Exception) { }
    }

    static void CatchAll()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e) { Oops(e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += delegate(object o, UnhandledExceptionEventArgs e) { if (e.ExceptionObject is Exception) WriteOops((Exception)e.ExceptionObject); };
    }

    // With every reading: saves what is waiting.
    static void KeepTick()
    {
        string problem = Disk.Flush();
        if (problem != "") Dialog.Show(ActiveForm, problem, false);
    }
}
