// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

// Newer drivers from the companies that made the parts, rather than from the motherboard's page.
// Only two places are asked, both official: Microsoft's catalog, where makers publish signed drivers, and NVIDIA.
// They are sent the part numbers of the hardware and nothing else.

class PartDriver
{
    public string Name, Maker, Id, Class, Newest = "", Note = "", Page = "";
    public Version Have;
    public DateTime Date;
    public CatalogDriver Update; // set when the app can install it
    public bool Newer;
}

static class MakerPages
{
    // Official download pages, by the name of the company in the driver.
    static readonly string[,] Known =
    {
        { "Advanced Micro Devices|^AMD", "AMD", "https://www.amd.com/en/support/download/drivers.html" },
        { "NVIDIA", "NVIDIA", "https://www.nvidia.com/en-us/drivers/" },
        { "Intel", "Intel", "https://www.intel.com/content/www/us/en/support/detect.html" },
        { "Realtek", "Realtek", "https://www.realtek.com/Download/Index?cate_id=194&menu_id=297" },
        { "Universal Audio", "Universal Audio", "https://www.uaudio.com/downloads" },
        { "Elgato|Corsair", "Elgato and Corsair", "https://www.elgato.com/us/en/s/downloads" }
    };

    static int Find(string provider)
    {
        for (int i = 0; i < Known.GetLength(0); i++) if (Regex.IsMatch(provider, Known[i, 0], RegexOptions.IgnoreCase)) return i;
        return -1;
    }

    public static string Name(string provider) { int i = Find(provider); return i < 0 ? provider : Known[i, 1]; }
    public static string Url(string provider) { int i = Find(provider); return i < 0 ? "" : Known[i, 2]; }
}

static class PartDrivers
{
    static readonly string[] Classes = { "NET", "MEDIA", "BLUETOOTH", "DISPLAY", "SYSTEM", "USB" }; // never storage or firmware

    // What is installed now. Parts that use Windows' own driver are left out: Windows looks after those.
    public static List<PartDriver> Installed()
    {
        var list = new List<PartDriver>();
        foreach (var d in Sys.Wmi("root\\cimv2", "SELECT DeviceName, DriverProviderName, DriverVersion, DriverDate, DeviceClass, HardWareID FROM Win32_PnPSignedDriver"))
        {
            string provider = Convert.ToString(d["DriverProviderName"]), id = Convert.ToString(d["HardWareID"]), type = Convert.ToString(d["DeviceClass"]).ToUpperInvariant(), date = Convert.ToString(d["DriverDate"]);
            Version v;
            if (provider == "" || provider == "Microsoft" || !Classes.Contains(type) || !Version.TryParse(Convert.ToString(d["DriverVersion"]), out v)) continue;
            var p = new PartDriver { Name = Convert.ToString(d["DeviceName"]), Maker = MakerPages.Name(provider), Page = MakerPages.Url(provider), Class = type, Have = v, Id = Regex.Replace(id, "&REV_.*$", "", RegexOptions.IgnoreCase) };
            if (date.Length >= 8) DateTime.TryParseExact(date.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out p.Date);
            list.Add(p);
        }
        return Tidy(list);
    }

    // One row per part. All of AMD's or Intel's chipset pieces come in one package, so they are one row too.
    public static List<PartDriver> Tidy(List<PartDriver> all)
    {
        var list = all.Where(x => x.Class != "SYSTEM").GroupBy(x => x.Id).Select(g => g.First()).ToList();
        foreach (var g in all.Where(x => x.Class == "SYSTEM" && (x.Maker == "AMD" || x.Maker == "Intel")).GroupBy(x => x.Maker))
        {
            PartDriver newest = g.OrderByDescending(x => x.Date).First();
            list.Insert(0, new PartDriver { Name = g.Key + " chipset", Maker = g.Key, Page = newest.Page, Class = "CHIPSET", Id = "", Date = newest.Date, Have = null });
        }
        return list;
    }

    // Fills in what is newest. Never throws: a part that cannot be checked says so.
    public static void Check(PartDriver p)
    {
        try
        {
            if (p.Class == "DISPLAY" && p.Maker == "NVIDIA") { Nvidia.Check(p); return; }
            if (p.Class == "CHIPSET" || p.Class == "DISPLAY") { p.Newest = "See " + p.Maker + "'s page"; p.Note = "Its page finds the right one"; return; }
            CatalogDriver d = Regex.IsMatch(p.Id, "^(PCI|USB|HDAUDIO)\\\\") ? Catalog.Search(p.Id) : null;
            if (d == null || d.Version == null) { p.Newest = "Not listed"; p.Note = p.Page == "" ? "See the maker's own site" : "See " + p.Maker + "'s page"; return; }
            p.Newest = d.Version.ToString();
            p.Newer = d.Version > p.Have && d.Date > p.Date;
            if (p.Newer) p.Update = d;
            p.Note = p.Newer ? "From Microsoft, made by " + p.Maker : "You have the newest";
            if (!p.Newer && d.Version != p.Have) p.Newest = "Yours is newer";
        }
        catch (Exception ex) { p.Newest = "Could not check"; p.Note = ex.Message; }
    }
}

