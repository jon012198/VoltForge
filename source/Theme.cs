// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A color with two partners: A to B fades across buttons and bars, A to C across the wide banner.
class Hue
{
    public string Name;
    public Color A, B, C;
    public Hue(string name, int a, int b, int c) { Name = name; A = Make(a); B = Make(b); C = Make(c); }
    static Color Make(int v) { return Color.FromArgb(unchecked((int)0xFF000000) | v); }
}

class ColorPage : TabPage
{
    public Hue Hue = Theme.Blue;
    public ColorPage(string title) : base(title) { }
}

// The dark look. Each group of pages has its own color, or the user picks one color for everything.
static class Theme
{
    public static readonly Hue Blue = new Hue("Blue", 0x5CB8FF, 0x4FE0F0, 0xA58BFF), Pink = new Hue("Pink", 0xFF7DB8, 0xFFA06B, 0xA58BFF),
        Violet = new Hue("Violet", 0xB49CFF, 0xEE8CFF, 0x5CB8FF), Teal = new Hue("Teal", 0x3FE0BE, 0x8BEB7A, 0x5CB8FF), Gold = new Hue("Gold", 0xFFC24D, 0xFF966B, 0xFF7DB8);
    public static readonly Hue[] All = { Blue, Pink, Violet, Teal, Gold };
    static Hue chosen;            // null means a mix, one color per group
    public static Hue Now = Blue; // the open page's color, for windows and buttons outside the pages

    static Color C(int v) { return Color.FromArgb(unchecked((int)0xFF000000) | v); }
    public static readonly Color Side = C(0x0E1019), Back = C(0x141723), Field = C(0x1E2233), Border = C(0x3A4160), Disabled = C(0x282D42),
        Text = C(0xF1F3FA), Muted = C(0xA3ABC6), Ink = C(0x0B0D16), WarnBack = C(0x4A3A17), WarnText = C(0xFFD27A);

    public static string ColorName { get { return chosen == null ? "Mix" : chosen.Name; } }
    static string FilePath { get { return Path.Combine(MainForm.UserDir, "color.txt"); } }

    public static void Load()
    {
        chosen = null;
        string saved = Disk.Word(FilePath);
        chosen = All.FirstOrDefault(h => h.Name == saved);
    }

    public static void NextColor()
    {
        int i = Array.IndexOf(All, chosen) + 1; // the mix counts as -1
        chosen = i < All.Length ? All[i] : null;
        Disk.Save(FilePath, ColorName);
    }

    // By its name. Anything else is the mix.
    public static void SetColor(string name)
    {
        chosen = All.FirstOrDefault(h => h.Name == name);
        Disk.Save(FilePath, ColorName);
    }

    public static Hue Of(Hue own) { return chosen ?? own; }
    public static Hue For(Control c)
    {
        for (; c != null; c = c.Parent) { var p = c as ColorPage; if (p != null) return Of(p.Hue); }
        return Of(Now);
    }

