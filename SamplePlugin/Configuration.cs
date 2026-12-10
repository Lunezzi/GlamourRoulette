using Dalamud.Configuration;
using Dalamud.Plugin;
using Glamourer.Api.Enums;
using System;
using System.Collections.Generic;

namespace SamplePlugin
{
    public enum DareType { InstantStrip, ProgressiveStrip, OutfitLock, EmoteAction, StationaryLock, WalkOnly, ChatAction, ConstantMotion, RussianRoulette, PublicSpeaker, HouseArrest }
    public enum DareLocation { Anywhere, CityOnly, HousingIndoorOnly, HousingYardOnly, DutyOnly }
    public enum DareDifficulty { Easy, Medium, Hard }

    public class DareDef
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public DareType Type { get; set; }
        public DareLocation RequiredLocation { get; set; } = DareLocation.Anywhere;
        public int TotalDurationSeconds { get; set; }
        public float TargetDistanceMeters { get; set; } = 0f;
        public int IntervalSeconds { get; set; }
        public int SlotsPerStep { get; set; } = 1;
        public int EmoteSteps { get; set; } = 1;
        public string RequiredChatPhrase { get; set; } = "";
        public bool UsesPreset { get; set; } = false;
        public ApiEquipSlot[] TargetSlots { get; set; } = Array.Empty<ApiEquipSlot>();
    }

    [Serializable]
    public class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 0;

        // --- STRIP ROULETTE SETTINGS ---
        public bool RouletteAllowParty { get; set; } = false;
        public bool RouletteAllowAlliance { get; set; } = false;
        public bool RouletteAllowFC { get; set; } = false;
        public bool RouletteAllowSay { get; set; } = false;

        public int ChanceCatastrophe { get; set; } = 5;
        public int ChanceForfeit { get; set; } = 10;
        public int ChanceLegs { get; set; } = 25;
        public int ChanceBody { get; set; } = 40;
        public int ChanceMid { get; set; } = 60;
        public int ChanceAcc { get; set; } = 80;
        public int ComboPenalty { get; set; } = 25;

        public int LockHours { get; set; } = 0;
        public int LockMinutes { get; set; } = 0;
        public int LockSeconds { get; set; } = 0;

        public int RestoreBehavior { get; set; } = 0;
        public Guid SelectedPresetGuid { get; set; } = Guid.Empty;
        public string SelectedPresetName { get; set; } = "";

        public bool ShowRouletteOverlay { get; set; } = true;
        public bool AutoCopyRoulette { get; set; } = true;
        public bool SkipTimerWarning { get; set; } = false;

        public bool IsCurrentlyLocked { get; set; } = false;
        public double RemainingLockTimeSeconds { get; set; } = 0;
        public double TotalLockTimeSeconds { get; set; } = 0;
        public ApiEquipSlot[] LockedSlots { get; set; } = Array.Empty<ApiEquipSlot>();
        public string LastSpinResultText { get; set; } = "Ready to spin!";
        public bool IsCatastropheState { get; set; } = false;
        public bool IsForfeitState { get; set; } = false;

        // STATISTIC ROULETTE
        public int StatTotalSpins { get; set; } = 0;
        public int StatCatastrophes { get; set; } = 0;
        public int StatForfeits { get; set; } = 0;
        public double StatTimeLocked { get; set; } = 0;
        public int StatCoopAccepted { get; set; } = 0;
        public int StatRestores { get; set; } = 0;

        // STATISTIC DARE GAMES
        public int StatDareSpins { get; set; } = 0;
        public int StatDareCoopAccepted { get; set; } = 0;
        public int StatDareRestores { get; set; } = 0;

        public Dictionary<ApiEquipSlot, int> SlotLossCounts { get; set; } = new Dictionary<ApiEquipSlot, int>();
        public Dictionary<ApiEquipSlot, bool> SlotStates { get; set; } = new Dictionary<ApiEquipSlot, bool>
        {
            { ApiEquipSlot.Head, false }, { ApiEquipSlot.Body, true }, { ApiEquipSlot.Hands, false },
            { ApiEquipSlot.Legs, true }, { ApiEquipSlot.Feet, true }, { ApiEquipSlot.Ears, false },
            { ApiEquipSlot.Neck, false }, { ApiEquipSlot.Wrists, false }, { ApiEquipSlot.RFinger, false }, { ApiEquipSlot.LFinger, false }
        };

        // --- DARE GAMES SETTINGS ---
        public bool DareAllowParty { get; set; } = false;
        public bool DareAllowAlliance { get; set; } = false;
        public bool DareAllowFC { get; set; } = false;
        public bool DareAllowSay { get; set; } = false;

        public DareDifficulty DareDifficulty { get; set; } = DareDifficulty.Medium;
        public DareDifficulty ReplayDareDifficulty { get; set; } = DareDifficulty.Medium;
        public List<int> UnlockedDares { get; set; } = new List<int>();

        public bool AllowProgressiveDares { get; set; } = true;
        public bool AllowInstantDares { get; set; } = true;
        public bool AllowOutfitDares { get; set; } = true;
        public bool AllowEmoteDares { get; set; } = true;
        public bool AllowStationaryDares { get; set; } = true;
        public bool AllowWalkDares { get; set; } = true;
        public bool AllowChatDares { get; set; } = true;

        public bool AllowConstantMotionDares { get; set; } = true;
        public bool AllowRussianRouletteDares { get; set; } = true;
        public bool AllowPublicSpeakerDares { get; set; } = true;
        public bool AllowHouseArrestDares { get; set; } = true;

        public bool ShowDareOverlay { get; set; } = true;
        public bool AutoCopyDare { get; set; } = true;
        public bool EnableDareChatAlerts { get; set; } = true;
        public bool EscalatePenalties { get; set; } = false;
        public int DarePenaltyCount { get; set; } = 0;
        public bool HouseLockActive { get; set; } = false;
        public DateTime HouseLockEndTime { get; set; } = DateTime.MinValue;

        // --- FRIENDS & REMOTE CONTROL ---
        public bool RemoteControlPaused { get; set; } = false;
        public List<FriendEntry> Friends { get; set; } = new List<FriendEntry>();

        // --- ONLINE ---
        public bool OnlineEnabled { get; set; } = false;
        public string RelayServer { get; set; } = "https://ntfy.sh";
        public string MyPeerId { get; set; } = "";
        public string? MyDisplayName { get; set; } = "";

        public bool KeepCollar { get; set; } = false;
        public bool SkipDareWarningMedium { get; set; } = false;
        public bool SkipDareWarningHard { get; set; } = false;

        // --- GLOBAL QOL & SAFEWORD ---
        public float OverlayOpacity { get; set; } = 0.6f;
        public bool OverlayPinned { get; set; } = false;
        public string LastRpMessage { get; set; } = "";
        public DateTime LastPluginSaveTime { get; set; } = DateTime.Now;

        public int StatSafewordsUsed { get; set; } = 0;
        public DateTime SafewordLockoutUntil { get; set; } = DateTime.MinValue;

        // --- DARE GAMES STATE ---
        public bool IsDareActive { get; set; } = false;
        public int ActiveDareId { get; set; } = -1;
        public DateTime DareStartTime { get; set; } = DateTime.MinValue;
        public DateTime LastProgressiveStep { get; set; } = DateTime.MinValue;
        public List<ApiEquipSlot> RemainingSlotsToStrip { get; set; } = new List<ApiEquipSlot>();
        public Guid ActiveOutfitDarePreset { get; set; } = Guid.Empty;
        public bool HasFailedLocationDare { get; set; } = false;
        public float DareStartX { get; set; } = 0f;
        public float DareStartY { get; set; } = 0f;
        public float DareStartZ { get; set; } = 0f;
        public float AccumulatedDistance { get; set; } = 0f;

        public DateTime LastRussianRouletteTick { get; set; } = DateTime.MinValue;
        public int PublicSpeakerCount { get; set; } = 0;
        public DateTime LastPublicSpeakerTime { get; set; } = DateTime.MinValue;

        public bool DarePreparationActive { get; set; } = false;
        public DateTime DarePreparationStartTime { get; set; } = DateTime.MinValue;
        public int PendingDareId { get; set; } = -1;

        [NonSerialized] private IDalamudPluginInterface? pluginInterface;
        public void Initialize(IDalamudPluginInterface pi) { this.pluginInterface = pi; }
        public void Save() { this.pluginInterface!.SavePluginConfig(this); }
    }
}