// The same lookup the driver page on nvidia.com uses.
static class Nvidia
{
    // Windows writes 617.42 as 32.0.16.1742.
    public static Version Friendly(Version v)
    {
        string s = v.Build.ToString() + v.Revision.ToString("0000");
        return s.Length < 5 ? new Version(0, 0) : new Version(int.Parse(s.Substring(s.Length - 5, 3)), int.Parse(s.Substring(s.Length - 2)));
    }

    static string Ask(string url)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var w = new WebClient { Encoding = Encoding.UTF8 }) return w.DownloadString(url);
    }

    static List<XmlElement> Lookup(string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml(xml.Substring(xml.IndexOf('<')));
        return doc.GetElementsByTagName("LookupValue").Cast<XmlElement>().ToList();
    }

    // Returns series and card numbers. Some names exist for desktops and for laptops, so the series decides.
    public static string[] Numbers(string cards, string series, string name, bool laptop)
    {
        Func<string, string> bare = s => Regex.Replace(s, "^NVIDIA ", "").Trim();
        var mobile = new HashSet<string>(Lookup(series).Where(x => x["Name"].InnerText.Contains("Notebook")).Select(x => x["Value"].InnerText));
        var hits = Lookup(cards).Where(x => bare(x["Name"].InnerText) == bare(name)).ToList();
        XmlElement hit = hits.FirstOrDefault(x => mobile.Contains(x.GetAttribute("ParentID")) == laptop) ?? hits.FirstOrDefault();
        return hit == null ? null : new[] { hit.GetAttribute("ParentID"), hit["Value"].InnerText };
    }

    static string Value(string json, string key) { return Uri.UnescapeDataString(Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value); }

    public static void Check(PartDriver p)
    {
        const string site = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=";
        string[] n = Numbers(Ask(site + "3"), Ask(site + "2"), p.Name, Pc.Laptop);
        Version have = Friendly(p.Have), newest;
        if (n == null) { p.Newest = "Not listed"; p.Note = "See NVIDIA's page"; return; }
        string json = Ask("https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psfid=" + n[0] + "&pfid=" + n[1] +
            "&osID=" + (Environment.OSVersion.Version.Build >= 22000 ? "135" : "57") + "&languageCode=1033&isWHQL=1&dch=1&sort1=0&numberOfResults=1");
        if (!Version.TryParse(Value(json, "Version"), out newest)) throw new Exception("NVIDIA did not answer as expected.");
        Uri page;
        if (Uri.TryCreate(Value(json, "DetailsURL"), UriKind.Absolute, out page) && page.Scheme == "https" && page.Host == "www.nvidia.com") p.Page = page.ToString();
        p.Newest = newest.ToString();
        p.Newer = newest > have;
        p.Note = p.Newer ? "Get it from NVIDIA's page, " + Value(json, "DownloadURLFileSize") : "You have the newest";
    }
}

partial class MainForm
{
    TabPage updatesTab;
    ListView parts = new ListView();
    Label partsStatus;
    bool partsBusy;

    TabPage UpdatesPage()
    {
        TableLayoutPanel g;
        TabPage p = Page("Driver updates", out g);
        Add(g, Heading("Newer drivers from the makers"), false);
        partsStatus = Text_("Choose Check for updates. It asks Microsoft and NVIDIA, and sends only the part numbers of your hardware.");
        partsStatus.Tag = "accent";
        Add(g, partsStatus, false);
        parts.View = View.Details;
        parts.FullRowSelect = true;
        parts.MultiSelect = false;
        parts.HideSelection = false;
        parts.CheckBoxes = true;
        parts.ShowItemToolTips = true;
        parts.BorderStyle = BorderStyle.FixedSingle;
        parts.Columns.Add("Part", Ui.Z(400));
        parts.Columns.Add("You have", Ui.Z(170));
        parts.Columns.Add("Newest", Ui.Z(180));
        parts.Columns.Add("What to do", Ui.Z(320));
        // Only rows the app can install may be ticked.
        parts.ItemCheck += delegate(object o, ItemCheckEventArgs e) { var x = parts.Items[e.Index].Tag2(); if (x == null || x.Update == null) e.NewValue = CheckState.Unchecked; };
        parts.DoubleClick += delegate { try { OpenPart(); } catch (Exception ex) { Dialog.Show(this, ex.Message, false); } };
        Add(g, parts, true);
        Button install = Btn("Install ticked", InstallParts, false);
        driverButtons.Add(install);
        Add(g, Row(Btn("Check for updates", CheckParts, true), install, Btn("Open the maker's page", OpenPart, false)), false);
        Add(g, Heading("Your " + (Pc.Laptop ? "PC" : "motherboard") + ": " + Pc.Brand.Name + " " + Pc.Model), false);
        Add(g, Text_("Its support page has the BIOS, the manual, and drivers picked for this exact model. If a maker's driver gives trouble, use the one from here."), false);
        Add(g, Row(Btn("Support and downloads", delegate { OpenMaker("#support-dl-driver"); }, false)), false);
        return p;
    }

