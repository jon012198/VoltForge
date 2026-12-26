// VoltForge. Copyright (C) 2026 jon012198 and contributors.
// Free software under the GNU GPL, version 3 or later, without any warranty. See licenses/GPL-3.0.txt.
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;

// Every driver setting on the Game settings page: what it does, when to change it, what it costs, and a suggestion.
// The codes come from NVIDIA's published list (NvApiDriverSettings.h). The few it leaves out come from the open
// source NVIDIA Profile Inspector: 0x10835000, 0x0005F543, 0x10835005, 0xB0D384C0 and 0x00EAD189.

enum Goal { Smooth, Fast, Pretty, Cool }

enum Area { Main, Dlss, Picture, Older }

class Choice_
{
    public string Text, Note = "";
    public uint[] Values;
    public Choice_(string text, params uint[] values) { Text = text; Values = values; }
    public Choice_ Says(string note) { Note = note; return this; }
    public override string ToString() { return Text; }
}

class DriverSetting
{
    public string Name, What, When, Cost, Catch = "";
    public Area Area;
    public uint[] Ids;
    public Choice_[] Choices;       // the first is what NVIDIA ships
    public bool OnlyAll, OnlyGame;
    public int Series;              // the oldest RTX series that can do it, 0 for every card
    public Func<uint[], uint[]> Read; // tidies up values that other programs only half fill in
    public Func<Goal, ScreenFacts, bool, uint[]> Best = (g, s, all) => null; // null: leave it alone
    public Func<Goal, ScreenFacts, string> Why = (g, s) => "The standard is the best choice for nearly every game.";

    static uint[] V(params uint[] v) { return v; }
    static Choice_ C(string text, string note, params uint[] v) { return new Choice_(text, v).Says(note); }

    public string Say(uint[] v)
    {
        Choice_ c = Choices.FirstOrDefault(x => x.Values.SequenceEqual(v));
        return c != null ? c.Text : Ids[0] == 0x10835002 || Ids[0] == 0x10835005 ? v[0] + " fps" : "Custom (" + string.Join(", ", v.Select(x => "0x" + x.ToString("X"))) + ")";
    }

    // The whole explanation, for the box under the list.
    public string Explain(uint[] best, Goal goal, ScreenFacts screen)
    {
        string choices = string.Join("\n", Choices.Where(c => c.Note != "").Select(c => "-  " + c.Text + ": " + c.Note));
        return "WHAT IT DOES\n" + What
            + "\n\nSUGGESTED\n" + (best == null ? "Leave as it is" : Say(best)) + ". " + Why(goal, screen)
            + "\n\nWHEN TO CHANGE IT\n" + When
            + "\n\nWHAT IT COSTS\n" + Cost
            + (choices == "" ? "" : "\n\nTHE CHOICES\n" + choices)
            + (Catch == "" ? "" : "\n\nGOOD TO KNOW\n" + Catch);
    }

