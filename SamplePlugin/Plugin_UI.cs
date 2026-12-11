#pragma warning disable CS0618

using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Glamourer.Api.Enums;
using Dalamud.Game.ClientState.Conditions;

namespace SamplePlugin
{
    public sealed partial class Plugin
    {
        private int dareTab = 0;
        private int dareListFilter = 0;
        private bool openDareWarningNextFrame = false;

        private bool focusRouletteNextFrame = false;
        private bool focusDaresNextFrame = false;

        private int achCategoryFilter = 0;
        private int achStatusFilter = 0;

        private void DrawOverlay()
        {
            if (!ClientState.IsLoggedIn) return;

            bool showRoulette = isLocked && !Config.IsDareActive && Config.ShowRouletteOverlay;
            bool showDare = Config.IsDareActive && activeDareObj != null && Config.ShowDareOverlay;

            if (showRoulette || showDare)
            {
                ImGuiWindowFlags overlayFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing;
                if (Config.OverlayPinned) overlayFlags |= ImGuiWindowFlags.NoMove;
                ImGui.SetNextWindowBgAlpha(Config.OverlayOpacity);
                PushTheme();
                if (ImGui.Begin("GlamourRouletteOverlay", overlayFlags))
                {
                    DrawOverlayAccent();
                    if (showDare)
                    {
                        TimeSpan elapsed = DateTime.Now - Config.DareStartTime;
                        TimeSpan clampedElapsed = elapsed.TotalSeconds < 0 ? TimeSpan.Zero : elapsed;
                        TimeSpan remaining = TimeSpan.FromSeconds(activeDareObj!.TotalDurationSeconds) - elapsed;
                        if (remaining.TotalSeconds < 0) remaining = TimeSpan.Zero;

                        bool isPenalized = (DateTime.Now - lastPenaltyTime).TotalSeconds < 2.0;
                        bool pulse = isPenalized && DateTime.Now.Millisecond % 500 < 250;
                        Vector4 highlightColor = pulse ? new Vector4(1, 0.2f, 0.2f, 1) : new Vector4(1, 1, 1, 1);
                        Vector4 distColor = pulse ? new Vector4(1, 0.2f, 0.2f, 1) : new Vector4(0.9f, 0.9f, 0.4f, 1);

                        ImGui.TextColored(new Vector4(1, 0.4f, 0.6f, 1), "[ DARE ACTIVE ]");
                        ImGui.Text(activeDareObj!.Title);
                        ImGui.Separator();

                        if (activeDareObj!.Type == DareType.ChatAction)
                        {
                            ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), "Awaiting Chat Confession...");
                            ImGui.TextWrapped($"Phrase: {activeDareObj!.RequiredChatPhrase}");
                        }
                        else if (activeDareObj!.Type == DareType.WalkOnly && activeDareObj!.TargetDistanceMeters > 0)
                        {
                            ImGui.TextColored(distColor, $"Distance: {Config.AccumulatedDistance:0.0} / {activeDareObj!.TargetDistanceMeters:0.0}m");
                        }
                        else if (activeDareObj!.TotalDurationSeconds > 0)
                        {
                            ImGui.TextColored(highlightColor, $"Time Remaining: {remaining.Hours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}");
                        }

                        if (activeDareObj!.RequiredLocation != DareLocation.Anywhere)
                        {
                            ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1), $"Zone: {activeDareObj!.RequiredLocation}");
                        }

                        if (activeDareObj!.Type == DareType.WalkOnly) ImGui.TextColored(new Vector4(0.9f, 0.4f, 0.4f, 1), "[SPEED SCANNER ACTIVE - DO NOT RUN!]");
                        else if (activeDareObj!.Type == DareType.StationaryLock) ImGui.TextColored(new Vector4(0.9f, 0.4f, 0.4f, 1), "[MOTION SENSOR ACTIVE - DO NOT MOVE!]");
                        else if (activeDareObj!.Type == DareType.ConstantMotion) ImGui.TextColored(new Vector4(0.9f, 0.4f, 0.4f, 1), "[SHARK SENSOR ACTIVE - DO NOT STOP!]");

