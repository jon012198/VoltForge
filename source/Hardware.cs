// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

// What this PC is made of, so the pages can fit other hardware too.

// The things that differ between motherboard makers.
class Brand
{
    public string Name, Support, Flash;
    public Func<string, long, bool> Image; // null: this maker updates the BIOS with its own Windows program

    const long Mb = 1024 * 1024;
    static bool ChipSize(long s) { return s == 16 * Mb || s == 32 * Mb || s == 64 * Mb; }
    static bool Ext(string name, string rx) { return Regex.IsMatch(System.IO.Path.GetExtension(name), "^\\.(" + rx + ")$", RegexOptions.IgnoreCase); }

    public static readonly Brand Gigabyte = new Brand { Name = "Gigabyte", Support = "https://www.gigabyte.com/Support", Flash = "Q-Flash", Image = (n, s) => Ext(n, "F[A-Z]?\\d+[a-z]?") && ChipSize(s) };
    static readonly Brand[] Known =
    {
        Gigabyte,
        // ASUS adds a small header, so the size is not a round number.
        new Brand { Name = "ASUS", Support = "https://www.asus.com/support/", Flash = "EZ Flash", Image = (n, s) => Ext(n, "CAP") && s >= 8 * Mb && s <= 80 * Mb },
        // MSI images end in a short code with a digit in it, such as .1A0
        new Brand { Name = "MSI", Support = "https://www.msi.com/support/download", Flash = "M-Flash", Image = (n, s) => Ext(n, "(?=[A-Z]*\\d)[0-9A-Z]{2,3}") && ChipSize(s) },
        new Brand { Name = "ASRock", Support = "https://www.asrock.com/support/index.asp", Flash = "Instant Flash", Image = (n, s) => Ext(n, "ROM|\\d\\d") && ChipSize(s) },
        new Brand { Name = "Dell", Support = "https://www.dell.com/support/home" },
        new Brand { Name = "HP", Support = "https://support.hp.com/drivers" },
        new Brand { Name = "Lenovo", Support = "https://support.lenovo.com" }
    };

    public static Brand Of(string maker)
    {
        string m = maker.ToUpperInvariant();
        if (m.StartsWith("ASUS")) return Known[1];
        if (m.StartsWith("MICRO-STAR") || m.StartsWith("MSI")) return Known[2];
        if (m.StartsWith("HEWLETT")) return Known[5];
        return Known.FirstOrDefault(b => Regex.IsMatch(m, "^" + b.Name + "\\b", RegexOptions.IgnoreCase)) ??
            new Brand { Name = maker == "Unknown" ? "your PC maker" : maker, Support = "" };
    }
}

static class Pc
{
    const string Bios = "HKEY_LOCAL_MACHINE\\HARDWARE\\DESCRIPTION\\System\\BIOS";
    const string CpuKey = "HKEY_LOCAL_MACHINE\\HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0";
    static string Reg(string key, string name) { return Convert.ToString(Registry.GetValue(key, name, null) ?? "Unknown").Trim(); }

    public static readonly string Board = Reg(Bios, "BaseBoardProduct");
    public static readonly string Maker = Reg(Bios, "BaseBoardManufacturer");
    public static readonly string Cpu = Reg(CpuKey, "ProcessorNameString");
    public static readonly bool Amd = Reg(CpuKey, "VendorIdentifier") == "AuthenticAMD";
    static readonly Match Id = Regex.Match(Reg(CpuKey, "Identifier"), "Family (\\d+) Model (\\d+)");
    public static readonly int Family = Id.Success ? int.Parse(Id.Groups[1].Value) : 0, CpuModel = Id.Success ? int.Parse(Id.Groups[2].Value) : 0;
    // Curve Optimizer came with Ryzen 5000.
    public static readonly bool CurveOptimizer = Amd && Family >= 25;
    public static readonly bool Laptop = (SystemInformation.PowerStatus.BatteryChargeStatus & (BatteryChargeStatus.NoSystemBattery | BatteryChargeStatus.Unknown)) == 0;
    public static readonly Brand Brand = Brand.Of(Maker);
    // Laptops are looked up by their own name, desktops by their motherboard.
    public static readonly string Model = Laptop ? Reg(Bios, "SystemProductName") : Board;

    // Some early Ryzen chips report a temperature that is too high on purpose.
    public static float TempOffset(string cpu)
    {
        return Regex.IsMatch(cpu, "Ryzen (5 1600X|7 1[78]00X)\\b") ? 20 : cpu.Contains("Ryzen 7 2700X") ? 10 : Regex.IsMatch(cpu, "Threadripper [12]9") ? 27 : 0;
    }

    // Where the temperature of the first core chiplet is, from the Linux k10temp driver. 0 when not known.
    public static uint ChipletSensor(int family, int model)
    {
        bool old = family == 23 && model < 0xA0 || family == 25 && (model == 0x21 || model >= 0x50 && model <= 0x5F);
        bool am5 = family == 25 && model >= 0x60 && model <= 0x7F || family == 26 && model >= 0x40 && model <= 0x4F;
        return old ? 0x59954u : am5 ? 0x59B08u : 0;
    }

    public static bool Am4(string chipset) { return Regex.IsMatch(chipset, "^(A320|B350|X370|B450|X470|A520|B550|X570)"); }

    // The support page for one exact model, for makers whose addresses follow a pattern. Otherwise their front page.
    public static string SupportLink(string brand, string model, bool amd)
    {
        string name = Regex.Replace(model, "\\s*\\(.*?\\)", "").Trim();
        if (name == "" || name == "Unknown") return Brand.Support;
        if (brand == "ASUS") return "https://www.asus.com/supportonly/" + Uri.EscapeDataString(name.ToLowerInvariant()) + "/helpdesk_download/";
        if (brand == "MSI" && !Laptop) return "https://www.msi.com/Motherboard/" + Uri.EscapeDataString(Regex.Replace(name, "\\s+", "-")) + "/support";
        if (brand == "ASRock") return "https://www.asrock.com/mb/" + (amd ? "AMD" : "Intel") + "/" + Uri.EscapeDataString(name) + "/index.asp";
        return Brand.Support;
    }

    // Why the CPU cannot be undervolted here, or "" when it can: Ryzen 5000 (AM4), 7000 and 9000 (AM5) desktop chips.
    // The exact chip is checked again when connecting.
    public static string UndervoltProblem(string cpu)
    {
        if (Regex.IsMatch(cpu, "Ryzen [3579] (PRO )?(5\\d[05]0(X3D|XT|X|F|G|GE|GT)?|[79]\\d[05]0(X3D2?|XT|X|F)?)(?![\\w])")) return "";
        return "This app cannot undervolt the " + cpu + " from Windows. " +
            (Regex.IsMatch(cpu, "Ryzen \\d (PRO )?[1-4]\\d{3}") ? "Curve Optimizer only exists from Ryzen 5000 on. The CPU modes page still works." : cpu.Contains("AMD") ? "If the BIOS has Curve Optimizer, use that instead." : "If the BIOS allows it, look for a voltage offset there.");
    }

    // Graphics that are part of the processor, as opposed to a card.
    public static bool BuiltInGraphics(string name)
    {
        return !name.Contains("NVIDIA") && !Regex.IsMatch(name, "Radeon.*\\b(RX|VII|Pro)\\b|Arc.*\\b[AB]\\d{3}");
    }
}
