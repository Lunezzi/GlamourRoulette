using System;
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
}
