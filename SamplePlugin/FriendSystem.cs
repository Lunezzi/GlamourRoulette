using System;
using System.Collections.Generic;
using System.Linq;

namespace SamplePlugin
{
    /// <summary>What a friend can ask your plugin to do to you.</summary>
    public enum RemoteAction { StripRoulette, DareRoulette, HouseLock, SendDare }

    /// <summary>Where a friend entry is in the pairing process.</summary>
    public enum PairState
    {
        /// <summary>Old offline-only entry (no link to another player). Kept so old saves still load.</summary>
        Local,
        /// <summary>You created an invite code and are waiting for your friend to type it in.</summary>
        InviteWaiting,
        /// <summary>You typed in a friend's code and are waiting for them to accept.</summary>
        JoinWaiting,
        /// <summary>Someone used your code. You must Accept or Decline.</summary>
        AwaitingAccept,
        /// <summary>Linked. Requests can be sent and received.</summary>
        Paired
    }

    /// <summary>
    /// What one friend is allowed to do. EVERYTHING defaults to "not allowed"
    /// so a new friend can do nothing until you say so.
    /// </summary>
    public class FriendPermissions
    {
        public bool AllowStripRoulette { get; set; } = false;
        public bool AllowDareRoulette { get; set; } = false;

        // Which dare modes they may ask for.
        public bool AllowEasy { get; set; } = false;
        public bool AllowMedium { get; set; } = false;
        public bool AllowHard { get; set; } = false;

        // Which kinds of dare can be rolled for them (their "roll pool").
        public List<DareType> AllowedDareTypes { get; set; } = new List<DareType>();

        public bool AllowHouseLock { get; set; } = false;

        /// <summary>May send you one specific dare (picked from their own unlocked list). Uses the modes, dare types and length limit below.</summary>
        public bool AllowSendDare { get; set; } = false;

        // Longest lock they may set (Strip Roulette lock time, House Lock and dare length), in minutes.
        public int MaxLockMinutes { get; set; } = 30;

        public bool AllowsDifficulty(DareDifficulty d)
        {
            switch (d)
            {
                case DareDifficulty.Easy: return AllowEasy;
                case DareDifficulty.Medium: return AllowMedium;
                case DareDifficulty.Hard: return AllowHard;
                default: return false;
            }
        }

        public void SetAll(bool value)
        {
            AllowStripRoulette = value;
            AllowDareRoulette = value;
            AllowEasy = value;
            AllowMedium = value;
            AllowHard = value;
            AllowHouseLock = value;
            AllowSendDare = value;
            AllowedDareTypes = value ? Enum.GetValues<DareType>().ToList() : new List<DareType>();
        }
    }

    /// <summary>One friend in your list.</summary>
    public class FriendEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "Friend";
        public bool Paused { get; set; } = false;
        public DateTime AddedAt { get; set; } = DateTime.Now;

        /// <summary>What THEY may do to YOU (you edit this).</summary>
        public FriendPermissions Permissions { get; set; } = new FriendPermissions();

        // ---------------- online pairing (filled in by Plugin_Online.cs) ----------------
        public PairState State { get; set; } = PairState.Local;

        /// <summary>The friend's anonymous id, once paired.</summary>
        public string PeerId { get; set; } = "";
        public string PendingPeerId { get; set; } = "";
        public string PendingPeerName { get; set; } = "";

        /// <summary>One-time secret from the invite code. Only used while pairing; cleared afterwards.</summary>
        public string BootstrapSecretB64 { get; set; } = "";
        /// <summary>The long-term shared key. KEEP SECRET (it is stored in your plugin config).</summary>
        public string PairKeyB64 { get; set; } = "";
        /// <summary>The code you give to your friend (only while the invite is waiting).</summary>
        public string InviteCode { get; set; } = "";
        public DateTime PairingStartedUtc { get; set; } = DateTime.MinValue;
        public DateTime LastSeenUtc { get; set; } = DateTime.MinValue;

        /// <summary>What YOU may do to THEM (they send this to you).</summary>
        public FriendPermissions GrantedToMe { get; set; } = new FriendPermissions();

