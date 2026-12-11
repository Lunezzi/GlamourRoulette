using System;
using System.Collections.Generic;
using System.Linq;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Dalamud.Plugin;
using Newtonsoft.Json.Linq;

namespace SamplePlugin
{
    /// <summary>
    /// Keeps a preset outfit on without using Glamourer's lock (the lock stops mod associations from applying).
    ///
    /// How it works:
    ///   1. The preset is applied normally by the plugin, so its associated mods work.
    ///   2. A few seconds later the watcher remembers what you are wearing (a "snapshot").
    ///   3. Once a second it compares your current outfit with the snapshot.
    ///   4. If it differs for two checks in a row, the preset is applied again (mods included).
    /// </summary>
    public sealed class PresetWatcher
    {
        private const double SettleSeconds = 3.0;     // wait for mods / redraw to finish before taking the snapshot
        private const double CheckEverySeconds = 1.0;
        private const double MinSecondsBetweenReapply = 5.0;

        private readonly GetState getState;

        private Guid watching = Guid.Empty;
        private JToken? snapshot = null;
        private DateTime snapshotDue = DateTime.MinValue;
        private DateTime nextCheck = DateTime.MinValue;
        private DateTime lastReapply = DateTime.MinValue;
        private int mismatches = 0;

        public PresetWatcher(IDalamudPluginInterface pi)
        {
            getState = new GetState(pi);
        }

        public bool IsWatching => watching != Guid.Empty;

        /// <summary>Start (or keep) watching this preset. Safe to call every frame.</summary>
        public void EnsureWatching(Guid preset)
        {
            if (watching == preset) return;
            watching = preset;
            snapshot = null;
            snapshotDue = DateTime.UtcNow.AddSeconds(SettleSeconds);
            nextCheck = DateTime.MinValue;
            mismatches = 0;
        }

        public void Stop()
        {
            watching = Guid.Empty;
            snapshot = null;
            snapshotDue = DateTime.MinValue;
            mismatches = 0;
        }

        /// <summary>Call once per frame while a preset outfit dare is running.</summary>
        public void Update(Action<Guid> reapply, Action<string> report)
        {
            if (watching == Guid.Empty) return;

            var now = DateTime.UtcNow;
            if (now < nextCheck) return;
            nextCheck = now.AddSeconds(CheckEverySeconds);

            var equipment = ReadEquipment();
            if (equipment == null) return;

            // Still settling after an apply: take the snapshot once the wait is over.
            if (snapshot == null)
            {
                if (now >= snapshotDue) snapshot = equipment;
                return;
            }

            if (JToken.DeepEquals(snapshot, equipment))
            {
                mismatches = 0;
                return;
            }

            // Require two checks in a row so a momentary change (zone change, redraw) does not trigger it.
            mismatches++;
            if (mismatches < 2) return;
            if ((now - lastReapply).TotalSeconds < MinSecondsBetweenReapply) return;

            mismatches = 0;
            lastReapply = now;
            report("[Glamour Dares] Your outfit was changed. Putting it back!");
            reapply(watching);

            // Take a fresh snapshot after the re-apply has settled.
            snapshot = null;
            snapshotDue = now.AddSeconds(SettleSeconds);
        }

