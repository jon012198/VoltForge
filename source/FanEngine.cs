// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ZenStates.Core.Hardware;
using ZenStates.Core.Hardware.Motherboard.Lpc;
using ZenStates.Core.OHWM;

// The only part of the app that sets fans. It runs as a separate small process: when the window closes, crashes
// or hangs, this one is still there to give every fan back to the BIOS and the graphics card.

interface IFanOutput
{
    void Set(string key, int percent); // throws when the hardware does not follow
    bool Restore();                    // true when everything is back as it was found
}

static class FanEngine
{
    public const int Lowest = 20, LowestCard = 30;
    public static int Floor(string key) { return key.StartsWith("gpu/") ? LowestCard : Lowest; }

    // Lines in: "set it8696e/0=45 gpu/1=60" or "end". No line for a while means the app hangs.
    public static int Run(TextReader input, TextWriter output, IFanOutput fans, int quietMs, string marker, string boot)
    {
        var lines = new BlockingCollection<string>();
        var reader = new Thread(delegate() { try { string l; while ((l = input.ReadLine()) != null) lines.Add(l); } catch (Exception) { } lines.CompleteAdding(); }) { IsBackground = true };
        reader.Start();
        bool active = false;
        string problem = "";
        Action<string> say = delegate(string s) { try { output.WriteLine(s); output.Flush(); } catch (Exception) { } }; // nobody may be listening any more
        try
        {
            while (true)
            {
                string line;
                if (!lines.TryTake(out line, active ? quietMs : Timeout.Infinite))
                {
                    if (lines.IsCompleted) break;
                    if (!GiveBack(fans, marker)) break; // tried again below
                    active = false;
                    say("quiet");
                    continue;
                }
                if (line == "end") break;
                Dictionary<string, int> want = Parse(line);
                if (want == null) continue;
                if (!active) { if (marker != "") File.WriteAllText(marker, boot); active = true; } // before the first change
                foreach (var x in want) fans.Set(x.Key, x.Value);
                say("ok");
            }
        }
        catch (Exception ex) { problem = ex.Message; }
        bool back = GiveBack(fans, marker);
        if (problem != "") say("error " + problem);
        say(back ? "back" : "stuck");
        return !back ? 3 : problem != "" ? 2 : 0;
    }

    static bool GiveBack(IFanOutput fans, string marker)
    {
        bool back = false;
        for (int i = 0; i < 5 && !back; i++)
        {
            try { back = fans.Restore(); } catch (Exception) { }
            if (!back) Thread.Sleep(200);
        }
        try { if (back && marker != "") File.Delete(marker); } catch (Exception) { }
        return back;
    }

    // Anything odd in a line makes the whole line count for nothing, and no speed can be below the lowest.
    public static Dictionary<string, int> Parse(string line)
    {
        string[] p = line.Split(' ');
        if (p.Length < 2 || p[0] != "set") return null;
        var d = new Dictionary<string, int>();
        foreach (string x in p.Skip(1))
        {
            string[] kv = x.Split('=');
            int v;
            if (kv.Length != 2 || !int.TryParse(kv[1], out v) || v < 0 || v > 100) return null;
            d[kv[0]] = Math.Max(Floor(kv[0]), v);
        }
        return d;
    }
}

// The real fans: the motherboard's chips through PawnIO, and NVIDIA cards through their own driver.
class RealFans : IFanOutput
{
    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int Init();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int GetDevice(uint i, out IntPtr d);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetFanSpeed_v2")] static extern int SetFan(IntPtr d, uint fan, uint percent);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetDefaultFanSpeed_v2")] static extern int DefaultFan(IntPtr d, uint fan);

    ISuperIO[] chips;
    IntPtr card;
    readonly HashSet<string> touched = new HashSet<string>();
    readonly Dictionary<string, int> misses = new Dictionary<string, int>();

    public static string Key(ISuperIO chip, int i) { return chip.Chip.ToString().ToLowerInvariant() + "/" + i; }

    ISuperIO Chip(string key, out int i)
    {
        if (chips == null) { HardwareLock.Open(); chips = new LpcIO(new SMBios()).SuperIO; }
        string[] p = key.Split('/');
        i = int.Parse(p[1]);
        ISuperIO c = chips.FirstOrDefault(x => x.Chip.ToString().ToLowerInvariant() == p[0]);
        if (c == null || i < 0 || i >= c.Controls.Length) throw new Exception("The motherboard has no fan control for " + key + ".");
        return c;
    }

    // The library gives up without a word when another tool is using the chip, so the turn is taken first.
    static bool Locked(Action work)
    {
        if (!Mutexes.WaitIsaBus(2000)) return false;
        try { work(); return true; }
        finally { Mutexes.ReleaseIsaBus(); }
    }

    public void Set(string key, int percent)
    {
        int i;
        if (key.StartsWith("gpu/"))
        {
            i = int.Parse(key.Substring(4));
            if (card == IntPtr.Zero && (Init() != 0 || GetDevice(0, out card) != 0)) throw new Exception("The NVIDIA driver did not answer.");
            touched.Add(key);
            int code = SetFan(card, (uint)i, (uint)percent);
            if (code != 0) throw new Exception("The graphics card did not accept the fan speed (code " + code + ").");
            return;
        }
        ISuperIO c = Chip(key, out i);
        float? now = null;
        touched.Add(key);
        bool done = Locked(delegate { c.SetControl(i, (byte)Math.Round(percent * 2.55)); c.Update(); now = c.Controls[i]; });
        // One miss can be another tool reading at the same moment. Many in a row means the board is not listening.
        int n;
        misses.TryGetValue(key, out n);
        misses[key] = n = done && now != null && Math.Abs(now.Value - percent) <= 3 ? 0 : n + 1;
        if (n >= 5) throw new Exception("The motherboard does not take the speed for one of its fans, so the app let go of all of them.");
    }

    public bool Restore()
    {
        foreach (string key in touched.ToArray())
        {
            int i;
            bool ok;
            if (key.StartsWith("gpu/")) ok = card == IntPtr.Zero || DefaultFan(card, uint.Parse(key.Substring(4))) == 0;
            else { ISuperIO c = Chip(key, out i); ok = Locked(delegate { c.SetControl(i, null); }); }
            if (ok) touched.Remove(key);
        }
        misses.Clear();
        return touched.Count == 0;
    }
}

// Writes down what it is told instead of touching a fan. Tests only.
class PretendFans : IFanOutput
{
    readonly string log;
    public PretendFans(string file) { log = file; }
    public void Set(string key, int percent) { File.AppendAllText(log, key + "=" + percent + "\n"); if (key == "bad/0") throw new Exception("refused"); }
    public bool Restore() { File.AppendAllText(log, "restored\n"); return true; }
}
