// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// A page with the readings for a phone on the same Wi-Fi. Off until it is turned on.
// It can only be looked at: there is no request that changes anything. The address has a secret part,
// and only devices on the home network get an answer.
class PhoneServer : IDisposable
{
    public const int FirstPort = 8787;
    const int Most = 16; // visitors at once
    readonly TcpListener listener;
    readonly string key;
    readonly Dictionary<string, int> wrong = new Dictionary<string, int>();
    volatile bool stop;
    int busy;
    public readonly int Port;
    public volatile string Data = "{\"rows\":[]}";

    public PhoneServer(IPAddress on, string key)
    {
        this.key = key;
        for (int port = FirstPort; ; port++)
            try { listener = new TcpListener(on, port) { ExclusiveAddressUse = true }; listener.Start(20); Port = port; break; }
            catch (SocketException) { if (port >= FirstPort + 9) throw new Exception("No free port for the phone page. Close another program and try again."); }
        new Thread(Accept) { IsBackground = true, Name = "phone" }.Start();
    }

    void Accept()
    {
        while (!stop)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); }
            catch (Exception) { if (stop) return; Thread.Sleep(200); continue; }
            if (Interlocked.Increment(ref busy) > Most) { Interlocked.Decrement(ref busy); c.Close(); continue; }
            Task.Run(delegate { try { Answer(c); } catch (Exception) { } finally { c.Close(); Interlocked.Decrement(ref busy); } });
        }
    }

    // Addresses that only exist inside a home network, and this PC itself.
    public static bool AtHome(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = new IPAddress(a.GetAddressBytes().Skip(12).ToArray());
        if (IPAddress.IsLoopback(a)) return true;
        byte[] b = a.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254));
    }

    void Answer(TcpClient c)
    {
        IPAddress who = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
        if (!AtHome(who)) return;
        c.ReceiveTimeout = c.SendTimeout = 4000;
        using (NetworkStream s = c.GetStream())
        {
            var got = new byte[4096];
            int n = 0;
            DateTime until = DateTime.Now.AddSeconds(5);
            string head = "";
            while (n < got.Length && DateTime.Now < until)
            {
                int r = s.Read(got, n, got.Length - n);
                if (r <= 0) return;
                n += r;
                head = Encoding.ASCII.GetString(got, 0, n);
                if (head.Contains("\r\n\r\n")) break;
            }
            string[] first = head.Split('\r')[0].Split(' ');
            string from = who.ToString();
            int tries;
            lock (wrong) wrong.TryGetValue(from, out tries);
            if (!head.Contains("\r\n\r\n") || first.Length != 3 || first[0] != "GET") { Send(s, "400 Bad Request", "text/plain", "No"); return; }
            if (tries > 30) { Send(s, "429 Too Many Requests", "text/plain", "Too many wrong addresses. Turn the phone page off and on again."); return; }
            if (first[1] == "/" + key + "/data") Send(s, "200 OK", "application/json", Data);
            else if (first[1] == "/" + key) Send(s, "200 OK", "text/html", Html.Replace("@KEY@", key));
            else
            {
                if (first[1] != "/favicon.ico") lock (wrong) { if (wrong.Count > 1000) wrong.Clear(); wrong[from] = tries + 1; }
                Send(s, "404 Not Found", "text/plain", "Nothing here. Check the address in the app.");
            }
        }
    }

    static void Send(Stream s, string status, string type, string text)
    {
        byte[] body = Encoding.UTF8.GetBytes(text), head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " + body.Length +
            "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'\r\nConnection: close\r\n\r\n");
        s.Write(head, 0, head.Length);
        s.Write(body, 0, body.Length);
    }

    public void Dispose() { stop = true; listener.Stop(); }

    public static string NewKey()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyz23456789"; // none that look alike
        var b = new byte[64];
        using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(b);
        return new string(b.Where(x => x < 256 / letters.Length * letters.Length).Take(8).Select(x => letters[x % letters.Length]).ToArray());
    }

    // This PC's own address on the network that leads to the internet.
    public static string Address()
    {
        foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback && x.NetworkInterfaceType != NetworkInterfaceType.Tunnel))
        {
            IPInterfaceProperties p = n.GetIPProperties();
            if (!p.GatewayAddresses.Any(x => x.Address.AddressFamily == AddressFamily.InterNetwork && !x.Address.Equals(IPAddress.Any))) continue;
            UnicastIPAddressInformation a = p.UnicastAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork && AtHome(x.Address));
            if (a != null) return a.Address.ToString();
        }
        return null;
    }

    public static string Quote(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s) if (c == '"' || c == '\\' || c < ' ' || c == '<') b.Append("\\u" + ((int)c).ToString("x4")); else b.Append(c);
        return b.Append('"').ToString();
    }

    const string Html = "<!DOCTYPE html><html lang='en'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>" + App.Name + "</title><style>" +
        "body{margin:0;background:#12101f;color:#f2f3fa;font:17px system-ui,sans-serif;padding:16px;max-width:560px;margin:auto}h1{font-size:22px;margin:4px 0 2px;color:#ff9a4d}#s{color:#a7adc9;margin:0 0 14px;font-size:15px}" +
        ".r{display:flex;justify-content:space-between;background:#1e1c30;border-radius:10px;padding:12px 14px;margin:7px 0}.r b{font-size:19px}.hot{background:#5a2430}</style>" +
        "<h1>" + App.Name + "</h1><p id='s'>Connecting...</p><div id='l'></div><script>" +
        "var s=document.getElementById('s'),l=document.getElementById('l');function go(){fetch('/@KEY@/data').then(function(r){if(!r.ok)throw 0;return r.json()}).then(function(d){s.textContent=d.say||'';l.textContent='';" +
        "d.rows.forEach(function(x){var r=document.createElement('div');r.className='r'+(x.hot?' hot':'');var n=document.createElement('span'),v=document.createElement('b');n.textContent=x.name;v.textContent=x.value;r.appendChild(n);r.appendChild(v);l.appendChild(r)})})" +
        ".catch(function(){s.textContent='No answer. Is the PC on and the app open?'}).then(function(){setTimeout(go,2000)})}go()</script></html>";
}