    public static Color Mix(Color a, Color b, float t)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    static double Light(Color c)
    {
        Func<int, double> f = v => { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
        return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
    }
    public static double Contrast(Color a, Color b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, Math.Min(2 * radius, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // A rounded bar that fades from A to B.
    public static void Bar(Graphics g, Hue h, Rectangle r, bool upright)
    {
        if (r.Width < 1 || r.Height < 1) return;
        SmoothingMode old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Round(r, Math.Min(r.Width, r.Height) / 2))
        using (var b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), h.A, h.B, upright ? 90f : 0f)) g.FillPath(b, p);
        g.SmoothingMode = old;
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr w, string app, string ids);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr w, int attribute, ref int value, int size);

    static void Native(object sender, EventArgs e)
    {
        var c = (Control)sender;
        if (c is Form)
        {
            int on = 1, caption = ColorTranslator.ToWin32(Side);
            DwmSetWindowAttribute(c.Handle, 20, ref on, 4);      // dark title bar
            DwmSetWindowAttribute(c.Handle, 35, ref caption, 4); // in the menu's color, Windows 11 only
        }
        else if (c is ListView || c is ListBox || c is TextBoxBase || c is ScrollableControl) // dark scroll bars
            SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
    }

    // Drawn out of sight first, so nothing flickers.
    static readonly System.Reflection.PropertyInfo buffered = typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    // Colors a control and everything inside it. Tag "accent", "warn" or "muted" picks the text color,
    // "side" and "card" the background for everything inside.
    public static void Apply(Control c) { Apply(c, c.Parent == null || c is Form ? Back : c.Parent.BackColor); }

    static void Apply(Control c, Color back)
    {
        string tag = c.Tag as string;
        if (tag == "side") back = Side;
        if (tag == "card") back = Field;
        c.BackColor = c is ListView || c is ListBox || c is ComboBox || c is TextBox ? Field : back;
        c.ForeColor = tag == "accent" ? For(c).A : tag == "warn" ? WarnText : tag == "muted" ? Muted : Text;
        var list = c as ListView;
        if (list != null) foreach (ListViewItem i in list.Items) Paint(i);
        if (c is Panel) buffered.SetValue(c, true, null);
        c.HandleCreated -= Native;
        c.HandleCreated += Native;
        if (c.IsHandleCreated) Native(c, EventArgs.Empty);
        var story = c as StoryBox;
        if (story != null && c.IsHandleCreated) story.Story(); // the headings in the new color
        foreach (Control child in c.Controls) Apply(child, back);
        c.Invalidate();
    }

    public static void Paint(ListViewItem i)
    {
        i.BackColor = (i.Tag as string) == "warn" ? WarnBack : Field;
        i.ForeColor = Text;
    }

    // Column headings Windows would otherwise draw light. The last column fills the leftover width.
    public static void Setup(ListView v)
    {
        v.OwnerDraw = true;
        buffered.SetValue(v, true, null);
        v.BorderStyle = BorderStyle.None;
        new CleanList(v);
        v.SmallImageList = new ImageList { ImageSize = new Size(1, Math.Min(256, Ui.S(25))) }; // the only way to set the row height
        // Windows picks dark text for the selected row and the one under the mouse, so rows are drawn here.
        v.DrawSubItem += delegate(object o, DrawListViewSubItemEventArgs e)
        {
            Rectangle r = e.ColumnIndex == 0 ? new Rectangle(e.Bounds.X, e.Bounds.Y, v.Columns[0].Width, e.Bounds.Height) : e.Bounds;
            bool on = e.Item.Selected;
            using (var b = new SolidBrush(on ? Mix(e.Item.BackColor, For(v).A, 0.28f) : e.Item.BackColor)) e.Graphics.FillRectangle(b, r);
            int left = 6;
            if (e.ColumnIndex == 0 && v.CheckBoxes)
            {
                var state = e.Item.Checked ? System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal : System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal;
                Size box = CheckBoxRenderer.GetGlyphSize(e.Graphics, state);
                Tick(e.Graphics, new Rectangle(r.X + 4, r.Y + (r.Height - box.Height) / 2, box.Width, box.Height), e.Item.Checked, For(v));
                left = box.Width + 9;
            }
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, v.Font, new Rectangle(r.X + left, r.Y, r.Width - left - 2, r.Height), Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        };
        v.DrawColumnHeader += delegate(object o, DrawListViewColumnHeaderEventArgs e)
        {
            Hue h = For(v);
            using (var b = new SolidBrush(Mix(Field, h.A, 0.16f))) e.Graphics.FillRectangle(b, e.Bounds);
            using (var b = new SolidBrush(Mix(Field, h.A, 0.6f))) e.Graphics.FillRectangle(b, e.Bounds.X, e.Bounds.Bottom - 2, e.Bounds.Width, 2);
            Rectangle r = e.Bounds;
            r.Inflate(-6, 0);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, v.Font, r, h.A, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
        bool filling = false;
        v.ClientSizeChanged += delegate { if (filling) return; filling = true; FillLast(v); filling = false; }; // also when a scroll bar comes or goes
        v.KeyDown += delegate(object o, KeyEventArgs e)
        {
            if (!e.Control || e.KeyCode != Keys.C || v.SelectedItems.Count == 0) return;
            try { Clipboard.SetText(string.Join(Environment.NewLine, v.SelectedItems.Cast<ListViewItem>().Select(CopyText))); }
            catch (ExternalException) { } // another program is using the clipboard
            e.SuppressKeyPress = true;
        };
    }

    // Windows only has a white one.
    static void Tick(Graphics g, Rectangle r, bool on, Hue h)
    {
        r = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Round(r, Math.Max(2, r.Width / 5)))
        {
            using (var b = new SolidBrush(on ? h.A : Back)) g.FillPath(b, p);
            using (var pen = new Pen(on ? h.A : Muted)) g.DrawPath(pen, p);
        }
        if (on)
            using (var pen = new Pen(Ink, Math.Max(1.6f, r.Width / 7f)))
                g.DrawLines(pen, new[] { new PointF(r.X + r.Width * 0.22f, r.Y + r.Height * 0.52f), new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.73f), new PointF(r.X + r.Width * 0.79f, r.Y + r.Height * 0.3f) });
        g.SmoothingMode = SmoothingMode.Default;
    }

    public static string CopyText(ListViewItem i) { return string.Join("\t", i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)).TrimEnd('\t'); }

    // Again after new rows, because a scroll bar takes some of the width.
    public static void FillLast(ListView v)
    {
        int used = 0, last = v.Columns.Count - 1;
        for (int i = 0; i < last; i++) used += v.Columns[i].Width;
        if (last < 0) return;
        if (Sideways(v)) v.Columns[last].Width = 120; // Windows only takes the lower bar away when the columns become clearly too narrow for it
        v.Columns[last].Width = Math.Max(120, v.ClientSize.Width - used);
    }

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr w, int index);
    public static bool Sideways(ListView v) { return v.IsHandleCreated && (GetWindowLong(v.Handle, -16) & 0x100000) != 0; }

    public static void Setup(ComboBox c)
    {
        c.FlatStyle = FlatStyle.Flat;
        c.DrawMode = DrawMode.OwnerDrawFixed;
        c.DrawItem += delegate(object o, DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0 && c.Enabled;
            using (var b = new SolidBrush(selected ? Mix(Field, For(c).A, 0.35f) : c.Enabled ? Field : Disabled)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, c.Items[e.Index].ToString(), c.Font, e.Bounds, c.Enabled ? Text : Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
    }

    public static void Setup(ListBox v)
    {
        v.BorderStyle = BorderStyle.None;
        v.DrawMode = DrawMode.OwnerDrawFixed;
        v.ItemHeight = Ui.Z(36);
        v.DrawItem += delegate(object o, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Rectangle r = e.Bounds;
            using (var b = new SolidBrush(selected ? Mix(Field, For(v).A, 0.28f) : Field)) e.Graphics.FillRectangle(b, r);
            if (selected) Bar(e.Graphics, For(v), new Rectangle(r.X, r.Y + r.Height / 5, Ui.S(4), r.Height * 3 / 5), true);
            TextRenderer.DrawText(e.Graphics, v.Items[e.Index].ToString(), v.Font, new Rectangle(r.X + Ui.S(12), r.Y, r.Width - Ui.S(12), r.Height), Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
    }
}

// A page heading with a colored bar in front.
class HeadingLabel : Label
{
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int h = Height * 7 / 10;
        Theme.Bar(e.Graphics, Theme.For(this), new Rectangle(1, (Height - h) / 2, Math.Max(3, Padding.Left / 3), h), true);
    }
}

class ThemedButton : Button
{
    public bool Primary;
    bool hover, marked;

    // Draws a line around it for a moment, so the eye finds it.
    public void Flash()
    {
        marked = true;
        Invalidate();
        var t = new Timer { Interval = 2500 };
        t.Tick += delegate { t.Dispose(); marked = false; if (!IsDisposed) Invalidate(); };
        t.Start();
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Hue h = Theme.For(this);
        bool bright = Enabled && Primary;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        g.Clear(Parent == null ? Theme.Back : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Theme.Round(r, Ui.S(6)))
        {
            Color a = bright ? h.A : !Enabled ? Theme.Disabled : hover ? Theme.Mix(Theme.Field, h.A, 0.25f) : Theme.Mix(Theme.Field, h.A, 0.07f), b2 = bright ? h.B : a;
            if (bright && hover) { a = Theme.Mix(a, Color.White, 0.3f); b2 = Theme.Mix(b2, Color.White, 0.3f); }
            using (var b = new LinearGradientBrush(Rectangle.Inflate(r, 1, 1), a, b2, 0f)) g.FillPath(b, p);
            if (!bright) using (var pen = new Pen(!Enabled ? Theme.Border : Theme.Mix(Theme.Border, h.A, hover ? 0.9f : 0.35f))) g.DrawPath(pen, p);
        }
        if (marked)
            using (var p = Theme.Round(Rectangle.Inflate(r, -1, -1), Ui.S(6)))
            using (var pen = new Pen(Theme.Text, Ui.S(2))) g.DrawPath(pen, p);
        if (Focused && ShowFocusCues)
            using (var p = Theme.Round(Rectangle.Inflate(r, -3, -3), Ui.S(4)))
            using (var pen = new Pen(bright ? Theme.Ink : h.A, 1.5f)) g.DrawPath(pen, p);
        g.SmoothingMode = SmoothingMode.Default;
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, !Enabled ? Theme.Muted : bright ? Theme.Ink : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Draws a control out of sight and puts it on the screen in one go, so it is never seen half done.
static class OneGo
{
    [StructLayout(LayoutKind.Sequential)] struct PaintInfo { public IntPtr Dc; public int Erase, Left, Top, Right, Bottom, Restore, Update; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Rest; }
    [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr w, out PaintInfo p);
    [DllImport("user32.dll")] static extern bool EndPaint(IntPtr w, ref PaintInfo p);

    public static void Paint(Control c, Rectangle all, Action<Graphics> draw)
    {
        PaintInfo p;
        IntPtr dc = BeginPaint(c.Handle, out p);
        try
        {
            if (dc == IntPtr.Zero || all.Width < 1 || all.Height < 1) return;
            using (Graphics to = Graphics.FromHdc(dc))
            using (BufferedGraphics b = BufferedGraphicsManager.Current.Allocate(to, all)) { draw(b.Graphics); b.Render(to); }
        }
        finally { EndPaint(c.Handle, ref p); }
    }
}

// A text box that says what it is for while it is empty. The hint of Windows itself is too dark to read here.
class HintBox : TextBox
{
    public string Hint = "";
    bool empty = true;

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (empty != (TextLength == 0)) { empty = !empty; Invalidate(); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x14 && TextLength == 0) { m.Result = (IntPtr)1; return; } // no wiping first
        if (m.Msg == 0x0F && m.WParam == IntPtr.Zero && TextLength == 0) { OneGo.Paint(this, ClientRectangle, g => { g.Clear(BackColor); Say(g); }); return; }
        base.WndProc(ref m);
        if (m.Msg == 0x318 && TextLength == 0) using (Graphics g = Graphics.FromHdc(m.WParam)) Say(g); // print to a picture
    }

    void Say(Graphics g)
    {
        TextRenderer.DrawText(g, Hint, Font, new Rectangle(Ui.S(3), 0, ClientSize.Width - Ui.S(3), ClientSize.Height), Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
    }
}

// Windows draws lines between the columns below the last row of a list. This draws over them, before the list is seen.
class CleanList : NativeWindow
{
    public static readonly Dictionary<ListView, string> Empty = new Dictionary<ListView, string>(); // what a list says while it has no rows
    readonly ListView v;
    public CleanList(ListView list)
    {
        v = list;
        v.HandleCreated += delegate { AssignHandle(v.Handle); };
        v.HandleDestroyed += delegate { ReleaseHandle(); };
        if (v.IsHandleCreated) AssignHandle(v.Handle);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x204E || Marshal.ReadInt32(m.LParam, 16) != -12) return; // the list asks how it should be drawn
        int stage = Marshal.ReadInt32(m.LParam, 24);
        if (stage == 1) m.Result = (IntPtr)((int)m.Result | 0x10); // tell me when the whole list is drawn
        if (stage != 2 || v.View != View.Details) return;
        int from = v.Items.Count == 0 ? 0 : v.GetItemRect(v.Items.Count - 1).Bottom;
        if (from >= v.ClientSize.Height) return;
        using (Graphics g = Graphics.FromHdc(Marshal.ReadIntPtr(m.LParam, 32)))
        using (var b = new SolidBrush(v.BackColor)) {
            g.FillRectangle(b, 0, from, v.ClientSize.Width, v.ClientSize.Height - from);
            string say;
            if (from == 0 && Empty.TryGetValue(v, out say))
                TextRenderer.DrawText(g, say, v.Font, new Rectangle(Ui.S(20), 0, v.ClientSize.Width - Ui.S(40), v.ClientSize.Height), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}

// Repaints the border and arrow, which Windows always draws light.
class ThemedCombo : ComboBox
{
    // Windows also draws outside of its paint message at these moments, in its own light colors.
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x14) { m.Result = (IntPtr)1; return; } // no wiping first
        if (m.Msg == 0x0F && m.WParam == IntPtr.Zero) { OneGo.Paint(this, ClientRectangle, Draw); return; }
        base.WndProc(ref m);
        if (m.Msg == 0x318) using (Graphics g = Graphics.FromHdc(m.WParam)) Draw(g); // print to a picture
    }

    void Draw(Graphics g)
    {
        {
            int w = SystemInformation.VerticalScrollBarWidth + 2;
            Color back = Enabled ? Theme.Field : Theme.Disabled, line = Enabled ? Theme.For(this).A : Theme.Muted;
            using (var b = new SolidBrush(back)) g.FillRectangle(b, 1, 1, Width - 2, Height - 2);
            TextRenderer.DrawText(g, GetItemText(SelectedItem), Font, new Rectangle(4, 0, Width - w - 5, Height), Enabled ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            using (var p = new Pen(back)) { g.DrawRectangle(p, 1, 1, Width - 3, Height - 3); g.DrawRectangle(p, 2, 2, Width - 5, Height - 5); }
            using (var p = new Pen(Theme.Mix(Theme.Border, line, !Enabled ? 0 : Focused ? 1 : 0.35f))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            int x = Width - w / 2 - 2, y = Height / 2;
            using (var p = new Pen(line, Math.Max(2f, Ui.S(3) / 2f))) g.DrawLines(p, new[] { new Point(x - Ui.S(4), y - Ui.S(2)), new Point(x, y + Ui.S(2)), new Point(x + Ui.S(4), y - Ui.S(2)) });
        }
    }
}

class ThemedTabs : TabControl
{
    public Action Changing;

    public ThemedTabs()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Multiline = true; // otherwise many pages bring up two small scroll arrows
    }

    // The menu on the left replaces the strip of tabs, so the pages get its space.
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x1328) { m.Result = (IntPtr)1; return; }
        if (m.Msg == 0x130C && Changing != null) Changing(); // another page is about to open
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Back); }
}
// Replaces the standard message box, which is always light.
class Dialog : Form
{
    public Dialog(string message, bool question)
    {
        Text = App.Name;
        Font = Ui.F("Segoe UI", 10f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(18), ColumnCount = 1 };
        grid.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = new Size(Ui.Z(460), 0), UseMnemonic = false, Margin = new Padding(3, 3, 3, 18) }, 0, 0);
        var row = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
        if (question) row.Controls.Add(Make("Yes", DialogResult.Yes, true));
        Button safe = Make(question ? "No" : "OK", question ? DialogResult.No : DialogResult.OK, !question);
        row.Controls.Add(safe);
        grid.Controls.Add(row, 0, 1);
        Controls.Add(grid);
        AcceptButton = CancelButton = safe; // Enter and Esc both pick the safe answer
        ActiveControl = safe;
        Icon = AppMark.Icon;
        Theme.Apply(this);
    }

    protected override bool ShowWithoutActivation { get { return MainForm.Testing; } }

    static Button Make(string text, DialogResult result, bool primary)
    {
        return new ThemedButton { Text = text, DialogResult = result, Primary = primary, MinimumSize = new Size(Ui.Z(90), Ui.Z(36)), Margin = new Padding(8, 0, 0, 0) };
    }

    // Without an answer in time, the safe choice is picked.
    public static DialogResult Show(IWin32Window owner, string message, bool question, int seconds)
    {
        if (MainForm.Testing) { MainForm.Trail("message: " + message); return question ? DialogResult.No : DialogResult.OK; } // nobody is there to answer
        using (var d = new Dialog(message, question))
        using (var t = new Timer { Interval = 1000 })
        {
            Button safe = (Button)d.CancelButton;
            string word = safe.Text;
            safe.Text = word + " (" + seconds + ")";
            t.Tick += delegate { if (--seconds <= 0) { t.Stop(); d.DialogResult = safe.DialogResult; } else safe.Text = word + " (" + seconds + ")"; };
            t.Start();
            return d.ShowDialog(owner);
        }
    }

    // Null when it was cancelled.
    public static string AskText(IWin32Window owner, string message, string now)
    {
        if (MainForm.Testing) { MainForm.Trail("message: " + message); return null; }
        using (var d = new Dialog(message, true))
        {
            var grid = d.Controls.OfType<TableLayoutPanel>().First();
            var box = new TextBox { Text = now, Width = Ui.Z(440), MaxLength = 200, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(3, 0, 3, 18), AccessibleName = message };
            Control row = grid.GetControlFromPosition(0, 1);
            grid.SetRow(row, 2);
            grid.Controls.Add(box, 0, 1);
            Button save = row.Controls.OfType<Button>().First(), no = (Button)d.CancelButton;
            save.Text = "Save"; save.DialogResult = DialogResult.OK; no.Text = "Cancel"; no.DialogResult = DialogResult.Cancel;
            d.AcceptButton = save;
            d.ActiveControl = box;
            Theme.Apply(d);
            return d.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
        }
    }

    public static DialogResult Show(IWin32Window owner, string message, bool question)
    {
        if (MainForm.Testing) { MainForm.Trail("message: " + message); return question ? DialogResult.No : DialogResult.OK; } // nobody is there to answer
        using (var d = new Dialog(message, question)) return d.ShowDialog(owner);
    }
}
