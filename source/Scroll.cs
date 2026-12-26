// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The grid of a page. Lists and graphs stretch to fill the window, but never below a useful height:
// when the window is too small for that, the page scrolls.
// Measuring text is slow and a page asks for the same sizes many times, so each answer is kept.
class TextLabel : Label
{
    readonly Dictionary<Size, Size> sizes = new Dictionary<Size, Size>();
    public override Size GetPreferredSize(Size room)
    {
        Size s;
        if (sizes.TryGetValue(room, out s)) return s;
        if (sizes.Count > 50) sizes.Clear();
        return sizes[room] = base.GetPreferredSize(room);
    }
    protected override void OnTextChanged(EventArgs e) { sizes.Clear(); base.OnTextChanged(e); }
    protected override void OnFontChanged(EventArgs e) { sizes.Clear(); base.OnFontChanged(e); }
    protected override void OnPaddingChanged(EventArgs e) { sizes.Clear(); base.OnPaddingChanged(e); }
}

class PageGrid : TableLayoutPanel
{
    bool measuring;

    public PageGrid() { AutoScroll = true; }

    static int Least(Control c)
    {
        if (!c.Visible || c is Label) return 0; // an empty label only takes up what is left over
        int usual = c is ListView || c is ListBox || c is TextBoxBase ? Ui.S(140) : Ui.S(190);
        return Math.Max(c.MinimumSize.Height, usual) + c.Margin.Vertical;
    }

    // The height a control asks for itself, whatever it was stretched to.
    static int Own(Control c) { return !c.Visible ? 0 : c.AutoSize ? c.GetPreferredSize(new Size(c.Width, 0)).Height : c.Dock == DockStyle.Fill ? c.MinimumSize.Height : c.Height; }

    // What the page needs with every row readable.
    public int Needed()
    {
        int[] tall = GetRowHeights();
        float share = 0, stretch = 0;
        int need = Padding.Vertical;
        for (int i = 0; i < tall.Length && i < RowStyles.Count; i++)
        {
            Control c = GetControlFromPosition(0, i);
            if (RowStyles[i].SizeType == SizeType.Absolute) continue; // hidden by the user; as the last row it may get what is left over
            if (RowStyles[i].SizeType == SizeType.Percent)
            {
                share += RowStyles[i].Height;
                if (c != null && RowStyles[i].Height > 0) stretch = Math.Max(stretch, Least(c) / RowStyles[i].Height);
            }
            else if (i == tall.Length - 1 && share == 0 && c != null) need += Own(c) + c.Margin.Vertical; // the last row also gets what is left over
            else need += tall[i];
        }
        return need + (int)Math.Ceiling(stretch * share);
    }

    // Scrolling is only on while the page does not fit. Windows Forms also counts what a stretched list covers now,
    // so a page that was long once would otherwise stay long: switching it off and on again starts from scratch.
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (measuring) return;
        measuring = true;
        try
        {
            // The scroll bar makes the page narrower, which can wrap more text, so it is measured again after a change.
            for (int i = 0; i < 6; i++)
            {
                int need = Needed(), at = -AutoScrollPosition.Y;
                bool scroll = need > ClientSize.Height;
                if (AutoScroll == scroll && (!scroll || (AutoScrollMinSize.Height == need && DisplayRectangle.Height <= need))) break;
                if (AutoScroll) { AutoScroll = false; base.OnLayout(e); } // Windows Forms skips a layout that is asked for during another one
                if (!scroll) continue;
                AutoScroll = true; // the next line does this too, but not when the size is the same as last time
                AutoScrollMinSize = new Size(0, need);
                base.OnLayout(e);
                if (at > 0) AutoScrollPosition = new Point(0, at);
            }
        }
        finally { measuring = false; }
    }

    // A page that is not open cannot be measured, so that happens when it opens.
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) PerformLayout();
    }
    // Windows Forms jumps to whatever is clicked. That is only wanted for the Tab key.
    protected override Point ScrollToControl(Control c)
    {
        return MouseButtons != MouseButtons.None || c.Height > ClientSize.Height ? DisplayRectangle.Location : base.ScrollToControl(c);
    }

    // Rows the user hides are taken off the page and kept here. Their own Visible stays free for the rest of the app.
    class Away { public int Row; public SizeType Type; public float Height; }
    readonly Dictionary<Control, Away> away = new Dictionary<Control, Away>();

    public void ShowRows(Control[] parts, bool on)
    {
        if (parts.All(c => away.ContainsKey(c) != on)) return;
        SuspendLayout();
        foreach (Control c in parts)
        {
            Away a;
            if (!on && !away.ContainsKey(c))
            {
                RowStyle s = RowStyles[GetRow(c)];
                away[c] = new Away { Row = GetRow(c), Type = s.SizeType, Height = s.Height };
                Controls.Remove(c);
                s.SizeType = SizeType.Absolute;
                s.Height = 0;
            }
            else if (on && away.TryGetValue(c, out a))
            {
                away.Remove(c);
                RowStyles[a.Row].SizeType = a.Type;
                RowStyles[a.Row].Height = a.Height;
                Controls.Add(c, 0, a.Row);
                Theme.Apply(c); // the colors may have changed since
            }
        }
        ResumeLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (Control c in away.Keys.ToArray()) c.Dispose();
        base.Dispose(disposing);
    }

    // Also the rows that are hidden now.
    public IEnumerable<Control> Everything() { return Controls.Cast<Control>().Concat(away.Keys).ToArray(); }
    public void ShowChild(Control c) { if (VerticalScroll.Visible && Controls.Contains(c)) AutoScrollPosition = new Point(0, Math.Max(0, c.Top - AutoScrollPosition.Y - Ui.S(12))); }
    public void ScrollBy(int pixels) { AutoScrollPosition = new Point(0, Math.Max(0, pixels - AutoScrollPosition.Y)); }
}

