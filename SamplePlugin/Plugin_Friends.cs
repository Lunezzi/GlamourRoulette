using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SamplePlugin
{
    public sealed partial class Plugin
    {
        private bool drawFriends = false;
        private int selectedFriend = -1;
        private bool removeFriendArmed = false;

        // "Test a request" panel state
        private int simAction = 0;        // 0 = Strip Roulette, 1 = Dare Roulette, 2 = House Lock
        private int simDifficulty = 1;    // 0 = Easy, 1 = Medium, 2 = Hard
        private int simMinutes = 15;
        private string simResultText = "";
        private bool simResultAllowed = false;

        private void DrawFriendsContent()
        {
            {
                ImGui.TextWrapped("Choose exactly what each friend may roll on you. Every request is checked against these rules on YOUR computer. A new friend can do nothing until you allow it.");
                ImGui.Spacing();

                bool paused = Config.RemoteControlPaused;
                if (ImGui.Checkbox("Pause ALL remote control (master switch)", ref paused)) { Config.RemoteControlPaused = paused; Config.Save(); }
                ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1), "Connecting to friends over the internet comes in the next stage. For now you can set up permissions and test them below.");
                ImGui.Separator();

                if (selectedFriend >= Config.Friends.Count) selectedFriend = Config.Friends.Count - 1;

                // ---------- Left: friend list ----------
                if (ImGui.BeginChild("FriendList", new Vector2(190, 0), true))
                {
                    for (int i = 0; i < Config.Friends.Count; i++)
                    {
                        var fr = Config.Friends[i];
                        string label = fr.Paused ? $"{fr.Name} (paused)" : fr.Name;
                        if (ImGui.Selectable($"{label}##friend{i}", selectedFriend == i))
                        {
                            selectedFriend = i;
                            removeFriendArmed = false;
                            simResultText = "";
                        }
                    }
                    ImGui.Separator();
                    if (ImGui.Button("+ Add friend", new Vector2(-1, 30)))
                    {
                        Config.Friends.Add(new FriendEntry { Name = $"Friend {Config.Friends.Count + 1}" });
                        selectedFriend = Config.Friends.Count - 1;
                        removeFriendArmed = false;
                        simResultText = "";
                        Config.Save();
                    }
                }
                ImGui.EndChild();

                ImGui.SameLine();

                // ---------- Right: permissions for the selected friend ----------
                if (ImGui.BeginChild("FriendDetails", new Vector2(0, 0), true))
                {
                    if (selectedFriend < 0 || selectedFriend >= Config.Friends.Count)
                    {
                        ImGui.TextWrapped("Select a friend on the left, or press \"+ Add friend\".");
                    }
                    else
                    {
                        DrawFriendDetails(Config.Friends[selectedFriend]);
                    }
                }
                ImGui.EndChild();
            }
        }

        private void DrawFriendDetails(FriendEntry f)
        {
            var p = f.Permissions;
            bool changed = false;

            string name = f.Name;
            ImGui.SetNextItemWidth(220);
            if (ImGui.InputText("Name##friendName", ref name, 32, ImGuiInputTextFlags.None)) { f.Name = name; changed = true; }

            bool fp = f.Paused;
            if (ImGui.Checkbox("Pause this friend", ref fp)) { f.Paused = fp; changed = true; }

            if (ImGui.Button("Allow nothing")) { p.SetAll(false); changed = true; }
            ImGui.SameLine();
            if (ImGui.Button("Allow everything")) { p.SetAll(true); changed = true; }

            ImGui.Separator();
            ImGui.TextColored(new Vector4(0.9f, 0.6f, 1.0f, 1), "What may they roll on you?");

            bool b;
            b = p.AllowStripRoulette; if (ImGui.Checkbox("Strip Roulette", ref b)) { p.AllowStripRoulette = b; changed = true; }
            b = p.AllowDareRoulette; if (ImGui.Checkbox("Dare Roulette", ref b)) { p.AllowDareRoulette = b; changed = true; }
            b = p.AllowHouseLock; if (ImGui.Checkbox("Timed House Lock (separate from dares)", ref b)) { p.AllowHouseLock = b; changed = true; }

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
            if (ImGui.SliderInt("Longest lock (minutes)", ref maxMin, 1, 240)) { p.MaxLockMinutes = maxMin; changed = true; }

            int poolCount = RemotePolicy.GetEffectiveDareTypes(Config, f).Count;
            ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.6f, 1), $"Dare types this friend can actually roll on you: {poolCount}");

            // ---------- Test panel ----------
            ImGui.Separator();
            ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1), "Test a request (nothing is applied)");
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
                bool busy = isLocked || Config.IsDareActive || Config.DarePreparationActive || isSpinningDare || isSpinning;
                var result = RemotePolicy.Check(Config, f, new RemoteRequest(action, diff, minutes), busy);
                simResultAllowed = result.Allowed;
                simResultText = result.Reason;
            }
            if (!string.IsNullOrEmpty(simResultText))
            {
                if (simResultAllowed) ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1), "ALLOWED: " + simResultText);
                else ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1), "DENIED: " + simResultText);
            }

            // ---------- Remove ----------
            ImGui.Separator();
            if (!removeFriendArmed)
            {
                if (ImGui.Button("Remove this friend")) removeFriendArmed = true;
            }
            else
            {
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1), "Really remove this friend?");
                if (ImGui.Button("Yes, remove"))
                {
                    Config.Friends.Remove(f);
                    selectedFriend = -1;
                    removeFriendArmed = false;
                    simResultText = "";
                    Config.Save();
                    return;
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) removeFriendArmed = false;
            }

            if (changed) Config.Save();
        }
    }
}
