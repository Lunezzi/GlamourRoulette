using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SamplePlugin
{
    /// <summary>
    /// The main "game inside a game" window: a navigation rail, an animated header and one page per section.
    /// The old separate windows (Hub, Strip Roulette, Dare Games, Achievements, Friends) are now pages of this window.
    /// </summary>
    public sealed partial class Plugin
    {
        private const float RailWidth = 238f;

        private int shellSection = 0;       // 0 Home, 1 Strip Roulette, 2 Dare Games, 3 Friends, 4 Achievements
        private bool shellFocusNext = false;
        private bool shellMinimized = false;
        private Vector2 shellLastPos = new Vector2(120, 120);
        private bool rouletteMirror, daresMirror, friendsMirror, achMirror;

        private static readonly string[] NavTitles = { "HOME", "STRIP ROULETTE", "DARE GAMES", "FRIENDS", "ACHIEVEMENTS" };
        private static readonly string[] NavSubs = { "Your dashboard", "Spin for your fate", "Accept a challenge", "Remote control", "Trophies & stats" };
        private static readonly string[] PageTitles = { "Welcome back, Kinkster", "Strip Roulette", "Dare Games", "Friends & Remote Control", "Achievements" };
        private static readonly string[] PageSubs =
        {
            "Choose your game.",
            "Risk your outfit and let fate decide.",
            "Timed, situational and distance challenges.",
            "Decide exactly what your friends can roll on you.",
            "Your trophies and statistics."
        };

        private bool AnyLockActive() => isLocked || Config.IsDareActive || Config.DarePreparationActive || isSpinningDare || isSpinning || Config.HouseLockActive;

        // ------------------------------------------------------------------ window dispatcher
        private void DrawWindows()
        {
            // Old code opens "windows" by setting these flags. They are now pages of the main window.
            if (drawRoulette && !rouletteMirror) { shellSection = 1; drawHub = true; shellFocusNext = true; shellMinimized = false; }
            if (drawDares && !daresMirror) { shellSection = 2; drawHub = true; shellFocusNext = true; shellMinimized = false; }
            if (drawFriends && !friendsMirror) { shellSection = 3; drawHub = true; shellFocusNext = true; shellMinimized = false; }
            if (drawAchievements && !achMirror) { shellSection = 4; drawHub = true; shellFocusNext = true; shellMinimized = false; }
            if (focusRouletteNextFrame) { shellSection = 1; drawHub = true; shellFocusNext = true; shellMinimized = false; focusRouletteNextFrame = false; }
            if (focusDaresNextFrame) { shellSection = 2; drawHub = true; shellFocusNext = true; shellMinimized = false; focusDaresNextFrame = false; }

            // Keep the flags true while their page is showing (some pop-ups use them as their "open" switch).
            drawRoulette = rouletteMirror = drawHub && shellSection == 1;
            drawDares = daresMirror = drawHub && shellSection == 2;
            drawFriends = friendsMirror = drawHub && shellSection == 3;
            drawAchievements = achMirror = drawHub && shellSection == 4;

            if (drawHub) { if (shellMinimized) DrawMiniBar(); else DrawShell(); }
            if (isPunishmentSpin) DrawPunishmentPopup();
        }

        // ------------------------------------------------------------------ the shell
        private void DrawShell()
        {
            PushTheme();
            ImGui.SetNextWindowSize(new Vector2(1080, 720), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSizeConstraints(new Vector2(940, 620), new Vector2(1700, 1200));
            if (shellFocusNext) { ImGui.SetNextWindowFocus(); shellFocusNext = false; }

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            bool open = ImGui.Begin("Glamour Games###GlamourGamesMain", ref drawHub,
                ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse);
            ImGui.PopStyleVar();

            if (open)
            {
                var wp = ImGui.GetWindowPos();
                var ws = ImGui.GetWindowSize();
                var wdl = ImGui.GetWindowDrawList();
                shellLastPos = wp;

                // background gradient, rail panel and divider
                wdl.AddRectFilledMultiColor(wp, new Vector2(wp.X + ws.X, wp.Y + ws.Y), UiCol(UiBgPanel), UiCol(UiBgPanel), UiCol(UiBgDeep), UiCol(UiBgDeep));
                wdl.AddRectFilled(wp, new Vector2(wp.X + RailWidth, wp.Y + ws.Y), UiCol(UiBgDeep, 0.70f), 10f, ImDrawFlags.RoundCornersLeft);
                wdl.AddLine(new Vector2(wp.X + RailWidth, wp.Y + 12), new Vector2(wp.X + RailWidth, wp.Y + ws.Y - 12), UiCol(UiAccent, 0.28f), 1f);

                var clear = new Vector4(0, 0, 0, 0);

                ImGui.PushStyleColor(ImGuiCol.ChildBg, clear); ImGui.PushStyleColor(ImGuiCol.Border, clear);
                bool railOpen = ImGui.BeginChild("##rail", new Vector2(RailWidth, 0), false, ImGuiWindowFlags.NoScrollbar);
                ImGui.PopStyleColor(2);
                if (railOpen) DrawRail();
                ImGui.EndChild();

                ImGui.SameLine(0, 0);

                ImGui.PushStyleColor(ImGuiCol.ChildBg, clear); ImGui.PushStyleColor(ImGuiCol.Border, clear);
                bool contentOpen = ImGui.BeginChild("##content", new Vector2(0, 0), false, ImGuiWindowFlags.NoScrollbar);
                ImGui.PopStyleColor(2);
                if (contentOpen) DrawContent();
                ImGui.EndChild();

                DrawRouletteWarningPopup();
            }
            ImGui.End();
            PopTheme();
        }


        // ------------------------------------------------------------------ minimised bar
        /// <summary>Round minimise button (a dash). Returns true when clicked.</summary>
        private bool UiMinimizeButton(string id)
        {
            var size = new Vector2(28, 28);
            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            var c = new Vector2(pos.X + 14, pos.Y + 14);
            dl.AddCircleFilled(c, 14f, UiCol(hovered ? UiAccent : UiBgRaised, hovered ? 0.85f : 1f));
            dl.AddLine(new Vector2(c.X - 6, c.Y + 4), new Vector2(c.X + 6, c.Y + 4), UiCol(UiText), 2f);
            if (hovered) ImGui.SetTooltip("Minimise");
            return clicked;
        }

        /// <summary>The small bar shown while the main window is minimised.</summary>
        private void DrawMiniBar()
        {
            PushTheme();
            ImGui.SetNextWindowPos(shellLastPos, ImGuiCond.Appearing);
            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar
                      | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            if (ImGui.Begin("Glamour Games Mini###GlamourGamesMini", flags))
            {
                DrawOverlayAccent();
                bool locked = AnyLockActive();
                ImGui.TextColored(UiText, "GLAMOUR GAMES");
                ImGui.SameLine();
                ImGui.TextColored(locked ? UiDanger : UiOk, locked ? "LOCKED" : "FREE");

                if (Config.DarePreparationActive && pendingDareObj != null)
                {
                    double prepLeft = 60 - (DateTime.Now - Config.DarePreparationStartTime).TotalSeconds;
                    if (prepLeft < 0) prepLeft = 0;
                    ImGui.TextColored(UiGold, $"Dare waiting for you: {(int)prepLeft}s left");
                }

                if (UiGlowButton("##miniRestore", "Open", new Vector2(110, 30), UiAccent)) shellMinimized = false;
                ImGui.SameLine();
                if (UiCloseButton("##miniClose")) { drawHub = false; shellMinimized = false; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Close");
            }
            ImGui.End();
            PopTheme();
        }

        // ------------------------------------------------------------------ left rail
        private void DrawStatusLine(Vector4 color, string text)
        {
            var p = ImGui.GetCursorScreenPos();
            float lh = ImGui.GetTextLineHeight();
            ImGui.GetWindowDrawList().AddCircleFilled(new Vector2(p.X + 6, p.Y + lh / 2f), 4f, UiCol(color));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 18);
            ImGui.TextColored(color, text);
        }

        private void DrawRail()
        {
            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();

            // emblem + wordmark
            var c = new Vector2(p.X + 24, p.Y + 30);
            dl.AddCircleFilled(c, 22f, UiCol(UiAccent, 0.30f));
            dl.AddCircleFilled(c, 17f, UiCol(UiAccent));
            dl.AddCircleFilled(c, 11f, UiCol(UiBgDeep));
            dl.AddCircleFilled(c, 5f, UiCol(UiHot));
            float lh = ImGui.GetTextLineHeight();
            dl.AddText(new Vector2(p.X + 56, p.Y + 30 - lh - 1), UiCol(UiText), "GLAMOUR");
            dl.AddText(new Vector2(p.X + 56, p.Y + 31), UiCol(UiHot), "G A M E S");
            ImGui.Dummy(new Vector2(1, 66));

            float w = ImGui.GetContentRegionAvail().X;
            UiGradientLine(w, UiAccent, UiHot);
            ImGui.Dummy(new Vector2(1, 2));

            for (int i = 0; i < NavTitles.Length; i++)
                if (UiNavButton("##nav" + i, NavTitles[i], NavSubs[i], shellSection == i, new Vector2(w, 54))) shellSection = i;

            // bottom block: status + safeword
            float blockHeight = 170f;
            float free = ImGui.GetContentRegionAvail().Y - blockHeight;
            if (free > 0) ImGui.Dummy(new Vector2(1, free));

            UiGradientLine(w, UiAccent, UiAccent);
            DrawStatusLine(isGlamourerConnected ? UiOk : UiDanger, isGlamourerConnected ? "Glamourer connected" : "Glamourer not found");
            DrawStatusLine(Config.RemoteControlPaused ? UiGold : (Config.Friends.Count(x => x.State == PairState.Paired) > 0 ? UiCool : UiDim),
                Config.RemoteControlPaused ? "Remote control paused" : $"{Config.Friends.Count(x => x.State == PairState.Paired)} friend(s) linked");
            DrawStatusLine(AnyLockActive() ? UiDanger : UiOk, AnyLockActive() ? "Locks active" : "Nothing locked");
            ImGui.Spacing();

            bool lockout = DateTime.Now < Config.SafewordLockoutUntil;
            if (lockout)
            {
                TimeSpan rem = Config.SafewordLockoutUntil - DateTime.Now;
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiDanger, $"SAFEWORD LOCKOUT\n{rem.Hours:D2}h {rem.Minutes:D2}m remaining");
                ImGui.PopTextWrapPos();
            }
            else if (AnyLockActive())
            {
                if (UiGlowButton("##safeword", "USE SAFEWORD", new Vector2(w, 40), new Vector4(0.78f, 0.10f, 0.18f, 1f)))
                    ExecuteSafeword();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Ends everything immediately.\n6 hour lockout + Walk of Shame.");
            }
            else
            {
                ImGui.TextColored(UiDim, "Safeword available while\nsomething is active.");
            }
        }

        // ------------------------------------------------------------------ header + page
        private void DrawContent()
        {
            var dl = ImGui.GetWindowDrawList();
            var hp = ImGui.GetCursorScreenPos();
            float cw = ImGui.GetContentRegionAvail().X;
            const float hh = 96f;

            // header band, accent line and a moving shimmer
            dl.AddRectFilledMultiColor(hp, new Vector2(hp.X + cw, hp.Y + hh), UiCol(UiAccent, 0.30f), UiCol(UiHot, 0.14f), UiCol(UiBgDeep, 0f), UiCol(UiBgDeep, 0f));
            dl.AddRectFilledMultiColor(new Vector2(hp.X, hp.Y + hh - 2), new Vector2(hp.X + cw, hp.Y + hh), UiCol(UiAccent), UiCol(UiHot, 0.20f), UiCol(UiHot, 0.20f), UiCol(UiAccent));
            float t = (float)((ImGui.GetTime() * 0.30) % 1.0);
            float sx = hp.X + t * cw;
            float x0 = Math.Max(hp.X, sx - 100f), x1 = Math.Min(hp.X + cw, sx + 100f);
            if (sx > x0) dl.AddRectFilledMultiColor(new Vector2(x0, hp.Y + hh - 2), new Vector2(Math.Min(sx, x1), hp.Y + hh), UiCol(UiText, 0f), UiCol(UiText, 0.9f), UiCol(UiText, 0.9f), UiCol(UiText, 0f));
            if (x1 > sx) dl.AddRectFilledMultiColor(new Vector2(sx, hp.Y + hh - 2), new Vector2(x1, hp.Y + hh), UiCol(UiText, 0.9f), UiCol(UiText, 0f), UiCol(UiText, 0f), UiCol(UiText, 0.9f));

            ImGui.SetCursorScreenPos(new Vector2(hp.X + 12, hp.Y + 14));
            ImGui.SetWindowFontScale(1.7f);
            ImGui.TextColored(UiText, PageTitles[shellSection]);
            ImGui.SetWindowFontScale(1f);
            ImGui.SetCursorScreenPos(new Vector2(hp.X + 14, hp.Y + 56));
            ImGui.TextColored(UiDim, PageSubs[shellSection]);

            // close button and live status chip (top right)
            ImGui.SetCursorScreenPos(new Vector2(hp.X + cw - 42, hp.Y + 14));
            if (UiCloseButton("##closeShell")) { drawHub = false; shellMinimized = false; }
            ImGui.SetCursorScreenPos(new Vector2(hp.X + cw - 76, hp.Y + 14));
            if (UiMinimizeButton("##minShell")) shellMinimized = true;
            bool locked = AnyLockActive();
            string chipText = locked ? "LOCKED" : "FREE";
            float chipW = ImGui.CalcTextSize(chipText).X + 32f;
            UiChipAt(new Vector2(hp.X + cw - 76 - chipW - 12, hp.Y + 16), chipText, locked ? UiDanger : UiOk);

            // sub-page pills
            ImGui.SetCursorScreenPos(new Vector2(hp.X + 12, hp.Y + hh + 12));
            if (shellSection == 1)
            {
                string[] names = { "Play", "Drop Rates", "Settings", "Info & Rules" };
                for (int i = 0; i < names.Length; i++) { if (i > 0) ImGui.SameLine(); if (UiPillTab(names[i], rouletteTab == i)) rouletteTab = i; }
            }
            else if (shellSection == 2)
            {
                string[] names = { "Play", "Settings", "Dare List", "Info & Rules" };
                for (int i = 0; i < names.Length; i++) { if (i > 0) ImGui.SameLine(); if (UiPillTab(names[i], dareTab == i)) dareTab = i; }
            }
            else
            {
                ImGui.Dummy(new Vector2(1, 2));
            }
            ImGui.Dummy(new Vector2(1, 4));

            // the page itself
            var clear = new Vector4(0, 0, 0, 0);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, clear); ImGui.PushStyleColor(ImGuiCol.Border, clear);
            bool bodyOpen = ImGui.BeginChild("##body", new Vector2(0, 0), false);
            ImGui.PopStyleColor(2);
            if (bodyOpen) DrawPage();
            ImGui.EndChild();
        }

        private void DrawPage()
        {
            switch (shellSection)
            {
                case 0: DrawHomePage(); break;
                case 1:
                    if (rouletteTab == 0) DrawPlayTab();
                    else if (rouletteTab == 1) DrawRngTab();
                    else if (rouletteTab == 2) DrawRouletteSettingsTab();
                    else DrawInfoTabContent();
                    break;
                case 2:
                    if (dareTab == 0) DrawDaresPlayTab();
                    else if (dareTab == 1) DrawDaresSettingsTab();
                    else if (dareTab == 2) DrawDareListTab();
                    else DrawDaresPlaceholders(dareTab);
                    break;
                case 3: DrawFriendsContent(); break;
                default: DrawAchievementsTabContent(); break;
            }
        }

        // ------------------------------------------------------------------ the roulette warning (moved from the old window, unchanged)
        private void DrawRouletteWarningPopup()
        {
            bool warnOpen = true;
            if (openWarningNextFrame) { ImGui.OpenPopup("Punishment Warning"); openWarningNextFrame = false; }
            if (ImGui.BeginPopupModal("Punishment Warning", ref warnOpen, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove))
            {
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] WARNING: You are about to lock your outfit!"); ImGui.Separator(); ImGui.Spacing(); ImGui.PushTextWrapPos(350f); ImGui.Text("- You will NOT be able to change these slots via Glamourer until the timer ends."); ImGui.Spacing(); ImGui.Text("- The timer ONLY ticks down while you are logged into the game (In-Game Time)."); ImGui.PopTextWrapPos(); ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            bool skip = Config.SkipTimerWarning; if (ImGui.Checkbox("Don't show this warning again", ref skip)) { Config.SkipTimerWarning = skip; Config.Save(); }
            ImGui.Spacing();
            double elapsed = (DateTime.Now - warningStartTime).TotalSeconds; int waitTime = 3; bool canAgree = elapsed >= waitTime; if (!canAgree) ImGui.BeginDisabled();
            if (ImGui.Button(canAgree ? "I Understand, Spin!" : $"Wait... ({waitTime - (int)elapsed}s)", new Vector2(160, 35))) { ImGui.CloseCurrentPopup(); StartSpinAnimation(); }
            if (!canAgree) ImGui.EndDisabled(); ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.3f, 0.3f, 0.3f, 1.0f)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.4f, 0.4f, 0.4f, 1.0f)); if (ImGui.Button("Cancel", new Vector2(100, 35))) ImGui.CloseCurrentPopup(); ImGui.PopStyleColor(2); ImGui.EndPopup();
            }
        }

        // ------------------------------------------------------------------ home page
        private void UiModeCard(string id, string title, string description, string status, Vector4 statusColor,
            string buttonText, Vector4 accent, float width, float height, Action onEnter)
        {
            if (UiBeginCard(id, new Vector2(width, height), accent))
            {
                var wp = ImGui.GetWindowPos();
                ImGui.GetWindowDrawList().AddRectFilledMultiColor(
                    new Vector2(wp.X + 1, wp.Y + 1), new Vector2(wp.X + width - 1, wp.Y + 5),
                    UiCol(accent), UiCol(accent, 0.10f), UiCol(accent, 0.10f), UiCol(accent));

                ImGui.SetWindowFontScale(1.45f);
                ImGui.TextColored(accent, title);
                ImGui.SetWindowFontScale(1f);
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiDim, description);
                ImGui.PopTextWrapPos();
                ImGui.Spacing();
                ImGui.TextColored(statusColor, status);

                ImGui.SetCursorPosY(ImGui.GetWindowHeight() - 62f);
                if (UiGlowButton(id + "btn", buttonText, new Vector2(ImGui.GetContentRegionAvail().X, 44), accent)) onEnter();
            }
            UiEndCard();
        }

        private static string FormatSpan(TimeSpan t)
        {
            if (t.TotalSeconds < 0) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2}" : $"{t.Minutes:D2}:{t.Seconds:D2}";
        }

        private void DrawHomePage()
        {
            float avail = ImGui.GetContentRegionAvail().X;
            float gap = ImGui.GetStyle().ItemSpacing.X;

            // statistics
            float statW = (avail - gap * 3f) / 4f;
            int totalDares = Math.Max(1, DaresCatalog.Dares.Count());
            UiStatCard("##stat1", "TOTAL SPINS", Config.StatTotalSpins.ToString(), UiAccent, statW); ImGui.SameLine();
            UiStatCard("##stat2", "DARES PLAYED", Config.StatDareSpins.ToString(), UiHot, statW); ImGui.SameLine();
            UiStatCard("##stat3", "CATASTROPHES", Config.StatCatastrophes.ToString(), UiDanger, statW); ImGui.SameLine();
            UiStatCard("##stat4", "DARE ALBUM", $"{Config.UnlockedDares.Count} / {totalDares}", UiGold, statW);

            // the two games
            float modeW = (avail - gap) / 2f;
            string rouletteStatus = isLocked ? $"LOCKED - {FormatSpan(TimeSpan.FromSeconds(remainingLockSeconds))} left" : "Ready to spin";
            string dareStatus = (Config.IsDareActive && activeDareObj != null) ? $"ACTIVE - {activeDareObj.Title}" : "Ready for a dare";

            UiModeCard("##modeRoulette", "STRIP ROULETTE",
                "Risk your current outfit in a game of chance. Set a timer and let fate decide what you lose.",
                rouletteStatus, isLocked ? UiDanger : UiOk, "ENTER ROULETTE", UiHot, modeW, 196f,
                () => { shellSection = 1; rouletteTab = 0; });
            ImGui.SameLine();
            UiModeCard("##modeDares", "DARE GAMES",
                "Accept situational, timed and distance challenges. Movement, door and teleport locks are enforced.",
                dareStatus, Config.IsDareActive ? UiDanger : UiOk, "ENTER DARE GAMES", UiAccent, modeW, 196f,
                () => { shellSection = 2; dareTab = 0; });

            // live status
            if (UiBeginCard("##live", new Vector2(avail, 214), UiCool))
            {
                UiSectionTitle("LIVE STATUS", UiCool);
                bool any = false;
                float barW = ImGui.GetContentRegionAvail().X;

                if (isLocked)
                {
                    any = true;
                    ImGui.TextColored(UiDim, "Roulette lock");
                    float frac = Config.TotalLockTimeSeconds > 0 ? (float)(remainingLockSeconds / Config.TotalLockTimeSeconds) : 0f;
                    UiProgress(frac, new Vector2(barW, 22), UiHot, UiAccent, FormatSpan(TimeSpan.FromSeconds(remainingLockSeconds)) + " left");
                }

                if (Config.IsDareActive && activeDareObj != null)
                {
                    any = true;
                    ImGui.TextColored(UiDim, "Dare: " + activeDareObj.Title);
                    if (activeDareObj.Type == DareType.WalkOnly && activeDareObj.TargetDistanceMeters > 0)
                    {
                        float frac = Config.AccumulatedDistance / activeDareObj.TargetDistanceMeters;
                        UiProgress(frac, new Vector2(barW, 22), UiAccent, UiCool, $"{Config.AccumulatedDistance:0.0} / {activeDareObj.TargetDistanceMeters:0.0} m");
                    }
                    else if (activeDareObj.Type == DareType.ChatAction)
                    {
                        UiProgress(0f, new Vector2(barW, 22), UiAccent, UiCool, "Awaiting your confession in chat");
                    }
                    else if (activeDareObj.TotalDurationSeconds > 0)
                    {
                        TimeSpan left = TimeSpan.FromSeconds(activeDareObj.TotalDurationSeconds) - (DateTime.Now - Config.DareStartTime);
                        float frac = (float)(left.TotalSeconds / activeDareObj.TotalDurationSeconds);
                        UiProgress(frac, new Vector2(barW, 22), UiAccent, UiHot, FormatSpan(left) + " left");
                    }
                }

                if (Config.HouseLockActive)
                {
                    any = true;
                    ImGui.TextColored(UiDim, "House Lock");
                    ImGui.TextColored(UiGold, $"Locked in - {FormatSpan(Config.HouseLockEndTime - DateTime.Now)} left");
                }

                if (!any)
                {
                    ImGui.Spacing();
                    ImGui.TextColored(UiOk, "All clear. Nothing is locked and you are free.");
                    ImGui.TextColored(UiDim, "Pick a game above to begin.");
                }
            }
            UiEndCard();
        }
    }
}
