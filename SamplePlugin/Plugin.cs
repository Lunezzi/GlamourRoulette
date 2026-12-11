#pragma warning disable CS0618

using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Chat;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SamplePlugin
{
    public sealed partial class Plugin : IDalamudPlugin
    {
        public string Name => "Glamour Roulette";
        private const string CommandName = "/roulette";

        private IDalamudPluginInterface PluginInterface { get; init; }
        private ICommandManager CommandManager { get; init; }
        private IFramework Framework { get; init; }
        private IClientState ClientState { get; init; }
        private IChatGui ChatGui { get; init; }
        private ICondition Condition { get; init; }
        private IObjectTable ObjectTable { get; init; }

        public Configuration Config { get; init; }

        private bool drawHub = false;
        private bool drawRoulette = false;
        private bool drawDares = false;
        private bool drawAchievements = false;
        private int rouletteTab = 0;
        private Random rnd = new Random();
        private HardLock hardLock;
        private int houseLockMinutes = 30;

        private DateTime lastMovedTime = DateTime.Now;
        private DateTime lastPresetReapplyTime = DateTime.MinValue;

        private ICallGateSubscriber<int> apiVersionIpc;
        private bool isGlamourerConnected = false;
        private DateTime lastGlamourerCheck = DateTime.MinValue;

        private bool isLocked = false;
        private double remainingLockSeconds = 0;
        private DateTime lastUpdateTime = DateTime.Now;
        private DateTime lastSaveTime = DateTime.MinValue;

        private DateTime locationViolationStartTime = DateTime.MinValue;
        private bool isViolatingLocation = false;
        private bool dareSeenInZone = false;              // has the player been in the required place at least once during this dare?
        private DateTime dutyLeftSince = DateTime.MinValue; // when the player left the duty (Duty dares end shortly after)

        private DateTime lastSpeedCheckTime = DateTime.Now;
        private Vector3 lastPlayerPosition = Vector3.Zero;

        private DateTime pendingStripTime = DateTime.MinValue;
        public DateTime lastPenaltyTime = DateTime.MinValue;

        private bool isSpinning = false;
        private bool isRevealing = false;
        private bool isCatastrophe = false;
        private bool isForfeit = false;
        public bool isPunishmentSpin = false;

        private DateTime phaseStartTime = DateTime.MinValue;
        private TimeSpan spinDuration = TimeSpan.FromSeconds(2.5);
        private TimeSpan revealDuration = TimeSpan.FromSeconds(2.0);
        private DateTime lastVisualUpdate = DateTime.MinValue;
        private string currentVisualResult = "";
        private ApiEquipSlot[] finalResultToApply = Array.Empty<ApiEquipSlot>();
        private string lastSpinResult = "Ready to spin!";
        private ApiEquipSlot[] lockedSlots = Array.Empty<ApiEquipSlot>();

        private bool isSpinningDare = false;
        private bool isRevealingDare = false;
        private string currentDareVisualResult = "";
        private DareDef? pendingDareObj = null;

        private Glamourer.Api.IpcSubscribers.SetItem setItemIpc;
        private UnlockingRevert revertToAutoIpc;
        private Glamourer.Api.IpcSubscribers.GetDesignList getDesignListIpc;
        private LockingApplyDesign applyDesignIpc;
        private GlamourLock glamourLock;
        private PresetWatcher presetWatcher;
        private StripWatcher stripWatcher;

        private string inputHoursStr = "0";
        private string inputMinutesStr = "0";
        private string inputSecondsStr = "0";

        private bool openWarningNextFrame = false;
        private DateTime warningStartTime = DateTime.MinValue;
        private DateTime restoreTime = DateTime.MinValue;

        private bool hasPendingCoopRequest = false;
        private string pendingRequesterName = "";
        private int pendingReqH = 0;
        private int pendingReqM = 0;
        private int pendingReqS = 0;

        private bool hasPendingDareRequest = false;
        private string pendingDareRequesterName = "";
        private DareDifficulty pendingDareReqDifficulty = DareDifficulty.Medium;

        private class SlotInfo { public ApiEquipSlot Slot; public string Name = ""; public bool IsEnabled; public int SortOrder; }

        public enum AchievementCategory { Roulette, Dares }
        private class AchievementDef { public string Name = string.Empty; public string Description = string.Empty; public int Goal = 0; public AchievementCategory Category; public Func<Configuration, int> GetProgress = _ => 0; }

        private List<SlotInfo> availableSlots = new List<SlotInfo>();
        private List<AchievementDef> achievementsList = new List<AchievementDef>();

        private DareDef? activeDareObj = null;
        private Guid selectedOutfitPreset = Guid.Empty;
        private Dictionary<ApiEquipSlot, bool> previewDareSlots = new Dictionary<ApiEquipSlot, bool>();

        // UPDATED
        public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IFramework framework, IClientState clientState, IChatGui chatGui, ICondition condition, IObjectTable objectTable, IGameInteropProvider gameInterop, IKeyState keyState, IPluginLog pluginLog, IAddonLifecycle addonLifecycle)
        {
            this.PluginInterface = pluginInterface; this.CommandManager = commandManager; this.Framework = framework; this.ClientState = clientState; this.ChatGui = chatGui; this.Condition = condition; this.ObjectTable = objectTable;
            this.Config = this.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration(); this.Config.Initialize(this.PluginInterface);
            this.hardLock = new HardLock(gameInterop, keyState, pluginLog, chatGui, addonLifecycle);
            this.hardLock.ExtraInsideCheck = () => IndoorHousingIds.Contains(this.ClientState.TerritoryType);
            this.glamourLock = new GlamourLock(pluginInterface);
            this.presetWatcher = new PresetWatcher(pluginInterface);
            this.stripWatcher = new StripWatcher(pluginInterface);
            this.glamourLock.ReleaseAll(); // stripping no longer uses Glamourer's lock: clear any lock left behind by an older version or a crash

            if (this.Config.SlotLossCounts == null) this.Config.SlotLossCounts = new Dictionary<ApiEquipSlot, int>();
            foreach (ApiEquipSlot slot in Enum.GetValues(typeof(ApiEquipSlot))) { if (!this.Config.SlotLossCounts.ContainsKey(slot)) this.Config.SlotLossCounts[slot] = 0; }

            this.apiVersionIpc = pluginInterface.GetIpcSubscriber<int>("Glamourer.ApiVersion");
            this.isLocked = Config.IsCurrentlyLocked; this.remainingLockSeconds = Config.RemainingLockTimeSeconds; this.lockedSlots = Config.LockedSlots; this.lastSpinResult = Config.LastSpinResultText; this.isCatastrophe = Config.IsCatastropheState; this.isForfeit = Config.IsForfeitState;
            this.inputHoursStr = Config.LockHours.ToString(); this.inputMinutesStr = Config.LockMinutes.ToString(); this.inputSecondsStr = Config.LockSeconds.ToString(); this.lastUpdateTime = DateTime.Now;

            if (this.isLocked) this.finalResultToApply = this.lockedSlots; else this.lastSpinResult = "Ready to spin!";

            availableSlots = new List<SlotInfo> {
                new SlotInfo { Slot = ApiEquipSlot.Head, Name = "Hat", IsEnabled = Config.SlotStates[ApiEquipSlot.Head], SortOrder = 1 }, new SlotInfo { Slot = ApiEquipSlot.Ears, Name = "Earrings", IsEnabled = Config.SlotStates[ApiEquipSlot.Ears], SortOrder = 2 },
                new SlotInfo { Slot = ApiEquipSlot.Body, Name = "Top", IsEnabled = Config.SlotStates[ApiEquipSlot.Body], SortOrder = 3 }, new SlotInfo { Slot = ApiEquipSlot.Neck, Name = "Necklace", IsEnabled = Config.SlotStates[ApiEquipSlot.Neck], SortOrder = 4 },
                new SlotInfo { Slot = ApiEquipSlot.Hands, Name = "Gloves", IsEnabled = Config.SlotStates[ApiEquipSlot.Hands], SortOrder = 5 }, new SlotInfo { Slot = ApiEquipSlot.Wrists, Name = "Bracelets", IsEnabled = Config.SlotStates[ApiEquipSlot.Wrists], SortOrder = 6 },
                new SlotInfo { Slot = ApiEquipSlot.Legs, Name = "Bottom", IsEnabled = Config.SlotStates[ApiEquipSlot.Legs], SortOrder = 7 }, new SlotInfo { Slot = ApiEquipSlot.RFinger, Name = "Right Ring", IsEnabled = Config.SlotStates[ApiEquipSlot.RFinger], SortOrder = 8 },
                new SlotInfo { Slot = ApiEquipSlot.Feet, Name = "Shoes", IsEnabled = Config.SlotStates[ApiEquipSlot.Feet], SortOrder = 9 }, new SlotInfo { Slot = ApiEquipSlot.LFinger, Name = "Left Ring", IsEnabled = Config.SlotStates[ApiEquipSlot.LFinger], SortOrder = 10 }
            };

            achievementsList = new List<AchievementDef> {
                new AchievementDef { Name = "First Taste", Description = "Spin the roulette for the very first time.", Goal = 1, Category = AchievementCategory.Roulette, GetProgress = c => c.StatTotalSpins },
                new AchievementDef { Name = "Addicted to the Thrill", Description = "Spin the roulette 50 times.", Goal = 50, Category = AchievementCategory.Roulette, GetProgress = c => c.StatTotalSpins },
                new AchievementDef { Name = "Fashion Victim", Description = "Suffer 5 Wardrobe Catastrophes.", Goal = 5, Category = AchievementCategory.Roulette, GetProgress = c => c.StatCatastrophes },
                new AchievementDef { Name = "Worst Luck Possible", Description = "Suffer a Total Forfeit 5 times.", Goal = 5, Category = AchievementCategory.Roulette, GetProgress = c => c.StatForfeits },
                new AchievementDef { Name = "Walk of Shame", Description = "Restore your original outfit 20 times.", Goal = 20, Category = AchievementCategory.Roulette, GetProgress = c => c.StatRestores },
                new AchievementDef { Name = "Serving Life", Description = "Spend a total of 10 hours locked.", Goal = 36000, Category = AchievementCategory.Roulette, GetProgress = c => (int)c.StatTimeLocked },
                new AchievementDef { Name = "First Dare", Description = "Spin the dare games roulette for the first time.", Goal = 1, Category = AchievementCategory.Dares, GetProgress = c => c.StatDareSpins },
                new AchievementDef { Name = "Daredevil", Description = "Spin the dare games roulette 50 times.", Goal = 50, Category = AchievementCategory.Dares, GetProgress = c => c.StatDareSpins },
                new AchievementDef { Name = "Peer Pressure", Description = "Accept 10 Co-Op Dare requests.", Goal = 10, Category = AchievementCategory.Dares, GetProgress = c => c.StatDareCoopAccepted },
                new AchievementDef { Name = "Album Collector", Description = "Unlock 10 dares in your album.", Goal = 10, Category = AchievementCategory.Dares, GetProgress = c => c.UnlockedDares.Count },
                new AchievementDef { Name = "Master of Dares", Description = "Unlock 50 dares in your album.", Goal = 50, Category = AchievementCategory.Dares, GetProgress = c => c.UnlockedDares.Count },
                new AchievementDef { Name = "Dare Restorer", Description = "Restore your outfit 20 times after a dare.", Goal = 20, Category = AchievementCategory.Dares, GetProgress = c => c.StatDareRestores }
            };

            this.setItemIpc = new Glamourer.Api.IpcSubscribers.SetItem(pluginInterface); this.revertToAutoIpc = new UnlockingRevert(pluginInterface);
            this.getDesignListIpc = new Glamourer.Api.IpcSubscribers.GetDesignList(pluginInterface); this.applyDesignIpc = new LockingApplyDesign(pluginInterface);
            this.CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand) { HelpMessage = "Opens the Glamour Games Hub." });

            this.PluginInterface.UiBuilder.OpenConfigUi += OpenUI; this.PluginInterface.UiBuilder.OpenMainUi += OpenUI; this.PluginInterface.UiBuilder.Draw += DrawWindows;
            this.PluginInterface.UiBuilder.Draw += DrawOverlay; this.PluginInterface.UiBuilder.Draw += DrawCoopOverlay; this.PluginInterface.UiBuilder.Draw += DrawDareCoopOverlay;
            this.Framework.Update += OnFrameworkUpdate; this.ChatGui.ChatMessage += OnChatMessage;

            if (Config.IsDareActive) { activeDareObj = DaresCatalog.Dares.FirstOrDefault(d => d.Id == Config.ActiveDareId); if (activeDareObj == null) Config.IsDareActive = false; }
            if (Config.DarePreparationActive && Config.PendingDareId != -1)
            {
                pendingDareObj = DaresCatalog.Dares.FirstOrDefault(d => d.Id == Config.PendingDareId); if (pendingDareObj == null) Config.DarePreparationActive = false;
                if (pendingDareObj != null && (pendingDareObj.Type == DareType.ProgressiveStrip || pendingDareObj.Type == DareType.RussianRoulette))
                {
                    previewDareSlots.Clear();
                    foreach (var slot in pendingDareObj.TargetSlots)
                    {
                        if (Config.KeepCollar && slot == ApiEquipSlot.Neck) continue;
                        previewDareSlots[slot] = Config.SlotStates.ContainsKey(slot) ? Config.SlotStates[slot] : true;
                    }
                }
            }

            this.PluginInterface.UiBuilder.Draw += DrawHouseLockRequestOverlay;
            this.PluginInterface.UiBuilder.Draw += DrawSpecificDareRequestOverlay;
            InitOnline(pluginLog);
        }

        // ------------------------------------------------------------------------------------------
        // LOCATIONS. Territory IDs below were checked against the game's own TerritoryType table.
        // ------------------------------------------------------------------------------------------
        // Cities and other public hubs (Limsa, Ul'dah, Gridania, Ishgard, Idyllshire, Rhalgr's Reach, Kugane,
        // Doman Enclave, Crystarium, Eulmore, Old Sharlayan, Radz-at-Han, Tuliyollal, Solution Nine, The Firmament).
        private static readonly HashSet<uint> CityIds = new HashSet<uint>
        {
            128, 129, 130, 131, 132, 133, 418, 419, 478, 628, 635, 759, 819, 820, 886, 962, 963, 1185, 1186
        };

        // Inside a house: cottage / house / mansion, FC private chambers, FC workshop and apartment rooms
        // for Mist, Lavender Beds, Goblet, Shirogane and Empyreum.
        private static readonly HashSet<uint> IndoorHousingIds = new HashSet<uint>
        {
            282, 283, 284, 384, 423, 608,        // Mist
            342, 343, 344, 385, 425, 609,        // Lavender Beds
            345, 346, 347, 386, 424, 610,        // The Goblet
            649, 650, 651, 652, 653, 655,        // Shirogane
            980, 981, 982, 983, 984, 999         // Empyreum
        };

        // The outdoor housing wards (the yard / plot area).
        private static readonly HashSet<uint> HousingYardIds = new HashSet<uint> { 339, 340, 341, 641, 979 };

        private bool IsCity(uint id) => CityIds.Contains(id);

        // Indoor = a known house interior, OR the game itself says you are standing inside a house.
        private bool IsIndoorHousing(uint id) => IndoorHousingIds.Contains(id) || (id == ClientState.TerritoryType && hardLock.IsInsideHouse());

        private bool CheckLocationRequirement(uint territoryId, DareLocation requirement)
        {
            if (requirement == DareLocation.Anywhere) return true;
            if (requirement == DareLocation.CityOnly) return IsCity(territoryId);
            if (requirement == DareLocation.HousingIndoorOnly) return IsIndoorHousing(territoryId);
            if (requirement == DareLocation.HousingYardOnly) return HousingYardIds.Contains(territoryId);
            if (requirement == DareLocation.DutyOnly) return Condition[ConditionFlag.BoundByDuty];
            return true;
        }

        // ------------------------------------------------------------------------------------------
        // Progressive Strip: which slot goes next.
        // ------------------------------------------------------------------------------------------
        private ApiEquipSlot PickProgressiveSlot(DareDef dare)
        {
            var remaining = Config.RemainingSlotsToStrip;

            // "Top-Down Exposure": strictly in the order listed (head, chest, gloves).
            if (dare.Id == 3)
            {
                foreach (var s in dare.TargetSlots) if (remaining.Contains(s)) return s;
            }

            // "Accessory First": jewellery goes first, then the clothes.
            if (dare.Id == 6)
            {
                var acc = remaining.Where(s => DaresCatalog.AccsOnly.Contains(s)).ToList();
                if (acc.Count > 0) return acc[rnd.Next(acc.Count)];
            }

            // Every other progressive dare: fate picks at random.
            return remaining[rnd.Next(remaining.Count)];
        }

        // ------------------------------------------------------------------------------------------
        // /roulette where  - tells you what the plugin thinks about the zone you are standing in.
        // ------------------------------------------------------------------------------------------
        private void ReportWhere()
        {
            uint t = ClientState.TerritoryType;
            string Yn(bool b) => b ? "YES" : "no";
            bool city = CheckLocationRequirement(t, DareLocation.CityOnly);
            bool indoor = CheckLocationRequirement(t, DareLocation.HousingIndoorOnly);
            bool yard = CheckLocationRequirement(t, DareLocation.HousingYardOnly);
            bool duty = CheckLocationRequirement(t, DareLocation.DutyOnly);
            ChatGui.Print($"[Where] Zone ID {t}  |  City: {Yn(city)}  |  Inside a house: {Yn(indoor)}  |  Housing yard: {Yn(yard)}  |  In a duty: {Yn(duty)}");

            var here = DaresCatalog.Dares.Where(d => RemotePolicy.IsDareTypeEnabledLocally(Config, d.Type) && CheckLocationRequirement(t, d.RequiredLocation)).ToList();
            int specific = here.Count(d => d.RequiredLocation != DareLocation.Anywhere);
            ChatGui.Print($"[Where] {here.Count} dares can roll here ({specific} of them only appear in this kind of place). Dare types switched off in your settings are not counted.");
            if (!city && !indoor && !yard && !duty)
                ChatGui.Print("[Where] This zone is not a city, house, housing yard or duty, so only 'Anywhere' dares will roll. If this is wrong, send me the Zone ID above.");
        }

        // ------------------------------------------------------------------------------------------
        // SECRET CODE: unlocks every dare in the Dare List.
        // Ways to use it: type it in the box that appears when you click the "Dare List & Album" heading 7 times,
        // or use the command  /roulette unlockall <code>.
        // To use your own password, change the text between the quotes on the next line.
        // ------------------------------------------------------------------------------------------
        private const string UnlockPassword = "glamouradmin";

        private bool TryUnlockAllDares(string attempt)
        {
            if (!string.Equals((attempt ?? "").Trim(), UnlockPassword, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var d in DaresCatalog.Dares)
                if (!Config.UnlockedDares.Contains(d.Id)) Config.UnlockedDares.Add(d.Id);
            Config.Save();
            ChatGui.Print("[Glamour Games] All dares are now unlocked in the Dare List!");
            return true;
        }

        private void ForceCompleteDare()
        {
            if (activeRemoteDareFriendId != Guid.Empty)
            {
                string doneTitle = activeDareObj?.Title ?? "the dare";
                SendDareUpdate(remoteDareEndedOk, remoteDareEndedOk ? $"They completed \"{doneTitle}\"!" : $"They stopped \"{doneTitle}\" early.");
                activeRemoteDareFriendId = Guid.Empty;
            }
            remoteDareEndedOk = false;
            if (Config.IsDareActive) { lastSpinResult = "[D] Dare Completed"; Config.LastSpinResultText = lastSpinResult; }
            Config.IsDareActive = false; activeDareObj = null; Config.ActiveOutfitDarePreset = Guid.Empty; Config.HasFailedLocationDare = false; Config.AccumulatedDistance = 0f; isViolatingLocation = false; dareSeenInZone = false; dutyLeftSince = DateTime.MinValue;
            isLocked = false; lockedSlots = Array.Empty<ApiEquipSlot>(); remainingLockSeconds = 0; Config.IsCurrentlyLocked = false; Config.RemainingLockTimeSeconds = 0; Config.LockedSlots = Array.Empty<ApiEquipSlot>(); Config.Save();
        }

        // CORRECTED
        private void OnChatMessage(IHandleableChatMessage chatMessage)
        {
            // Fallback
            XivChatType type = XivChatType.Say;
            var typeProp = chatMessage.GetType().GetProperty("Type") ?? chatMessage.GetType().GetProperty("ChatType");
            if (typeProp != null)
            {
                var val = typeProp.GetValue(chatMessage);
                if (val != null) Enum.TryParse(val.ToString(), out type);
            }

            string senderText = chatMessage.Sender?.TextValue ?? "";
            string msgText = chatMessage.Message?.TextValue?.Trim()?.ToLower() ?? "";

            // CHEAT CODE / ADMIN MODE
            if (ObjectTable.LocalPlayer != null && senderText == ObjectTable.LocalPlayer.Name.TextValue)
            {
                if (msgText == UnlockPassword.ToLowerInvariant())
                {
                    TryUnlockAllDares(UnlockPassword);
                    return;
                }
            }

            if (Config.IsDareActive && activeDareObj != null)
            {
                if (ObjectTable.LocalPlayer != null && senderText == ObjectTable.LocalPlayer.Name.TextValue)
                {
                    if (type == XivChatType.Say || type == XivChatType.Shout || type == XivChatType.Yell || type == XivChatType.Party || type == XivChatType.FreeCompany)
                    {
                        if (activeDareObj.Type == DareType.ChatAction)
                        {
                            if (msgText.Contains(activeDareObj.RequiredChatPhrase.ToLower()))
                            {
                                ChatGui.Print("[Glamour Dares] You confessed! The dare is over. You may dress yourself.");
                                if (!Config.UnlockedDares.Contains(activeDareObj.Id)) { Config.UnlockedDares.Add(activeDareObj.Id); Config.Save(); }
                                ForceCompleteDare(); return;
                            }
                        }
                        else if (activeDareObj.Type == DareType.PublicSpeaker)
                        {
                            if (msgText.Contains(activeDareObj.RequiredChatPhrase.ToLower()))
                            {
                                if ((DateTime.Now - Config.LastPublicSpeakerTime).TotalSeconds >= activeDareObj.IntervalSeconds)
                                {
                                    Config.PublicSpeakerCount++;
                                    Config.LastPublicSpeakerTime = DateTime.Now;
                                    Config.Save();

                                    if (Config.PublicSpeakerCount >= activeDareObj.EmoteSteps)
                                    {
                                        ChatGui.Print("[Glamour Dares] Speech completed! The dare is over.");
                                        if (!Config.UnlockedDares.Contains(activeDareObj.Id)) { Config.UnlockedDares.Add(activeDareObj.Id); Config.Save(); }
                                        ForceCompleteDare(); return;
                                    }
                                    else
                                    {
                                        ChatGui.Print($"[Glamour Dares] Message {Config.PublicSpeakerCount}/{activeDareObj.EmoteSteps} accepted! Wait {activeDareObj.IntervalSeconds}s before the next one.");
                                    }
                                }
                                else
                                {
                                    ChatGui.Print($"[Glamour Dares] You spoke too soon! You must wait {activeDareObj.IntervalSeconds} seconds between messages.");
                                }
                            }
                        }
                    }
                }
            }

            if (isSpinning || isRevealing || isLocked || !isGlamourerConnected || Config.IsDareActive) return;

            if (!hasPendingCoopRequest && msgText.StartsWith("!spin"))
            {
                bool isRoulAllowed = false;
                if (type == XivChatType.Party && Config.RouletteAllowParty) isRoulAllowed = true;
                if (type == XivChatType.Alliance && Config.RouletteAllowAlliance) isRoulAllowed = true;
                if (type == XivChatType.FreeCompany && Config.RouletteAllowFC) isRoulAllowed = true;
                if (type == XivChatType.Say && Config.RouletteAllowSay) isRoulAllowed = true;

                if (isRoulAllowed)
                {
                    string[] parts = msgText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); int reqH = 0, reqM = 0, reqS = 0;
                    if (parts.Length == 4 && int.TryParse(parts[1], out int h) && int.TryParse(parts[2], out int m) && int.TryParse(parts[3], out int s)) { reqH = Math.Clamp(h, 0, 99); reqM = Math.Clamp(m, 0, 59); reqS = Math.Clamp(s, 0, 59); }
                    else if (parts.Length == 2 && int.TryParse(parts[1], out int onlyMins)) { onlyMins = Math.Clamp(onlyMins, 0, 1440); reqH = onlyMins / 60; reqM = onlyMins % 60; reqS = 0; }
                    pendingRequesterName = senderText; pendingReqH = reqH; pendingReqM = reqM; pendingReqS = reqS; hasPendingCoopRequest = true;
                }
            }

            if (!hasPendingDareRequest && msgText.StartsWith("!dare"))
            {
                bool isDareAllowed = false;
                if (type == XivChatType.Party && Config.DareAllowParty) isDareAllowed = true;
                if (type == XivChatType.Alliance && Config.DareAllowAlliance) isDareAllowed = true;
                if (type == XivChatType.FreeCompany && Config.DareAllowFC) isDareAllowed = true;
                if (type == XivChatType.Say && Config.DareAllowSay) isDareAllowed = true;

                if (isDareAllowed)
                {
                    string[] parts = msgText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    DareDifficulty reqDiff = DareDifficulty.Medium;
                    if (parts.Length > 1)
                    {
                        string dArg = parts[1].ToLower();
                        if (dArg == "e" || dArg == "easy") reqDiff = DareDifficulty.Easy;
                        else if (dArg == "m" || dArg == "medium") reqDiff = DareDifficulty.Medium;
                        else if (dArg == "h" || dArg == "hard") reqDiff = DareDifficulty.Hard;
                    }
                    pendingDareRequesterName = senderText; pendingDareReqDifficulty = reqDiff; hasPendingDareRequest = true;
                }
            }
        }

        private void StartDareSpin()
        {
            if (!isGlamourerConnected) return;

            var validDares = DaresCatalog.Dares.Where(d =>
                CheckLocationRequirement(ClientState.TerritoryType, d.RequiredLocation) &&
                ((d.Type == DareType.ProgressiveStrip && Config.AllowProgressiveDares) || (d.Type == DareType.InstantStrip && Config.AllowInstantDares) ||
                 (d.Type == DareType.OutfitLock && Config.AllowOutfitDares) || (d.Type == DareType.EmoteAction && Config.AllowEmoteDares) ||
                 (d.Type == DareType.StationaryLock && Config.AllowStationaryDares) || (d.Type == DareType.WalkOnly && Config.AllowWalkDares) ||
                 (d.Type == DareType.ChatAction && Config.AllowChatDares) || (d.Type == DareType.ConstantMotion && Config.AllowConstantMotionDares) ||
                 (d.Type == DareType.RussianRoulette && Config.AllowRussianRouletteDares) || (d.Type == DareType.PublicSpeaker && Config.AllowPublicSpeakerDares) || (d.Type == DareType.HouseArrest && Config.AllowHouseArrestDares))
            ).ToList();

            // A dare requested by a friend can only be one of the kinds that friend may roll, and not longer than their limit.
            var remoteFilter = remoteDareTypeFilter;
            if (remoteFilter != null)
            {
                validDares = validDares.Where(d => remoteFilter.Contains(d.Type) &&
                    (remoteDareMaxSeconds <= 0 || d.TotalDurationSeconds <= remoteDareMaxSeconds)).ToList();
                remoteDareTypeFilter = null;
                activeRemoteDareFriendId = pendingDareRequesterFriendId;     // remember who asked, to tell them what happens
                pendingDareRequesterFriendId = Guid.Empty;
            }
            else activeRemoteDareFriendId = Guid.Empty;

            if (validDares.Count == 0)
            {
                ChatGui.Print("[Glamour Dares] No dare matches what is allowed here.");
                SendDareUpdate(false, "They accepted, but no dare could be rolled (nothing matches what is allowed for you where they are).");
                activeRemoteDareFriendId = Guid.Empty;
                return;
            }
            SendDareUpdate(true, "They accepted the challenge. Rolling a dare...");

            Config.StatDareSpins++;
            Config.Save();

            pendingDareObj = validDares[rnd.Next(validDares.Count)];
            isSpinningDare = true;
            isRevealingDare = false;
            phaseStartTime = DateTime.Now;
        }

        private void ExecuteSafeword()
        {
            glamourLock.ReleaseAll();
            activeRemoteDareFriendId = Guid.Empty; pendingDareRequesterFriendId = Guid.Empty;   // the safeword is private: nothing is sent to the friend
            Config.HouseLockActive = false;
            Config.HouseLockEndTime = DateTime.MinValue;
            hardLock.EmergencyRelease();
            Config.IsDareActive = false;
            activeDareObj = null;
            Config.DarePreparationActive = false;
            Config.PendingDareId = -1;
            pendingDareObj = null;
            Config.ActiveOutfitDarePreset = Guid.Empty;

            isLocked = false;
            lockedSlots = Array.Empty<ApiEquipSlot>();
            remainingLockSeconds = 0;
            Config.IsCurrentlyLocked = false;
            Config.RemainingLockTimeSeconds = 0;
            Config.LockedSlots = Array.Empty<ApiEquipSlot>();

            isSpinning = false;
            isRevealing = false;
            isSpinningDare = false;
            isRevealingDare = false;
            isPunishmentSpin = false;

            Config.StatSafewordsUsed++;
            Config.SafewordLockoutUntil = DateTime.Now.AddHours(6);

            lastSpinResult = "SAFEWORD ACTIVATED - 6H LOCKOUT";
            Config.LastSpinResultText = lastSpinResult;
            Config.Save();

            try
            {
                // CORRECTED
                if (Config.RestoreBehavior == 0) revertToAutoIpc.Invoke(0, 0);
                else if (Config.SelectedPresetGuid != Guid.Empty) applyDesignIpc.Invoke(Config.SelectedPresetGuid, 0);
            }
            catch { }
        }

        private void FinalizeDareSpin()
        {
            isSpinningDare = false; isRevealingDare = false; previewDareSlots.Clear(); selectedOutfitPreset = Guid.Empty;
            if (pendingDareObj != null && (pendingDareObj.Type == DareType.ProgressiveStrip || pendingDareObj.Type == DareType.RussianRoulette))
            {
                foreach (var slot in pendingDareObj.TargetSlots)
                {
                    if (Config.KeepCollar && slot == ApiEquipSlot.Neck) continue;
                    previewDareSlots[slot] = Config.SlotStates.ContainsKey(slot) ? Config.SlotStates[slot] : true;
                }
            }
            Config.PendingDareId = pendingDareObj!.Id; Config.DarePreparationActive = true; Config.DarePreparationStartTime = DateTime.Now; Config.Save();
            SendDareUpdate(true, "Rolled: " + DareSummary(pendingDareObj!) + $" ({Config.DareDifficulty} mode) - waiting for them to accept.");
        }

        private void PlaySpecificDare(DareDef dare)
        {
            if (!isGlamourerConnected) return;

            pendingDareObj = dare; previewDareSlots.Clear(); selectedOutfitPreset = Guid.Empty;
            if (pendingDareObj.Type == DareType.ProgressiveStrip || pendingDareObj.Type == DareType.RussianRoulette)
            {
                foreach (var slot in pendingDareObj.TargetSlots)
                {
                    if (Config.KeepCollar && slot == ApiEquipSlot.Neck) continue;
                    previewDareSlots[slot] = Config.SlotStates.ContainsKey(slot) ? Config.SlotStates[slot] : true;
                }
            }
            Config.PendingDareId = pendingDareObj.Id; Config.DarePreparationActive = true; Config.DarePreparationStartTime = DateTime.Now; Config.Save();
        }

        private void AcceptPendingDare() { Config.DarePreparationActive = false; Config.PendingDareId = -1; if (pendingDareObj != null) AcceptDare(pendingDareObj); Config.Save(); }
        private void DeclinePendingDare()
        {
            // Only while the dare was still waiting for an answer; stopping a running dare is reported by ForceCompleteDare.
            if (Config.DarePreparationActive && pendingDareObj != null && activeRemoteDareFriendId != Guid.Empty)
            {
                SendDareUpdate(false, $"They backed out of \"{pendingDareObj.Title}\".");
                activeRemoteDareFriendId = Guid.Empty;
            }
            Config.DarePreparationActive = false; Config.PendingDareId = -1; pendingDareObj = null; Config.Save();
        }

        private void PunishAndDeclineDare()
        {
            DeclinePendingDare(); ForceCompleteDare();

            int punishmentSeconds = rnd.Next(120, 7201);

            var activeSlots = availableSlots.Where(s => s.IsEnabled).ToList(); if (activeSlots.Count == 0) activeSlots = availableSlots;
            isCatastrophe = false; isForfeit = true; finalResultToApply = activeSlots.Select(s => s.Slot).ToArray();
            Config.LockHours = punishmentSeconds / 3600; Config.LockMinutes = (punishmentSeconds % 3600) / 60; Config.LockSeconds = punishmentSeconds % 60;
            if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Roulette] You took the gamble and backed out! PUNISHMENT: Locked for {(punishmentSeconds / 60)} minutes and {(punishmentSeconds % 60)} seconds!");

            isPunishmentSpin = true;
            StartSpinAnimation();
        }

        private void AbortActiveDare() { if (Config.DareDifficulty == DareDifficulty.Medium) PunishAndDeclineDare(); else ForceCompleteDare(); }

        private void AcceptDare(DareDef dare)
        {
            if (isSpinning || isRevealing) return;
            SendDareUpdate(true, $"They accepted \"{dare.Title}\". The dare has started!");
            activeDareObj = dare; Config.ActiveDareId = dare.Id; Config.DareStartTime = DateTime.Now; Config.IsDareActive = true; Config.DarePenaltyCount = 0; Config.HasFailedLocationDare = false; Config.AccumulatedDistance = 0f; isViolatingLocation = false; locationViolationStartTime = DateTime.MinValue; pendingStripTime = DateTime.MinValue; dareSeenInZone = false; dutyLeftSince = DateTime.MinValue;

            Config.LastRussianRouletteTick = DateTime.Now;
            Config.PublicSpeakerCount = 0;
            Config.LastPublicSpeakerTime = DateTime.MinValue;
            lastMovedTime = DateTime.Now;

            if (ObjectTable.LocalPlayer != null) { Config.DareStartX = ObjectTable.LocalPlayer.Position.X; Config.DareStartY = ObjectTable.LocalPlayer.Position.Y; Config.DareStartZ = ObjectTable.LocalPlayer.Position.Z; lastPlayerPosition = ObjectTable.LocalPlayer.Position; lastSpeedCheckTime = DateTime.Now; }

            // CORRECTED
            if (dare.UsesPreset && selectedOutfitPreset != Guid.Empty) { Config.ActiveOutfitDarePreset = selectedOutfitPreset; try { applyDesignIpc.Invoke(selectedOutfitPreset, 0); } catch { } pendingStripTime = DateTime.Now.AddMilliseconds(300); }
            else { Config.ActiveOutfitDarePreset = Guid.Empty; }

            if (dare.Type == DareType.ProgressiveStrip || dare.Type == DareType.RussianRoulette)
            {
                if (dare.Type == DareType.ProgressiveStrip) Config.LastProgressiveStep = DateTime.Now;
                Config.RemainingSlotsToStrip = previewDareSlots.Where(kvp => kvp.Value).Select(kvp => kvp.Key).ToList();

                if (Config.KeepCollar && Config.RemainingSlotsToStrip.Contains(ApiEquipSlot.Neck)) Config.RemainingSlotsToStrip.Remove(ApiEquipSlot.Neck);

                int durSecs = dare.TotalDurationSeconds; if (durSecs > remainingLockSeconds) { remainingLockSeconds = durSecs; Config.TotalLockTimeSeconds = durSecs; }
                isLocked = true; Config.IsCurrentlyLocked = true; lockedSlots = Array.Empty<ApiEquipSlot>();
                lastSpinResult = "[D] " + dare.Title; Config.LastSpinResultText = lastSpinResult; Config.LastRpMessage = $"I accepted the dare: '{dare.Title}'. I have {durSecs / 60} minutes to survive...";
            }
            else if (dare.TargetSlots.Length > 0)
            {
                isCatastrophe = false; isForfeit = false;

                var targetList = dare.TargetSlots.ToList();
                if (Config.KeepCollar && targetList.Contains(ApiEquipSlot.Neck)) targetList.Remove(ApiEquipSlot.Neck);
                finalResultToApply = targetList.ToArray();

                int durSecs = dare.TotalDurationSeconds; if (durSecs > remainingLockSeconds) { remainingLockSeconds = durSecs; Config.TotalLockTimeSeconds = durSecs; }
                lastSpinResult = "[D] " + dare.Title;
                if (pendingStripTime == DateTime.MinValue) { foreach (var slot in finalResultToApply) { StripSlot(slot); if (Config.SlotLossCounts.ContainsKey(slot)) Config.SlotLossCounts[slot]++; } }
                isLocked = true; lockedSlots = finalResultToApply; Config.IsCurrentlyLocked = isLocked; Config.RemainingLockTimeSeconds = remainingLockSeconds; Config.LockedSlots = lockedSlots; Config.LastSpinResultText = lastSpinResult;
                string itemsStr = ""; if (dare.TargetSlots.Length == DaresCatalog.AllSlots.Length) itemsStr = "EVERYTHING (Fully Naked)"; else if (dare.TargetSlots.SequenceEqual(DaresCatalog.AccsOnly)) itemsStr = "all my accessories"; else if (dare.TargetSlots.SequenceEqual(DaresCatalog.CoreClothes)) itemsStr = "my core clothes"; else if (dare.TargetSlots.SequenceEqual(DaresCatalog.TopHalf)) itemsStr = "my top half"; else if (dare.TargetSlots.SequenceEqual(DaresCatalog.BottomHalf)) itemsStr = "my bottom half"; else itemsStr = string.Join(", ", finalResultToApply.Select(GetFriendlySlotName));
                Config.LastRpMessage = $"I submitted to the dare '{dare.Title}' and had to strip {itemsStr}...";
            }
            else
            {
                isCatastrophe = false; isForfeit = false; finalResultToApply = Array.Empty<ApiEquipSlot>();
                int durSecs = dare.TotalDurationSeconds; if (durSecs > remainingLockSeconds) { remainingLockSeconds = durSecs; Config.TotalLockTimeSeconds = durSecs; }
                lastSpinResult = "[D] " + dare.Title; isLocked = true; lockedSlots = Array.Empty<ApiEquipSlot>();
                Config.IsCurrentlyLocked = isLocked; Config.RemainingLockTimeSeconds = remainingLockSeconds; Config.LockedSlots = lockedSlots; Config.LastSpinResultText = lastSpinResult;
                Config.LastRpMessage = dare.UsesPreset ? $"I accepted the dare '{dare.Title}' and must wear this specific outfit!" : $"I am doing the dare '{dare.Title}'!";
            }

            if (dare.Type == DareType.ChatAction || dare.Type == DareType.PublicSpeaker) { if (Config.AutoCopyDare) { try { ImGui.SetClipboardText(dare.RequiredChatPhrase); } catch { } } }
            else { if (Config.AutoCopyDare) { try { ImGui.SetClipboardText(Config.LastRpMessage); } catch { } } }
            Config.Save();
        }

        private void StartSpinAnimation()
        {
            if (!isGlamourerConnected) return;
            var activeSlots = availableSlots.Where(s => s.IsEnabled).ToList(); if (activeSlots.Count == 0) activeSlots = availableSlots;
            double roll = rnd.NextDouble(); double cataChance = Config.ChanceCatastrophe / 100.0; double forfeitChance = Config.ChanceForfeit / 100.0;
            if (roll <= cataChance) { isCatastrophe = true; isForfeit = false; finalResultToApply = availableSlots.Select(s => s.Slot).ToArray(); }
            else if (roll <= cataChance + forfeitChance) { isCatastrophe = false; isForfeit = true; finalResultToApply = activeSlots.Select(s => s.Slot).ToArray(); }
            else
            {
                isCatastrophe = false; isForfeit = false; List<List<SlotInfo>> allCombos = new List<List<SlotInfo>>(); int count = activeSlots.Count;
                for (int i = 1; i < (1 << count); i++) { List<SlotInfo> combo = new List<SlotInfo>(); for (int j = 0; j < count; j++) { if ((i & (1 << j)) != 0) combo.Add(activeSlots[j]); } allCombos.Add(combo); }
                double totalWeight = 0; List<double> weights = new List<double>();
                foreach (var combo in allCombos)
                {
                    double w = 10000.0; double sumChance = 0;
                    foreach (var s in combo) { if (s.Slot == ApiEquipSlot.Legs) sumChance += Config.ChanceLegs; else if (s.Slot == ApiEquipSlot.Body) sumChance += Config.ChanceBody; else if (s.Slot == ApiEquipSlot.Hands || s.Slot == ApiEquipSlot.Feet || s.Slot == ApiEquipSlot.Head) sumChance += Config.ChanceMid; else sumChance += Config.ChanceAcc; }
                    double avgChance = (sumChance / combo.Count) / 100.0; w *= avgChance; w *= Math.Pow(1.0 - (Config.ComboPenalty / 100.0), combo.Count - 1); weights.Add(w); totalWeight += w;
                }
                finalResultToApply = allCombos.Last().Select(s => s.Slot).ToArray(); double randomValue = rnd.NextDouble() * totalWeight;
                for (int i = 0; i < allCombos.Count; i++) { randomValue -= weights[i]; if (randomValue <= 0) { finalResultToApply = allCombos[i].Select(s => s.Slot).ToArray(); break; } }
            }
            isSpinning = true; isRevealing = false; phaseStartTime = DateTime.Now; lastVisualUpdate = DateTime.MinValue;
        }

        private void FinalizeSpin()
        {
            isSpinning = false; isRevealing = false;
            string res = isCatastrophe ? "Wardrobe Catastrophe" : (isForfeit ? "Total Forfeit" : "Standard Hit");

            if (isPunishmentSpin) { lastSpinResult = "[D] Punishment: " + res; isPunishmentSpin = false; }
            else { lastSpinResult = "[R] " + res; }

            Config.StatTotalSpins++; if (isCatastrophe) Config.StatCatastrophes++; if (isForfeit) Config.StatForfeits++;
            foreach (var slot in finalResultToApply) { StripSlot(slot); if (Config.SlotLossCounts.ContainsKey(slot)) Config.SlotLossCounts[slot]++; }
            TimeSpan duration = new TimeSpan(Config.LockHours, Config.LockMinutes, Config.LockSeconds); string lockTimeText = "";
            if (duration.TotalSeconds > 0) { List<string> timeParts = new List<string>(); if (duration.Hours > 0) timeParts.Add($"{duration.Hours}h"); if (duration.Minutes > 0) timeParts.Add($"{duration.Minutes}m"); if (duration.Seconds > 0 || timeParts.Count == 0) timeParts.Add($"{duration.Seconds}s"); lockTimeText = $" I'm locked like this for {string.Join(" ", timeParts)}!"; }
            else { lockTimeText = " Luckily, I'm not locked!"; }
            string rpMessage = "";
            if (isCatastrophe) rpMessage = $"Oh no... The roulette just stripped me completely naked!{lockTimeText}";
            else if (isForfeit) rpMessage = $"I lost the forfeit! Every single item I risked is gone...{lockTimeText}";
            else { var names = finalResultToApply.Select(GetFriendlySlotName).ToList(); string itemsStr = string.Join(", ", names); rpMessage = $"*blushes* The roulette just took my {itemsStr}...{lockTimeText}"; }

            Config.LastRpMessage = rpMessage;
            if (Config.AutoCopyRoulette) { try { ImGui.SetClipboardText(rpMessage); } catch { } }

            if (duration.TotalSeconds > 0) { isLocked = true; remainingLockSeconds = duration.TotalSeconds; Config.TotalLockTimeSeconds = duration.TotalSeconds; lockedSlots = finalResultToApply; }
            else { isLocked = false; remainingLockSeconds = 0; }
            Config.IsCurrentlyLocked = isLocked; Config.RemainingLockTimeSeconds = remainingLockSeconds; Config.LockedSlots = lockedSlots; Config.LastSpinResultText = lastSpinResult; Config.IsCatastropheState = isCatastrophe; Config.IsForfeitState = isForfeit; Config.Save();
        }

        // Takes the item off by applying "nothing" (item id 0) WITHOUT Glamourer's lock, so mods keep working.
        // The StripWatcher (see OnFrameworkUpdate) puts "nothing" back if something changes the slot.
        private void StripSlot(ApiEquipSlot slot)
        {
            if (!ClientState.IsLoggedIn || !isGlamourerConnected) return;
            // CORRECTED
            try { var stripResult = setItemIpc.Invoke(0, slot, 0ul, new List<byte> { 0, 0 }); if (stripResult == GlamourerApiEc.InvalidKey) ChatGui.PrintError("[Glamour Roulette] Your Glamourer outfit is locked by another plugin, so it could not be changed."); } catch (Exception ex) { ChatGui.PrintError($"[Glamour Roulette Error] {ex.Message}"); }
        }

        private bool isFirstFrame = true;
        private void OnFrameworkUpdate(IFramework framework)
        {
            DateTime now = DateTime.Now;

            glamourLock.Tick(msg => ChatGui.PrintError(msg));

            // Online: receive friend messages and send permission updates.
            if (ClientState.IsLoggedIn) { TickOnline(); FlushPermsPing(); }

            // Preset outfit dares: put the outfit back if it is changed (without Glamourer's lock, so mods keep working).
            if (Config.IsDareActive && Config.ActiveOutfitDarePreset != Guid.Empty)
            {
                presetWatcher.EnsureWatching(Config.ActiveOutfitDarePreset);
                presetWatcher.Update(g => { try { applyDesignIpc.Invoke(g, 0); } catch { } stripWatcher.RequestReenforce(); }, msg => ChatGui.Print(msg));
            }
            else presetWatcher.Stop();

            // Locks: work out everything that should be blocked right now.
            LockFlags lockFlags = LockFlags.None;
            if (Config.IsDareActive && activeDareObj != null)
                lockFlags |= DareFunctions.GetLocks(Config, activeDareObj);
            if (Config.HouseLockActive)
            {
                if (now >= Config.HouseLockEndTime)
                {
                    Config.HouseLockActive = false; Config.HouseLockEndTime = DateTime.MinValue; Config.Save();
                    ChatGui.Print("[House Lock] Time is up. You are free to leave.");
                }
                else lockFlags |= LockFlags.Teleport | LockFlags.HouseExit;
            }
            hardLock.Update(lockFlags);

            if (isFirstFrame)
            {
                isFirstFrame = false;
                lastUpdateTime = now;
                if (Config.LastPluginSaveTime != DateTime.MinValue && Config.LastPluginSaveTime < now)
                {
                    double offlineGap = (now - Config.LastPluginSaveTime).TotalSeconds;
                    if (Config.IsDareActive)
                    {
                        Config.DareStartTime = Config.DareStartTime.AddSeconds(offlineGap);
                        Config.LastProgressiveStep = Config.LastProgressiveStep.AddSeconds(offlineGap);
                        Config.LastRussianRouletteTick = Config.LastRussianRouletteTick.AddSeconds(offlineGap);
                        if (Config.LastPublicSpeakerTime != DateTime.MinValue) Config.LastPublicSpeakerTime = Config.LastPublicSpeakerTime.AddSeconds(offlineGap);
                        Config.Save();
                    }
                }
                return;
            }

            double dt = (now - lastUpdateTime).TotalSeconds; lastUpdateTime = now;

            if (!ClientState.IsLoggedIn)
            {
                if (Config.IsDareActive)
                {
                    Config.DareStartTime = Config.DareStartTime.AddSeconds(dt);
                    Config.LastProgressiveStep = Config.LastProgressiveStep.AddSeconds(dt);
                    Config.LastRussianRouletteTick = Config.LastRussianRouletteTick.AddSeconds(dt);
                    if (Config.LastPublicSpeakerTime != DateTime.MinValue) Config.LastPublicSpeakerTime = Config.LastPublicSpeakerTime.AddSeconds(dt);
                }
                Config.LastPluginSaveTime = now;
                return;
            }

            if ((now - lastGlamourerCheck).TotalSeconds > 2)
            {
                lastGlamourerCheck = now;
                try { apiVersionIpc.InvokeFunc(); isGlamourerConnected = true; } catch { isGlamourerConnected = false; }
            }

            if (isSpinning)
            {
                if (now >= phaseStartTime + spinDuration)
                {
                    isSpinning = false; isRevealing = true; phaseStartTime = now;
                    if (isCatastrophe) currentVisualResult = "WARDROBE CATASTROPHE!"; else if (isForfeit) currentVisualResult = "TOTAL FORFEIT!"; else currentVisualResult = ">> " + string.Join(" - ", finalResultToApply.Select(GetFriendlySlotName)) + " <<";
                }
                else if ((now - lastVisualUpdate).TotalMilliseconds > 75)
                {
                    lastVisualUpdate = now; var activeSlots = availableSlots.Where(s => s.IsEnabled).ToList();
                    if (activeSlots.Count > 0) { int pickCount = rnd.Next(1, Math.Min(4, activeSlots.Count + 1)); var pickedNames = activeSlots.OrderBy(x => rnd.Next()).Take(pickCount).Select(s => s.Name); currentVisualResult = ">> " + string.Join(" - ", pickedNames) + " <<"; }
                }
            }
            else if (isRevealing && now >= phaseStartTime + revealDuration) FinalizeSpin();

            if (isSpinningDare)
            {
                if (now >= phaseStartTime + spinDuration)
                {
                    isSpinningDare = false; isRevealingDare = true; phaseStartTime = now;
                    currentDareVisualResult = $"[ {pendingDareObj?.Type} ] {pendingDareObj?.Title}";
                }
                else if ((now - lastVisualUpdate).TotalMilliseconds > 75)
                {
                    lastVisualUpdate = now;
                    var randomDare = DaresCatalog.Dares[rnd.Next(DaresCatalog.Dares.Count)];
                    currentDareVisualResult = $"[ {randomDare.Type} ] {randomDare.Title}";
                }
            }
            else if (isRevealingDare && now >= phaseStartTime + revealDuration) FinalizeDareSpin();

            if (Config.DarePreparationActive && pendingDareObj != null && !isSpinningDare && !isRevealingDare)
            {
                if ((now - Config.DarePreparationStartTime).TotalSeconds >= 60)
                {
                    if (Config.DareDifficulty == DareDifficulty.Hard) AcceptPendingDare();
                    else if (Config.DareDifficulty == DareDifficulty.Medium) PunishAndDeclineDare();
                    else DeclinePendingDare();
                }
            }

            if (Config.IsDareActive && activeDareObj != null && ClientState.IsLoggedIn)
            {
                if (activeDareObj.Type == DareType.StationaryLock || activeDareObj.Type == DareType.WalkOnly || activeDareObj.Type == DareType.ConstantMotion)
                {
                    if (ObjectTable.LocalPlayer != null)
                    {
                        Vector3 currentPos = ObjectTable.LocalPlayer.Position;

                        if (activeDareObj.Type == DareType.StationaryLock)
                        {
                            Vector3 startPos = new Vector3(Config.DareStartX, Config.DareStartY, Config.DareStartZ);
                            if (Vector3.Distance(currentPos, startPos) > 1.5f)
                            {
                                int penStat = EscalateSeconds(60);
                                if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] Motion detected! PENALTY: +{penStat} Seconds!");
                                Config.DareStartX = currentPos.X; Config.DareStartY = currentPos.Y; Config.DareStartZ = currentPos.Z;
                                Config.DareStartTime = Config.DareStartTime.AddSeconds(penStat);
                                lastPenaltyTime = now;
                                Config.Save();
                            }
                        }
                        else if (activeDareObj.Type == DareType.WalkOnly)
                        {
                            double dtSpeed = (now - lastSpeedCheckTime).TotalSeconds;
                            if (dtSpeed >= 0.5)
                            {
                                float dist = Vector3.Distance(new Vector3(currentPos.X, 0, currentPos.Z), new Vector3(lastPlayerPosition.X, 0, lastPlayerPosition.Z));
                                float speed = dist / (float)dtSpeed;
                                if (speed > 3.0f)
                                {
                                    if (activeDareObj.TargetDistanceMeters > 0)
                                    {
                                        Config.AccumulatedDistance -= 10f; if (Config.AccumulatedDistance < 0) Config.AccumulatedDistance = 0;
                                        if (Config.EnableDareChatAlerts) ChatGui.Print("[Glamour Dares] Speed Scanner penalty: -10 Meters.");
                                    }
                                    else
                                    {
                                        int penWalk = EscalateSeconds(10);
                                        Config.DareStartTime = Config.DareStartTime.AddSeconds(penWalk);
                                        if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] Speed Scanner penalty: +{penWalk} Seconds.");
                                    }
                                    lastPenaltyTime = now;
                                }
                                else { Config.AccumulatedDistance += dist; }
                                lastPlayerPosition = currentPos; lastSpeedCheckTime = now;
                            }
                        }
                        else if (activeDareObj.Type == DareType.ConstantMotion)
                        {
                            double dtSpeed = (now - lastSpeedCheckTime).TotalSeconds;
                            if (dtSpeed >= 0.5)
                            {
                                float dist = Vector3.Distance(new Vector3(currentPos.X, 0, currentPos.Z), new Vector3(lastPlayerPosition.X, 0, lastPlayerPosition.Z));
                                float speed = dist / (float)dtSpeed;
                                if (speed > 0.5f) { lastMovedTime = now; }
                                else if ((now - lastMovedTime).TotalSeconds > 3.0)
                                {
                                    int penShark = EscalateSeconds(60);
                                    Config.DareStartTime = Config.DareStartTime.AddSeconds(penShark);
                                    if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] Shark Sensor penalty: +{penShark} Seconds.");
                                    lastMovedTime = now; lastPenaltyTime = now;
                                }
                                lastPlayerPosition = currentPos; lastSpeedCheckTime = now;
                            }
                        }
                    }
                }
                else if (activeDareObj.Type == DareType.RussianRoulette)
                {
                    if ((now - Config.LastRussianRouletteTick).TotalSeconds >= activeDareObj.IntervalSeconds)
                    {
                        Config.LastRussianRouletteTick = now;
                        if (rnd.Next(100) < activeDareObj.SlotsPerStep)
                        {
                            if (Config.RemainingSlotsToStrip.Count > 0)
                            {
                                var slotToStrip = Config.RemainingSlotsToStrip[rnd.Next(Config.RemainingSlotsToStrip.Count)];
                                Config.RemainingSlotsToStrip.Remove(slotToStrip);
                                StripSlot(slotToStrip);
                                var newLocked = lockedSlots.ToList(); if (!newLocked.Contains(slotToStrip)) newLocked.Add(slotToStrip);
                                lockedSlots = newLocked.ToArray(); Config.LockedSlots = lockedSlots; isLocked = true;
                                if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] Russian Roulette took your {GetFriendlySlotName(slotToStrip)}!");
                            }
                            else
                            {
                                int penRoulette = EscalateSeconds(60);
                                Config.DareStartTime = Config.DareStartTime.AddSeconds(penRoulette);
                                if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] No clothes left! Penalty: +{penRoulette} Seconds.");
                            }
                            lastPenaltyTime = now;
                        }
                        Config.Save();
                    }
                }

                // ---- PROGRESSIVE STRIP: every IntervalSeconds, SlotsPerStep pieces are taken ----
                if (activeDareObj.Type == DareType.ProgressiveStrip && activeDareObj.IntervalSeconds > 0
                    && (now - Config.LastProgressiveStep).TotalSeconds >= activeDareObj.IntervalSeconds)
                {
                    Config.LastProgressiveStep = now;
                    for (int stepNo = 0; stepNo < activeDareObj.SlotsPerStep && Config.RemainingSlotsToStrip.Count > 0; stepNo++)
                    {
                        var progSlot = PickProgressiveSlot(activeDareObj);
                        Config.RemainingSlotsToStrip.Remove(progSlot);
                        StripSlot(progSlot);
                        if (Config.SlotLossCounts.ContainsKey(progSlot)) Config.SlotLossCounts[progSlot]++;
                        var progLocked = lockedSlots.ToList(); if (!progLocked.Contains(progSlot)) progLocked.Add(progSlot);
                        lockedSlots = progLocked.ToArray(); Config.LockedSlots = lockedSlots; isLocked = true;
                        if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] Fate claimed your {GetFriendlySlotName(progSlot)}!");
                    }
                    Config.Save();
                }

                // ---- LOCATION GUARD + DUTY END ----
                // Skipped while zoning (loading screens), so crossing a zone line never counts as leaving.
                bool dutyOver = false;
                if (activeDareObj.RequiredLocation != DareLocation.Anywhere
                    && !Condition[ConditionFlag.BetweenAreas] && !Condition[ConditionFlag.BetweenAreas51])
                {
                    bool inZone = CheckLocationRequirement(ClientState.TerritoryType, activeDareObj.RequiredLocation);
                    if (inZone)
                    {
                        dareSeenInZone = true;
                        isViolatingLocation = false;
                        dutyLeftSince = DateTime.MinValue;
                    }
                    else if (activeDareObj.RequiredLocation == DareLocation.DutyOnly)
                    {
                        // Duty dares are over as soon as you have left the duty (10 second grace).
                        if (dareSeenInZone)
                        {
                            if (dutyLeftSince == DateTime.MinValue) dutyLeftSince = now;
                            else if ((now - dutyLeftSince).TotalSeconds >= 10)
                            {
                                dutyOver = true;
                                ChatGui.Print("[Glamour Dares] You left the duty. The dare is over!");
                            }
                        }
                    }
                    else
                    {
                        // 15 seconds out of bounds = one penalty, then the next 15 seconds count again.
                        if (!isViolatingLocation) { isViolatingLocation = true; locationViolationStartTime = now; }
                        else if ((now - locationViolationStartTime).TotalSeconds >= 15)
                        {
                            locationViolationStartTime = now;
                            Config.HasFailedLocationDare = true;
                            if (activeDareObj.TargetDistanceMeters > 0)
                            {
                                Config.AccumulatedDistance = Math.Max(0f, Config.AccumulatedDistance - 10f);
                                lastPenaltyTime = now;
                                if (Config.EnableDareChatAlerts) ChatGui.Print("[Glamour Dares] Wrong location! PENALTY: -10 Meters.");
                            }
                            else if (activeDareObj.TotalDurationSeconds > 0)
                            {
                                int penLoc = EscalateSeconds(60);
                                Config.DareStartTime = Config.DareStartTime.AddSeconds(penLoc);
                                lastPenaltyTime = now;
                                if (Config.EnableDareChatAlerts) ChatGui.Print($"[Glamour Dares] Wrong location! PENALTY: +{penLoc} Seconds.");
                            }
                            Config.Save();
                        }
                    }
                }

                bool isCompleted = dutyOver;
                if (activeDareObj.TargetDistanceMeters > 0) { if (Config.AccumulatedDistance >= activeDareObj.TargetDistanceMeters) isCompleted = true; }
                else if (activeDareObj.TotalDurationSeconds > 0) { if ((now - Config.DareStartTime).TotalSeconds >= activeDareObj.TotalDurationSeconds) isCompleted = true; }

                if (isCompleted)
                {
                    if (!Config.UnlockedDares.Contains(activeDareObj.Id)) { Config.UnlockedDares.Add(activeDareObj.Id); }
                    remoteDareEndedOk = true;
                    ForceCompleteDare();
                    if (Config.EnableDareChatAlerts) ChatGui.Print("[Glamour Roulette] Dare Completed Successfully!");
                }
            }

            if (isLocked && ClientState.IsLoggedIn)
            {
                // Keep the stripped slots empty without Glamourer's lock: the watcher notices a change and takes the item off again.
                stripWatcher.SetSlots(lockedSlots);
                stripWatcher.Update(slots => { foreach (var s in slots) StripSlot(s); }, msg => ChatGui.Print(msg));

                if (remainingLockSeconds > 0) remainingLockSeconds -= dt;
                Config.StatTimeLocked += dt;

                if (remainingLockSeconds <= 0 && !Config.IsDareActive)
                {
                    isLocked = false; lockedSlots = Array.Empty<ApiEquipSlot>(); remainingLockSeconds = 0;
                    Config.IsCurrentlyLocked = false; Config.RemainingLockTimeSeconds = 0; Config.LockedSlots = lockedSlots; Config.Save();
                }
            }

            if (!isLocked || !ClientState.IsLoggedIn) stripWatcher.Stop();

            if ((now - lastSaveTime).TotalSeconds > 10)
            {
                Config.LastPluginSaveTime = now;
                Config.RemainingLockTimeSeconds = remainingLockSeconds;
                if (Config.IsCurrentlyLocked) Config.LockedSlots = lockedSlots;
                Config.Save();
                lastSaveTime = now;
            }
        }

        private void OpenUI() { drawHub = true; shellMinimized = false; }
        private void OnCommand(string command, string args)
        {
            string a = (args ?? "").Trim().ToLower();
            if (a == "unlock")
            {
                Config.HouseLockActive = false; Config.HouseLockEndTime = DateTime.MinValue; Config.Save();
                hardLock.EmergencyRelease();
                glamourLock.ReleaseAll();
                return;
            }
            if (a.StartsWith("unlockall"))
            {
                // /roulette unlockall <password>   (slash commands are not shown to other players)
                if (!TryUnlockAllDares(a.Substring("unlockall".Length).Trim())) ChatGui.Print("[Glamour Games] Wrong code.");
                return;
            }
            if (a == "locktest") { hardLock.StartTest(15, LockFlags.Movement | LockFlags.Teleport); return; }
            if (a == "housetest") { hardLock.StartTest(30, LockFlags.Teleport | LockFlags.HouseExit); return; }
            if (a == "lockdebug") { hardLock.ToggleDebug(); return; }
            if (a == "where") { ReportWhere(); return; }
            if (a.StartsWith("houselock"))
            {
                int m = 30;
                var parts = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1) int.TryParse(parts[1], out m);
                StartHouseLock(m);
                return;
            }
            if (drawHub && shellMinimized) { shellMinimized = false; return; }   // minimised: the command brings it back
            drawHub = !drawHub;
        }

        // Penalty length. If escalation is on, every penalty in the same dare is 25% bigger than the last (max 3x).
        private int EscalateSeconds(int baseSeconds)
        {
            if (!Config.EscalatePenalties) return baseSeconds;
            double mult = Math.Min(3.0, 1.0 + 0.25 * Config.DarePenaltyCount);
            Config.DarePenaltyCount++;
            return (int)Math.Round(baseSeconds * mult);
        }

        private void StartHouseLock(int minutes)
        {
            if (!hardLock.IsInsideHouse()) { ChatGui.Print("[House Lock] You must be inside a house to start the House Lock."); return; }
            minutes = Math.Clamp(minutes, 1, 1440);
            Config.HouseLockActive = true; Config.HouseLockEndTime = DateTime.Now.AddMinutes(minutes); Config.Save();
            ChatGui.Print($"[House Lock] Locked in for {minutes} minutes. No leaving, no Teleport, no Return.");
        }

        public void Dispose()
        {
            DisposeOnline();
            this.PluginInterface.UiBuilder.Draw -= DrawHouseLockRequestOverlay;
            this.PluginInterface.UiBuilder.Draw -= DrawSpecificDareRequestOverlay;
            this.hardLock.Dispose();
            this.glamourLock.ReleaseAll();
            this.PluginInterface.UiBuilder.Draw -= DrawCoopOverlay; this.PluginInterface.UiBuilder.Draw -= DrawDareCoopOverlay; this.ChatGui.ChatMessage -= OnChatMessage;
            this.PluginInterface.UiBuilder.OpenConfigUi -= OpenUI; this.PluginInterface.UiBuilder.OpenMainUi -= OpenUI;
            this.PluginInterface.UiBuilder.Draw -= DrawWindows; this.PluginInterface.UiBuilder.Draw -= DrawOverlay;
            this.Framework.Update -= OnFrameworkUpdate; this.CommandManager.RemoveHandler(CommandName);
            if (int.TryParse(inputHoursStr, out int h)) this.Config.LockHours = Math.Clamp(h, 0, 99);
            if (int.TryParse(inputMinutesStr, out int m)) this.Config.LockMinutes = Math.Clamp(m, 0, 59);
            if (int.TryParse(inputSecondsStr, out int s)) this.Config.LockSeconds = Math.Clamp(s, 0, 59);
            this.Config.RemainingLockTimeSeconds = this.remainingLockSeconds; this.Config.Save();
        }
    }
}