partial class MainForm
{
    PhoneServer phone;
    Button phoneButton;
    TextBox phoneAddress;
    Label phoneStatus;

    void PhonePart(TableLayoutPanel g)
    {
        Add(g, Heading("On your phone"), false);
        phoneButton = Btn("", delegate { Prefs.Set("phone", !Prefs.On("phone", false)); PhoneShow(); }, false);
        Setting(g, "Phone page", "Temperatures, power and fans on any phone or tablet on your own Wi-Fi. Only to look at: nothing can be changed from there.", phoneButton);
        phoneAddress = new TextBox { ReadOnly = true, Width = Ui.Z(360), BorderStyle = BorderStyle.FixedSingle, Font = Ui.F("Consolas", 12f), Margin = new Padding(3, 7, 10, 3), AccessibleName = "Address for your phone" };
        Add(g, Row(phoneAddress, Btn("Copy", delegate { if (phone == null) throw new Exception("Turn the phone page on first."); Clipboard.SetText(phoneAddress.Text); }, false), Btn("New address", delegate { if (!Ask("Make a new address? The old one stops working.")) return; Prefs.Set("phone-key", PhoneServer.NewKey()); PhoneStop(); PhoneShow(); }, false)), false);
        phoneStatus = Text_("");
        phoneStatus.Tag = "muted";
        Add(g, phoneStatus, false);
        FormClosed += delegate { PhoneStop(); };
        PhoneShow();
    }

    void PhoneStop() { if (phone != null) { phone.Dispose(); phone = null; } }

    void PhoneShow()
    {
        bool on = Prefs.On("phone", false);
        phoneStatus.Text = "Off.";
        if (!on) PhoneStop();
        else if (phone == null)
            try
            {
                string key = Prefs.Word("phone-key");
                if (key.Length != 8 || !key.All(c => char.IsLetterOrDigit(c) && c < 128)) Prefs.Set("phone-key", key = PhoneServer.NewKey());
                phone = new PhoneServer(Testing ? IPAddress.Loopback : IPAddress.Any, key); // a test never opens a door to the network
                if (lastReadings != null) phone.Data = PhoneData(lastReadings);
            }
            catch (Exception ex) { on = false; phoneStatus.Text = ex.Message; }
        phoneButton.Text = on ? "On" : "Off";
        ((ThemedButton)phoneButton).Primary = on;
        phoneButton.Invalidate();
        string at = phone == null ? null : Testing ? "127.0.0.1" : PhoneServer.Address();
        phoneAddress.Text = phone == null ? "" : at == null ? "No home network found" : "http://" + at + ":" + phone.Port + "/" + Prefs.Word("phone-key");
        if (phone != null) phoneStatus.Text = "Type this address in your phone's browser. If Windows asks about the firewall, allow private networks only. Anyone on your Wi-Fi with the address can look.";
    }