        // Result of the last request you sent to them.
        public string LastResult { get; set; } = "";
        public bool LastResultOk { get; set; } = false;
        public DateTime LastResultAtUtc { get; set; } = DateTime.MinValue;
    }

    /// <summary>A request a friend wants to make.</summary>
    public readonly struct RemoteRequest
    {
        public RemoteAction Action { get; }
        public DareDifficulty Difficulty { get; }
        /// <summary>Requested lock length in minutes. 0 = "use my own settings".</summary>
        public int Minutes { get; }
        /// <summary>Only used by SendDare: the id of the dare that is being sent.</summary>
        public int DareId { get; }

        public RemoteRequest(RemoteAction action, DareDifficulty difficulty, int minutes, int dareId = 0)
        {
            Action = action;
            Difficulty = difficulty;
            Minutes = minutes;
            DareId = dareId;
        }
    }

    public readonly struct PermissionResult
    {
        public bool Allowed { get; }
        public string Reason { get; }

        private PermissionResult(bool allowed, string reason) { Allowed = allowed; Reason = reason; }

        public static PermissionResult Allow(string reason = "All checks passed.") => new PermissionResult(true, reason);
        public static PermissionResult Deny(string reason) => new PermissionResult(false, reason);
    }

    /// <summary>
    /// The rules. Every remote request must pass through Check() on YOUR computer before anything happens.
    /// The friend's copy of the plugin is never trusted.
    /// </summary>
    public static class RemotePolicy
    {
        public static string DareTypeLabel(DareType t)
        {
            switch (t)
            {
                case DareType.InstantStrip: return "Instant Strip";
                case DareType.ProgressiveStrip: return "Progressive Strip";
                case DareType.OutfitLock: return "Outfit Lock";
                case DareType.EmoteAction: return "Emote Action";
                case DareType.StationaryLock: return "Stationary Lock (freeze in place)";
                case DareType.WalkOnly: return "Walk Only";
                case DareType.ChatAction: return "Chat Action";
                case DareType.ConstantMotion: return "Constant Motion";
                case DareType.RussianRoulette: return "Russian Roulette";
                case DareType.PublicSpeaker: return "Public Speaker";
                case DareType.HouseArrest: return "House Arrest (locked in your house)";
                default: return t.ToString();
            }
        }

        /// <summary>Is this kind of dare switched on in YOUR own Dare settings?</summary>
        public static bool IsDareTypeEnabledLocally(Configuration cfg, DareType t)
        {
            switch (t)
            {
                case DareType.InstantStrip: return cfg.AllowInstantDares;
                case DareType.ProgressiveStrip: return cfg.AllowProgressiveDares;
                case DareType.OutfitLock: return cfg.AllowOutfitDares;
                case DareType.EmoteAction: return cfg.AllowEmoteDares;
                case DareType.StationaryLock: return cfg.AllowStationaryDares;
                case DareType.WalkOnly: return cfg.AllowWalkDares;
                case DareType.ChatAction: return cfg.AllowChatDares;
                case DareType.ConstantMotion: return cfg.AllowConstantMotionDares;
                case DareType.RussianRoulette: return cfg.AllowRussianRouletteDares;
                case DareType.PublicSpeaker: return cfg.AllowPublicSpeakerDares;
                case DareType.HouseArrest: return cfg.AllowHouseArrestDares;
                default: return false;
            }
        }

        /// <summary>
        /// The dare types that can really be rolled for this friend:
        /// allowed for the friend AND switched on in your own Dare settings.
        /// </summary>
        public static List<DareType> GetEffectiveDareTypes(Configuration cfg, FriendEntry friend)
        {
            return friend.Permissions.AllowedDareTypes
                .Distinct()
                .Where(t => IsDareTypeEnabledLocally(cfg, t))
                .ToList();
        }

        /// <param name="busy">True if you are already locked or in the middle of a game.</param>
        public static PermissionResult Check(Configuration cfg, FriendEntry friend, RemoteRequest req, bool busy)
        {
            var p = friend.Permissions;

            if (cfg.RemoteControlPaused)
                return PermissionResult.Deny("Remote control is paused (master switch).");
            if (friend.Paused)
                return PermissionResult.Deny($"{friend.Name} is paused.");
            if (DateTime.Now < cfg.SafewordLockoutUntil)
                return PermissionResult.Deny("Your Safeword lockout is still active.");
            if (busy)
                return PermissionResult.Deny("You are already locked or in the middle of a game.");

            switch (req.Action)
            {
                case RemoteAction.StripRoulette:
                    if (!p.AllowStripRoulette)
                        return PermissionResult.Deny($"{friend.Name} is not allowed to roll Strip Roulette.");
                    if (req.Minutes > p.MaxLockMinutes)
                        return PermissionResult.Deny($"Requested lock ({req.Minutes} min) is longer than the {p.MaxLockMinutes} min limit.");
                    return PermissionResult.Allow();

                case RemoteAction.DareRoulette:
                    if (!p.AllowDareRoulette)
                        return PermissionResult.Deny($"{friend.Name} is not allowed to roll Dare Roulette.");
                    if (!p.AllowsDifficulty(req.Difficulty))
                        return PermissionResult.Deny($"{friend.Name} is not allowed to use {req.Difficulty} mode.");
                    if (GetEffectiveDareTypes(cfg, friend).Count == 0)
                        return PermissionResult.Deny("No dare type is both allowed for this friend to roll and switched on in your own Dare settings.");
                    return PermissionResult.Allow();

                case RemoteAction.HouseLock:
                    if (!p.AllowHouseLock)
                        return PermissionResult.Deny($"{friend.Name} is not allowed to use House Lock.");
                    if (req.Minutes < 1)
                        return PermissionResult.Deny("A House Lock needs a length of at least 1 minute.");
                    if (req.Minutes > p.MaxLockMinutes)
                        return PermissionResult.Deny($"Requested lock ({req.Minutes} min) is longer than the {p.MaxLockMinutes} min limit.");
                    return PermissionResult.Allow();

                case RemoteAction.SendDare:
                {
                    if (!p.AllowSendDare)
                        return PermissionResult.Deny($"{friend.Name} is not allowed to send you specific dares.");
                    if (!p.AllowsDifficulty(req.Difficulty))
                        return PermissionResult.Deny($"{friend.Name} is not allowed to use {req.Difficulty} mode.");
                    var sent = DaresCatalog.Dares.FirstOrDefault(d => d.Id == req.DareId);
                    if (sent == null)
                        return PermissionResult.Deny("That dare does not exist in your version of the plugin.");
                    if (!p.AllowedDareTypes.Contains(sent.Type))
                        return PermissionResult.Deny($"{friend.Name} is not allowed to send {DareTypeLabel(sent.Type)} dares.");
                    if (!IsDareTypeEnabledLocally(cfg, sent.Type))
                        return PermissionResult.Deny("This kind of dare is switched off in your own Dare settings.");
                    if (sent.TotalDurationSeconds > p.MaxLockMinutes * 60)
                        return PermissionResult.Deny($"That dare is longer than the {p.MaxLockMinutes} min limit.");
                    return PermissionResult.Allow();
                }

                default:
                    return PermissionResult.Deny("Unknown request.");
            }
        }
    }
}
