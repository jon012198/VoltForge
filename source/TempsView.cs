// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// Which readings the Temps page shows right now. It sits on top of the choice in Customize and never changes it,
// so "Usual readings" always brings everything back. Alerts, lowest and highest go on for hidden readings.
partial class MainForm
{
    const string Cable = "GPU power cable";
    static readonly string[] TempsViews = { "Usual readings", "Main ones", "Only temperatures", "My pick" };
    static readonly string[] TempsMain = { "CPU temperature", "GPU temperature", "GPU memory", "Water", "CPU power", "GPU power", Cable };
    ComboBox tempsPick;
    FlowLayoutPanel tempsShow;
    bool tempsFilling;

    static int TempsView { get { return Prefs.Number("temps-view", 0, new[] { 0, 1, 2, 3 }); } }

    // Null means: the way it was chosen in Customize.
    HashSet<string> TempsSet()
    {
        int v = TempsView;
        if (v == 0) return null;
        var s = new HashSet<string>(v == 1 ? TempsMain : v == 2 ? rows.Where(r => r.Unit == " °C").Select(r => r.Name) : Prefs.Word("temps-pick").Split('|'));
        return rows.Any(r => s.Contains(r.Name)) ? s : null;
    }

    bool InTemps(string name) { HashSet<string> s = TempsSet(); return s == null || s.Contains(name); }

    // What is on the page now, by name.
    HashSet<string> TempsNow()
    {
        var s = new HashSet<string>(temps.Items.Cast<ListViewItem>().Select(i => i.Text));
        if (InTemps(Cable)) s.Add(Cable);
        return s;
    }

    void SetTempsView(int view)
    {
        if (TempsView != view) Prefs.Set("temps-view", view.ToString());
        ApplyLooks();
    }

    void SavePick(HashSet<string> names)
    {
        if (!rows.Any(r => names.Contains(r.Name))) throw new Exception("Keep at least one reading.");
        Prefs.Set("temps-pick", string.Join("|", rows.Select(r => r.Name).Concat(new[] { Cable }).Where(names.Contains)));
        SetTempsView(3);
    }

    string[] PickedRows()
    {
        string[] p = temps.SelectedItems.Cast<ListViewItem>().Select(i => i.Text).ToArray();
        if (p.Length == 0) throw new Exception("Click a reading in the list first. Hold Ctrl to choose more than one.");
        return p;
    }

    void OnlySelected() { SavePick(new HashSet<string>(PickedRows())); temps.SelectedItems.Clear(); }
    void HideSelected() { string[] p = PickedRows(); HashSet<string> s = TempsNow(); s.ExceptWith(p); SavePick(s); }
    void ToggleReading(string name) { HashSet<string> s = TempsNow(); if (!s.Remove(name)) s.Add(name); SavePick(s); }

    void TempsShowRow(TableLayoutPanel g)
    {
        Label t = Text_("Show:");
        t.Margin = new Padding(3, 11, 3, 3);
        tempsPick = Pick("Which readings to show", TempsViews, TempsView, delegate(int i)
        {
            if (tempsFilling) return;
            if (i == 3 && Prefs.Word("temps-pick") == "") SavePick(TempsNow()); else SetTempsView(i);
        });
        tempsPick.Width = Ui.Z(190);
        tempsPick.Margin = new Padding(3, 8, 10, 3);
        ContextMenuStrip menu = PickMenu();
        Button pick = null;
        pick = Btn("Pick readings", delegate { FillPick(menu); menu.Show(pick, new Point(0, pick.Height)); }, false);
        Button only = Btn("Show only selected", OnlySelected, false), hide = Btn("Hide selected", HideSelected, false);
        tips.SetToolTip(only, "Click a reading in the list, or several with Ctrl. Everything else goes until you choose Usual readings again.");
        tips.SetToolTip(hide, "You can also right-click a reading. Heat alerts go on for what is hidden.");
        Add(g, tempsShow = Row(t, tempsPick, pick, only, hide), false);

        ContextMenuStrip right = DarkStrip();
        right.Items.Add("Show only this", null, Guard(OnlySelected));
        right.Items.Add("Hide", null, Guard(HideSelected));
        right.Items.Add("Back to the usual readings", null, Guard(delegate { SetTempsView(0); }));
        right.Items.Add("Show its graph", null, Guard(OpenGraph));
        right.Opening += delegate(object o, System.ComponentModel.CancelEventArgs e)
        {
            int n = temps.SelectedItems.Count;
            right.Items[0].Text = n > 1 ? "Show only these " + n : "Show only this";
            right.Items[0].Visible = right.Items[1].Visible = n > 0;
            right.Items[2].Visible = TempsView != 0;
            right.Items[3].Visible = n == 1;
            e.Cancel = n == 0 && TempsView == 0;
        };
        temps.ContextMenuStrip = right;
        foreach (var x in new Dictionary<Control, string> { { cpuTile, "CPU temperature" }, { gpuTile, "GPU temperature" }, { waterTile, "Water" }, { tempsPins, Cable } })
        {
            string name = x.Value;
            ContextMenuStrip m = DarkStrip();
            m.Items.Add("Hide", null, Guard(delegate { ToggleReading(name); }));
            m.Items.Add("Back to the usual readings", null, Guard(delegate { SetTempsView(0); }));
            x.Key.ContextMenuStrip = m;
        }
    }