    string PhoneData(Readings r)
    {
        var l = new List<string>();
        Action<string, string, bool> add = (name, value, hot) => l.Add("{\"name\":" + PhoneServer.Quote(name) + ",\"value\":" + PhoneServer.Quote(value) + ",\"hot\":" + (hot ? "true" : "false") + "}");
        FpsNow f = Frames.Now();
        if (f != null) add("FPS", f.Average.ToString("0") + "  (slowest 1%: " + f.Low.ToString("0") + ")", false);
        foreach (Row_ x in rows)
        {
            float? v = x.Get(r);
            if (v != null && Shows("row:" + x.Name)) add(x.Name, Show(v, x), x.Warn != null && v >= x.Warn);
        }
        if (r.Pins != null && r.Pins.Length > 0) add("Highest cable pin", r.Pins.Max(x => x.Amps).ToString("0.0") + " A", r.Pins.Max(x => x.Amps) > PinPanel.Limit);
        foreach (ListViewItem i in fanList.Items) if (i.SubItems.Count > 1) add(i.Text, i.SubItems[1].Text, false);
        return "{\"say\":" + PhoneServer.Quote("Updated " + DateTime.Now.ToString("HH:mm:ss")) + ",\"rows\":[" + string.Join(",", l) + "]}";
    }

    void TestPhone(Action<string, bool> check)
    {
        Tabs.SelectedTab = overlayTab; SetTab(OverlayIndex, 1);
        Prefs.Set("phone", true);
        PhoneShow();
        phone.Data = PhoneData(new Readings { GpuTemp = 99, CpuTemp = 50 });
        string at = phoneAddress.Text;
        Func<string, string> get = delegate(string url)
        {
            string got = null;
            var t = Task.Run(delegate { try { using (var w = new WebClient { Encoding = Encoding.UTF8, Proxy = null }) got = w.DownloadString(url); } catch (WebException ex) { var h = ex.Response as HttpWebResponse; got = h == null ? "error" : ((int)h.StatusCode).ToString(); } });
            while (!t.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
            return got;
        };
        string page = get(at), data = get(at + "/data");
        check("the phone page opens: " + at.Substring(0, 21), page.Contains("<title>" + App.Name) && !page.Contains("@KEY@"));
        check("it has the readings, too hot is marked", data.Contains("\"name\":\"GPU temperature\",\"value\":\"99 °C\",\"hot\":true") && data.Contains("CPU temperature"));
        string root = at.Substring(0, at.LastIndexOf('/'));
        check("without the secret part there is nothing", get(root + "/") == "404" && get(root + "/wrongkey/data") == "404" && get(at + "/../settings.txt") == "404");
        string last = "";
        for (int i = 0; i < 32; i++) last = get(root + "/guess" + i);
        check("guessing is stopped: " + last, last == "429" && get(at) == "429");
        check("only the home network gets an answer", PhoneServer.AtHome(IPAddress.Parse("192.168.1.7")) && PhoneServer.AtHome(IPAddress.Parse("172.20.0.1")) && !PhoneServer.AtHome(IPAddress.Parse("8.8.8.8")) && !PhoneServer.AtHome(IPAddress.Parse("172.40.0.1")) && !PhoneServer.AtHome(IPAddress.Parse("2001:db8::1")));
        check("names cannot break the page", PhoneServer.Quote("a\"</script>\n") == "\"a\\u0022\\u003c/script>\\u000a\"");
        string old = Prefs.Word("phone-key");
        Prefs.Set("phone-key", PhoneServer.NewKey()); PhoneStop(); PhoneShow();
        check("a new address replaces the old", old != Prefs.Word("phone-key") && Prefs.Word("phone-key").Length == 8 && get(phoneAddress.Text).Contains(App.Name) && get(root + "/" + old) == "404");
        Prefs.Set("phone", false);
        PhoneShow();
        check("off is off", phone == null && phoneAddress.Text == "" && get(at) == "error");
    }
}
