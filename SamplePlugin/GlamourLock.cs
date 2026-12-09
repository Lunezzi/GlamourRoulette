using System;
using Dalamud.Plugin;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;

namespace SamplePlugin
{
    /// <summary>The key this plugin uses to lock Glamourer's state. Must never be 0.</summary>
    public static class GlamourKey
    {
        public const uint Value = 0x47524C4B; // "GRLK"
    }

    /// <summary>
    /// Releases the Glamourer lock this plugin created (Glamourer's own key-lock feature).
    /// While locked, Glamourer's window and other plugins cannot change your outfit.
    /// </summary>
    public sealed class GlamourLock
    {
        private readonly UnlockState unlockState;
        private readonly UnlockAll unlockAll;

        // Set by the apply wrapper below, reported once per frame by Tick().
        internal static GlamourerApiEc? LastApplyCode = null;

        public GlamourLock(IDalamudPluginInterface pi)
        {
            unlockState = new UnlockState(pi);
            unlockAll = new UnlockAll(pi);
        }

        /// <summary>Remember the result of an outfit apply so a failure can be shown in chat.</summary>
        internal static void NoteApplied(GlamourerApiEc code)
        {
            LastApplyCode = code;
        }

        /// <summary>Call once per frame. Reports a failed outfit apply in chat.</summary>
        public void Tick(Action<string> report)
        {
            if (LastApplyCode is GlamourerApiEc code)
            {
                LastApplyCode = null;
                if (code != GlamourerApiEc.Success)
                    report($"[Glamour] Applying the outfit failed: {code}");
            }
        }

        /// <summary>Unlock the local player's state.</summary>
        public void Unlock()
        {
            try { unlockState.Invoke(0, GlamourKey.Value); } catch { }
        }

        /// <summary>Unlock everything this plugin has locked. Safe to call at any time.</summary>
        public void ReleaseAll()
        {
            try { unlockAll.Invoke(GlamourKey.Value); } catch { }
        }
    }

    /// <summary>Same call shape as Glamourer's RevertToAutomation, but releases our lock first.</summary>
    public sealed class UnlockingRevert
    {
        private readonly RevertToAutomation inner;
        private readonly UnlockState unlockState;

        public UnlockingRevert(IDalamudPluginInterface pi)
        {
            inner = new RevertToAutomation(pi);
            unlockState = new UnlockState(pi);
        }

        public GlamourerApiEc Invoke(int objectIndex, uint key = 0)
        {
            try { unlockState.Invoke(objectIndex, GlamourKey.Value); } catch { }
            return inner.Invoke(objectIndex, key);
        }
    }

    /// <summary>Same call shape as Glamourer's ApplyDesign. Invoke() releases our lock first; applies a design normally.</summary>
    public sealed class LockingApplyDesign
    {
        private readonly ApplyDesign inner;
        private readonly UnlockState unlockState;

        public LockingApplyDesign(IDalamudPluginInterface pi)
        {
            inner = new ApplyDesign(pi);
            unlockState = new UnlockState(pi);
        }

        /// <summary>Apply a design normally (used when restoring). Releases our lock first.</summary>
        public GlamourerApiEc Invoke(Guid designId, int objectIndex, uint key = 0)
        {
            try { unlockState.Invoke(objectIndex, GlamourKey.Value); } catch { }
            var code = inner.Invoke(designId, objectIndex, key);
            GlamourLock.NoteApplied(code);
            return code;
        }
    }
}