// The wheel scrolls the page, also with the mouse over a button, a closed list box or a list that shows all its rows.
class PageWheel : IMessageFilter
{
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr w, int index);

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x20A) return false;
        int delta = (short)((long)m.WParam >> 16 & 0xFFFF), at = unchecked((int)(long)m.LParam);
        PageGrid page = PageFor(Control.FromHandle(WindowFromPoint(new Point((short)(at & 0xFFFF), (short)(at >> 16 & 0xFFFF)))));
        if (page == null) return false;
        int lines = SystemInformation.MouseWheelScrollLines;
        page.ScrollBy(-delta * (lines < 0 ? page.ClientSize.Height * 9 / 10 : lines * Ui.S(22)) / 120);
        return true;
    }

    // The page to scroll, or null when the control under the mouse should get the wheel itself.
    public static PageGrid PageFor(Control c)
    {
        for (; c != null; c = c.Parent)
        {
            var page = c as PageGrid;
            if (page != null) return page.VerticalScroll.Visible ? page : null;
            var box = c as ComboBox;
            if (box != null && box.DroppedDown) return null;
            if ((c is ListView || c is ListBox || c is TextBoxBase) && c.IsHandleCreated && (GetWindowLong(c.Handle, -16) & 0x200000) != 0) return null; // it has its own scroll bar
        }
        return null;
    }
}

partial class MainForm
{
    PageGrid OpenGrid { get { return Tabs.SelectedTab.Controls.OfType<PageGrid>().First(); } }

    // Page Up and Page Down, unless the control in use needs those keys itself.
    bool PageKey(Keys key)
    {
        Control c = ActiveControl;
        if (key != Keys.PageUp && key != Keys.PageDown || c is ListView || c is ListBox || c is TextBoxBase || c is ComboBox || c is TuneSlider || c is FanGraph || !OpenGrid.VerticalScroll.Visible) return false;
        OpenGrid.ScrollBy((key == Keys.PageDown ? 1 : -1) * OpenGrid.ClientSize.Height * 9 / 10);
        return true;
    }

    void TestScroll(string dir, Action<string, bool> check)
    {
        int before = Tabs.SelectedIndex;
        Size usual = Size;
        var wrong = new List<string>();
        var scrolls = new List<string>();
        foreach (bool small in new[] { false, true })
        {
            Size = small ? MinimumSize : usual;
            for (int i = 0; i < Tabs.TabCount; i++)
            {
                Tabs.SelectedIndex = i;
                Application.DoEvents();
                EachTab(delegate(string tab)
                {
                PageGrid g = OpenGrid;
                string name = Tabs.SelectedTab.Text + (tab == "" ? "" : ", " + tab) + (small ? " (small)" : "");
                bool bar = g.VerticalScroll.Visible;
                if (bar) scrolls.Add(name);
                if (g.HorizontalScroll.Visible) wrong.Add(name + " scrolls sideways");
                if (g.Needed() > g.ClientSize.Height && !bar) wrong.Add(name + " is cut off");
                if (bar && g.Needed() <= g.ClientSize.Height) wrong.Add(name + " scrolls for nothing");
                g.ScrollBy(100000);
                Application.DoEvents();
                int end = g.Controls.Cast<Control>().Where(c => c.Visible).Max(c => c.Bottom);
                if (end > g.ClientSize.Height) wrong.Add(name + " does not reach its end: " + end + " of " + g.ClientSize.Height);
                if (g.Controls.Cast<Control>().Any(c => c.Visible && (c is ListView || c is ListBox) && g.RowStyles[g.GetRow(c)].SizeType == SizeType.Percent && c.Height < Ui.S(130))) wrong.Add(name + " has a squeezed list");
                if (small && bar) Shot(this, Path.Combine(dir, "scroll" + i + ".png"));
                g.ScrollBy(-100000);
                if (bar && g.AutoScrollPosition.Y != 0) wrong.Add(name + " does not go back up");
                });
            }
        }
        check("every page scrolls when it has to, and only then: " + string.Join(", ", wrong) + " | with a bar: " + string.Join(", ", scrolls), wrong.Count == 0 && scrolls.Count > 0);
        Tabs.SelectedIndex = SettingsIndex;
        SetTab(SettingsIndex, 4);
        ToggleChanges(); // the change log is too long for every window
        OpenGrid.ScrollBy(-100000);
        Application.DoEvents();
        var full = new ListView { View = View.Details, Size = new Size(200, 80) };
        full.Columns.Add("x");
        for (int i = 0; i < 40; i++) full.Items.Add("x");
        aboutButton.Parent.Controls.Add(full);
        Application.DoEvents();
        check("the wheel moves the page, but not over a list with its own bar", PageWheel.PageFor(aboutButton) == OpenGrid && PageWheel.PageFor(full) == null && PageWheel.PageFor(this) == null);
        full.Dispose();
        PageKey(Keys.PageDown);
        bool down = OpenGrid.AutoScrollPosition.Y < 0;
        OpenGrid.PerformLayout();
        check("Page Down moves the page, and it stays there", down && OpenGrid.AutoScrollPosition.Y < 0);
        PageKey(Keys.PageUp);
        ToggleChanges();
        SetTab(SettingsIndex, 0);
        Size = usual;
        Tabs.SelectedIndex = before;
        Application.DoEvents();
    }
}