    EventHandler Guard(Action a) { return delegate { try { a(); } catch (Exception ex) { Dialog.Show(this, ex.Message, false); } }; }

    static ContextMenuStrip DarkStrip()
    {
        return new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkMenu()), BackColor = Theme.Field, ForeColor = Theme.Text, ShowImageMargin = false, Font = Ui.F("Segoe UI", 9.5f) };
    }

    // A list with ticks that stays open while you choose.
    ContextMenuStrip PickMenu()
    {
        ContextMenuStrip m = DarkStrip();
        m.Closing += delegate(object o, ToolStripDropDownClosingEventArgs e) { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && !(m.Tag is string)) e.Cancel = true; };
        m.ItemClicked += delegate(object o, ToolStripItemClickedEventArgs e)
        {
            string name = e.ClickedItem.Name;
            if (name == "more") { m.Tag = "close"; m.Close(); OpenLooks(RowsGroup); return; }
            try { ToggleReading(name); } catch (Exception) { System.Media.SystemSounds.Beep.Play(); } // the last one stays
            MarkPick(m);
        };
        return m;
    }

    void FillPick(ContextMenuStrip m)
    {
        m.Tag = null;
        m.Items.Clear();
        foreach (Row_ r in rows) m.Items.Add(new ToolStripMenuItem { Name = r.Name, Tag = r.Name });
        if (lastReadings != null && lastReadings.HasPins) m.Items.Add(new ToolStripMenuItem { Name = Cable, Tag = Cable });
        m.Items.Add(new ToolStripMenuItem { Name = "more", Text = "       More in Customize..." });
        MarkPick(m);
    }

    void MarkPick(ContextMenuStrip m)
    {
        HashSet<string> on = TempsNow();
        foreach (ToolStripMenuItem i in m.Items)
            if (i.Tag != null) { bool yes = on.Contains(i.Name); i.Text = (yes ? "\u2713   " : "       ") + i.Name; i.AccessibleName = i.Name + (yes ? ", shown" : ", hidden"); }
    }

    // Called by ApplyLooks.
    void ShowTempsPick()
    {
        tempsFilling = true;
        if (tempsPick.SelectedIndex != TempsView) tempsPick.SelectedIndex = TempsView;
        tempsFilling = false;
        tempsPins.Visible = lastReadings != null && lastReadings.HasPins && InTemps(Cable);
    }

    void TestTempsView(string dir, Action<string, bool> check)
    {
        int before = Tabs.SelectedIndex;
        UseView("usual");
        Tabs.SelectedIndex = 1;
        Func<string> shown = () => string.Join("|", temps.Items.Cast<ListViewItem>().Select(i => i.Text));
        string usual = shown();
        temps.SelectedItems.Clear();
        rows.First(r => r.Name == "GPU temperature").Item.Selected = true;
        rows.First(r => r.Name == "GPU power").Item.Selected = true;
        OnlySelected();
        check("only the chosen readings show: " + shown(), shown() == "GPU temperature|GPU power" && tempsPick.SelectedIndex == 3 && tempsTop.Controls.Count == 1 && Prefs.Word("view") == "");
        Shot(this, Path.Combine(dir, "temps-only.png"));
        Prefs.Forget(); ApplyLooks();
        check("and that is remembered", shown() == "GPU temperature|GPU power");
        ToggleReading("CPU load");
        check("one more by its tick, in the usual order", shown() == "GPU temperature|CPU load|GPU power" || shown() == "CPU load|GPU temperature|GPU power" || shown().Split('|').Length == 3);
        temps.SelectedItems.Clear(); rows.First(r => r.Name == "CPU load").Item.Selected = true; HideSelected(); ToggleReading("GPU power");
        bool kept = false; try { ToggleReading("GPU temperature"); } catch (Exception) { kept = true; }
        check("hiding goes one by one, and one always stays", kept && shown() == "GPU temperature");
        ShowTemps(new Readings { CpuTemp = CpuLimit + 3, GpuTemp = 50 });
        check("a hidden reading still says when it is too hot", tempsNote.Text.StartsWith("Too high:") || !rows.Any(r => r.Name == "CPU temperature"));
        tempsPick.SelectedIndex = 2;
        check("only temperatures", rows.Where(r => r.Item.ListView == temps).All(r => r.Unit == " °C") && temps.Items.Count > 2);
        tempsPick.SelectedIndex = 1;
        check("main ones: " + shown(), temps.Items.Count <= 6 && shown().Contains("GPU temperature"));
        Shot(this, Path.Combine(dir, "temps-main.png"));
        tempsPick.SelectedIndex = 3;
        check("my pick is still there", shown() == "GPU temperature");
        SetLook("row:GPU voltage", false);
        check("a choice in Customize shows at once", TempsView == 0 && !shown().Contains("GPU voltage") && tempsPick.SelectedIndex == 0);
        UseView("usual");
        check("the usual readings come back", shown() == usual && tempsTop.Controls.Count == 3);
        using (ContextMenuStrip m = PickMenu()) { FillPick(m); check("the tick list has every reading", m.Items.Count >= rows.Count + 1 && m.Items.Cast<ToolStripItem>().Count(i => i.Text.StartsWith("\u2713")) >= temps.Items.Count); }
        Tabs.SelectedIndex = before;
    }
}
