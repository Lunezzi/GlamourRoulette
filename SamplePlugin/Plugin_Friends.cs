using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SamplePlugin
{
    /// <summary>
    /// The Friends page: go online, create / join with an invite code, accept pairings,
    /// choose what each friend may roll on you, and roll things on friends who allowed it.
    /// </summary>
    public sealed partial class Plugin
    {
        private bool drawFriends = false;
        private Guid selectedFriendId = Guid.Empty;
        private bool removeFriendArmed = false;

        // join box
        private string joinCodeInput = "";
        private string joinError = "";

        // relay server box
        private string relayInput = "";
        private bool relayInputInit = false;

        // "ask your friend" panel
        private int reqStripMinutes = 0;
        private int reqDifficulty = 1;      // 0 Easy, 1 Medium, 2 Hard
        private int reqHouseMinutes = 15;

        // "Test a request" panel (checks YOUR rules for the selected friend, applies nothing)
        private int simAction = 0;        // 0 = Strip Roulette, 1 = Dare Roulette, 2 = House Lock
        private int simDifficulty = 1;    // 0 = Easy, 1 = Medium, 2 = Hard
        private int simMinutes = 15;
        private string simResultText = "";
        private bool simResultAllowed = false;

        // After you change a friend's permissions, they are sent to the friend a moment later
        // (so dragging a slider does not send a message every frame).
        private readonly HashSet<Guid> permsDirty = new HashSet<Guid>();
        private DateTime permsDirtyUtc = DateTime.MinValue;

        private FriendEntry? SelectedFriend()
            => selectedFriendId == Guid.Empty ? null : Config.Friends.FirstOrDefault(x => x.Id == selectedFriendId);

        private void MarkPermsChanged(FriendEntry f)
        {
            if (f.State != PairState.Paired) return;
            permsDirty.Add(f.Id);
            permsDirtyUtc = DateTime.UtcNow;
        }

        /// <summary>Call once per frame (from OnFrameworkUpdate). Sends changed permissions to friends.</summary>
        private void FlushPermsPing()
        {
            if (permsDirty.Count == 0) return;
            if ((DateTime.UtcNow - permsDirtyUtc).TotalSeconds < 1.5) return;
            foreach (var id in permsDirty.ToList())
            {
                var f = Config.Friends.FirstOrDefault(x => x.Id == id);
                if (f != null && relay != null) SendPing(f);
            }
            permsDirty.Clear();
        }

        private static string AgoText(DateTime utc)
        {
            var t = DateTime.UtcNow - utc;
            if (t.TotalSeconds < 90) return "just now";
            if (t.TotalMinutes < 90) return $"{(int)t.TotalMinutes} min ago";
            if (t.TotalHours < 48) return $"{(int)t.TotalHours} h ago";
            return $"{(int)t.TotalDays} days ago";
        }

        private static string FriendListLabel(FriendEntry f)
        {
            switch (f.State)
            {
                case PairState.InviteWaiting: return "Invite (waiting)";
                case PairState.JoinWaiting: return "Joining...";
                case PairState.AwaitingAccept:
                    return (f.PendingPeerName.Length > 0 ? f.PendingPeerName : "Someone") + " (wants to pair)";
                case PairState.Paired: return f.Paused ? $"{f.Name} (paused)" : f.Name;
                default: return f.Name + " (not linked)";
            }
        }

        // =====================================================================================
        // The page
        // =====================================================================================
        private void DrawFriendsContent()
        {
            DrawOnlineHeader();
            ImGui.Separator();

            // ---------- Left: friend list + create / join ----------
            if (ImGui.BeginChild("FriendList", new Vector2(220, 0), true))
            {
                for (int i = 0; i < Config.Friends.Count; i++)
                {
                    var fr = Config.Friends[i];
                    if (ImGui.Selectable($"{FriendListLabel(fr)}##friend{fr.Id}", selectedFriendId == fr.Id))
                    {
                        selectedFriendId = fr.Id;
                        removeFriendArmed = false;
                        simResultText = "";
                    }
                }

                ImGui.Separator();
                float w = ImGui.GetContentRegionAvail().X;

                if (UiGlowButton("##newInvite", "Create invite code", new Vector2(w, 34), UiAccent))
                {
                    var created = StartInvite();
                    selectedFriendId = created.Id;
                    removeFriendArmed = false;
                    simResultText = "";
                }

                ImGui.Spacing();
                ImGui.TextColored(UiDim, "Got a code from a friend?");
                ImGui.SetNextItemWidth(w);
                ImGui.InputText("##joinCode", ref joinCodeInput, 64, ImGuiInputTextFlags.None);
                if (UiGlowButton("##joinBtn", "Join with code", new Vector2(w, 34), UiHot))
                {
                    var err = StartJoin(joinCodeInput);
                    if (err == null)
                    {
                        joinCodeInput = "";
                        joinError = "";
                        var joined = Config.Friends.LastOrDefault();
                        if (joined != null) selectedFriendId = joined.Id;
                    }
                    else joinError = err;
                }
                if (joinError.Length > 0)
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(UiDanger, joinError);
                    ImGui.PopTextWrapPos();
                }
            }
            ImGui.EndChild();

            ImGui.SameLine();

            // ---------- Right: details of the selected entry ----------
            if (ImGui.BeginChild("FriendDetails", new Vector2(0, 0), true))
            {
                var f = SelectedFriend();
                if (f == null) DrawFriendsIntro();
                else
                {
                    switch (f.State)
                    {
                        case PairState.InviteWaiting: DrawInviteWaiting(f); break;
                        case PairState.JoinWaiting: DrawJoinWaiting(f); break;
                        case PairState.AwaitingAccept: DrawAwaitingAccept(f); break;
                        case PairState.Paired: DrawPairedFriend(f); break;
                        default: DrawLocalFriend(f); break;
                    }
                }
            }
            ImGui.EndChild();
        }

        // =====================================================================================
        // Header: online switch, your name, master pause, relay
        // =====================================================================================
        private void DrawOnlineHeader()
        {
            if (!relayInputInit) { relayInput = Config.RelayServer ?? ""; relayInputInit = true; }

            // Fill in your character name once, so friends see who you are. You can change it below.
            if (string.IsNullOrWhiteSpace(Config.MyDisplayName) && ObjectTable.LocalPlayer != null)
            {
                Config.MyDisplayName = ObjectTable.LocalPlayer.Name.TextValue;
                Config.Save();
            }

            bool on = Config.OnlineEnabled;
            if (ImGui.Checkbox("Online", ref on))
            {
                Config.OnlineEnabled = on;
                Config.Save();
                if (on) GoOnline(); else GoOffline();
            }
            ImGui.SameLine();
            string status = OnlineStatusText;
            Vector4 col = !IsOnline ? UiDim : (status == "Online" ? UiOk : UiGold);
            ImGui.TextColored(col, status);

            ImGui.SameLine();
            bool paused = Config.RemoteControlPaused;
            if (ImGui.Checkbox("Pause ALL remote control (master switch)", ref paused)) { Config.RemoteControlPaused = paused; Config.Save(); }

            string myName = Config.MyDisplayName ?? "";
            ImGui.SetNextItemWidth(220);
            if (ImGui.InputText("Your name (shown to friends)##myName", ref myName, 24, ImGuiInputTextFlags.None))
            {
                Config.MyDisplayName = myName;
                Config.Save();
            }

            if (ImGui.CollapsingHeader("Advanced: relay server"))
            {
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiDim, "Messages are end-to-end encrypted. The relay only carries scrambled text (it can still see timing and your IP). You and your friends must all use the SAME relay. Leave the default unless you run your own ntfy server.");
                ImGui.PopTextWrapPos();
                ImGui.SetNextItemWidth(300);
                ImGui.InputText("##relay", ref relayInput, 200, ImGuiInputTextFlags.None);
                ImGui.SameLine();
                if (ImGui.Button("Apply relay"))
                {
                    Config.RelayServer = string.IsNullOrWhiteSpace(relayInput) ? "https://ntfy.sh" : relayInput.Trim();
                    Config.Save();
                    if (Config.OnlineEnabled) { GoOffline(); GoOnline(); }
                }
            }
        }

        private void DrawFriendsIntro()
        {
            UiSectionTitle("HOW TO CONNECT WITH A FRIEND", UiAccent);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextWrapped("1. Press \"Create invite code\" and send the code to your friend (Discord, whisper, anything).");
            ImGui.TextWrapped("2. Your friend opens this page, pastes the code under \"Got a code from a friend?\" and presses \"Join with code\".");
            ImGui.TextWrapped("3. You get a request here. Check the name is who you expect, then press Accept.");
            ImGui.TextWrapped("4. Choose what they may roll on you. They do the same for you. A new friend can do nothing until you allow it.");
            ImGui.Spacing();
            ImGui.TextColored(UiDim, "A code works once and expires after 30 minutes, so nobody can reuse it later. Every request is checked on YOUR computer and still needs your own Accept click.");
            ImGui.PopTextWrapPos();
        }

        // =====================================================================================
        // Pairing states
        // =====================================================================================
        private void DrawInviteWaiting(FriendEntry f)
        {
            UiSectionTitle("YOUR INVITE CODE", UiAccent);
            ImGui.TextWrapped("Send this code to your friend. It works once.");
            ImGui.Spacing();

            ImGui.PushTextWrapPos(0f);
            ImGui.SetWindowFontScale(1.3f);
            ImGui.TextColored(UiGold, f.InviteCode);
            ImGui.SetWindowFontScale(1f);
            ImGui.PopTextWrapPos();
            ImGui.Spacing();

            if (ImGui.Button("Copy code")) ImGui.SetClipboardText(f.InviteCode);
            ImGui.SameLine();
            if (ImGui.Button("Cancel invite"))
            {
                RemoveFriend(f, false);
                selectedFriendId = Guid.Empty;
                return;
            }

            double left = 30 - (DateTime.UtcNow - f.PairingStartedUtc).TotalMinutes;
            ImGui.Spacing();
            ImGui.TextColored(UiDim, $"Waiting for your friend... expires in {Math.Max(0, (int)left)} min.");
            if (!IsOnline) ImGui.TextColored(UiGold, "You are offline. Turn on \"Online\" at the top so your friend can reach you.");
        }

        private void DrawJoinWaiting(FriendEntry f)
        {
            UiSectionTitle("WAITING FOR YOUR FRIEND", UiHot);
            ImGui.TextWrapped("Your request was sent. Your friend must be online and press Accept.");
            ImGui.Spacing();
            if (!IsOnline) ImGui.TextColored(UiGold, "You are offline. Turn on \"Online\" at the top.");
            if (ImGui.Button("Cancel"))
            {
                RemoveFriend(f, false);
                selectedFriendId = Guid.Empty;
            }
        }

        private void DrawAwaitingAccept(FriendEntry f)
        {
            string who = f.PendingPeerName.Length > 0 ? f.PendingPeerName : "Someone";
            UiSectionTitle("PAIRING REQUEST", UiGold);
            ImGui.TextColored(UiAccentLt, $"{who} used your invite code.");
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiDim, "The name was typed in by them, so only accept if this is the person you sent the code to.");
            ImGui.PopTextWrapPos();
            ImGui.Spacing();

            if (UiGlowButton("##acceptPair", "Accept", new Vector2(130, 36), new Vector4(0.2f, 0.6f, 0.3f, 1f)))
            {
                AcceptPairing(f);
                return;
            }
            ImGui.SameLine();
            if (UiGlowButton("##declinePair", "Decline", new Vector2(130, 36), new Vector4(0.55f, 0.2f, 0.2f, 1f)))
            {
                DeclinePairing(f);
                selectedFriendId = Guid.Empty;
            }
        }

        // =====================================================================================
        // A paired friend
        // =====================================================================================
        private void DrawPairedFriend(FriendEntry f)
        {
            bool changed = false;

            string name = f.Name;
            ImGui.SetNextItemWidth(220);
            if (ImGui.InputText("Name##friendName", ref name, 32, ImGuiInputTextFlags.None)) { f.Name = name; changed = true; }

            bool fp = f.Paused;
            if (ImGui.Checkbox("Pause this friend", ref fp)) { f.Paused = fp; changed = true; }

            bool recent = f.LastSeenUtc != DateTime.MinValue && (DateTime.UtcNow - f.LastSeenUtc).TotalMinutes < 25;
            if (recent) ImGui.TextColored(UiOk, "Seen recently (probably online)");
            else if (f.LastSeenUtc == DateTime.MinValue) ImGui.TextColored(UiDim, "Not seen yet");
            else ImGui.TextColored(UiDim, $"Last seen {AgoText(f.LastSeenUtc)}");

            if (changed) Config.Save();

            ImGui.Spacing();
            if (ImGui.CollapsingHeader("What THEY may do to YOU", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (DrawPermissionEditor(f)) { Config.Save(); MarkPermsChanged(f); }
            }

            if (ImGui.CollapsingHeader("What YOU may do to THEM", ImGuiTreeNodeFlags.DefaultOpen))
                DrawRequestPanel(f);

            if (ImGui.CollapsingHeader("Test a request on yourself (nothing is applied)"))
                DrawSimPanel(f);

            ImGui.Separator();
            DrawRemoveButton(f);
        }

        /// <summary>The toggles for what a friend may roll on you. Returns true if anything changed.</summary>
        private bool DrawPermissionEditor(FriendEntry f)
        {
            var p = f.Permissions;
            bool changed = false;

            if (ImGui.Button("Allow nothing")) { p.SetAll(false); changed = true; }
            ImGui.SameLine();
            if (ImGui.Button("Allow everything")) { p.SetAll(true); changed = true; }

            ImGui.Spacing();
            ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "What may they roll on you?");

            bool b;
            b = p.AllowStripRoulette; if (ImGui.Checkbox("Strip Roulette", ref b)) { p.AllowStripRoulette = b; changed = true; }
            b = p.AllowDareRoulette; if (ImGui.Checkbox("Dare Roulette", ref b)) { p.AllowDareRoulette = b; changed = true; }
            b = p.AllowHouseLock; if (ImGui.Checkbox("Timed House Lock (separate from dares)", ref b)) { p.AllowHouseLock = b; changed = true; }
            b = p.AllowSendDare; if (ImGui.Checkbox("Send me a specific dare (one from their unlocked list)", ref b)) { p.AllowSendDare = b; changed = true; }

            ImGui.Spacing();
            ImGui.Text("Dare modes they may request:");
            b = p.AllowEasy; if (ImGui.Checkbox("Easy", ref b)) { p.AllowEasy = b; changed = true; }
            ImGui.SameLine();
            b = p.AllowMedium; if (ImGui.Checkbox("Medium", ref b)) { p.AllowMedium = b; changed = true; }
            ImGui.SameLine();
            b = p.AllowHard; if (ImGui.Checkbox("Hard", ref b)) { p.AllowHard = b; changed = true; }

            ImGui.Spacing();
            ImGui.Text("Kinds of dare they may roll on you:");
            foreach (DareType t in Enum.GetValues<DareType>())
            {
                bool on = p.AllowedDareTypes.Contains(t);
                if (ImGui.Checkbox($"{RemotePolicy.DareTypeLabel(t)}##dt{(int)t}", ref on))
                {
                    if (on) { if (!p.AllowedDareTypes.Contains(t)) p.AllowedDareTypes.Add(t); }
                    else p.AllowedDareTypes.Remove(t);
                    changed = true;
                }
                if (!RemotePolicy.IsDareTypeEnabledLocally(Config, t))
                {
                    ImGui.SameLine();
                    ImGui.TextColored(new Vector4(0.7f, 0.5f, 0.2f, 1), "(switched off in your own Dare settings)");
                }
            }

            ImGui.Spacing();
            int maxMin = p.MaxLockMinutes;
            ImGui.SetNextItemWidth(220);
            if (ImGui.SliderInt("Longest lock / dare (minutes)", ref maxMin, 1, 240)) { p.MaxLockMinutes = maxMin; changed = true; }

            int poolCount = RemotePolicy.GetEffectiveDareTypes(Config, f).Count;
            ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1), $"Dare types this friend can actually roll on you: {poolCount}");
            return changed;
        }

        /// <summary>Roll things on a friend, limited to what THEY allowed you.</summary>
        private void DrawRequestPanel(FriendEntry f)
        {
            var g = f.GrantedToMe;

            if (!IsOnline)
                ImGui.TextColored(UiGold, "You are offline. Turn on \"Online\" at the top to send requests.");

            bool any = g.AllowStripRoulette || g.AllowDareRoulette || g.AllowHouseLock || g.AllowSendDare;
            if (!any)
            {
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiDim, $"{f.Name} has not allowed you to roll anything yet. (Their permissions arrive when they are online.)");
                ImGui.PopTextWrapPos();
            }
            else
            {
                int max = Math.Max(1, g.MaxLockMinutes);

                if (g.AllowStripRoulette)
                {
                    ImGui.TextColored(UiHot, "Strip Roulette");
                    reqStripMinutes = Math.Clamp(reqStripMinutes, 0, max);
                    ImGui.SetNextItemWidth(220);
                    ImGui.SliderInt("Lock length, min (0 = their own setting)##reqStrip", ref reqStripMinutes, 0, max);
                    if (ImGui.Button($"Roll Strip Roulette on {f.Name}##reqStripBtn"))
                        SendRequest(f, RemoteAction.StripRoulette, DareDifficulty.Medium, reqStripMinutes);
                    ImGui.Spacing();
                }

                if (g.AllowDareRoulette)
                {
                    ImGui.TextColored(UiAccentLt, "Dare Roulette");
                    var allowed = new[] { DareDifficulty.Easy, DareDifficulty.Medium, DareDifficulty.Hard }
                        .Where(d => g.AllowsDifficulty(d)).ToList();
                    if (allowed.Count == 0 || g.AllowedDareTypes.Count == 0)
                    {
                        ImGui.TextColored(UiDim, "They allowed Dare Roulette but no difficulty or dare type, so nothing can be rolled yet.");
                    }
                    else
                    {
                        if (!allowed.Contains((DareDifficulty)reqDifficulty)) reqDifficulty = (int)allowed[0];
                        for (int i = 0; i < allowed.Count; i++)
                        {
                            if (i > 0) ImGui.SameLine();
                            ImGui.RadioButton($"{allowed[i]}##reqd{(int)allowed[i]}", ref reqDifficulty, (int)allowed[i]);
                        }
                        if (ImGui.Button($"Roll a dare on {f.Name}##reqDareBtn"))
                            SendRequest(f, RemoteAction.DareRoulette, (DareDifficulty)reqDifficulty, 0);
                    }
                    ImGui.Spacing();
                }

                if (g.AllowHouseLock)
                {
                    ImGui.TextColored(UiGold, "House Lock");
                    reqHouseMinutes = Math.Clamp(reqHouseMinutes, 1, max);
                    ImGui.SetNextItemWidth(220);
                    ImGui.SliderInt("Length, min##reqHouse", ref reqHouseMinutes, 1, max);
                    if (ImGui.Button($"House Lock {f.Name}##reqHouseBtn"))
                        SendRequest(f, RemoteAction.HouseLock, DareDifficulty.Medium, reqHouseMinutes);
                    ImGui.Spacing();
                }

                if (g.AllowSendDare)
                {
                    ImGui.TextColored(UiCool, "Send a dare");
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(UiDim, $"{f.Name} lets you send them a dare you have already unlocked. Open the Dare List, expand an unlocked dare and press \"Send to friend\".");
                    ImGui.PopTextWrapPos();
                }
            }

            if (!string.IsNullOrEmpty(f.LastResult))
            {
                ImGui.Spacing();
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(f.LastResultOk ? UiOk : UiDanger, $"{f.LastResult}  ({AgoText(f.LastResultAtUtc)})");
                ImGui.PopTextWrapPos();
            }
        }

        private void DrawSimPanel(FriendEntry f)
        {
            ImGui.RadioButton("Strip Roulette##sim", ref simAction, 0); ImGui.SameLine();
            ImGui.RadioButton("Dare Roulette##sim", ref simAction, 1); ImGui.SameLine();
            ImGui.RadioButton("House Lock##sim", ref simAction, 2);

            if (simAction == 1)
            {
                ImGui.RadioButton("Easy##sim", ref simDifficulty, 0); ImGui.SameLine();
                ImGui.RadioButton("Medium##sim", ref simDifficulty, 1); ImGui.SameLine();
                ImGui.RadioButton("Hard##sim", ref simDifficulty, 2);
            }
            else
            {
                ImGui.SetNextItemWidth(220);
                ImGui.SliderInt("Requested minutes##sim", ref simMinutes, 0, 480);
            }

            if (ImGui.Button("Check this request"))
            {
                var action = simAction == 0 ? RemoteAction.StripRoulette : (simAction == 1 ? RemoteAction.DareRoulette : RemoteAction.HouseLock);
                var diff = simDifficulty == 0 ? DareDifficulty.Easy : (simDifficulty == 2 ? DareDifficulty.Hard : DareDifficulty.Medium);
                int minutes = simAction == 1 ? 0 : simMinutes;
                var result = RemotePolicy.Check(Config, f, new RemoteRequest(action, diff, minutes), BusyForRemote());
                simResultAllowed = result.Allowed;
                simResultText = result.Reason;
            }
            if (!string.IsNullOrEmpty(simResultText))
            {
                if (simResultAllowed) ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1), "ALLOWED: " + simResultText);
                else ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1), "DENIED: " + simResultText);
            }
        }

        /// <summary>Two-click remove. Paired friends are told you removed them. Returns true if removed.</summary>
        private bool DrawRemoveButton(FriendEntry f)
        {
            if (!removeFriendArmed)
            {
                if (ImGui.Button("Remove this friend")) removeFriendArmed = true;
                return false;
            }

            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1), "Really remove this friend?");
            if (ImGui.Button("Yes, remove"))
            {
                RemoveFriend(f);
                selectedFriendId = Guid.Empty;
                removeFriendArmed = false;
                simResultText = "";
                return true;
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) removeFriendArmed = false;
            return false;
        }

        // =====================================================================================
        // Old offline-only entries (from before online play). They cannot send or receive anything.
        // =====================================================================================
        private void DrawLocalFriend(FriendEntry f)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiGold, "This is an old offline entry. It is not linked to another player, so it cannot send or receive anything. You can remove it.");
            ImGui.PopTextWrapPos();
            ImGui.Spacing();
            DrawRemoveButton(f);
        }
    }
}