    public static DriverSetting[] All(ScreenFacts screen)
    {
        const uint Std = 0x96861077, Adaptive = 0x99941284;
        const uint SyncApp = 0x60925292, SyncOn = 0x47814940, SyncOff = 0x08416747, SyncFast = 0x18888888;
        var limits = new List<Choice_> { new Choice_("No limit", 0) };
        foreach (int f in new[] { screen.Limit, 60, 90, 116, 120, 138, 141, 157, 160, 224, 237, screen.Hz / 2 }.Where(x => x >= 30 && x < screen.Hz).Distinct().OrderByDescending(x => x)) limits.Add(new Choice_(f + " fps", (uint)f));
        var list = new[]
        {
            new DriverSetting
            {
                Name = "V-Sync", Ids = V(0x00A879CF, 0x005A375C),
                Choices = new[]
                {
                    C("The game decides", "uses the switch in the game's own menu.", SyncApp, Std),
                    C("On", "never tears. Best together with G-SYNC and a frame limit.", SyncOn, Std),
                    C("Off", "least lag, but tearing.", SyncOff, Std),
                    C("Fast", "no tearing and little lag, but it can stutter. Only good far above the screen's speed.", SyncFast, Std),
                    C("Adaptive", "on while the game is fast, off while it is slow. Only for screens without G-SYNC.", SyncOn, Adaptive)
                },
                What = "Makes the card wait until the screen is ready for the next picture. Without it, one half of the screen can show an older picture than the other half, which is called tearing.",
                When = "You see a line running through the picture when you turn quickly: turn it on. The mouse feels slow and you do not have G-SYNC: turn it off.",
                Cost = "No speed. Without G-SYNC, On adds lag, and when the game drops below the screen's speed it can suddenly halve the frame rate.",
                Catch = "Turn V-Sync off inside the game when it is on here, so only one of them works.",
                Best = (g, s, all) => g == Goal.Fast ? V(SyncOff, Std) : s.VrrOn ? V(SyncOn, Std) : null,
                Why = (g, s) => g == Goal.Fast ? "Off gives the least lag. You may see tearing." : s.VrrOn ? "Your screen uses G-SYNC. With G-SYNC and the frame limit below, On only removes the last bit of tearing and adds almost no lag." : "Without G-SYNC it is best to choose this inside each game. Does your screen use G-SYNC or FreeSync? Then press the G-SYNC button above."
            },
            new DriverSetting
            {
                Name = "Frame limit", Ids = V(0x10835002), Choices = limits.ToArray(),
                What = "Stops the card from making more pictures per second than you want. A steady number feels smoother than one that jumps up and down, and the card stays cooler.",
                When = "The card is hot or loud in a game that runs faster than you need, or the game feels uneven although the number is high. Pick a number the game can always reach.",
                Cost = "Frames above the limit, which your screen could not show anyway. It saves power and heat.",
                Catch = "With DLSS frame generation the made-up frames count too. If the game has a good limiter of its own, that one can give a little less lag. Use only one.",
                Best = (g, s, all) => g == Goal.Fast ? V(0) : g == Goal.Cool ? V((uint)Math.Max(60, s.Hz / 2)) : s.VrrOn ? V((uint)s.Limit) : null,
                Why = (g, s) => g == Goal.Fast ? "No limit, so the newest picture is always on its way." : g == Goal.Cool ? "Half of what your screen can show still looks smooth, and uses far less power." : s.VrrOn ? "Your screen runs at " + s.Hz + " Hz. G-SYNC only works below that, so " + s.Limit + " keeps it working all the time." : "Only needed with G-SYNC. Does your screen use G-SYNC or FreeSync? Then press the G-SYNC button above."
            },
            new DriverSetting
            {
                Name = "Background frame limit", Ids = V(0x10835005),
                Choices = new[] { new Choice_("No limit", 0), new Choice_("20 fps", 20), new Choice_("30 fps", 30), new Choice_("60 fps", 60) },
                What = "A second frame limit that only counts while you are in another window, for example when you check your browser during a game.",
                When = "The fans stay loud after you switch away from a game, or you leave games open for hours.",
                Cost = "Nothing while you play. The card works far less while the game waits.",
                Catch = "With two screens, the game also slows down when you click something on the other screen while you can still see it.",
                Best = (g, s, all) => g == Goal.Cool ? V(30) : null,
                Why = (g, s) => g == Goal.Cool ? "A game you are not looking at does not need more." : "Not needed for this goal. 30 fps is a good value if you often switch away from a game."
            },
            new DriverSetting
            {
                Name = "Low latency", Ids = V(0x007BA09E, 0x10835000, 0x0005F543),
                Read = v => V(v[0], v[1], v[1] == 1 ? 2u : v[0] == 1 ? 1u : 0u), // the last one only tells NVIDIA's own app what to show
                Choices = new[]
                {
                    C("The game decides", "usually 1 to 3 pictures wait in line.", 0, 0, 0),
                    C("On", "at most 1 picture waits. Safe nearly everywhere.", 1, 0, 1),
                    C("Ultra", "pictures are made at the last moment, so almost none wait. The least lag, but it can stutter when the processor is the slow part.", 1, 1, 2),
                    C("2 frames waiting", "a little steadier for games that are heavy on the processor.", 2, 0, 0),
                    C("3 frames waiting", "the steadiest, with the most lag.", 3, 0, 0)
                },
                What = "How many pictures the processor may prepare ahead of the card. Fewer means your mouse and keys show up on screen sooner.",
                When = "The mouse feels like it is dragging behind while the card is at 95% or more. If the card is not that busy, there is no line to shorten and it changes nothing.",
                Cost = "On costs next to nothing. Ultra can cost a few frames, most in games that are heavy on the processor.",
                Catch = "It does nothing in DirectX 12 and Vulkan games, which arrange this themselves. NVIDIA Reflex does the same job better and wins when both are on, so turn Reflex on in the game if it is there.",
                Best = (g, s, all) => g == Goal.Fast ? V(1, 1, 2) : g == Goal.Smooth ? V(1, 0, 1) : null,
                Why = (g, s) => g == Goal.Fast ? "The least lag this setting can give. Go back to On if a game starts to stutter." : g == Goal.Smooth ? "Less lag in older games, and harmless in the others." : "Not needed for this goal."
            },
            new DriverSetting
            {
                Name = "Power mode", Ids = V(0x1057EB71),
                Choices = new[]
                {
                    C("Normal", "NVIDIA's standard. Slows down when nothing changes on screen.", 5),
                    C("Adaptive", "the older kind of Normal. Slows down a little less.", 0),
                    C("Maximum performance", "stays at high speed as long as the game is open.", 1),
                    C("Steady performance", "holds one speed. Meant for measuring, not for playing.", 3),
                    C("Lowest power", "keeps the card slow. Games will run badly.", 4)
                },
                What = "Whether the card may slow down when there is little to do. In a demanding game it runs at full speed either way.",
                When = "A light or old game stutters although the card is hardly busy. Then try Maximum performance for that one game.",
                Cost = "Maximum performance uses more power and makes more heat in menus and light games. For all games it does that on the desktop too, all day.",
                Best = (g, s, all) => g == Goal.Fast && !all ? V(1) : V(5),
                Why = (g, s) => g == Goal.Fast ? "For one fast game, maximum performance avoids short dips. For all games, Normal is better." : "The card speeds up by itself when a game needs it, and rests when nothing does."
            },
            new DriverSetting
            {
                Name = "Screen refresh rate", Ids = V(0x0064B541),
                Choices = new[] { C("The game decides", "the game picks, and some pick 60.", 0), C("Highest available", "the game gets the fastest speed your screen has.", 1) },
                What = "Some games start at 60 Hz even on a fast screen. Highest available makes them use the full speed.",
                When = "A game feels less smooth than the desktop, or its menu only offers 60 Hz.",
                Cost = "Nothing.",
                Catch = "It only matters in true full screen. Set the refresh rate in Windows' display settings too.",
                Best = (g, s, all) => s.Hz > 60 ? V(1) : null,
                Why = (g, s) => s.Hz > 60 ? "Your screen can do " + s.Hz + " Hz, so use it." : "Nothing to gain on a 60 Hz screen."
            },
            new DriverSetting
            {
                Name = "G-SYNC", Ids = V(0x1194F158, 0x1094F1F7), OnlyAll = true,
                Choices = new[]
                {
                    C("Full screen games", "the safe choice.", 1, 1),
                    C("Full screen and windows", "also for games in a window. A few programs can make the screen flicker.", 2, 2),
                    C("Off", "the screen always runs at one speed.", 0, 0)
                },
                What = "The screen waits for the card instead of the other way around. No tearing and no stutter from a changing frame rate. Also covers FreeSync screens.",
                When = "Turn it on once and leave it. Choose the one with windows if you play borderless and still see tearing.",
                Cost = "Next to nothing.",
                Catch = "The screen's own menu must have it on as well. Some screens flicker in dark scenes when the frame rate jumps. A frame limit helps against that.",
                Best = (g, s, all) => s.VrrPossible && !s.VrrOn ? V(1, 1) : null,
                Why = (g, s) => s.VrrOn ? "Already on, and your screen supports it. Good." : s.VrrPossible ? "Your screen can do it, but it is off." : "Your main screen does not tell the card that it can do this. If it can, look for Adaptive Sync or FreeSync in the screen's own menu."
            },
            new DriverSetting
            {
                Name = "G-SYNC in this game", Ids = V(0x10A879CF, 0x10A879AC), OnlyGame = true,
                Choices = new[] { C("Allowed", "follows the G-SYNC setting for all games.", 0, 0), C("Not in this game", "the screen keeps one fixed speed here.", 4, 4) },
                What = "Switches G-SYNC off for this one game and leaves it on for the rest.",
                When = "The screen flickers or changes brightness in this game only, often in its menus or loading screens.",
                Cost = "Without G-SYNC you get tearing, or lag from V-Sync, in this game.",
                Why = (g, s) => s.VrrOn ? "G-SYNC is on and makes most games better. Only switch it off here if this game flickers." : "G-SYNC is off, so there is nothing to switch off here."
            },
            new DriverSetting
            {
                Name = "Shader cache", Ids = V(0x00198FFF),
                Choices = new[] { C("On", "prepared once, kept on the drive.", 1), C("Off", "prepared again every time. Expect stutter.", 0) },
                What = "Games prepare small programs for the card, called shaders. With the cache on they are kept on the drive and used again the next time.",
                When = "Hardly ever. Some old guides tell you to switch it off for slow hard drives. On an SSD that only makes things worse.",
                Cost = "Some drive space, up to the size below.",
                Best = (g, s, all) => V(1),
                Why = (g, s) => "Off makes nearly every new game stutter."
            },
            new DriverSetting
            {
                Name = "Shader cache size", Ids = V(0x00AC8497), OnlyAll = true,
                Choices = new[] { new Choice_("16 GB", 0x4000), new Choice_("10 GB", 0x2800), new Choice_("100 GB", 0x19000), new Choice_("No limit", 0xffffffff) },
                What = "How much room those shaders may take on your drive. When it is full, the driver throws out old ones.",
                When = "You play several big games, and one you have not played for a while stutters again.",
                Cost = "It only takes the space it needs. Often that is a few GB.",
                Catch = "A new graphics driver empties it, so the first start of each game after an update is slower. Cleaning the graphics cache on the Storage page does the same.",
                Best = (g, s, all) => V(0x19000),
                Why = (g, s) => "Room for many big games, so nothing has to be prepared twice."
            },
            new DriverSetting
            {
                Name = "Prepare shaders while idle", Ids = V(0x00EAD189), OnlyAll = true,
                Choices = new[] { C("Off", "each game does it itself.", 0), C("Light", "uses little of the processor and takes longer.", 1), C("Medium", "in between.", 2), C("Heavy", "done soonest, but the PC is busier meanwhile.", 3) },
                What = "NVIDIA's Auto Shader Compilation. After a driver update, the PC prepares the shaders again while you are not using it, so games start faster and stutter less.",
                When = "You are tired of waiting for \"compiling shaders\" after every driver update.",
                Cost = "The processor works while you are away, so the fans can start for no visible reason. It also takes extra drive space.",
                Catch = "NVIDIA still calls it a test version. It needs driver 595.97 or newer, only works for DirectX 12 games, and only for games you have started before.",
                Why = (g, s) => "Handy but not needed, and NVIDIA still tests it. Light is the one to try."
            },

            new DriverSetting
            {
                Name = "DLSS model", Area = Area.Dlss, Ids = V(0x10E41E01, 0x10E41DF3), OnlyGame = true, Series = 20,
                Choices = new[]
                {
                    C("The game decides", "the version the makers tested.", 0, 0),
                    C("Newest (NVIDIA picks)", "the newest version on this PC, with the model NVIDIA advises.", 1, 0x00ffffff),
                    C("Preset K", "the first transformer model. Clearly sharper than the old ones.", 1, 0xB),
                    C("Preset L", "the second transformer model. Costs more speed.", 1, 0xC),
                    C("Preset M", "also the second transformer model. Costs more speed than K.", 1, 0xD)
                },
                What = "DLSS draws the game smaller and enlarges it with AI. This swaps the game's DLSS version for the newest one, or for one certain AI model.",
                When = "A stable game looks soft, or leaves trails behind moving things, with DLSS on.",
                Cost = "The newer models cost some speed, more on older cards. And there is a real risk that the game does not like the swap.",
                Catch = "The game was not tested with it. If a game flickers, crashes or loses speed, put this back first. The game must have DLSS, and DLSS must be on in the game.",
                Why = (g, s) => "Left alone on purpose. A swapped DLSS version can look better, but it can also crash a game. Try it only on a game that is stable, one game at a time."
            },
            new DriverSetting
            {
                Name = "DLSS quality", Area = Area.Dlss, Ids = V(0x10AFB768), OnlyGame = true, Series = 20,
                Choices = new[]
                {
                    C("The game decides", "uses the game's own menu.", 3),
                    C("DLAA", "drawn at full size, AI only smooths edges. Best picture, no extra speed.", 4),
                    C("Quality", "drawn at 67% of the width and height.", 2),
                    C("Balanced", "drawn at 58%.", 1),
                    C("Performance", "drawn at 50%. Made for 4K screens.", 0),
                    C("Ultra performance", "drawn at 33%. Clearly softer.", 5)
                },
                What = "How small the game is drawn before DLSS enlarges it. This overrules what the game's menu says.",
                When = "The game has DLSS but no good choice for it, for example no DLAA. Otherwise use the game's own menu.",
                Cost = "Smaller is faster but softer. On a 4K screen even Performance still looks good. On a 1080p screen stay with Quality or DLAA.",
                Catch = "The menu in the game keeps showing its own choice. Not every game listens to this.",
                Why = (g, s) => "Set it inside the game. That always works and you can see what is on."
            },
            new DriverSetting
            {
                Name = "DLSS frame generation", Area = Area.Dlss, Ids = V(0x104D6667), OnlyGame = true, Series = 50,
                Choices = new[] { C("The game decides", "uses the game's own menu.", 0), C("2x", "one made-up frame after every real one.", 1), C("3x", "two made-up frames.", 2), C("4x", "three made-up frames.", 3) },
                What = "With frame generation the card makes up extra frames between the real ones. This sets how many, also in games that only offer 2x.",
                When = "The game already runs at 60 real frames or more, has frame generation switched on, and your screen can show far more.",
                Cost = "It looks smoother but does not react faster. Your mouse still follows the real frames, with a little extra lag. Thin things can smear.",
                Catch = "Frame generation must be on in the game itself. For fast shooters leave it off.",
                Why = (g, s) => "Set it inside the game if you can. More made-up frames than your screen can show are wasted."
            },
            new DriverSetting
            {
                Name = "Frame generation version", Area = Area.Dlss, Ids = V(0x10E41E03), OnlyGame = true, Series = 40,
                Choices = new[] { C("The game decides", "the version the makers tested.", 0), C("Newest", "the newest version on this PC.", 1) },
                What = "Swaps the game's frame generation for the newest version on this PC.",
                When = "Frame generation smears or flickers in a game that is stable otherwise.",
                Cost = "Usually no speed. The risk is the same as with the DLSS model: the game was not tested with it.",
                Why = (g, s) => "Left alone on purpose, like the DLSS model. A swapped version can crash a game."
            },
            new DriverSetting
            {
                Name = "Ray reconstruction model", Area = Area.Dlss, Ids = V(0x10E41E02, 0x10E41DF7), OnlyGame = true, Series = 20,
                Choices = new[] { C("The game decides", "the version the makers tested.", 0, 0), C("Newest (NVIDIA picks)", "the newest version, with the model NVIDIA advises.", 1, 0x00ffffff) },
                What = "Ray reconstruction cleans up ray traced light and reflections with AI. This swaps the game's version for the newest one.",
                When = "Reflections or shadows look grainy, or leave trails, in a stable game that uses ray reconstruction.",
                Cost = "The newer model costs some speed, more on RTX 20 and 30 cards.",
                Catch = "It only does something when ray reconstruction is on in the game.",
                Why = (g, s) => "Left alone on purpose, like the DLSS model. A swapped version can crash a game."
            },
            new DriverSetting
            {
                Name = "Smooth Motion", Area = Area.Dlss, Ids = V(0xB0D384C0), OnlyGame = true, Series = 40,
                Choices = new[] { C("Off", "only real frames.", 0), C("On", "one made-up frame after every real one.", 1) },
                What = "Frame generation done by the driver, for games that do not have it themselves. Works with DirectX 11, DirectX 12 and Vulkan.",
                When = "A game without DLSS frame generation is stuck at 60 frames, or your processor is the slow part, and you want it to look smoother.",
                Cost = "The real frame rate drops a little, and there is some extra lag. Text and markers on screen can shimmer when you move.",
                Catch = "Do not combine it with the game's own frame generation. A frame limit counts the made-up frames too. If a game crashes or does not start, put this back first.",
                Why = (g, s) => "Off unless you want it for a certain game. If the game has DLSS frame generation, that looks better, because the game tells it how things move."
            },

            new DriverSetting
            {
                Name = "Texture quality", Area = Area.Picture, Ids = V(0x00CE2691),
                Choices = new[] { C("Quality", "NVIDIA's standard.", 0), C("High quality", "no shortcuts at all.", 0xfffffff6), C("Performance", "more shortcuts, a little shimmer.", 0xa), C("High performance", "the most shortcuts. For very old cards.", 0x14) },
                What = "How carefully the card draws surfaces such as walls and ground.",
                When = "Far surfaces shimmer while you walk: try High quality.",
                Cost = "On a modern card you will hardly see or measure a difference either way.",
                Best = (g, s, all) => g == Goal.Pretty ? V(0xfffffff6) : null,
                Why = (g, s) => g == Goal.Pretty ? "A little less shimmering on far surfaces, for almost no speed." : "The standard is already a good choice."
            },
            new DriverSetting
            {
                Name = "Sharp ground at a distance", Area = Area.Picture, Ids = V(0x10D2BB16, 0x101E61A9), OnlyGame = true,
                Choices = new[] { C("The game decides", "uses the game's own menu.", 0, 1), C("8x", "nearly as sharp as 16x.", 1, 8), C("16x", "the sharpest.", 1, 16) },
                What = "Anisotropic filtering. Keeps roads and floors sharp when you look along them.",
                When = "The ground turns blurry a few steps ahead and the game has no setting for it.",
                Cost = "Almost no speed on any card from the last ten years.",
                Catch = "Works in DirectX 11 and older. A few games show odd shadows or lines with it. Put it back if you see that. It is better to set 16x inside the game if you can.",
                Best = (g, s, all) => g == Goal.Pretty && !all ? V(1, 16) : null,
                Why = (g, s) => g == Goal.Pretty ? "Sharper ground for almost no speed." : "Set it to 16x inside the game."
            },
            new DriverSetting
            {
                Name = "Extra sharp textures", Area = Area.Picture, Ids = V(0x0019BB68),
                Choices = new[] { C("Allowed", "the game may ask for it.", 0), C("Not allowed", "a calmer picture, a little softer.", 1) },
                What = "Some games ask for textures that are sharper than they should be. It looks crisp in a screenshot, but can sparkle when you move. NVIDIA calls this negative LOD bias.",
                When = "Fine patterns such as grass, gravel or fences sparkle in an older game.",
                Cost = "No speed.",
                Catch = "Leave it on Allowed for games with DLSS. DLSS needs it to look sharp.",
                Why = (g, s) => "Games with DLSS need this, so leave it on Allowed."
            },
            new DriverSetting
            {
                Name = "FXAA", Area = Area.Picture, Ids = V(0x1074C972), OnlyGame = true,
                Choices = new[] { C("Off", "the game smooths edges itself.", 0), C("On", "smooths everything a little, text too.", 1) },
                What = "Smooths jagged edges by blurring them slightly after the picture is made.",
                When = "An old game has jagged edges and no setting for it.",
                Cost = "Almost no speed, but the whole picture gets softer, including text.",
                Catch = "Never needed together with DLSS or TAA, which already do this better.",
                Why = (g, s) => "Modern games smooth edges better themselves. This would only blur them."
            },
            new DriverSetting
            {
                Name = "Soft corner shadows", Area = Area.Picture, Ids = V(0x00667329, 0x00664339), OnlyGame = true,
                Choices = new[] { C("The game decides", "nothing is added.", 0, 0), C("Performance", "light shadows, some speed.", 1, 1), C("Quality", "fuller shadows, more speed.", 2, 1) },
                What = "Ambient occlusion. Adds soft shadows in corners and under objects, so things look like they stand on the ground.",
                When = "An older game looks flat and has no such setting itself.",
                Cost = "A clear part of your speed, the most with Quality.",
                Catch = "The driver can only add it to some older games. In most new ones nothing happens. If shadows show through smoke or menus, put it back.",
                Why = (g, s) => "New games have their own, which looks better. This is for older games only."
            },

            new DriverSetting
            {
                Name = "Threaded optimization", Area = Area.Older, Ids = V(0x20C1221E),
                Choices = new[] { C("Automatic", "the driver knows what suits each game.", 0), C("On", "always spreads the work.", 1), C("Off", "one core does it all.", 2) },
                What = "Lets the driver spread its own work over several processor cores.",
                When = "An old OpenGL game, for example an old Minecraft, stutters or crashes: try Off for that game.",
                Cost = "The wrong choice costs speed in one direction or the other. Automatic is right nearly always.",
                Why = (g, s) => "Automatic is right for nearly every game."
            },
            new DriverSetting
            {
                Name = "Vulkan and OpenGL windows", Area = Area.Older, Ids = V(0x20D690F8),
                Choices = new[] { C("Automatic", "the driver chooses.", 2), C("The direct way", "the game's own way. Switching windows can flicker.", 0), C("The Windows way", "handed over like a DirectX game. Smoother switching.", 1) },
                What = "How games that use Vulkan or OpenGL hand their pictures to Windows. NVIDIA calls it the present method.",
                When = "Such a game goes black when you switch windows, or HDR, G-SYNC or recording does not work in it: try The Windows way.",
                Cost = "Normally nothing.",
                Catch = "Does nothing in DirectX games. If a game does not start after changing it, put it back.",
                Why = (g, s) => "Automatic works for most games. Only change it for a game with one of the problems below."
            },
            new DriverSetting
            {
                Name = "Triple buffering", Area = Area.Older, Ids = V(0x20FDD1F9),
                Choices = new[] { C("Off", "NVIDIA's standard.", 0), C("On", "one spare picture is kept ready.", 1) },
                What = "Keeps a spare picture ready, so V-Sync does not halve the frame rate when an OpenGL game is a little too slow.",
                When = "An old OpenGL game drops from 60 straight to 30 with V-Sync on, and you do not have G-SYNC.",
                Cost = "A little graphics memory, and slightly more lag.",
                Catch = "Only works in OpenGL games, and only while V-Sync is on.",
                Why = (g, s) => s.VrrOn ? "Not needed with G-SYNC." : "Only useful in old OpenGL games with V-Sync on."
            },
            new DriverSetting
            {
                Name = "MFAA", Area = Area.Older, Ids = V(0x0098C1AC),
                Choices = new[] { C("Off", "NVIDIA's standard.", 0), C("On", "smoother edges for the same speed, with MSAA on.", 1) },
                What = "Makes the older kind of edge smoothing, called MSAA, look better for the same speed.",
                When = "You play an older game with MSAA on in its menu.",
                Cost = "Almost nothing. In some games edges flicker a little.",
                Catch = "Does nothing in games without MSAA, which is nearly every new game.",
                Why = (g, s) => "Hardly any new game still uses MSAA, so this would do nothing."
            }
        };
        return list.Where(x => screen.Series == 0 || x.Series <= screen.Series).ToArray();
    }
}