    async void CheckParts()
    {
        if (partsBusy) return;
        partsBusy = true;
        partsStatus.Text = "Checking...";
        try
        {
            List<PartDriver> found = await Task.Run(delegate
            {
                List<PartDriver> l = PartDrivers.Installed();
                Parallel.ForEach(l, new ParallelOptions { MaxDegreeOfParallelism = 3 }, x => PartDrivers.Check(x));
                return l;
            });
            if (!IsDisposed) ShowParts(found);
        }
        catch (Exception ex) { if (!IsDisposed) partsStatus.Text = ex.Message; }
        finally { partsBusy = false; }
    }

    void ShowParts(List<PartDriver> found)
    {
        parts.BeginUpdate();
        parts.Items.Clear();
        foreach (PartDriver p in found.OrderByDescending(x => x.Newer))
        {
            string have = p.Have == null ? p.Date.ToString("yyyy-MM-dd") : p.Maker == "NVIDIA" && p.Class == "DISPLAY" ? Nvidia.Friendly(p.Have).ToString() : p.Have.ToString();
            var i = new PartRow(new[] { p.Name, have, p.Newest, p.Note }) { Part = p, ToolTipText = p.Name + "\n" + p.Note };
            if (p.Newer) i.Tag = "warn";
            Theme.Paint(i);
            parts.Items.Add(i);
            i.Checked = p.Update != null;
        }
        parts.EndUpdate();
        Theme.FillLast(parts);
        int n = found.Count(x => x.Newer), failed = found.Count(x => x.Newest == "Could not check");
        partsStatus.Text = (n == 0 ? "No newer drivers found." : n == 1 ? "1 newer driver found." : n + " newer drivers found.") +
            (failed > 0 ? " " + failed + " could not be checked. Is the internet connection working?" : " If everything works well, there is no need to update.");
    }

    void InstallParts()
    {
        var pick = parts.CheckedItems.Cast<ListViewItem>().Select(i => i.Tag2()).Where(x => x != null && x.Update != null).ToList();
        if (pick.Count == 0) throw new Exception("Nothing is ticked. Rows without an update here are done from the maker's page: select one, then choose Open the maker's page.");
        InstallFromCatalog(pick.Select(x => x.Id).ToArray(), partsStatus);
    }

    void OpenPart()
    {
        PartDriver p = parts.SelectedItems.Count == 0 ? null : parts.SelectedItems[0].Tag2();
        if (p == null) throw new Exception("Select a part in the list first.");
        if (p.Page != "") Open(p.Page);
        else if (Ask("The app does not know " + p.Maker + "'s download page. Open the support page for your " + (Pc.Laptop ? "PC" : "motherboard") + " instead?")) OpenMaker("#support-dl-driver");
    }

