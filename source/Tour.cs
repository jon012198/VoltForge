// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// The short tour for a new install, and whether the app opens as administrator.

partial class MainForm
{
    class TourStep
    {
        public int Page, Tab;
        public string Title, Text;
    }

    static readonly TourStep[] tour =
    {
        new TourStep { Page = 0, Title = "Welcome to " + App.Name, Text = "This is your PC in one look. To do lists what is worth fixing, with a button that helps. The tour takes about a minute, and you can use each page while you look around." },
        new TourStep { Page = 1, Title = "Temps and power", Text = "The temperatures that matter, live, with what is normal beside them. Double-click one to see its graph, or choose which ones you want to see." },
        new TourStep { Page = 20, Title = "While you play", Text = "The overlay shows FPS and temperatures on top of a game, once you switch it on. Game sessions, also in the menu, records every game by itself, so you can look back later." },
        new TourStep { Page = 16, Title = "Fans", Text = "Easy has ready-made fan modes. Advanced lets you set the curve yourself. Your fans stay as they are until you let the app run them." },
        new TourStep { Page = 8, Title = "Tuning", Text = "GPU tuning and CPU tuning can make your PC cooler, quieter or faster. Nothing changes until you choose it, and a restart clears every undervolt and graphics card setting." },
        new TourStep { Page = 18, Title = "Test and compare", Text = "Check that your PC is still stable after a change, and compare a game before and after it. Save your work before you start a test." },
        new TourStep { Page = 5, Title = "BIOS, drivers and storage", Text = "Look for a newer BIOS and back up your BIOS settings here. Drivers, Startup apps and Storage are right below it in the menu." },
        new TourStep { Page = 13, Title = "Make it yours", Text = "Alerts, colors and everything else about the app. Customize hides what you never use. Looking for something? Press Ctrl+F and type it." },
        new TourStep { Page = 13, Tab = 2, Title = "How should the app open?", Text = "Normally: no questions. Choose Unlock on a page when you want the rest. As administrator: CPU and water temperatures, FPS and tuning work right away, but Windows asks for permission every time you open it. You can change this here later." }
    };

    TableLayoutPanel tourCard;
    Label tourTitle, tourText, tourCount;
    Button tourSkip, tourBack, tourNext, tourNormal, tourAdmin;
    int tourAt;