                        if (activeDareObj!.Type == DareType.ProgressiveStrip)
                        {
                            TimeSpan stepRem = TimeSpan.FromSeconds(activeDareObj!.IntervalSeconds) - (DateTime.Now - Config.LastProgressiveStep); if (stepRem.TotalSeconds < 0) stepRem = TimeSpan.Zero;
                            ImGui.TextColored(new Vector4(0.8f, 0.2f, 0.2f, 1), $"Next strip: {stepRem.Minutes:D2}:{stepRem.Seconds:D2}");
                        }
                        else if (activeDareObj!.Type == DareType.RussianRoulette)
                        {
                            double nextClick = activeDareObj!.IntervalSeconds - (DateTime.Now - Config.LastRussianRouletteTick).TotalSeconds;
                            if (nextClick < 0) nextClick = 0;
                            ImGui.TextColored(new Vector4(0.8f, 0.2f, 0.2f, 1), $"Next Click in: {nextClick:0.0}s ({activeDareObj!.SlotsPerStep}% Risk)");
                        }
                        else if (activeDareObj!.Type == DareType.PublicSpeaker)
                        {
                            double cdRemaining = 0;
                            if (Config.LastPublicSpeakerTime != DateTime.MinValue) cdRemaining = activeDareObj!.IntervalSeconds - (DateTime.Now - Config.LastPublicSpeakerTime).TotalSeconds;
                            if (cdRemaining < 0) cdRemaining = 0;

                            ImGui.Separator();
                            ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), $"Progress: [ {Config.PublicSpeakerCount} / {activeDareObj!.EmoteSteps} ]");
                            if (cdRemaining > 0) ImGui.TextColored(new Vector4(0.9f, 0.9f, 0.4f, 1), $"Cooldown: {cdRemaining:0.0}s");
                            else ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1), "Ready to speak!");
                        }
                        else if (activeDareObj!.EmoteSteps > 1)
                        {
                            double timePerStep = activeDareObj!.TotalDurationSeconds / (double)activeDareObj!.EmoteSteps;
                            int currentStep = (int)(clampedElapsed.TotalSeconds / timePerStep) + 1;
                            if (currentStep > activeDareObj!.EmoteSteps) currentStep = activeDareObj!.EmoteSteps;
                            if (currentStep < 1) currentStep = 1;
                            double stepRemainingSecs = timePerStep - (clampedElapsed.TotalSeconds % timePerStep); if (stepRemainingSecs < 0) stepRemainingSecs = 0; TimeSpan stepRem = TimeSpan.FromSeconds(stepRemainingSecs);
                            ImGui.Separator(); ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), $"Current Pose: [ {currentStep} / {activeDareObj!.EmoteSteps} ]"); ImGui.TextColored(new Vector4(0.9f, 0.9f, 0.4f, 1), $"Switch Pose In: {stepRem.Minutes:D2}:{stepRem.Seconds:D2}");
                        }

                        if (isViolatingLocation)
                        {
                            double graceRemaining = 15 - (DateTime.Now - locationViolationStartTime).TotalSeconds; if (graceRemaining < 0) graceRemaining = 0;
                            ImGui.Spacing(); ImGui.TextColored(new Vector4(1, 0.2f, 0.2f, 1), "WRONG LOCATION! Return quickly!"); ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(1f, 0.1f, 0.1f, 1f)); ImGui.ProgressBar((float)(graceRemaining / 15f), new Vector2(-1, 15), $"{graceRemaining:0.0}s"); ImGui.PopStyleColor();
                        }
                    }

                    if (showDare && showRoulette) { ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing(); }

                    if (showRoulette)
                    {
                        TimeSpan remaining = TimeSpan.FromSeconds(remainingLockSeconds); string timeString = remaining.Hours > 0 ? $"{remaining.Hours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}" : $"{remaining.Minutes:D2}:{remaining.Seconds:D2}";
                        ImGui.TextColored(new Vector4(0.9f, 0.4f, 0.9f, 1), "Roulette Timer"); ImGui.Separator(); ImGui.TextColored(new Vector4(1, 1, 1, 1), $"[ {timeString} ]");
                    }
                }
                ImGui.End();
                PopTheme();
            }
        }


        private void DrawCoopOverlay()
        {
            if (!hasPendingCoopRequest) return;
            PushTheme(); ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse;
            if (ImGui.Begin("Co-Op Spin Request", flags))
            {
                ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), $"{pendingRequesterName} wants to spin the roulette!"); ImGui.Separator(); ImGui.Spacing();
                if (pendingReqH == 0 && pendingReqM == 0 && pendingReqS == 0) ImGui.TextColored(new Vector4(0.4f, 1.0f, 0.4f, 1), "Requested Lock: NONE (Unlocked)"); else { ImGui.TextColored(new Vector4(1.0f, 0.4f, 0.4f, 1), $"Requested Lock: {pendingReqH}h {pendingReqM}m {pendingReqS}s"); ImGui.TextWrapped("Accepting this will lock your outfit for this duration!"); }
                ImGui.Spacing(); ImGui.Spacing(); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.6f, 0.3f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.3f, 0.7f, 0.4f, 1));

                if (ImGui.Button("Accept", new Vector2(120, 35)))
                {
                    Config.LockHours = pendingReqH; Config.LockMinutes = pendingReqM; Config.LockSeconds = pendingReqS;
                    inputHoursStr = pendingReqH.ToString(); inputMinutesStr = pendingReqM.ToString(); inputSecondsStr = pendingReqS.ToString();
                    Config.StatCoopAccepted++; Config.Save();
                    hasPendingCoopRequest = false;

                    drawRoulette = true;
                    rouletteTab = 0;
                    focusRouletteNextFrame = true;

                    bool hasDuration = Config.LockHours > 0 || Config.LockMinutes > 0 || Config.LockSeconds > 0;
                    if (hasDuration && !Config.SkipTimerWarning) { openWarningNextFrame = true; warningStartTime = DateTime.Now; }
                    else StartSpinAnimation();
                }
                ImGui.PopStyleColor(2); ImGui.SameLine(); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.4f, 0.2f, 0.2f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.5f, 0.3f, 0.3f, 1)); if (ImGui.Button("Decline", new Vector2(120, 35))) hasPendingCoopRequest = false; ImGui.PopStyleColor(2);
            }
            ImGui.End(); PopTheme();
        }

        private void DrawDareCoopOverlay()
        {
            if (hasPendingDareRequest && !Config.IsDareActive && !Config.DarePreparationActive)
            {
                PushTheme(); ImGuiWindowFlags flagsReq = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse;
                if (Config.OverlayPinned) flagsReq |= ImGuiWindowFlags.NoMove;

                if (ImGui.Begin("Dare Co-Op Request", flagsReq))
                {
                    ImGui.TextColored(new Vector4(1, 0.4f, 1f, 1), "[ INCOMING DARE REQUEST ]");
                    ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), $"{pendingDareRequesterName} has challenged you!");
                    ImGui.Separator(); ImGui.Spacing();

                    Vector4 diffColor = pendingDareReqDifficulty == DareDifficulty.Hard ? new Vector4(1.0f, 0.3f, 0.3f, 1) : (pendingDareReqDifficulty == DareDifficulty.Medium ? new Vector4(1.0f, 0.8f, 0.2f, 1) : new Vector4(0.4f, 1.0f, 0.4f, 1));
                    ImGui.TextColored(diffColor, $"Requested Difficulty: {pendingDareReqDifficulty}");

                    if (pendingDareReqDifficulty == DareDifficulty.Hard) ImGui.TextWrapped("Accepting will force you into Hard Mode (No Abortion)!");
                    else if (pendingDareReqDifficulty == DareDifficulty.Medium) ImGui.TextWrapped("Accepting will put you in Medium Mode (Punishment for Abortion)!");
                    else ImGui.TextWrapped("Easy Mode: You can abort anytime without consequences.");

                    ImGui.Spacing(); ImGui.Spacing();
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.6f, 0.3f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.3f, 0.7f, 0.4f, 1));

                    if (ImGui.Button("Accept Dare", new Vector2(120, 35)))
                    {
                        Config.DareDifficulty = pendingDareReqDifficulty;
                        Config.StatDareCoopAccepted++;
                        Config.Save();
                        hasPendingDareRequest = false;

                        drawDares = true;
                        dareTab = 0;
                        focusDaresNextFrame = true;

                        bool showWarning = false;
                        if (Config.DareDifficulty == DareDifficulty.Hard && !Config.SkipDareWarningHard) showWarning = true;
                        if (Config.DareDifficulty == DareDifficulty.Medium && !Config.SkipDareWarningMedium) showWarning = true;

                        if (showWarning)
                        {
                            openDareWarningNextFrame = true;
                        }
                        else
                        {
                            StartDareSpin();
                        }
                    }
                    ImGui.PopStyleColor(2); ImGui.SameLine();

                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.4f, 0.2f, 0.2f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.5f, 0.3f, 0.3f, 1));
                    if (ImGui.Button("Decline", new Vector2(120, 35))) hasPendingDareRequest = false;
                    ImGui.PopStyleColor(2);
                }
                ImGui.End(); PopTheme();
            }
        }



        private void DrawPunishmentPopup()
        {
            PushTheme();
            ImGui.SetNextWindowSizeConstraints(new Vector2(400, 200), new Vector2(600, 400));
            if (ImGui.Begin("Dare Punishment!", ref isPunishmentSpin, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextColored(new Vector4(1, 0.3f, 0.3f, 1), "The roulette claims its toll.");
                ImGui.Separator(); ImGui.Spacing();

                if (isSpinning || isRevealing)
                {
                    ImGui.SetWindowFontScale(1.2f);
                    Vector4 color = isSpinning ? new Vector4(1, 0.9f, 0.4f, 1) : (isCatastrophe ? new Vector4(1, 0.3f, 0.3f, 1) : (isForfeit ? new Vector4(1, 0.5f, 0, 1) : new Vector4(0.4f, 1, 0.4f, 1)));
                    string displayText = isSpinning ? $"{currentVisualResult}" : $" {currentVisualResult} ";
                    ImGui.TextColored(color, displayText);
                    ImGui.SetWindowFontScale(1.0f);
                }
                else
                {
                    ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), $"Result: {lastSpinResult.Replace("[D] ", "").Replace("[R] ", "")}");
                    foreach (var slotInfo in finalResultToApply.Select(slot => availableSlots.First(s => s.Slot == slot)).OrderBy(s => s.SortOrder).ToList())
                        ImGui.BulletText(GetImmersiveText(slotInfo.Slot));
                    ImGui.Spacing();
                    if (ImGui.Button("Accept Fate", new Vector2(-1, 35))) isPunishmentSpin = false;
                }
            }
            ImGui.End(); PopTheme();
        }




        private void DrawPlayTab()
        {
            bool saveNeeded = false;

            if (Config.IsDareActive || Config.DarePreparationActive)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.3f, 0.05f, 0.05f, 0.8f));
                if (ImGui.BeginChild("DareWarning", new Vector2(0, 60), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] A DARE IS CURRENTLY ACTIVE!");
                    ImGui.TextWrapped("Standard Roulette spins are disabled until the Dare is completed or aborted.");
                }
                ImGui.EndChild(); ImGui.PopStyleColor(); return;
            }

            if (!isGlamourerConnected) { ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.3f, 0.05f, 0.05f, 0.8f)); if (ImGui.BeginChild("GlamourerWarning", new Vector2(0, 60), true, ImGuiWindowFlags.NoScrollbar)) { ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] WARNING: Glamourer is not connected!"); ImGui.TextWrapped("The roulette cannot change your outfit without Glamourer running."); } ImGui.EndChild(); ImGui.PopStyleColor(); ImGui.Spacing(); }
            if (ImGui.BeginChild("SlotsCol", new Vector2(250, 0), false, ImGuiWindowFlags.None))
            {
                if (ImGui.BeginChild("RiskPanel", new Vector2(0, 290), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Risk Your Outfit"); ImGui.Separator(); ImGui.Spacing();
                    if (ImGui.Button("Select All", new Vector2(90, 25))) { foreach (var s in availableSlots) { s.IsEnabled = true; Config.SlotStates[s.Slot] = true; } saveNeeded = true; }
                    ImGui.SameLine();
                    if (ImGui.Button("Unselect", new Vector2(90, 25))) { foreach (var s in availableSlots) { s.IsEnabled = false; Config.SlotStates[s.Slot] = false; } saveNeeded = true; }
                    ImGui.Spacing();
                    ImGui.Columns(2, "slotsColumns", false);
                    foreach (var slotInfo in availableSlots.OrderBy(s => s.SortOrder).ToList()) { bool isEnabled = slotInfo.IsEnabled; if (ImGui.Checkbox(slotInfo.Name, ref isEnabled)) { slotInfo.IsEnabled = isEnabled; Config.SlotStates[slotInfo.Slot] = isEnabled; saveNeeded = true; } ImGui.NextColumn(); }
                    ImGui.Columns(1); ImGui.EndChild();
                }
                ImGui.Spacing();
                if (ImGui.BeginChild("ModifiersPanel", new Vector2(0, 85), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.Spacing(); float currentRisk = 0f; foreach (var slotInfo in availableSlots.Where(s => s.IsEnabled)) { if (slotInfo.Slot == ApiEquipSlot.Body || slotInfo.Slot == ApiEquipSlot.Legs) currentRisk += 0.25f; else if (slotInfo.Slot == ApiEquipSlot.Head || slotInfo.Slot == ApiEquipSlot.Hands || slotInfo.Slot == ApiEquipSlot.Feet) currentRisk += 0.10f; else currentRisk += 0.05f; }
                    currentRisk = Math.Clamp(currentRisk, 0f, 1f);
                    Vector4 riskColor = new Vector4(0.2f, 0.8f, 0.2f, 1f); if (currentRisk >= 0.4f) riskColor = new Vector4(0.8f, 0.8f, 0.2f, 1f); if (currentRisk >= 0.7f) riskColor = new Vector4(0.9f, 0.3f, 0.3f, 1f); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Risk Level"); ImGui.PushStyleColor(ImGuiCol.PlotHistogram, riskColor); ImGui.ProgressBar(currentRisk, new Vector2(-1, 8), ""); ImGui.PopStyleColor(); ImGui.EndChild();
                }
                ImGui.EndChild();
            }
            ImGui.SameLine();
            if (ImGui.BeginChild("ActionCol", new Vector2(0, 0), false, ImGuiWindowFlags.None))
            {
                if (!isLocked && !isSpinning && !isRevealing)
                {
                    if (ImGui.BeginChild("DurationPanel", new Vector2(0, 100), true, ImGuiWindowFlags.NoScrollbar))
                    {
                        ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Punishment Duration"); ImGui.Separator(); ImGui.Spacing();
                        float inputWidth = 45f; var inputFlags = ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.AutoSelectAll;
                        ImGui.SetNextItemWidth(inputWidth); if (ImGui.InputText("h##H", ref inputHoursStr, 3, inputFlags)) { Config.LockHours = string.IsNullOrEmpty(inputHoursStr) ? 0 : Math.Clamp(int.Parse(inputHoursStr), 0, 99); saveNeeded = true; }
                        if (ImGui.IsItemDeactivated() && string.IsNullOrEmpty(inputHoursStr)) inputHoursStr = "0"; ImGui.SameLine(85);
                        ImGui.SetNextItemWidth(inputWidth); if (ImGui.InputText("m##M", ref inputMinutesStr, 3, inputFlags)) { Config.LockMinutes = string.IsNullOrEmpty(inputMinutesStr) ? 0 : Math.Clamp(int.Parse(inputMinutesStr), 0, 59); saveNeeded = true; }
                        if (ImGui.IsItemDeactivated() && string.IsNullOrEmpty(inputMinutesStr)) inputMinutesStr = "0"; ImGui.SameLine(160);
                        ImGui.SetNextItemWidth(inputWidth); if (ImGui.InputText("s##S", ref inputSecondsStr, 3, inputFlags)) { Config.LockSeconds = string.IsNullOrEmpty(inputSecondsStr) ? 0 : Math.Clamp(int.Parse(inputSecondsStr), 0, 59); saveNeeded = true; }
                        if (ImGui.IsItemDeactivated() && string.IsNullOrEmpty(inputSecondsStr)) inputSecondsStr = "0"; ImGui.EndChild();
                    }
                    ImGui.Spacing();

                    var activeSlots = availableSlots.Where(s => s.IsEnabled).ToList();
                    bool isLockoutActive = DateTime.Now < Config.SafewordLockoutUntil;

                    if (!isGlamourerConnected || isLockoutActive) ImGui.BeginDisabled();
                    if (activeSlots.Count > 0) { ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.8f, 0.2f, 0.4f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.9f, 0.3f, 0.5f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(1.0f, 0.4f, 0.6f, 1)); if (ImGui.Button("SPIN THE ROULETTE", new Vector2(-1, 60))) { bool hasDuration = Config.LockHours > 0 || Config.LockMinutes > 0 || Config.LockSeconds > 0; if (hasDuration && !Config.SkipTimerWarning) { openWarningNextFrame = true; warningStartTime = DateTime.Now; } else StartSpinAnimation(); } ImGui.PopStyleColor(3); } else ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "Please select at least one slot to spin!");
                    if (!isGlamourerConnected || isLockoutActive) ImGui.EndDisabled();

                    if (isLockoutActive) ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "You are locked out for using the Safeword.");
                }
                else if (isSpinning || isRevealing)
                {
                    if (ImGui.BeginChild("SpinningPanel", new Vector2(0, 160), true, ImGuiWindowFlags.NoScrollbar))
                    {
                        ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), isSpinning ? "Fate is Deciding..." : "The roulette has spoken!"); ImGui.Separator(); ImGui.Spacing();
                        ImGui.SetWindowFontScale(1.2f); Vector4 color = isSpinning ? new Vector4(1, 0.9f, 0.4f, 1) : (isCatastrophe ? new Vector4(1, 0.3f, 0.3f, 1) : (isForfeit ? new Vector4(1, 0.5f, 0, 1) : new Vector4(0.4f, 1, 0.4f, 1))); string displayText = isSpinning ? $"{currentVisualResult}" : $" {currentVisualResult} "; ImGui.TextColored(color, displayText); ImGui.SetWindowFontScale(1.0f);
                        ImGui.Spacing(); ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f); ImGui.Button("Spinning...", new Vector2(-1, 40)); ImGui.PopStyleVar(); ImGui.EndChild();
                    }
                }

                if (isLocked && lastSpinResult.StartsWith("[R]"))
                {
                    if (ImGui.BeginChild("LockedPanel", new Vector2(0, 240), true, ImGuiWindowFlags.NoScrollbar))
                    {
                        ImGui.Spacing(); ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "SYSTEM LOCKED"); ImGui.Separator(); ImGui.Spacing();
                        TimeSpan remaining = TimeSpan.FromSeconds(remainingLockSeconds); string timeString = remaining.Hours > 0 ? $"{remaining.Hours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}" : $"{remaining.Minutes:D2}:{remaining.Seconds:D2}";
                        ImGui.TextColored(new Vector4(1, 1, 1, 1), $"Time Remaining: {timeString}"); float progress = Config.TotalLockTimeSeconds > 0 ? 1.0f - (float)(remainingLockSeconds / Config.TotalLockTimeSeconds) : 0f; ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(0.8f, 0.2f, 0.4f, 1f)); ImGui.ProgressBar(progress, new Vector2(-1, 6), ""); ImGui.PopStyleColor(); ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                        Vector4 lastResColor = isCatastrophe ? new Vector4(1, 0.3f, 0.3f, 1) : (isForfeit ? new Vector4(1, 0.6f, 0.2f, 1) : new Vector4(0.8f, 0.6f, 1.0f, 1));
                        ImGui.TextColored(lastResColor, $"Result: {lastSpinResult.Replace("[R] ", "")}");
                        foreach (var slotInfo in finalResultToApply.Select(slot => availableSlots.First(s => s.Slot == slot)).OrderBy(s => s.SortOrder).ToList()) ImGui.BulletText(GetImmersiveText(slotInfo.Slot)); ImGui.EndChild();
                    }
                    DrawRpMessagePreview();
                }

                if (finalResultToApply.Length > 0 && !isSpinning && !isRevealing && !isLocked && lastSpinResult.StartsWith("[R]"))
                {
                    if (ImGui.BeginChild("RollStatusPanel", new Vector2(0, 140), true, ImGuiWindowFlags.AlwaysAutoResize))
                    {
                        ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Previous Roll Status"); ImGui.Separator(); ImGui.Spacing();
                        Vector4 lastResColor = isCatastrophe ? new Vector4(1, 0.3f, 0.3f, 1) : (isForfeit ? new Vector4(1, 0.6f, 0.2f, 1) : new Vector4(0.8f, 0.6f, 1.0f, 1));
                        ImGui.TextColored(lastResColor, $"Result: {lastSpinResult.Replace("[R] ", "")}");
                        foreach (var slotInfo in finalResultToApply.Select(slot => availableSlots.First(s => s.Slot == slot)).OrderBy(s => s.SortOrder).ToList()) ImGui.BulletText(GetImmersiveText(slotInfo.Slot)); ImGui.EndChild();
                    }
                    ImGui.Spacing();
                    if (ImGui.BeginChild("RestorePanel", new Vector2(0, 150), true, ImGuiWindowFlags.AlwaysAutoResize))
                    {
                        ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Restore Glamour Options"); ImGui.Separator(); ImGui.Spacing();
                        int rb = Config.RestoreBehavior; ImGui.RadioButton("Automation State", ref rb, 0); ImGui.SameLine(); ImGui.RadioButton("Specific Preset", ref rb, 1); if (rb != Config.RestoreBehavior) { Config.RestoreBehavior = rb; saveNeeded = true; }
                        if (Config.RestoreBehavior == 1) { ImGui.SetNextItemWidth(-1); if (ImGui.BeginCombo("##presetCombo", string.IsNullOrEmpty(Config.SelectedPresetName) ? "Select a preset..." : Config.SelectedPresetName)) { try { var designs = getDesignListIpc.Invoke(); foreach (var design in designs) { if (ImGui.Selectable(design.Value, Config.SelectedPresetGuid == design.Key)) { Config.SelectedPresetGuid = design.Key; Config.SelectedPresetName = design.Value; saveNeeded = true; } } } catch { ImGui.Selectable("Failed to load presets.", false); } ImGui.EndCombo(); } }
                        ImGui.Spacing();
                        if (!isGlamourerConnected) ImGui.BeginDisabled(); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.6f, 0.3f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.3f, 0.7f, 0.4f, 1));
                        if (ImGui.Button("Restore Look", new Vector2(-1, 35)))
                        {
                            try { if (Config.RestoreBehavior == 0) revertToAutoIpc.Invoke(0, 0u); else if (Config.SelectedPresetGuid != Guid.Empty) applyDesignIpc.Invoke(Config.SelectedPresetGuid, 0); } catch (Exception ex) { ChatGui.PrintError($"[Glamour Roulette Error] {ex.Message}"); }
                            lastSpinResult = "Glamour Restored!"; Config.LastSpinResultText = lastSpinResult; Config.StatRestores++; restoreTime = DateTime.Now; saveNeeded = true;
                        }
                        ImGui.PopStyleColor(2); if (!isGlamourerConnected) ImGui.EndDisabled(); ImGui.EndChild();
                    }
                    DrawRpMessagePreview();
                }
                else if (lastSpinResult == "Glamour Restored!")
                {
                    if ((DateTime.Now - restoreTime).TotalSeconds < 4) { ImGui.Spacing(); ImGui.TextColored(new Vector4(0.3f, 1f, 0.3f, 1f), "Your original outfit has been restored!"); }
                    else { lastSpinResult = "Ready to spin!"; Config.LastSpinResultText = lastSpinResult; finalResultToApply = Array.Empty<ApiEquipSlot>(); Config.LastRpMessage = ""; saveNeeded = true; }
                }
                ImGui.EndChild();
            }
            if (saveNeeded) Config.Save();
        }

        private void DrawDaresPlayTab()
        {
            if (Config.IsDareActive && activeDareObj != null)
            {
                ImGui.TextColored(new Vector4(1, 0.3f, 0.3f, 1), "DARE IN PROGRESS"); ImGui.Separator(); ImGui.Spacing();
                ImGui.SetWindowFontScale(1.2f); ImGui.TextColored(new Vector4(1, 0.6f, 0.6f, 1), activeDareObj!.Title); ImGui.SetWindowFontScale(1.0f);
                ImGui.PushTextWrapPos(0f); ImGui.TextWrapped(activeDareObj!.Description); ImGui.PopTextWrapPos(); ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                TimeSpan elapsed = DateTime.Now - Config.DareStartTime;
                TimeSpan remaining = TimeSpan.FromSeconds(activeDareObj!.TotalDurationSeconds) - elapsed;
                if (remaining.TotalSeconds < 0) remaining = TimeSpan.Zero;

                bool isPenalized = (DateTime.Now - lastPenaltyTime).TotalSeconds < 2.0;
                bool pulse = isPenalized && DateTime.Now.Millisecond % 500 < 250;
                Vector4 highlightColor = pulse ? new Vector4(1, 0.2f, 0.2f, 1) : new Vector4(1, 1, 1, 1);
                Vector4 distColor = pulse ? new Vector4(1, 0.2f, 0.2f, 1) : new Vector4(0.9f, 0.9f, 0.4f, 1);

                if (activeDareObj!.Type == DareType.ChatAction)
                {
                    ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), "Awaiting your confession in chat...");
                    ImGui.TextWrapped($"You must type exactly: \"{activeDareObj!.RequiredChatPhrase}\"");
                    ImGui.Spacing();
                    if (ImGui.Button("Copy Phrase", new Vector2(150, 25))) { try { ImGui.SetClipboardText(activeDareObj!.RequiredChatPhrase); } catch { } }
                }
                else if (activeDareObj!.Type == DareType.PublicSpeaker)
                {
                    ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), $"Public Speaker: {Config.PublicSpeakerCount} / {activeDareObj!.EmoteSteps} messages sent");
                    ImGui.TextWrapped($"You must type exactly: \"{activeDareObj!.RequiredChatPhrase}\"");

                    double cdRemaining = 0;
                    if (Config.LastPublicSpeakerTime != DateTime.MinValue) cdRemaining = activeDareObj!.IntervalSeconds - (DateTime.Now - Config.LastPublicSpeakerTime).TotalSeconds;

                    if (cdRemaining > 0) ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), $"Cooldown: {cdRemaining:0.0}s");
                    else ImGui.TextColored(new Vector4(0.5f, 1, 0.5f, 1), "Ready to speak!");

                    ImGui.Spacing();
                    if (ImGui.Button("Copy Phrase", new Vector2(150, 25))) { try { ImGui.SetClipboardText(activeDareObj!.RequiredChatPhrase); } catch { } }
                }
                else if (activeDareObj!.Type == DareType.WalkOnly && activeDareObj!.TargetDistanceMeters > 0) ImGui.TextColored(distColor, $"Distance Walked: {Config.AccumulatedDistance:0.0} / {activeDareObj!.TargetDistanceMeters:0.0} meters");
                else if (activeDareObj!.TotalDurationSeconds > 0) ImGui.TextColored(highlightColor, $"Total Time Remaining: {remaining.Hours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}");

                if (activeDareObj!.Type == DareType.StationaryLock) ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), "[MOTION SENSOR ACTIVE: DO NOT MOVE!]");
                else if (activeDareObj!.Type == DareType.WalkOnly) ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), "[SPEED SCANNER ACTIVE: DO NOT RUN!]");
                else if (activeDareObj!.Type == DareType.ConstantMotion) ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), "[SHARK SENSOR ACTIVE: DO NOT STOP MOVING!]");
                else if (activeDareObj!.Type == DareType.RussianRoulette)
                {
                    double nextClick = activeDareObj!.IntervalSeconds - (DateTime.Now - Config.LastRussianRouletteTick).TotalSeconds;
                    if (nextClick < 0) nextClick = 0;
                    ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), $"[RUSSIAN ROULETTE] Next Click in: {nextClick:0.0}s ({activeDareObj!.SlotsPerStep}% Risk)");
                }

                if (activeDareObj!.RequiredLocation != DareLocation.Anywhere)
                {
                    ImGui.TextColored(new Vector4(0.5f, 0.8f, 1f, 1), $"Required Zone: {activeDareObj!.RequiredLocation}");
                    if (activeDareObj!.RequiredLocation == DareLocation.DutyOnly) ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "(This dare will automatically complete when you leave the duty.)");
                }

                ImGui.Spacing(); ImGui.Spacing();
                if (Config.DareDifficulty != DareDifficulty.Hard)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.3f, 0.3f, 0.3f, 1));
                    if (ImGui.Button("Abort Dare", new Vector2(200, 35))) AbortActiveDare();
                    ImGui.PopStyleColor();
                }
                else
                {
                    ImGui.TextColored(new Vector4(1, 0.3f, 0.3f, 1), "[HARD MODE] Abortion is disabled. You must endure.");
                }
                return;
            }

            if (Config.DarePreparationActive && pendingDareObj != null)
            {
                ImGui.TextColored(new Vector4(0.9f, 0.6f, 1f, 1), "Dare Preparation (1 Minute)"); ImGui.Separator();
                double elapsedPrep = (DateTime.Now - Config.DarePreparationStartTime).TotalSeconds;
                double remainingPrep = 60 - elapsedPrep; if (remainingPrep < 0) remainingPrep = 0;
                ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"Time remaining to accept: {(int)remainingPrep / 60:D2}:{(int)remainingPrep % 60:D2}");
                ImGui.Spacing(); ImGui.TextColored(new Vector4(1, 0.6f, 0.6f, 1), pendingDareObj!.Title);
                ImGui.PushTextWrapPos(0f); ImGui.TextWrapped(pendingDareObj!.Description); ImGui.PopTextWrapPos();

                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextColored(new Vector4(0.5f, 0.8f, 1f, 1), "[ Dare Requirements ]");

                if (pendingDareObj!.TotalDurationSeconds > 0)
                {
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Duration:"); ImGui.SameLine();
                    ImGui.TextColored(new Vector4(1f, 0.8f, 0.2f, 1), $" {pendingDareObj!.TotalDurationSeconds / 60} Minutes");
                }

                if (pendingDareObj!.TargetDistanceMeters > 0)
                {
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Distance to Walk:"); ImGui.SameLine();
                    ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), $" {pendingDareObj!.TargetDistanceMeters} Meters");
                }

                ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Location:"); ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1), $" {pendingDareObj!.RequiredLocation}");

                if (pendingDareObj!.Type == DareType.ChatAction || pendingDareObj!.Type == DareType.PublicSpeaker)
                {
                    ImGui.Spacing();
                    ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1), "Message to send:");
                    ImGui.TextWrapped($"\"{pendingDareObj!.RequiredChatPhrase}\"");
                    if (pendingDareObj!.Type == DareType.PublicSpeaker)
                    {
                        ImGui.TextColored(new Vector4(0.9f, 0.9f, 0.4f, 1), $"Times to repeat: {pendingDareObj!.EmoteSteps} (Wait {pendingDareObj!.IntervalSeconds}s between)");
                    }
                    if (Config.AutoCopyDare) ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1), "(Message will be auto-copied to clipboard upon acceptance)");
                }

                if (pendingDareObj!.TargetSlots.Length > 0 && pendingDareObj!.Type != DareType.ProgressiveStrip && pendingDareObj!.Type != DareType.RussianRoulette)
                {
                    ImGui.Spacing(); string stripText = "";
                    var visualTargetSlots = pendingDareObj!.TargetSlots.Where(s => !(Config.KeepCollar && s == ApiEquipSlot.Neck)).ToArray();

                    if (visualTargetSlots.Length == DaresCatalog.AllSlots.Length) stripText = "Fully Naked (All Clothes & Accessories)";
                    else if (visualTargetSlots.SequenceEqual(DaresCatalog.AccsOnly.Where(s => !(Config.KeepCollar && s == ApiEquipSlot.Neck)))) stripText = "All Accessories";
                    else if (visualTargetSlots.SequenceEqual(DaresCatalog.CoreClothes)) stripText = "Core Clothes (Naked, keep accessories)";
                    else if (visualTargetSlots.SequenceEqual(DaresCatalog.TopHalf)) stripText = "Top Half (Hat, Chest, Hands)";
                    else if (visualTargetSlots.SequenceEqual(DaresCatalog.BottomHalf)) stripText = "Bottom Half (Legs & Shoes)";
                    else stripText = string.Join(", ", visualTargetSlots.Select(s => GetFriendlySlotName(s)));
                    ImGui.TextColored(new Vector4(1.0f, 0.7f, 0.3f, 1f), $"Items to be stripped: {stripText}");
                }

                if (pendingDareObj!.Type == DareType.ProgressiveStrip)
                {
                    ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1), $"Strips {pendingDareObj!.SlotsPerStep} item(s) every: {pendingDareObj!.IntervalSeconds} Seconds");
                    ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                    ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Risk Your Outfit (For this dare only):");
                    ImGui.Columns(2, "dareSlotsCols", false);
                    foreach (var s in availableSlots.OrderBy(x => x.SortOrder))
                    {
                        if (!pendingDareObj!.TargetSlots.Contains(s.Slot)) continue;
                        if (Config.KeepCollar && s.Slot == ApiEquipSlot.Neck) continue; // HIDE UI OPTION

                        bool isEnabled = previewDareSlots.ContainsKey(s.Slot) && previewDareSlots[s.Slot];
                        if (ImGui.Checkbox(s.Name, ref isEnabled)) { previewDareSlots[s.Slot] = isEnabled; }
                        ImGui.NextColumn();
                    }
                    ImGui.Columns(1);
                }

                if (pendingDareObj!.UsesPreset)
                {
                    ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                    ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), "This Dare requires a specific Outfit/Mod Preset!");
                    if (ImGui.BeginCombo("Select Glamourer Design", selectedOutfitPreset == Guid.Empty ? "Choose Preset..." : "Preset Selected"))
                    {
                        try
                        {
                            var designs = getDesignListIpc.Invoke();
                            foreach (var design in designs)
                            {
                                if (ImGui.Selectable(design.Value, selectedOutfitPreset == design.Key)) { selectedOutfitPreset = design.Key; }
                            }
                        }
                        catch { ImGui.Selectable("Failed to load presets.", false); }
                        ImGui.EndCombo();
                    }
                }

                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                bool locValid = CheckLocationRequirement(ClientState.TerritoryType, pendingDareObj!.RequiredLocation);
                bool canAccept = locValid;
                if (pendingDareObj!.UsesPreset && selectedOutfitPreset == Guid.Empty) canAccept = false;

                float btnW = (ImGui.GetContentRegionAvail().X - 10) / 2;
                if (!canAccept) ImGui.BeginDisabled();
                if (ImGui.Button(locValid ? "ACCEPT DARE" : "WRONG LOCATION", new Vector2(Config.DareDifficulty == DareDifficulty.Hard ? -1 : btnW, 40))) AcceptPendingDare();
                if (!canAccept) ImGui.EndDisabled();

                if (Config.DareDifficulty != DareDifficulty.Hard)
                {
                    ImGui.SameLine(); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.4f, 0.2f, 0.2f, 1));
                    if (ImGui.Button(Config.DareDifficulty == DareDifficulty.Medium ? "DECLINE (Suffer Punishment)" : "DECLINE (No Consequence)", new Vector2(btnW, 40)))
                    {
                        if (Config.DareDifficulty == DareDifficulty.Medium) PunishAndDeclineDare(); else DeclinePendingDare();
                    }
                    ImGui.PopStyleColor();
                }
                return;
            }

            if (isLocked && lastSpinResult.StartsWith("[D]"))
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.3f, 0.05f, 0.05f, 0.8f));
                if (ImGui.BeginChild("DareWarning", new Vector2(0, 100), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] SYSTEM LOCKED");
                    ImGui.TextWrapped($"You are locked by: {lastSpinResult.Replace("[D] ", "")}");
                    TimeSpan remaining = TimeSpan.FromSeconds(remainingLockSeconds); string timeString = remaining.Hours > 0 ? $"{remaining.Hours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}" : $"{remaining.Minutes:D2}:{remaining.Seconds:D2}";
                    ImGui.TextColored(new Vector4(1, 1, 1, 1), $"Time Remaining: {timeString}");
                }
                ImGui.EndChild(); ImGui.PopStyleColor();

                if (lastSpinResult.Contains("Punishment"))
                {
                    if (restoreTime < phaseStartTime)
                    {
                        ImGui.Spacing(); ImGui.Spacing();
                        if (ImGui.BeginChild("DareRestorePanelLocked", new Vector2(0, 165), true, ImGuiWindowFlags.AlwaysAutoResize))
                        {
                            ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Restore Glamour Options"); ImGui.Separator(); ImGui.Spacing();
                            ImGui.TextColored(new Vector4(1f, 0.8f, 0.2f, 1f), "Note: Restoring will recover your dare clothes, but punishment items stay locked!");
                            ImGui.Spacing();

                            int rb = Config.RestoreBehavior; ImGui.RadioButton("Automation State##D1", ref rb, 0); ImGui.SameLine(); ImGui.RadioButton("Specific Preset##D1", ref rb, 1); if (rb != Config.RestoreBehavior) { Config.RestoreBehavior = rb; Config.Save(); }
                            if (Config.RestoreBehavior == 1) { ImGui.SetNextItemWidth(-1); if (ImGui.BeginCombo("##presetComboD1", string.IsNullOrEmpty(Config.SelectedPresetName) ? "Select a preset..." : Config.SelectedPresetName)) { try { var designs = getDesignListIpc.Invoke(); foreach (var design in designs) { if (ImGui.Selectable(design.Value, Config.SelectedPresetGuid == design.Key)) { Config.SelectedPresetGuid = design.Key; Config.SelectedPresetName = design.Value; Config.Save(); } } } catch { ImGui.Selectable("Failed to load presets.", false); } ImGui.EndCombo(); } }
                            ImGui.Spacing();
                            if (!isGlamourerConnected) ImGui.BeginDisabled(); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.6f, 0.3f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.3f, 0.7f, 0.4f, 1));
                            if (ImGui.Button("Restore Look", new Vector2(-1, 35)))
                            {
                                try
                                {
                                    if (Config.RestoreBehavior == 0) revertToAutoIpc.Invoke(0, 0u);
                                    else if (Config.SelectedPresetGuid != Guid.Empty) applyDesignIpc.Invoke(Config.SelectedPresetGuid, 0);
                                }
                                catch (Exception ex) { ChatGui.PrintError($"[Glamour Dares Error] {ex.Message}"); }
                                Config.StatDareRestores++; Config.Save(); restoreTime = DateTime.Now;
                            }
                            ImGui.PopStyleColor(2); if (!isGlamourerConnected) ImGui.EndDisabled(); ImGui.EndChild();
                        }
                    }
                    else if ((DateTime.Now - restoreTime).TotalSeconds < 4)
                    {
                        ImGui.Spacing(); ImGui.TextColored(new Vector4(0.3f, 1f, 0.3f, 1f), "Glamour restored! Punishment items immediately removed again.");
                    }
                }

                return;
            }
            else if (isLocked && lastSpinResult.StartsWith("[R]"))
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.3f, 0.05f, 0.05f, 0.8f));
                if (ImGui.BeginChild("DareWarning", new Vector2(0, 60), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] SYSTEM LOCKED");
                    ImGui.TextWrapped("You cannot play Dare Games while you are locked by the Strip Roulette.");
                }
                ImGui.EndChild(); ImGui.PopStyleColor(); return;
            }

            if (isSpinningDare || isRevealingDare)
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), isSpinningDare ? "Rolling your punishment..." : "Your dare has been chosen!"); ImGui.Separator(); ImGui.Spacing();
                ImGui.SetWindowFontScale(1.2f); Vector4 color = isSpinningDare ? new Vector4(1, 0.9f, 0.4f, 1) : new Vector4(1, 0.4f, 0.6f, 1);
                ImGui.TextColored(color, currentDareVisualResult); ImGui.SetWindowFontScale(1.0f); return;
            }

            if (!isGlamourerConnected)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.3f, 0.05f, 0.05f, 0.8f));
                if (ImGui.BeginChild("GlamourerWarningDare", new Vector2(0, 60), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] WARNING: Glamourer is not connected!");
                    ImGui.TextWrapped("Dare Games cannot change your outfit without Glamourer running.");
                }
                ImGui.EndChild();
                ImGui.PopStyleColor();
                ImGui.Spacing();
            }

            ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Configure Your Dare Session"); ImGui.Separator(); ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Difficulty Level:"); int diff = (int)Config.DareDifficulty;
            if (ImGui.RadioButton("Easy", ref diff, 0)) { Config.DareDifficulty = DareDifficulty.Easy; Config.Save(); }
            ImGui.SameLine();
            if (ImGui.RadioButton("Medium", ref diff, 1)) { Config.DareDifficulty = DareDifficulty.Medium; Config.Save(); }
            ImGui.SameLine();
            if (ImGui.RadioButton("Hard", ref diff, 2)) { Config.DareDifficulty = DareDifficulty.Hard; Config.Save(); }
            ImGui.Spacing();
            if (Config.DareDifficulty == DareDifficulty.Easy) ImGui.TextColored(new Vector4(0.5f, 1f, 0.5f, 1), "-> You can decline or abort dares anytime with no consequences.");
            else if (Config.DareDifficulty == DareDifficulty.Medium) ImGui.TextColored(new Vector4(1f, 0.8f, 0.2f, 1), "-> Declining/Aborting a dare triggers the Strip Roulette with a random timer (up to 2 hrs!).");
            else if (Config.DareDifficulty == DareDifficulty.Hard) ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1), "-> NO BACKING OUT. Dares must be completed. Auto-accepts after 1 minute.");

            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

            bool hasAnyDareFilter = Config.AllowProgressiveDares || Config.AllowInstantDares || Config.AllowOutfitDares ||
                                    Config.AllowEmoteDares || Config.AllowStationaryDares || Config.AllowWalkDares || Config.AllowChatDares ||
                                    Config.AllowConstantMotionDares || Config.AllowRussianRouletteDares || Config.AllowPublicSpeakerDares || Config.AllowHouseArrestDares;

            if (!hasAnyDareFilter)
            {
                ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "Please enable at least one Dare Category in Settings!");
            }
            else
            {
                bool isLockoutActive = DateTime.Now < Config.SafewordLockoutUntil;

                if (!isGlamourerConnected || isLockoutActive) ImGui.BeginDisabled();
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.4f, 0.1f, 0.5f, 1));
                if (ImGui.Button("SPIN RANDOM DARE", new Vector2(-1, 50)))
                {
                    if (Config.DareDifficulty == DareDifficulty.Hard && !Config.SkipDareWarningHard) { openDareWarningNextFrame = true; }
                    else if (Config.DareDifficulty == DareDifficulty.Medium && !Config.SkipDareWarningMedium) { openDareWarningNextFrame = true; }
                    else { StartDareSpin(); }
                }
                ImGui.PopStyleColor();
                if (!isGlamourerConnected || isLockoutActive) ImGui.EndDisabled();

                if (isLockoutActive) ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "You are locked out for using the Safeword.");
            }

            if (!Config.IsDareActive && !Config.DarePreparationActive && !isLocked && !isSpinningDare && !isRevealingDare && lastSpinResult.StartsWith("[D]"))
            {
                ImGui.Spacing(); ImGui.Spacing();
                if (ImGui.BeginChild("DareRestorePanel", new Vector2(0, 150), true, ImGuiWindowFlags.AlwaysAutoResize))
                {
                    ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Restore Glamour Options"); ImGui.Separator(); ImGui.Spacing();
                    int rb = Config.RestoreBehavior; ImGui.RadioButton("Automation State##D", ref rb, 0); ImGui.SameLine(); ImGui.RadioButton("Specific Preset##D", ref rb, 1); if (rb != Config.RestoreBehavior) { Config.RestoreBehavior = rb; Config.Save(); }
                    if (Config.RestoreBehavior == 1) { ImGui.SetNextItemWidth(-1); if (ImGui.BeginCombo("##presetComboD", string.IsNullOrEmpty(Config.SelectedPresetName) ? "Select a preset..." : Config.SelectedPresetName)) { try { var designs = getDesignListIpc.Invoke(); foreach (var design in designs) { if (ImGui.Selectable(design.Value, Config.SelectedPresetGuid == design.Key)) { Config.SelectedPresetGuid = design.Key; Config.SelectedPresetName = design.Value; Config.Save(); } } } catch { ImGui.Selectable("Failed to load presets.", false); } ImGui.EndCombo(); } }
                    ImGui.Spacing();
                    if (!isGlamourerConnected) ImGui.BeginDisabled(); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.6f, 0.3f, 1)); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.3f, 0.7f, 0.4f, 1));
                    if (ImGui.Button("Restore Look", new Vector2(-1, 35)))
                    {
                        try
                        {
                            if (Config.RestoreBehavior == 0) revertToAutoIpc.Invoke(0, 0u);
                            else if (Config.SelectedPresetGuid != Guid.Empty) applyDesignIpc.Invoke(Config.SelectedPresetGuid, 0);
                        }
                        catch (Exception ex) { ChatGui.PrintError($"[Glamour Dares Error] {ex.Message}"); }
                        lastSpinResult = "Dare Glamour Restored!"; Config.LastSpinResultText = lastSpinResult; Config.StatDareRestores++; Config.Save(); restoreTime = DateTime.Now;
                    }
                    ImGui.PopStyleColor(2); if (!isGlamourerConnected) ImGui.EndDisabled(); ImGui.EndChild();
                }
            }
            else if (lastSpinResult == "Dare Glamour Restored!")
            {
                if ((DateTime.Now - restoreTime).TotalSeconds < 4) { ImGui.Spacing(); ImGui.TextColored(new Vector4(0.3f, 1f, 0.3f, 1f), "Your original outfit has been restored!"); }
                else { lastSpinResult = "Ready to play!"; Config.LastSpinResultText = lastSpinResult; finalResultToApply = Array.Empty<ApiEquipSlot>(); Config.LastRpMessage = ""; }
            }

            if (openDareWarningNextFrame) { ImGui.OpenPopup("Dare Difficulty Warning"); openDareWarningNextFrame = false; }
            if (ImGui.BeginPopupModal("Dare Difficulty Warning", ref drawDares, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove))
            {
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] WARNING: High Stakes Selected!"); ImGui.Separator(); ImGui.Spacing();
                ImGui.PushTextWrapPos(350f);
                if (Config.DareDifficulty == DareDifficulty.Hard) ImGui.Text("- You selected HARD mode.\n- You will have 1 minute to prepare.\n- After 1 min, the dare AUTO-ACCEPTS.\n- You CANNOT abort once accepted.");
                else ImGui.Text("- You selected MEDIUM mode.\n- Declining or aborting the dare will force a Strip Roulette roll with a random timer (up to 2 hours!).");
                ImGui.PopTextWrapPos(); ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                if (Config.DareDifficulty == DareDifficulty.Hard)
                {
                    bool skipH = Config.SkipDareWarningHard;
                    if (ImGui.Checkbox("Don't show this warning again for HARD mode", ref skipH)) { Config.SkipDareWarningHard = skipH; Config.Save(); }
                }
                else if (Config.DareDifficulty == DareDifficulty.Medium)
                {
                    bool skipM = Config.SkipDareWarningMedium;
                    if (ImGui.Checkbox("Don't show this warning again for MEDIUM mode", ref skipM)) { Config.SkipDareWarningMedium = skipM; Config.Save(); }
                }
                ImGui.Spacing();

                if (ImGui.Button("I accept the risks, Spin!", new Vector2(180, 35))) { ImGui.CloseCurrentPopup(); StartDareSpin(); }
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.3f, 0.3f, 0.3f, 1.0f)); if (ImGui.Button("Cancel", new Vector2(100, 35))) ImGui.CloseCurrentPopup(); ImGui.PopStyleColor(); ImGui.EndPopup();
            }
        }

        private void DrawRouletteSettingsTab()
        {
            bool saveNeeded = false;
            if (ImGui.BeginChild("RouletteChatConfigPanel", new Vector2(0, 160), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Chat Co-Op Triggers (!spin)"); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextWrapped("Allow other players in these channels to spin the roulette for you."); ImGui.Spacing();
                bool bParty = Config.RouletteAllowParty; if (ImGui.Checkbox("Party", ref bParty)) { Config.RouletteAllowParty = bParty; saveNeeded = true; }
                ImGui.SameLine(100);
                bool bAlli = Config.RouletteAllowAlliance; if (ImGui.Checkbox("Alliance", ref bAlli)) { Config.RouletteAllowAlliance = bAlli; saveNeeded = true; }
                bool bFC = Config.RouletteAllowFC; if (ImGui.Checkbox("FC", ref bFC)) { Config.RouletteAllowFC = bFC; saveNeeded = true; }
                ImGui.SameLine(100);
                bool bSay = Config.RouletteAllowSay; if (ImGui.Checkbox("Say", ref bSay)) { Config.RouletteAllowSay = bSay; saveNeeded = true; }
                ImGui.EndChild();
            }
            ImGui.Spacing();

            if (ImGui.BeginChild("RouletteQoLPanel", new Vector2(0, 0), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Quality of Life & UI"); ImGui.Separator(); ImGui.Spacing();

                bool bClipRoul = Config.AutoCopyRoulette; if (ImGui.Checkbox("Auto-Copy Roulette RP Text to Clipboard", ref bClipRoul)) { Config.AutoCopyRoulette = bClipRoul; saveNeeded = true; }

                bool bSkipWarn = Config.SkipTimerWarning; if (ImGui.Checkbox("Disable Popup Warning for Timer Lock", ref bSkipWarn)) { Config.SkipTimerWarning = bSkipWarn; saveNeeded = true; }

                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                bool bRoulOverlay = Config.ShowRouletteOverlay; if (ImGui.Checkbox("Enable Roulette Overlay (Timer)", ref bRoulOverlay)) { Config.ShowRouletteOverlay = bRoulOverlay; saveNeeded = true; }

                if (Config.ShowRouletteOverlay)
                {
                    ImGui.Indent(); bool bPin = Config.OverlayPinned; if (ImGui.Checkbox("Pin Overlays (Lock Position)", ref bPin)) { Config.OverlayPinned = bPin; saveNeeded = true; }
                    float fOpac = Config.OverlayOpacity; ImGui.SetNextItemWidth(150f); if (ImGui.SliderFloat("Opacity", ref fOpac, 0.0f, 1.0f)) { Config.OverlayOpacity = fOpac; saveNeeded = true; }
                    ImGui.SameLine(); if (ImGui.Button("Reset##opacR")) { Config.OverlayOpacity = 0.6f; saveNeeded = true; }
                    ImGui.Unindent();
                }
                ImGui.EndChild();
            }
            if (saveNeeded) Config.Save();
        }

        private void DrawDaresSettingsTab()
        {
            bool saveNeeded = false;

            if (ImGui.BeginChild("DareChatConfigPanel", new Vector2(0, 160), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Chat Co-Op Triggers (!dare)"); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextWrapped("Allow players to trigger dare prompts. Usage: !dare [e/m/h] (e.g. '!dare h' for hard mode)"); ImGui.Spacing();
                bool bParty = Config.DareAllowParty; if (ImGui.Checkbox("Party", ref bParty)) { Config.DareAllowParty = bParty; saveNeeded = true; }
                ImGui.SameLine(100);
                bool bAlli = Config.DareAllowAlliance; if (ImGui.Checkbox("Alliance", ref bAlli)) { Config.DareAllowAlliance = bAlli; saveNeeded = true; }
                bool bFC = Config.DareAllowFC; if (ImGui.Checkbox("FC", ref bFC)) { Config.DareAllowFC = bFC; saveNeeded = true; }
                ImGui.SameLine(100);
                bool bSay = Config.DareAllowSay; if (ImGui.Checkbox("Say", ref bSay)) { Config.DareAllowSay = bSay; saveNeeded = true; }
                ImGui.EndChild();
            }
            ImGui.Spacing();

            if (ImGui.BeginChild("DaresFiltersPanel", new Vector2(0, 310), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Dare Categories & Filters"); ImGui.Separator(); ImGui.Spacing();

                if (ImGui.Button("Select All", new Vector2(120, 25)))
                {
                    Config.AllowProgressiveDares = true; Config.AllowInstantDares = true; Config.AllowOutfitDares = true; Config.AllowEmoteDares = true;
                    Config.AllowStationaryDares = true; Config.AllowWalkDares = true; Config.AllowChatDares = true;
                    Config.AllowConstantMotionDares = true; Config.AllowRussianRouletteDares = true; Config.AllowPublicSpeakerDares = true; Config.AllowHouseArrestDares = true;
                    saveNeeded = true;
                }
                ImGui.SameLine();
                if (ImGui.Button("Deselect All", new Vector2(120, 25)))
                {
                    Config.AllowProgressiveDares = false; Config.AllowInstantDares = false; Config.AllowOutfitDares = false; Config.AllowEmoteDares = false;
                    Config.AllowStationaryDares = false; Config.AllowWalkDares = false; Config.AllowChatDares = false;
                    Config.AllowConstantMotionDares = false; Config.AllowRussianRouletteDares = false; Config.AllowPublicSpeakerDares = false; Config.AllowHouseArrestDares = false;
                    saveNeeded = true;
                }
                ImGui.Spacing();

                ImGui.Columns(2, "dareFiltersCols", false);
                bool bProg = Config.AllowProgressiveDares; if (ImGui.Checkbox("Progressive Strips", ref bProg)) { Config.AllowProgressiveDares = bProg; saveNeeded = true; }
                bool bInst = Config.AllowInstantDares; if (ImGui.Checkbox("Instant Strips", ref bInst)) { Config.AllowInstantDares = bInst; saveNeeded = true; }
                bool bOut = Config.AllowOutfitDares; if (ImGui.Checkbox("Outfit Locks", ref bOut)) { Config.AllowOutfitDares = bOut; saveNeeded = true; }
                bool bEmote = Config.AllowEmoteDares; if (ImGui.Checkbox("Emote Actions", ref bEmote)) { Config.AllowEmoteDares = bEmote; saveNeeded = true; }
                bool bConst = Config.AllowConstantMotionDares; if (ImGui.Checkbox("Constant Motion", ref bConst)) { Config.AllowConstantMotionDares = bConst; saveNeeded = true; }
                bool bHArrest = Config.AllowHouseArrestDares; if (ImGui.Checkbox("House Arrest", ref bHArrest)) { Config.AllowHouseArrestDares = bHArrest; saveNeeded = true; }

                ImGui.NextColumn();
                bool bStat = Config.AllowStationaryDares; if (ImGui.Checkbox("Stationary Locks", ref bStat)) { Config.AllowStationaryDares = bStat; saveNeeded = true; }
                bool bWalk = Config.AllowWalkDares; if (ImGui.Checkbox("Walk Only", ref bWalk)) { Config.AllowWalkDares = bWalk; saveNeeded = true; }
                bool bChat = Config.AllowChatDares; if (ImGui.Checkbox("Chat Actions", ref bChat)) { Config.AllowChatDares = bChat; saveNeeded = true; }
                bool bRuss = Config.AllowRussianRouletteDares; if (ImGui.Checkbox("Russian Roulette", ref bRuss)) { Config.AllowRussianRouletteDares = bRuss; saveNeeded = true; }
                bool bPub = Config.AllowPublicSpeakerDares; if (ImGui.Checkbox("Public Speaker", ref bPub)) { Config.AllowPublicSpeakerDares = bPub; saveNeeded = true; }
                ImGui.Columns(1); ImGui.EndChild();
            }
            ImGui.Spacing();

            if (ImGui.BeginChild("DareQoLPanel", new Vector2(0, 610), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Quality of Life & UI"); ImGui.Separator(); ImGui.Spacing();

                bool bCollar = Config.KeepCollar;
                if (ImGui.Checkbox("Wear a Slave Collar (Protect Necklace Slot)", ref bCollar)) { Config.KeepCollar = bCollar; saveNeeded = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("If checked, Dares will completely ignore your necklace slot, allowing you to wear a collar permanently.");

                bool bClipDare = Config.AutoCopyDare; if (ImGui.Checkbox("Auto-Copy Dare RP Text & Phrases to Clipboard", ref bClipDare)) { Config.AutoCopyDare = bClipDare; saveNeeded = true; }
                bool bChatWarn = Config.EnableDareChatAlerts; if (ImGui.Checkbox("Enable Chat Warnings for Dare Penalties", ref bChatWarn)) { Config.EnableDareChatAlerts = bChatWarn; saveNeeded = true; }

                bool skipM = Config.SkipDareWarningMedium; if (ImGui.Checkbox("Disable Popup Warning for MEDIUM Mode", ref skipM)) { Config.SkipDareWarningMedium = skipM; saveNeeded = true; }
                bool skipH = Config.SkipDareWarningHard; if (ImGui.Checkbox("Disable Popup Warning for HARD Mode", ref skipH)) { Config.SkipDareWarningHard = skipH; saveNeeded = true; }
                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextColored(new Vector4(1.0f, 0.6f, 0.4f, 1), "Dare Lock Functions");
                ImGui.PushTextWrapPos(0f); ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.8f, 1), "Always active: Stationary dares freeze you, indoor and House Arrest dares lock the door, city and yard dares block Teleport and Return, and Walk Only dares force walking. Emergency release: /roulette unlock, or the Safeword."); ImGui.PopTextWrapPos();
                bool bEscalate = Config.EscalatePenalties; if (ImGui.Checkbox("Escalating penalties (each one 25% bigger, max 3x)", ref bEscalate)) { Config.EscalatePenalties = bEscalate; saveNeeded = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Within one dare, every penalty is longer than the one before.");

                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextColored(new Vector4(1.0f, 0.6f, 0.4f, 1), "Timed House Lock (separate from dares)");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stay inside your house: blocks leaving through the door, Teleport and Return.\nYou must be inside a house to start it. Ends when the timer runs out, or with the Safeword.");
                if (Config.HouseLockActive)
                {
                    var hlRemain = Config.HouseLockEndTime - DateTime.Now; if (hlRemain < TimeSpan.Zero) hlRemain = TimeSpan.Zero;
                    ImGui.TextColored(new Vector4(1.0f, 0.4f, 0.4f, 1), $"LOCKED IN - {(int)hlRemain.TotalHours:D2}:{hlRemain.Minutes:D2}:{hlRemain.Seconds:D2} remaining");
                }
                else
                {
                    ImGui.SetNextItemWidth(220); ImGui.SliderInt("Minutes##HouseLock", ref houseLockMinutes, 5, 240);
                    if (ImGui.Button("Start House Lock")) StartHouseLock(houseLockMinutes);
                }


                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                bool bDareOverlay = Config.ShowDareOverlay; if (ImGui.Checkbox("Enable Dare Overlay (Timer/Sensors)", ref bDareOverlay)) { Config.ShowDareOverlay = bDareOverlay; saveNeeded = true; }

                if (Config.ShowDareOverlay)
                {
                    ImGui.Indent(); bool bPin = Config.OverlayPinned; if (ImGui.Checkbox("Pin Overlays (Lock Position)", ref bPin)) { Config.OverlayPinned = bPin; saveNeeded = true; }
                    float fOpac = Config.OverlayOpacity; ImGui.SetNextItemWidth(150f); if (ImGui.SliderFloat("Opacity", ref fOpac, 0.0f, 1.0f)) { Config.OverlayOpacity = fOpac; saveNeeded = true; }
                    ImGui.SameLine(); if (ImGui.Button("Reset##opacD")) { Config.OverlayOpacity = 0.6f; saveNeeded = true; }
                    ImGui.Unindent();
                }
                ImGui.EndChild();
            }
            if (saveNeeded) Config.Save();
        }

        // ---- secret code box (appears after clicking the "Dare List & Album" heading 7 times) ----
        private int secretTitleClicks = 0;
        private bool showUnlockCodeBox = false;
        private string unlockCodeInput = "";
        private string unlockCodeMessage = "";

        private void DrawUnlockCodeBox()
        {
            ImGui.TextColored(UiGold, "Secret code:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(220);
            bool enter = ImGui.InputText("##secretCode", ref unlockCodeInput, 64, ImGuiInputTextFlags.Password | ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine();
            bool clicked = ImGui.Button("Unlock##secretCode");
            if (enter || clicked)
            {
                if (TryUnlockAllDares(unlockCodeInput)) { showUnlockCodeBox = false; secretTitleClicks = 0; unlockCodeMessage = ""; }
                else unlockCodeMessage = "Wrong code.";
                unlockCodeInput = "";
            }
            if (unlockCodeMessage.Length > 0) ImGui.TextColored(UiDanger, unlockCodeMessage);
            ImGui.Spacing();
        }

        private void DrawDareListTab()
        {
            ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Dare List & Album");
            if (ImGui.IsItemClicked()) { secretTitleClicks++; if (secretTitleClicks >= 7) showUnlockCodeBox = true; }
            ImGui.Separator();
            if (showUnlockCodeBox) DrawUnlockCodeBox();
            ImGui.Spacing();

            if (!isGlamourerConnected)
            {
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "[!] Glamourer is disconnected. You cannot play dares.");
                ImGui.Spacing();
            }

            int unlockedCount = Config.UnlockedDares.Count;
            int totalDares = DaresCatalog.Dares.Count;
            ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), $"Progress: {unlockedCount} / {totalDares} Unlocked");
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(0.6f, 0.2f, 0.8f, 1f));
            ImGui.ProgressBar((float)unlockedCount / totalDares, new Vector2(-1, 8), "");
            ImGui.PopStyleColor();
            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

            ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Filter:");
            ImGui.SameLine();
            ImGui.RadioButton("All", ref dareListFilter, 0); ImGui.SameLine();
            ImGui.RadioButton("Unlocked", ref dareListFilter, 1); ImGui.SameLine();
            ImGui.RadioButton("Locked", ref dareListFilter, 2);
            ImGui.Spacing();

            if (ImGui.BeginChild("UnlockedList", new Vector2(0, 0), true))
            {
                foreach (var dare in DaresCatalog.Dares.OrderBy(d => d.Id))
                {
                    bool isUnlocked = Config.UnlockedDares.Contains(dare.Id);

                    if (dareListFilter == 1 && !isUnlocked) continue;
                    if (dareListFilter == 2 && isUnlocked) continue;

                    if (isUnlocked)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(0.3f, 0.15f, 0.4f, 0.6f));
                        if (ImGui.CollapsingHeader($"[#{dare.Id:D3}] {dare.Title}"))
                        {
                            ImGui.Indent();
                            ImGui.Spacing();
                            ImGui.PushTextWrapPos(0f);
                            ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.7f, 1f), dare.Description);
                            ImGui.PopTextWrapPos();
                            ImGui.Spacing();

                            if (Config.IsDareActive || Config.DarePreparationActive || isLocked || isSpinningDare || !isGlamourerConnected) ImGui.BeginDisabled();

                            ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Select Difficulty:");
                            int diff = (int)Config.ReplayDareDifficulty;
                            if (ImGui.RadioButton($"Easy##d{dare.Id}", ref diff, 0)) { Config.ReplayDareDifficulty = DareDifficulty.Easy; Config.Save(); }
                            ImGui.SameLine();
                            if (ImGui.RadioButton($"Medium##d{dare.Id}", ref diff, 1)) { Config.ReplayDareDifficulty = DareDifficulty.Medium; Config.Save(); }
                            ImGui.SameLine();
                            if (ImGui.RadioButton($"Hard##d{dare.Id}", ref diff, 2)) { Config.ReplayDareDifficulty = DareDifficulty.Hard; Config.Save(); }

                            ImGui.Spacing();
                            if (ImGui.Button($"Play Dare #{dare.Id}", new Vector2(150, 30)))
                            {
                                Config.DareDifficulty = Config.ReplayDareDifficulty;
                                Config.Save();
                                PlaySpecificDare(dare);
                                dareTab = 0;
                            }
                            if (Config.IsDareActive || Config.DarePreparationActive || isLocked || isSpinningDare || !isGlamourerConnected) ImGui.EndDisabled();

                            // Send this dare to a friend (they must have allowed it on their Friends page).
                            ImGui.SameLine();
                            if (!IsOnline) ImGui.BeginDisabled();
                            if (ImGui.Button($"Send to friend##send{dare.Id}", new Vector2(150, 30))) { sendDareTarget = dare; openSendDarePopup = true; }
                            if (!IsOnline) ImGui.EndDisabled();
                            if (!IsOnline) { ImGui.SameLine(); ImGui.TextColored(UiDim, "(turn on Online in Friends)"); }

                            ImGui.Unindent();
                        }
                        ImGui.PopStyleColor();
                    }
                    else
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.4f, 0.4f, 0.4f, 1f));
                        ImGui.CollapsingHeader($"[#{dare.Id:D3}] ??? (Locked)", ImGuiTreeNodeFlags.Leaf);
                        ImGui.PopStyleColor();
                    }
                }
                ImGui.EndChild();
            }

            DrawSendDarePopup();
        }

        private void DrawDaresPlaceholders(int tab)
        {
            if (tab == 3)
            {
                // SCROLL FIX
                if (ImGui.BeginChild("DareInfoMain", new Vector2(0, 0), true, ImGuiWindowFlags.None))
                {
                    ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Dare Games - Information"); ImGui.Separator(); ImGui.Spacing();

                    if (ImGui.BeginTabBar("DareInfoTabs"))
                    {
                        // PAGE 1: RULES AND MECHANICS
                        if (ImGui.BeginTabItem("Rules & Mechanics"))
                        {
                            ImGui.Spacing();
                            ImGui.TextColored(new Vector4(1, 1, 0, 1), "The Basics:");
                            ImGui.TextWrapped("Dare Games are high-stakes, scenario-based challenges. You enter a 1-Minute Preparation Phase to equip requested presets or mentally prepare yourself before it begins.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(1, 0.5f, 0, 1), "Difficulties:");
                            ImGui.BulletText("EASY: You can decline or abort dares anytime without consequences.");
                            ImGui.BulletText("MEDIUM: Backing out or failing to accept triggers the Strip Roulette! You will be randomly stripped and locked for up to 1 hour.");
                            ImGui.BulletText("HARD: No backing out. Dares auto-accept after 1 minute. The 'Abort' button is removed.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(1, 0.3f, 0.3f, 1), "Strict Enforcement (Dynamic Penalties):");
                            ImGui.TextWrapped("Breaking the rules won't fail the dare, it will just make you suffer longer!");
                            ImGui.BulletText("Location Guard: Leaving the required zone adds +60 Seconds to your dare for every 15 seconds you are out of bounds.");
                            ImGui.BulletText("Motion Sensor: Moving more than 1.5 meters from your anchor adds +60 Seconds to the timer (and your anchor resets).");
                            ImGui.BulletText("Speed Scanner: Running/Sprinting penalizes you instantly: -10 Meters of progress (or +10 Seconds) for every moment you run!");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0, 1, 0, 1), "Chat Co-Op Mode (!dare):");
                            ImGui.TextWrapped("Other players can trigger dares for you via chat! They can even specify the difficulty.");
                            ImGui.BulletText("!dare (Triggers a random dare on Medium difficulty)");
                            ImGui.BulletText("!dare e (Triggers a dare on EASY)");
                            ImGui.BulletText("!dare m (Triggers a dare on MEDIUM)");
                            ImGui.BulletText("!dare h (Triggers a dare on HARD)");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0, 1, 0, 1), "Unlocked Album:");
                            ImGui.TextWrapped("Successfully completing a random dare unlocks it permanently in your Dare List, allowing you to replay it anytime on your preferred difficulty.");

                            ImGui.EndTabItem();
                        }

                        // PAGE 2: DARE CATEGORIES
                        if (ImGui.BeginTabItem("Dare Categories"))
                        {
                            ImGui.Spacing();
                            ImGui.TextColored(new Vector4(1, 0.6f, 0.8f, 1), "What to Expect:");
                            ImGui.TextWrapped("Dares are split into several categories, each testing a different kind of submission and using different sensors.");
                            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                            ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), "Progressive Strips");
                            ImGui.TextWrapped("A test of patience. Your clothes are removed piece by piece at set intervals. The longer it goes, the more exposed you become.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), "Instant Strips & Situational");
                            ImGui.TextWrapped("You lose specific items immediately and must endure the lock duration. Often combined with specific locations (e.g., completely naked inside a Duty).");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(1, 0.5f, 0.5f, 1), "Outfit Locks");
                            ImGui.TextWrapped("Forces you to wear a specific Glamourer Preset (usually something embarrassing or fetish-wear) for a duration.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0.5f, 1, 0.5f, 1), "Emote Actions");
                            ImGui.TextWrapped("You must perform a sequence of emotes over the duration of the dare. A tracker will tell you exactly when to switch to the next pose.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0.4f, 0.8f, 1, 1), "Stationary Locks (Motion Sensor)");
                            ImGui.TextWrapped("You are rooted to your spot. If you move more than 1.5 meters, the sensor triggers and adds massive penalty time to your lock.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0.4f, 0.8f, 1, 1), "Walk Only (Speed Scanner)");
                            ImGui.TextWrapped("You must cover a target distance, but sprinting or running is forbidden. Using the in-game RP Walk toggle is highly recommended to avoid penalties.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0.4f, 0.8f, 1, 1), "Constant Motion (Shark Sensor)");
                            ImGui.TextWrapped("Like a shark, if you stop moving for more than 3 seconds, you are penalized. Perfect for forcing you to run laps around the city.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), "Russian Roulette");
                            ImGui.TextWrapped("A ticking time bomb. Every few seconds, the RNG rolls the dice. If you lose the roll, a piece of your outfit is forcefully stripped off.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0.9f, 0.4f, 0.9f, 1), "Chat Actions");
                            ImGui.TextWrapped("You are locked and you have to type a specific, embarrassing phrase in chat. Typing it exactly as requested instantly frees you.");
                            ImGui.Spacing();

                            ImGui.TextColored(new Vector4(0.9f, 0.4f, 0.9f, 1), "Public Speaker");
                            ImGui.TextWrapped("You must spam an embarrassing phrase multiple times. There is a strict cooldown between each message to prolong your public humiliation.");

                            ImGui.EndTabItem();
                        }

                        ImGui.EndTabBar();
                    }

                    ImGui.EndChild();
                }
            }
        }

        private void DrawRpMessagePreview()
        {
            if (string.IsNullOrEmpty(Config.LastRpMessage)) return;
            if (ImGui.BeginChild("RpPanel", new Vector2(0, 160), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Roleplay Message"); ImGui.Separator(); ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.04f, 0.04f, 0.05f, 1)); string tempMsg = Config.LastRpMessage; ImGui.InputTextMultiline("##rpmsg", ref tempMsg, 500, new Vector2(-1, 55), ImGuiInputTextFlags.ReadOnly); ImGui.PopStyleColor();
                ImGui.Spacing(); if (ImGui.Button("Copy to Clipboard", new Vector2(-1, 25))) { try { ImGui.SetClipboardText(Config.LastRpMessage); } catch { } }
                ImGui.EndChild();
            }
        }

        private void DrawRngTab()
        {
            bool saveNeeded = false;
            if (ImGui.BeginChild("RatesPanel", new Vector2(0, 200), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Customize Drop Rates (%)"); ImGui.Separator(); ImGui.Spacing(); float sliderWidth = 200f; float resetAlign = ImGui.GetWindowContentRegionMax().X - 80f;
                int tAcc = Config.ChanceAcc; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Accessories", ref tAcc, 1, 100)) { Config.ChanceAcc = tAcc; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##acc")) { Config.ChanceAcc = 80; saveNeeded = true; }
                int tMid = Config.ChanceMid; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Gloves/Shoes/Hat", ref tMid, 1, 100)) { Config.ChanceMid = tMid; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##mid")) { Config.ChanceMid = 60; saveNeeded = true; }
                int tBody = Config.ChanceBody; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Shirt (Top)", ref tBody, 1, 100)) { Config.ChanceBody = tBody; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##body")) { Config.ChanceBody = 40; saveNeeded = true; }
                int tLegs = Config.ChanceLegs; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Pants (Bottom)", ref tLegs, 1, 100)) { Config.ChanceLegs = tLegs; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##legs")) { Config.ChanceLegs = 25; saveNeeded = true; }
                ImGui.EndChild();
            }
            ImGui.Spacing();
            if (ImGui.BeginChild("EventsPanel", new Vector2(0, 0), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Special Events (%)"); ImGui.Separator(); ImGui.Spacing(); float sliderWidth = 200f; float resetAlign = ImGui.GetWindowContentRegionMax().X - 80f;
                int tCata = Config.ChanceCatastrophe; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Catastrophe (Naked)", ref tCata, 0, 100)) { Config.ChanceCatastrophe = tCata; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##cata")) { Config.ChanceCatastrophe = 5; saveNeeded = true; }
                int tForf = Config.ChanceForfeit; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Total Forfeit", ref tForf, 0, 100)) { Config.ChanceForfeit = tForf; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##forf")) { Config.ChanceForfeit = 10; saveNeeded = true; }
                int tCombo = Config.ComboPenalty; ImGui.SetNextItemWidth(sliderWidth); if (ImGui.SliderInt("Combo Penalty", ref tCombo, 0, 99)) { Config.ComboPenalty = tCombo; saveNeeded = true; }
                ImGui.SameLine(resetAlign); if (ImGui.Button("Reset##combo")) { Config.ComboPenalty = 25; saveNeeded = true; }

                ImGui.Spacing(); ImGui.Spacing();
                if (ImGui.Button("Reset All to Defaults", new Vector2(-1, 35))) { Config.ChanceCatastrophe = 5; Config.ChanceForfeit = 10; Config.ChanceLegs = 25; Config.ChanceBody = 40; Config.ChanceMid = 60; Config.ChanceAcc = 80; Config.ComboPenalty = 25; saveNeeded = true; }
                ImGui.EndChild();
            }
            if (saveNeeded) Config.Save();
        }

        private string GetImmersiveText(ApiEquipSlot slot) { return slot switch { ApiEquipSlot.Head => "Hatless (Your face and hair are completely exposed)", ApiEquipSlot.Body => "Topless (A cold breeze teases your bare skin, leaving your chest completely exposed)", ApiEquipSlot.Hands => "Barehanded (Your sensitive fingers are left without protection)", ApiEquipSlot.Legs => "Bottomless (Your lower half is completely bare and exposed to the world)", ApiEquipSlot.Feet => "Barefoot (Your bare feet curl against the cold floor)", ApiEquipSlot.Ears => "Earring-less (Your sensitive ears are laid bare)", ApiEquipSlot.Neck => "Necklace-less (Your bare neck looks inviting)", ApiEquipSlot.Wrists => "Bracelet-less (Your delicate wrists are completely exposed)", ApiEquipSlot.RFinger => "Missing Right Ring (Your hand feels surprisingly naked)", ApiEquipSlot.LFinger => "Missing Left Ring (Your hand feels surprisingly naked)", _ => "Missing item" }; }
        private string GetFriendlySlotName(ApiEquipSlot slot) { var info = availableSlots.FirstOrDefault(s => s.Slot == slot); return info != null ? info.Name : slot.ToString(); }

        private void DrawHeatmapBox(ApiEquipSlot slot, string label, int count, int maxCount, float width)
        {
            float ratio = maxCount > 0 ? (float)count / maxCount : 0f; Vector4 bgColor = new Vector4(0.15f + 0.65f * ratio, 0.12f, 0.15f - 0.1f * ratio, 0.9f);
            ImGui.PushStyleColor(ImGuiCol.Button, bgColor); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, bgColor); ImGui.PushStyleColor(ImGuiCol.ButtonActive, bgColor);
            ImGui.Button($"{label}: {count}", new Vector2(width, 28)); ImGui.PopStyleColor(3);
        }

        private void DrawAchievementsTabContent()
        {
            if (ImGui.BeginChild("AchCol", new Vector2(ImGui.GetContentRegionAvail().X * 0.58f, 0), false, ImGuiWindowFlags.None))
            {
                ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Achievements"); ImGui.Separator(); ImGui.Spacing();

                ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Category Filter:");
                ImGui.SameLine();
                ImGui.RadioButton("All##cat", ref achCategoryFilter, 0); ImGui.SameLine();
                ImGui.RadioButton("Roulette", ref achCategoryFilter, 1); ImGui.SameLine();
                ImGui.RadioButton("Dare Games", ref achCategoryFilter, 2);

                ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Status Filter:");
                ImGui.SameLine(98);
                ImGui.RadioButton("All##stat", ref achStatusFilter, 0); ImGui.SameLine();
                ImGui.RadioButton("Unlocked", ref achStatusFilter, 1); ImGui.SameLine();
                ImGui.RadioButton("Locked", ref achStatusFilter, 2);
                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();

                var filteredAchs = achievementsList.Where(a =>
                    (achCategoryFilter == 0 || (achCategoryFilter == 1 && a.Category == AchievementCategory.Roulette) || (achCategoryFilter == 2 && a.Category == AchievementCategory.Dares)) &&
                    (achStatusFilter == 0 || (achStatusFilter == 1 && Math.Min(a.GetProgress(Config), a.Goal) >= a.Goal) || (achStatusFilter == 2 && Math.Min(a.GetProgress(Config), a.Goal) < a.Goal))
                ).ToList();

                foreach (var ach in filteredAchs)
                {
                    int current = Math.Min(ach.GetProgress(Config), ach.Goal); bool isUnlocked = current >= ach.Goal;
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, isUnlocked ? new Vector4(0.15f, 0.12f, 0.18f, 0.8f) : new Vector4(0.08f, 0.08f, 0.09f, 0.8f));
                    ImGui.PushStyleColor(ImGuiCol.Border, isUnlocked ? new Vector4(0.5f, 0.3f, 0.7f, 0.6f) : new Vector4(0.2f, 0.2f, 0.25f, 0.5f));
                    if (ImGui.BeginChild($"ach_{ach.Name}", new Vector2(0, 80), true, ImGuiWindowFlags.NoScrollbar))
                    {
                        ImGui.Columns(2, $"cols_{ach.Name}", false); ImGui.SetColumnWidth(0, ImGui.GetWindowWidth() - 100f);
                        string symbol = isUnlocked ? "★" : "☆"; Vector4 titleColor = isUnlocked ? new Vector4(1.0f, 0.8f, 0.2f, 1.0f) : new Vector4(0.6f, 0.6f, 0.6f, 1.0f);

                        string catTag = ach.Category == AchievementCategory.Roulette ? "[Roulette]" : "[Dare]";
                        ImGui.TextColored(titleColor, $"{symbol} {catTag} {ach.Name}");

                        ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1f), ach.Description); ImGui.NextColumn();
                        string statusText = isUnlocked ? "COMPLETED" : $"{current} / {ach.Goal}"; ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 8f);
                        ImGui.TextColored(isUnlocked ? new Vector4(0.3f, 1.0f, 0.3f, 1f) : new Vector4(0.5f, 0.5f, 0.5f, 1f), statusText); ImGui.Columns(1); ImGui.Spacing();
                        float progressRatio = (float)current / ach.Goal; ImGui.PushStyleColor(ImGuiCol.PlotHistogram, isUnlocked ? new Vector4(0.8f, 0.6f, 0.2f, 1f) : new Vector4(0.4f, 0.2f, 0.6f, 1f));
                        ImGui.ProgressBar(progressRatio, new Vector2(-1, 3), ""); ImGui.PopStyleColor();
                    }
                    ImGui.EndChild(); ImGui.PopStyleColor(2);
                }
                ImGui.EndChild();
            }
            ImGui.SameLine();
            if (ImGui.BeginChild("StatsCol", new Vector2(0, 0), false, ImGuiWindowFlags.None))
            {
                // Changed pannel size
                if (ImGui.BeginChild("StatsPanel", new Vector2(0, 310), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Detailed Statistics"); ImGui.Separator(); ImGui.Spacing();

                    double hoursLocked = Config.StatTimeLocked / 3600.0;

                    ImGui.TextColored(new Vector4(0.7f, 0.4f, 0.8f, 1), "[ Strip Roulette ]");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Roulette Spins:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{Config.StatTotalSpins}");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Hours Locked:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{hoursLocked:0.0}");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Co-Op Accepted:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{Config.StatCoopAccepted}");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Restores Used:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{Config.StatRestores}");
                    ImGui.Spacing();

                    ImGui.TextColored(new Vector4(0.7f, 0.4f, 0.8f, 1), "[ Dare Games ]");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Dares Played:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{Config.StatDareSpins}");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Co-Op Dares:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{Config.StatDareCoopAccepted}");
                    ImGui.TextColored(new Vector4(0.8f, 0.8f, 0.8f, 1), "Dare Restores:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1, 0.8f, 0.2f, 1), $"{Config.StatDareRestores}");

                    // SAFEWORD STATS
                    ImGui.Spacing();
                    ImGui.TextColored(new Vector4(1.0f, 0.4f, 0.4f, 1), "Safewords Used:"); ImGui.SameLine(160); ImGui.TextColored(new Vector4(1.0f, 0.4f, 0.4f, 1), $"{Config.StatSafewordsUsed}");

                    ImGui.EndChild();
                }
                ImGui.Spacing();
                if (ImGui.BeginChild("HeatmapPanel", new Vector2(0, 0), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                {
                    ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Hall of Shame (Items Lost)"); ImGui.Separator(); ImGui.Spacing();
                    int maxL = Config.SlotLossCounts.Values.DefaultIfEmpty(1).Max(); if (maxL == 0) maxL = 1;
                    float w = ImGui.GetContentRegionAvail().X; float boxW = (w - 10) / 2;
                    DrawHeatmapBox(ApiEquipSlot.Head, "Hat", Config.SlotLossCounts[ApiEquipSlot.Head], maxL, w);
                    DrawHeatmapBox(ApiEquipSlot.Ears, "Earrings", Config.SlotLossCounts[ApiEquipSlot.Ears], maxL, boxW); ImGui.SameLine();
                    DrawHeatmapBox(ApiEquipSlot.Neck, "Necklace", Config.SlotLossCounts[ApiEquipSlot.Neck], maxL, boxW);
                    DrawHeatmapBox(ApiEquipSlot.Body, "Top", Config.SlotLossCounts[ApiEquipSlot.Body], maxL, boxW); ImGui.SameLine();
                    DrawHeatmapBox(ApiEquipSlot.Wrists, "Bracelets", Config.SlotLossCounts[ApiEquipSlot.Wrists], maxL, boxW);
                    DrawHeatmapBox(ApiEquipSlot.Hands, "Gloves", Config.SlotLossCounts[ApiEquipSlot.Hands], maxL, boxW); ImGui.SameLine();
                    DrawHeatmapBox(ApiEquipSlot.RFinger, "Rings", Config.SlotLossCounts[ApiEquipSlot.RFinger] + Config.SlotLossCounts[ApiEquipSlot.LFinger], maxL, boxW);
                    DrawHeatmapBox(ApiEquipSlot.Legs, "Bottom", Config.SlotLossCounts[ApiEquipSlot.Legs], maxL, w);
                    DrawHeatmapBox(ApiEquipSlot.Feet, "Shoes", Config.SlotLossCounts[ApiEquipSlot.Feet], maxL, w);
                    ImGui.EndChild();
                }
                ImGui.EndChild();
            }
        }

        private void DrawInfoTabContent()
        {
            if (ImGui.BeginChild("InfoMain", new Vector2(0, 0), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.Spacing(); ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "Strip Roulette Rules"); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextColored(new Vector4(1, 1, 0, 1), "How to Play:"); ImGui.BulletText("Check the boxes for the items you are currently wearing."); ImGui.BulletText("Set the Punishment Timer. If set to 0, you can re-equip immediately."); ImGui.BulletText("Click 'Spin the Roulette!' and pray to Hydaelyn."); ImGui.Spacing();
                ImGui.TextColored(new Vector4(1, 0.5f, 0, 1), "Combo Penalty:"); ImGui.TextWrapped($"It makes losing multiple items harder. For each extra item it tries to strip at once, the success chance drops by {Config.ComboPenalty}%."); ImGui.Spacing();
                ImGui.TextColored(new Vector4(1, 0.3f, 0.3f, 1), "Special Events:"); ImGui.TextWrapped($"TOTAL FORFEIT ({Config.ChanceForfeit}%): You lose every single item you checked."); ImGui.TextWrapped($"CATASTROPHE ({Config.ChanceCatastrophe}%): Ignores your checks and strips all 10 slots! You are fully naked."); ImGui.Spacing();
                ImGui.TextColored(new Vector4(0, 1, 0, 1), "Chat Co-Op Mode (!spin):"); ImGui.TextWrapped("Friends can type !spin in allowed chat channels. Formats:"); ImGui.BulletText("!spin (Unlocked spin, no timer)"); ImGui.BulletText("!spin 10 (10 minutes)"); ImGui.BulletText("!spin 1 30 0 (1 hour, 30 mins)");
                ImGui.EndChild();
            }
        }
    }
}