        private JToken? ReadEquipment()
        {
            try
            {
                var (code, state) = getState.Invoke(0);
                if (code != GlamourerApiEc.Success || state == null) return null;
                return state["Equipment"];
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// Keeps stripped slots EMPTY without Glamourer's lock (the lock stops mod associations from applying).
    ///
    /// How it works (same idea as the PresetWatcher, but the thing it puts back is "nothing"):
    ///   1. The plugin takes the item off normally (SetItem "nothing", no lock).
    ///   2. A moment later the watcher takes the item off once more, to be sure it really is empty.
    ///   3. A few seconds after that it remembers what those slots look like (a "snapshot").
    ///   4. Once a second it compares the slots with the snapshot.
    ///   5. If a slot changed on two checks in a row (someone put clothes back on), "nothing" is applied again.
    /// </summary>
    public sealed class StripWatcher
    {
        private const double FirstEnforceSeconds = 1.5;
        private const double SettleSeconds = 2.0;
        private const double CheckEverySeconds = 1.0;
        private const double MinSecondsBetweenReapply = 5.0;
        private const double BlindRetrySeconds = 10.0;
        private const int MaxVerifyTries = 3;

        private readonly Func<(GlamourerApiEc, JObject?)> readState;
        private readonly Func<DateTime> clock;

        private ApiEquipSlot[] slots = Array.Empty<ApiEquipSlot>();
        private readonly List<ApiEquipSlot> pendingEnforce = new List<ApiEquipSlot>();
        private Dictionary<ApiEquipSlot, string>? snapshot = null;
        private DateTime enforceDue = DateTime.MinValue;
        private DateTime snapshotDue = DateTime.MinValue;
        private DateTime nextCheck = DateTime.MinValue;
        private DateTime lastReapply = DateTime.MinValue;
        private DateTime lastBlind = DateTime.MinValue;
        private int mismatches = 0;
        private int verifyTries = 0;

        public StripWatcher(IDalamudPluginInterface pi) : this(MakeReader(pi), () => DateTime.UtcNow) { }

        internal StripWatcher(Func<(GlamourerApiEc, JObject?)> readState, Func<DateTime> clock)
        {
            this.readState = readState;
            this.clock = clock;
        }

        private static Func<(GlamourerApiEc, JObject?)> MakeReader(IDalamudPluginInterface pi)
        {
            var gs = new GetState(pi);
            return () => gs.Invoke(0);
        }

        public bool IsWatching => slots.Length > 0;

        /// <summary>Tell the watcher which slots must stay empty. Safe to call every frame.</summary>
        public void SetSlots(ApiEquipSlot[] wanted)
        {
            if (wanted.Length == 0) { Stop(); return; }
            if (wanted.Length == slots.Length && wanted.All(s => slots.Contains(s))) return;

            var now = clock();
            foreach (var s in wanted)
                if (!slots.Contains(s) && !pendingEnforce.Contains(s)) pendingEnforce.Add(s);

            slots = wanted.ToArray();
            pendingEnforce.RemoveAll(s => !slots.Contains(s));
            enforceDue = now.AddSeconds(FirstEnforceSeconds);
            snapshot = null;
            snapshotDue = enforceDue.AddSeconds(SettleSeconds);
            mismatches = 0;
            verifyTries = 0;
        }

        /// <summary>Take everything off again shortly (use after something re-dressed you on purpose, e.g. a preset re-apply).</summary>
        public void RequestReenforce()
        {
            if (slots.Length == 0) return;
            pendingEnforce.Clear();
            pendingEnforce.AddRange(slots);
            enforceDue = clock().AddSeconds(FirstEnforceSeconds);
            snapshot = null;
            snapshotDue = enforceDue.AddSeconds(SettleSeconds);
            mismatches = 0;
            verifyTries = 0;
        }

        public void Stop()
        {
            slots = Array.Empty<ApiEquipSlot>();
            pendingEnforce.Clear();
            snapshot = null;
            mismatches = 0;
            verifyTries = 0;
        }

        /// <summary>Call once per frame. reapply = "apply nothing to these slots", report = print a message in chat.</summary>
        public void Update(Action<ApiEquipSlot[]> reapply, Action<string> report)
        {
            if (slots.Length == 0) return;

            var now = clock();
            if (now < nextCheck) return;
            nextCheck = now.AddSeconds(CheckEverySeconds);

            // 1) shortly after slots were added: make sure they really are empty.
            if (pendingEnforce.Count > 0)
            {
                if (now < enforceDue) return;
                var toApply = pendingEnforce.ToArray();
                pendingEnforce.Clear();
                reapply(toApply);
                snapshotDue = now.AddSeconds(SettleSeconds);
                return;
            }

            var current = ReadSlots();
            if (current == null)
            {
                // Glamourer's state could not be read: fall back to taking the items off again every few seconds.
                if ((now - lastBlind).TotalSeconds >= BlindRetrySeconds) { lastBlind = now; reapply(slots); }
                return;
            }

            // 2) take the snapshot once things have settled (and double-check the slots look empty).
            if (snapshot == null)
            {
                if (now < snapshotDue) return;
                if (verifyTries < MaxVerifyTries)
                {
                    var notEmpty = slots.Where(s => !LooksEmpty(s, current[s])).ToArray();
                    if (notEmpty.Length > 0)
                    {
                        verifyTries++;
                        snapshotDue = now.AddSeconds(SettleSeconds);
                        reapply(notEmpty);
                        return;
                    }
                }
                snapshot = current;
                mismatches = 0;
                return;
            }

            // 3) compare with the snapshot; two checks in a row so a momentary change (redraw, zone change) is ignored.
            var snap = snapshot;
            bool Differs(ApiEquipSlot s)
            {
                if (!current.TryGetValue(s, out var now1)) return false;
                if (!snap.TryGetValue(s, out var was)) return false;
                return now1 != was;
            }
            var changed = slots.Where(Differs).ToArray();
            if (changed.Length == 0) { mismatches = 0; return; }

            mismatches++;
            if (mismatches < 2) return;
            if ((now - lastReapply).TotalSeconds < MinSecondsBetweenReapply) return;

            mismatches = 0;
            lastReapply = now;
            report("[Glamour] Something put your clothes back on. Taking them off again!");
            reapply(changed);
            snapshot = null;
            snapshotDue = now.AddSeconds(SettleSeconds);
            verifyTries = 0;
        }

        /// <summary>
        /// Glamourer's "Nothing" item has the id (uint.MaxValue - 128 - slot number). Used only as a double-check
        /// right after stripping; if Glamourer ever changes that, the watcher still works, it just checks less.
        /// </summary>
        private static bool LooksEmpty(ApiEquipSlot slot, string itemId)
        {
            if (!ulong.TryParse(itemId, out var id)) return true;   // unknown format: do not retry
            return id == 4294967167UL - (ulong)(byte)slot;
        }

        private Dictionary<ApiEquipSlot, string>? ReadSlots()
        {
            try
            {
                var (code, state) = readState();
                if (code != GlamourerApiEc.Success || state == null) return null;
                var equipment = state["Equipment"];
                if (equipment == null) return null;

                var result = new Dictionary<ApiEquipSlot, string>();
                foreach (var s in slots)
                {
                    var slotToken = equipment[s.ToString()];
                    var idToken = slotToken?["ItemId"];
                    result[s] = idToken != null ? (idToken.ToString() ?? "?") : "?";
                }
                return result;
            }
            catch { return null; }
        }
    }
}