    // Nothing saved yet means the app was never used on this PC.
    static bool NewInstall(string folder)
    {
        try { return !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch (Exception) { return false; }
    }

    bool TourHas(int i) { return Shows("page:" + tour[i].Page); }

    void StartTour()
    {
        if (tourCard != null) return;
        Smooth();
        tourTitle = Text_(""); tourText = Text_(""); tourCount = Text_("");
        tourTitle.Font = Ui.F("Segoe UI Semibold", 12f);
        tourCount.Tag = "muted";
        tourText.AutoSize = false;
        tourText.Dock = DockStyle.Fill;
        tourSkip = Btn("Skip the tour", EndTour, false);
        tourBack = Btn("Back", delegate { TourGo(-1); }, false);
        tourNext = Btn("Next", delegate { TourGo(1); }, true);
        tourNormal = Btn("Open normally", delegate { TourOpen(false); }, false);
        tourAdmin = Btn("Always as administrator", delegate { TourOpen(true); }, false);
        ((ThemedButton)(Prefs.On("admin", false) ? tourAdmin : tourNormal)).Primary = true;
        FlowLayoutPanel buttons = Row(tourBack, tourNext, tourNormal, tourAdmin, tourSkip);
        buttons.WrapContents = false;
        tourCard = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, RowCount = 3, Tag = "card", Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), Ui.S(4)) };
        tourCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tourCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tourCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tourCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tourCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tourCard.Controls.Add(tourTitle, 0, 0);
        tourCard.Controls.Add(tourCount, 1, 0);
        tourCard.Controls.Add(tourText, 0, 1);
        tourCard.SetColumnSpan(tourText, 2);
        tourCard.Controls.Add(buttons, 0, 2);
        tourCard.SetColumnSpan(buttons, 2);
        tourCard.SizeChanged += delegate { FitTour(); };
        tourAt = 0;
        SuspendLayout();
        Controls.Add(tourCard);
        Controls.SetChildIndex(tourCard, Controls.GetChildIndex(Tabs) + 1); // below the page, beside the menu
        Theme.Apply(tourCard);
        ResumeLayout();
        ShowTour();
    }

    // As tall as the longest text needs, so the page above does not move with every step.
    void FitTour()
    {
        if (tourCard == null) return;
        int wide = Math.Max(Ui.S(200), tourCard.ClientSize.Width - tourCard.Padding.Horizontal - tourText.Margin.Horizontal - Ui.S(6));
        int text = tour.Max(s => TextRenderer.MeasureText(s.Text, tourText.Font, new Size(wide, 9999), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
        int tall = tourCard.Padding.Vertical + tourTitle.Height + tourTitle.Margin.Vertical + text + tourText.Margin.Vertical + Ui.S(4) + tourNext.Parent.Height + tourNext.Parent.Margin.Vertical;
        if (tourCard.Height != tall) tourCard.Height = tall;
    }

    void TourGo(int step)
    {
        int to = tourAt + step;
        while (to > 0 && to < tour.Length - 1 && !TourHas(to)) to += step; // pages the user hid are left out
        if (to < 0 || to >= tour.Length) return;
        Smooth();
        tourAt = to;
        ShowTour();
    }

    void ShowTour()
    {
        TourStep s = tour[tourAt];
        int[] all = Enumerable.Range(0, tour.Length).Where(i => TourHas(i)).ToArray();
        bool last = tourAt == tour.Length - 1;
        tourTitle.Text = s.Title;
        tourText.Text = s.Text;
        tourCount.Text = (Array.IndexOf(all, tourAt) + 1) + " of " + all.Length;
        tourBack.Enabled = tourAt > 0;
        tourNext.Visible = tourSkip.Visible = !last;
        tourNormal.Visible = tourAdmin.Visible = last;
        FitTour();
        Tabs.SelectedIndex = s.Page;
        if (TabsOf(s.Page) != null) SetTab(s.Page, s.Tab);
    }

    void EndTour()
    {
        if (tourCard == null) return;
        Prefs.Set("tour", "seen");
        Smooth();
        Control old = tourCard;
        tourCard = null;
        Controls.Remove(old);
        old.Dispose();
        Tabs.SelectedIndex = OverviewIndex;
        SetTab(OverviewIndex, 0);
    }

    void TourOpen(bool admin)
    {
        Prefs.Set("admin", admin);
        ShowSettings();
        EndTour();
        if (admin && !Testing && !Sys.IsAdmin()) Unlock("--temps"); // from now on, starting with this time
    }

    // ---------- opening as administrator ----------
    static bool adminRefused; // not asked again while the app only opens itself again

    static bool WantsAdmin(string[] args, bool chosen, bool now) { return chosen && !now && !args.Contains("--tray") && !args.Contains("--asked"); }

    // True when this copy has to stop, because another one goes on.
    static bool OpenAsAdmin(string[] args)
    {
        adminRefused = args.Contains("--asked");
        if (!WantsAdmin(args, Prefs.On("admin", false), Sys.IsAdmin())) return false;
        OneCopy.Release();
        try
        {
            using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args)) { UseShellExecute = true, Verb = "runas" })) { }
            return true;
        }
        catch (Win32Exception) { adminRefused = true; } // the answer was no, so it opens normally this time
        if (OneCopy.Claim(true)) return false;
        OneCopy.ShowOther();
        return true;
    }

    void TestTour(string dir, Action<string, bool> check)
    {
        string empty = Path.Combine(dir, "never used"), used = Path.Combine(dir, "used before");
        bool none = NewInstall(empty);
        Directory.CreateDirectory(empty); Directory.CreateDirectory(used); File.WriteAllText(Path.Combine(used, "settings.txt"), "x=1");
        check("only a new install gets the tour", none && NewInstall(empty) && !NewInstall(used));
        check("it opens as administrator only when chosen, and never by itself with Windows", WantsAdmin(new string[0], true, false) && !WantsAdmin(new string[0], false, false) && !WantsAdmin(new string[0], true, true) && !WantsAdmin(new[] { "--tray" }, true, false) && !WantsAdmin(new[] { "--asked" }, true, false));
        Size usual = Size;
        foreach (Size size in new[] { usual, MinimumSize })
        {
            Size = size;
            StartTour(); StartTour();
            var wrong = new List<string>();
            for (int i = 0; i < tour.Length; i++)
            {
                Application.DoEvents();
                int need = TextRenderer.MeasureText(tourText.Text, tourText.Font, new Size(tourText.Width, 9999), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                if (tourAt != i || Tabs.SelectedIndex != tour[i].Page || tourText.Text != tour[i].Text) wrong.Add(i + " is not open");
                if (need > tourText.Height) wrong.Add(i + " text needs " + need + " of " + tourText.Height);
                foreach (Button b in tourNext.Parent.Controls.OfType<Button>().Where(b => b.Visible)) if (!tourCard.ClientRectangle.Contains(tourCard.RectangleToClient(b.RectangleToScreen(b.ClientRectangle)))) wrong.Add(i + " " + b.Text + " is cut off");
                if (Tabs.Bottom > tourCard.Top) wrong.Add(i + " covers the page");
                if (i == 0 || i == 3 || i == tour.Length - 1) Shot(this, Path.Combine(dir, "tour-" + (size == usual ? "" : "small-") + i + ".png"));
                TourGo(1);
            }
            check("the tour shows every step at " + size + ": " + string.Join(", ", wrong), wrong.Count == 0 && tourNormal.Visible && tourAdmin.Visible && !tourNext.Visible);
            TourOpen(size == usual);
            check("the choice is kept: " + size, Prefs.On("admin", false) == (size == usual) && tourCard == null && Prefs.Word("tour") == "seen" && Tabs.SelectedIndex == OverviewIndex && (settingsAdmin.Text == "On") == (size == usual));
        }
        Size = usual;
        SetLook("page:20", false);
        StartTour(); TourGo(1); TourGo(1);
        check("hidden pages are left out of the tour", tourAt == 3 && tourCount.Text == "3 of " + (tour.Length - 1));
        TourGo(-1);
        check("and on the way back", tourAt == 1);
        EndTour();
        SetLook("page:20", true);
    }
}