    static void TestAm4(Action<string, bool> check)
    {
        Func<uint, uint, uint, Func<uint, uint>> vermeer = (down, c0, c1) => a => a == 0x5D218 ? 0u : a == 0x5D21C ? down : a == 0x30081D98 ? c0 : a == 0x32081D98 ? c1 : 0xFFFFFFFF;
        Func<uint[], string> show = m => m == null ? "refused" : string.Join(" ", m.Select(x => (x >> 28) + "." + ((x >> 20) & 15)));
        Func<string, string, Func<uint, uint>, int, bool> map = (want, code, read, cores) => show(CpuLink.CoreMap(code, read, cores)) == want;
        check("Ryzen 5 5600X: gaps in the core numbers skipped", map("0.0 0.1 0.3 0.4 0.6 0.7", "Vermeer", vermeer(0xFE, 0x24, 0), 6));
        check("Ryzen 7 5800X3D: eight cores", map("0.0 0.1 0.2 0.3 0.4 0.5 0.6 0.7", "Vermeer", vermeer(0xFE, 0, 0), 8));
        check("eight cores on the second chiplet", map("1.0 1.1 1.2 1.3 1.4 1.5 1.6 1.7", "Vermeer", vermeer(0xFD, 0, 0), 8));
        check("Ryzen 9 5900X: two chiplets of six", map("0.2 0.3 0.4 0.5 0.6 0.7 1.0 1.1 1.2 1.3 1.4 1.5", "Vermeer", vermeer(0xFC, 0x03, 0xC0), 12));
        check("Ryzen 3 5300G: real chip value", map("0.0 0.2 0.3 0.6", "Cezanne", a => a == 0x5D448 ? 0x002D9470 : 0xFFFFFFFF, 4));
        check("Ryzen 9 7950X: real chiplet value", map("0.0 0.1 0.2 0.3 0.4 0.5 0.6 0.7 1.0 1.1 1.2 1.3 1.4 1.5 1.6 1.7", "Raphael", a => a == 0x5D3BC ? 0x00E97051 : 0u, 16));
        check("core count that does not match is refused", map("refused", "Vermeer", vermeer(0xFE, 0x24, 0), 8) && map("refused", "Vermeer", a => 0xFFFFFFFF, 6) && map("refused", "Matisse", a => 0u, 8));
        check("Ryzen 9 command reaches the second chiplet", CpuLink.Encode(CpuLink.Mask(1, 5), -10) == 0x1050FFF6);
        check("older Ryzen temperatures corrected", Pc.TempOffset("AMD Ryzen 7 2700X Eight-Core Processor") == 10 && Pc.TempOffset("AMD Ryzen 5 1600X Six-Core Processor") == 20 && Pc.TempOffset("AMD Ryzen 5 3600 6-Core Processor") == 0);
        check("chiplet sensor per generation", Pc.ChipletSensor(25, 33) == 0x59954 && Pc.ChipletSensor(23, 113) == 0x59954 && Pc.ChipletSensor(26, 68) == 0x59B08 && Pc.ChipletSensor(25, 97) == 0x59B08 && Pc.ChipletSensor(6, 1) == 0);
        check("AM4 boards recognised", Pc.Am4("B450") && Pc.Am4("X570") && !Pc.Am4("X870") && !Pc.Am4(""));
        check("support links", Pc.SupportLink("MSI", "MAG B550 TOMAHAWK (MS-7C91)", true) == "https://www.msi.com/Motherboard/MAG-B550-TOMAHAWK/support" && Pc.SupportLink("ASUS", "ROG STRIX B550-F GAMING", true) == "https://www.asus.com/supportonly/rog%20strix%20b550-f%20gaming/helpdesk_download/"
            && Pc.SupportLink("ASRock", "B550 Steel Legend", true) == "https://www.asrock.com/mb/AMD/B550%20Steel%20Legend/index.asp");
        check("NVIDIA version read", Nvidia.Friendly(new Version("32.0.16.1742")).ToString() == "617.42" && Nvidia.Friendly(new Version("31.0.15.3623")).ToString() == "536.23");
        const string cards = "<L><LookupValue ParentID=\"107\"><Name>GeForce RTX 2070</Name><Value>880</Value></LookupValue><LookupValue ParentID=\"111\"><Name>GeForce RTX 2070</Name><Value>889</Value></LookupValue></L>";
        const string series = "<L><LookupValue><Name>RTX 20</Name><Value>107</Value></LookupValue><LookupValue><Name>RTX 20 (Notebooks)</Name><Value>111</Value></LookupValue></L>";
        check("desktop and laptop cards told apart", Nvidia.Numbers(cards, series, "NVIDIA GeForce RTX 2070", false)[1] == "880" && Nvidia.Numbers(cards, series, "NVIDIA GeForce RTX 2070", true)[1] == "889" && Nvidia.Numbers(cards, series, "NVIDIA X", false) == null);
        check("Windows cores found: " + CoreCheck.CoreMasks().Length, CoreCheck.CoreMasks().Length == Convert.ToInt32(Sys.Str(Sys.Wmi("root\\cimv2", "SELECT NumberOfCores FROM Win32_Processor"), "NumberOfCores")));
    }

    // Looks only, installs nothing: --probe-updates <file>
    static int ProbeUpdates(string file)
    {
        List<PartDriver> l = PartDrivers.Installed();
        Parallel.ForEach(l, new ParallelOptions { MaxDegreeOfParallelism = 3 }, x => PartDrivers.Check(x));
        File.WriteAllLines(file, l.Select(x => x.Name + " | " + x.Maker + " | " + x.Have + " | " + x.Newest + " | newer " + x.Newer + " | " + x.Note + " | " + x.Page + " | " + (x.Update == null ? "" : x.Update.Title)));
        return 0;
    }
}

class PartRow : ListViewItem
{
    public PartDriver Part;
    public PartRow(string[] text) : base(text) { }
}

static class PartRows
{
    public static PartDriver Tag2(this ListViewItem i) { var r = i as PartRow; return r == null ? null : r.Part; }
}
