using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace SamplePlugin
{
    /// <summary>What the lock should currently block.</summary>
    [Flags]
    public enum LockFlags
    {
        None = 0,
        Movement = 1,   // keyboard, controller, left+right mouse run, auto-run
        Teleport = 2,   // Teleport and Return actions
        HouseExit = 4,  // leaving a house through the door
        ForceWalk = 8,  // you can only walk, never run or sprint
    }

    // Only the two fields we need from the game's movement controller (offsets from Project GagSpeak).
    [StructLayout(LayoutKind.Explicit, Size = 0x130)]
    internal struct MouseMoveState
    {
        [FieldOffset(0x3F)] public byte MouseRunning;     // 1 while running with left+right mouse buttons
        [FieldOffset(0x110)] public int WishdirChanged;
    }

    /// <summary>
    /// Hard lock. Blocks movement, Teleport/Return and/or leaving a house, depending on the flags
    /// passed to Update() every frame.
    ///
    /// SAFETY DESIGN
    ///   - Nothing is hooked when the plugin loads. Each group of hooks is created the first time it is needed.
    ///   - If a hook cannot be created (e.g. after a game patch) that part is skipped and a chat message
    ///     tells you what is working. It never stops the plugin from loading.
    ///   - Hooks are switched OFF as soon as they are no longer needed, and on plugin unload.
    ///   - EmergencyRelease() always works.
    ///
    /// Hook signatures and structure follow Project GagSpeak (Apache-2.0,
    /// https://github.com/Project-GagSpeak/client), which targets the same Dalamud SDK.
    /// </summary>
    public sealed unsafe class HardLock : IDisposable
    {
        // Byte patterns from Project GagSpeak's Signatures.cs. They can break after a game patch.
        private const string SigPressed   = "E8 ?? ?? ?? ?? 84 C0 74 ?? 8D 93";
        private const string SigDown      = "E8 ?? ?? ?? ?? 48 8B 75 ?? BB";
        private const string SigHeld      = "E8 ?? ?? ?? ?? 84 C0 74 ?? EB ?? BE";
        private const string SigUnknown   = "E8 ?? ?? ?? ?? 84 C0 8B EF";
        private const string SigMouseMove = "48 8b c4 4c 89 48 ?? 53 55 57 41 54 48 81 ec ?? 00 00 00";
        private const string SigAutoMove  = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 56 41 57 48 83 EC 20 44 0F B6 7A ?? 48 8B D9";

        private static readonly InputId[] MovementInputs =
        {
            InputId.MOVE_AND_STEER, InputId.MOVE_ANGLE_DESCENT, InputId.MOVE_ANGLE_RISING,
            InputId.MOVE_LEFT, InputId.MOVE_RIGHT, InputId.MOVE_DESCENT, InputId.MOVE_RETENTION,
            InputId.MOVE_STRIFE_L, InputId.MOVE_STRIFE_R, InputId.MOVE_FORE, InputId.MOVE_BACK
        };

        // Only used as a fallback when the input hooks could not be created.
        private static readonly VirtualKey[] FallbackKeys =
        {
            VirtualKey.W, VirtualKey.A, VirtualKey.S, VirtualKey.D, VirtualKey.Q, VirtualKey.E,
            VirtualKey.UP, VirtualKey.DOWN, VirtualKey.LEFT, VirtualKey.RIGHT, VirtualKey.NUMLOCK
        };

        // Names of the door you use to leave a house / apartment (English, German, French, Japanese/Chinese).
        private static readonly string[] ExitNames = { "Exit", "Ausgang", "Sortie", "出口" };

        // Text of the "leave?" confirmation (spaces removed). From Project GagSpeak.
        private static readonly string[] LeavePrompts = { "Leavetheestatehall", "DasGebäudeverlassen" };

        private delegate byte InputQueryDelegate(void* unk, InputId inputId);
        private delegate void MouseMoveDelegate(MouseMoveState* thisx, float* wishH, float* wishV, float* rotateDir,
            byte* alignWithCamera, byte* autorun, byte dontRotateWithCamera);
        private delegate void AutoMoveDelegate(void* unk1, nint unk2);

        private readonly IGameInteropProvider hooks;
        private readonly IKeyState keyState;
        private readonly IPluginLog log;
        private readonly IChatGui chat;
        private readonly IAddonLifecycle addonLifecycle;

        private Hook<InputQueryDelegate>? pressedHook;
        private Hook<InputQueryDelegate>? downHook;
        private Hook<InputQueryDelegate>? heldHook;
        private Hook<InputQueryDelegate>? unknownHook;
        private Hook<PadDevice.Delegates.Update>? padHook;
        private Hook<MouseMoveDelegate>? mouseMoveHook;
        private Hook<AutoMoveDelegate>? autoMoveHook;
        private Hook<ActionManager.Delegates.UseAction>? useActionHook;
        private Hook<TargetSystem.Delegates.InteractWithObject>? interactHook;

        private bool movementHooksTried = false;
        private bool teleportHookTried = false;
        private bool interactHookTried = false;
        private int inputHooksOk = 0;
        private bool exitListenerOn = false;

        private volatile bool blockMovement = false;
        private volatile bool blockTeleport = false;
        private volatile bool blockExit = false;
        private volatile bool debugInteract = false;

        private LockFlags active = LockFlags.None;
        private bool suppressed = false;
        private DateTime testUntil = DateTime.MinValue;
        private LockFlags testFlags = LockFlags.None;
        private DateTime lastNotify = DateTime.MinValue;

        public HardLock(IGameInteropProvider hooks, IKeyState keyState, IPluginLog log, IChatGui chat, IAddonLifecycle addonLifecycle)
        {
            this.hooks = hooks;
            this.keyState = keyState;
            this.log = log;
            this.chat = chat;
            this.addonLifecycle = addonLifecycle;
        }

        public bool IsEngaged => active != LockFlags.None;

        /// <summary>True while the player is standing inside a house / apartment.</summary>
        public bool IsInsideHouse()
        {
            try
            {
                var housing = HousingManager.Instance();
                if (housing != null && housing->IsInside()) return true;
            }
            catch { }

            // The plugin can add its own list of known house interiors (apartments, workshops...).
            try { return ExtraInsideCheck?.Invoke() ?? false; }
            catch { return false; }
        }

        /// <summary>Set by the plugin: returns true when the current zone is a known house interior.</summary>
        public Func<bool>? ExtraInsideCheck { get; set; }

        /// <summary>
        /// Call once per frame with everything that should currently be blocked.
        /// </summary>
        public void Update(LockFlags requested)
        {
            try
            {
                // Once nothing wants a lock any more, the emergency override is forgotten.
                if (requested == LockFlags.None) suppressed = false;

                var flags = suppressed ? LockFlags.None : requested;

                if (DateTime.UtcNow < testUntil) flags |= testFlags;
                else if (testUntil != DateTime.MinValue)
                {
                    testUntil = DateTime.MinValue;
                    testFlags = LockFlags.None;
                    chat.Print("[Lock] Test finished.");
                }

                Apply(flags);

                // Force Walk: the game's own "walking" switch, set every frame.
                if ((active & LockFlags.ForceWalk) != 0)
                {
                    var ctrl = Control.Instance();
                    if (ctrl != null) { ctrl->IsWalking = true; ctrl->IsWalkingDuringAutorun = true; }
                }

                // Fallback: if the game-input hooks are not working, cancel the movement keys ourselves.
                if ((active & LockFlags.Movement) != 0 && movementHooksTried && inputHooksOk == 0)
                {
                    foreach (var key in FallbackKeys)
                        if (keyState.GetRawValue(key) != 0) keyState.SetRawValue(key, 0);
                }
            }
            catch (Exception ex)
            {
                log.Error(ex, "[Lock] Update failed");
            }
        }

        /// <summary>Engage some blocks for a short time to test them. They release themselves.</summary>
        public void StartTest(int seconds, LockFlags flags)
        {
            testFlags = flags;
            testUntil = DateTime.UtcNow.AddSeconds(seconds);
            chat.Print($"[Lock] Testing for {seconds} seconds. Type /roulette unlock to stop early.");
        }

        /// <summary>Show the name of every object you interact with (helps find a door's name).</summary>
        public void ToggleDebug()
        {
            debugInteract = !debugInteract;
            EnsureInteractHook();
            RefreshInteractHook();
            chat.Print(debugInteract
                ? "[Lock] Debug ON: interacted object names will be shown in chat."
                : "[Lock] Debug OFF.");
        }

        /// <summary>Immediately frees the player. Cannot be undone by the active dare.</summary>
        public void EmergencyRelease()
        {
            testUntil = DateTime.MinValue;
            testFlags = LockFlags.None;
            suppressed = true;
            try { Apply(LockFlags.None); }
            catch (Exception ex) { log.Error(ex, "[Lock] Emergency release failed"); }
            chat.Print("[Lock] Emergency unlock: you are free.");
        }

        // ---------- Applying a set of flags ----------

        private void Apply(LockFlags wanted)
        {
            if (wanted == active) return;
            active = wanted;

            bool wantMove = (wanted & LockFlags.Movement) != 0;
            bool wantTele = (wanted & LockFlags.Teleport) != 0;
            bool wantExit = (wanted & LockFlags.HouseExit) != 0;

            if (wantMove) EnsureMovementHooks();
            if (wantTele) EnsureTeleportHook();
            if (wantExit) EnsureInteractHook();

            blockMovement = wantMove;
            blockTeleport = wantTele;
            blockExit = wantExit;

            SetHook(pressedHook, wantMove);
            SetHook(downHook, wantMove);
            SetHook(heldHook, wantMove);
            SetHook(unknownHook, wantMove);
            SetHook(padHook, wantMove);
            SetHook(mouseMoveHook, wantMove);
            SetHook(autoMoveHook, wantMove);
            SetHook(useActionHook, wantTele);
            RefreshInteractHook();
            SetExitListener(wantExit);

            AnnounceChange();
        }

        private void AnnounceChange()
        {
            if (active == LockFlags.None) { chat.Print("[Lock] Released."); return; }

            var parts = new List<string>();
            if ((active & LockFlags.Movement) != 0)
                parts.Add($"movement (input hooks {inputHooksOk}/4, controller {YesNo(padHook)}, mouse-run {YesNo(mouseMoveHook)}, auto-run {YesNo(autoMoveHook)})");
            if ((active & LockFlags.Teleport) != 0)
                parts.Add($"teleport/return block {YesNo(useActionHook)}");
            if ((active & LockFlags.HouseExit) != 0)
                parts.Add($"door block {YesNo(interactHook)}, prompt guard {(exitListenerOn ? "yes" : "no")}");
            if ((active & LockFlags.ForceWalk) != 0) parts.Add("force walk");
            chat.Print("[Lock] ENGAGED: " + string.Join("; ", parts) + ".");
        }

        private static string YesNo(object? hook) => hook != null ? "yes" : "no";

        private void SetHook<T>(Hook<T>? h, bool on) where T : Delegate
        {
            if (h == null) return;
            try
            {
                if (on && !h.IsEnabled) h.Enable();
                else if (!on && h.IsEnabled) h.Disable();
            }
            catch (Exception ex) { log.Error(ex, "[Lock] Could not switch a hook"); }
        }

        private void RefreshInteractHook() => SetHook(interactHook, blockExit || debugInteract);

        private void SetExitListener(bool on)
        {
            try
            {
                if (on && !exitListenerOn)
                {
                    addonLifecycle.RegisterListener(AddonEvent.PostSetup, "SelectYesno", OnYesNoSetup);
                    exitListenerOn = true;
                }
                else if (!on && exitListenerOn)
                {
                    addonLifecycle.UnregisterListener(OnYesNoSetup);
                    exitListenerOn = false;
                }
            }
            catch (Exception ex) { log.Warning(ex, "[Lock] Prompt guard unavailable"); }
        }

        // ---------- Creating hooks (only when first needed) ----------

        private void EnsureMovementHooks()
        {
            if (movementHooksTried) return;
            movementHooksTried = true;

            pressedHook = TryHook<InputQueryDelegate>(SigPressed, PressedDetour, "IsInputIdPressed");
            downHook    = TryHook<InputQueryDelegate>(SigDown, DownDetour, "IsInputIdDown");
            heldHook    = TryHook<InputQueryDelegate>(SigHeld, HeldDetour, "IsInputIdHeld");
            unknownHook = TryHook<InputQueryDelegate>(SigUnknown, UnknownDetour, "IsInputIdUnknown");
            inputHooksOk = (pressedHook != null ? 1 : 0) + (downHook != null ? 1 : 0)
                         + (heldHook != null ? 1 : 0) + (unknownHook != null ? 1 : 0);

            mouseMoveHook = TryHook<MouseMoveDelegate>(SigMouseMove, MouseMoveDetour, "MouseMove");
            autoMoveHook  = TryHook<AutoMoveDelegate>(SigAutoMove, AutoMoveDetour, "AutoMove");

            try
            {
                padHook = hooks.HookFromAddress<PadDevice.Delegates.Update>(
                    (nint)PadDevice.StaticVirtualTablePointer->Update, PadDetour);
            }
            catch (Exception ex) { log.Warning(ex, "[Lock] Controller hook unavailable"); }
        }

        private void EnsureTeleportHook()
        {
            if (teleportHookTried) return;
            teleportHookTried = true;
            try
            {
                useActionHook = hooks.HookFromAddress<ActionManager.Delegates.UseAction>(
                    (nint)ActionManager.MemberFunctionPointers.UseAction, UseActionDetour);
            }
            catch (Exception ex) { log.Warning(ex, "[Lock] Teleport-block hook unavailable"); }
        }

        private void EnsureInteractHook()
        {
            if (interactHookTried) return;
            interactHookTried = true;
            try
            {
                interactHook = hooks.HookFromAddress<TargetSystem.Delegates.InteractWithObject>(
                    (nint)TargetSystem.MemberFunctionPointers.InteractWithObject, InteractDetour);
            }
            catch (Exception ex) { log.Warning(ex, "[Lock] Door-block hook unavailable"); }
        }

        private Hook<T>? TryHook<T>(string signature, T detour, string name) where T : Delegate
        {
            try { return hooks.HookFromSignature<T>(signature, detour); }
            catch (Exception ex)
            {
                log.Warning(ex, $"[Lock] Could not hook {name}");
                return null;
            }
        }

        // ---------- Detours (run on the game's main thread; keep them tiny and safe) ----------

        private bool IsBlockedInput(InputId id)
        {
            if (!blockMovement) return false;
            for (int i = 0; i < MovementInputs.Length; i++)
                if (MovementInputs[i] == id) return true;
            return false;
        }

        private byte PressedDetour(void* unk, InputId id) => IsBlockedInput(id) ? (byte)0 : pressedHook!.Original(unk, id);
        private byte DownDetour(void* unk, InputId id) => IsBlockedInput(id) ? (byte)0 : downHook!.Original(unk, id);
        private byte HeldDetour(void* unk, InputId id) => IsBlockedInput(id) ? (byte)0 : heldHook!.Original(unk, id);
        private byte UnknownDetour(void* unk, InputId id) => IsBlockedInput(id) ? (byte)0 : unknownHook!.Original(unk, id);

        // The controller's left stick is analog, so zero it after the game has updated the pad.
        private void PadDetour(PadDevice* pad)
        {
            padHook!.Original(pad);
            if (!blockMovement) return;
            var data = pad->GetData();
            if (data == null) return;
            data->LeftStickX = 0;
            data->LeftStickY = 0;
            data->LeftStickLeft = 0;
            data->LeftStickRight = 0;
            data->LeftStickUp = 0;
            data->LeftStickDown = 0;
        }

        // Running with left + right mouse buttons.
        private void MouseMoveDetour(MouseMoveState* thisx, float* wishH, float* wishV, float* rotateDir,
            byte* alignWithCamera, byte* autorun, byte dontRotateWithCamera)
        {
            mouseMoveHook!.Original(thisx, wishH, wishV, rotateDir, alignWithCamera, autorun, dontRotateWithCamera);
            if (!blockMovement || thisx == null) return;
            if (thisx->MouseRunning != 0)
            {
                thisx->MouseRunning = 0;
                thisx->WishdirChanged = 0;
                if (wishV != null) *wishV = 0;
            }
        }

        // Auto-run requests.
        private void AutoMoveDetour(void* unk1, nint unk2)
        {
            if (blockMovement && unk2 != 0 && *(byte*)(unk2 + 8) == 3) return;
            autoMoveHook!.Original(unk1, unk2);
        }

        private bool UseActionDetour(ActionManager* am, ActionType type, uint actionId, ulong targetId,
            uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted)
        {
            if (blockTeleport)
            {
                // Teleport (7) and Return (8) from the menu / hotbar.
                if (type == ActionType.GeneralAction && (actionId == 7 || actionId == 8)) return false;
                // The underlying Teleport / Return actions.
                if (type == ActionType.Action && (actionId == 5 || actionId == 6 || actionId == 11408)) return false;
            }
            return useActionHook!.Original(am, type, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        // Right-clicking / interacting with an object. Blocks the exit door while locked inside a house.
        private ulong InteractDetour(TargetSystem* thisPtr, GameObject* obj, bool checkLineOfSight)
        {
            try
            {
                if ((blockExit || debugInteract) && obj != null)
                {
                    string name = obj->NameString.ToString();
                    if (debugInteract) chat.Print($"[Lock Debug] Interacted with: \"{name}\"");

                    if (blockExit && IsExitName(name) && IsInsideHouse())
                    {
                        Notify("The door will not open.");
                        return 0;
                    }
                }
            }
            catch (Exception ex) { log.Error(ex, "[Lock] Interact check failed"); }

            return interactHook!.Original(thisPtr, obj, checkLineOfSight);
        }

        private static bool IsExitName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            name = name.Trim();
            foreach (var n in ExitNames)
                if (string.Equals(name, n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Safety net: if a "Leave the estate hall?" prompt still appears, answer No.
        private void OnYesNoSetup(AddonEvent type, AddonArgs args)
        {
            try
            {
                if (!blockExit || !IsInsideHouse()) return;

                var addon = (AtkUnitBase*)args.Addon.Address;
                var yesNo = (AddonSelectYesno*)addon;
                if (yesNo == null || yesNo->PromptText == null) return;

                string text = yesNo->PromptText->NodeText.ToString().Replace(" ", "");
                foreach (var p in LeavePrompts)
                {
                    if (!text.Contains(p)) continue;
                    var no = yesNo->NoButton;
                    if (no != null && no->IsEnabled) ClickButton(no, addon);
                    Notify("You cannot leave right now.");
                    return;
                }
            }
            catch (Exception ex) { log.Error(ex, "[Lock] Prompt guard failed"); }
        }

        // Presses a button inside a game window by sending it the same click event the mouse would
        // (same technique as Project GagSpeak's AtkHelper.ClickAddonButton), with null checks.
        private static void ClickButton(AtkComponentButton* button, AtkUnitBase* addon)
        {
            if (button == null || addon == null) return;
            var owner = button->AtkComponentBase.OwnerNode;
            if (owner == null) return;
            var evt = owner->AtkResNode.AtkEventManager.Event;
            if (evt == null) return;
            addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt);
        }

        private void Notify(string message)
        {
            var now = DateTime.UtcNow;
            if ((now - lastNotify).TotalSeconds < 2) return;
            lastNotify = now;
            chat.Print("[House Lock] " + message);
        }

        public void Dispose()
        {
            blockMovement = false;
            blockTeleport = false;
            blockExit = false;
            debugInteract = false;
            active = LockFlags.None;

            try { if (exitListenerOn) addonLifecycle.UnregisterListener(OnYesNoSetup); }
            catch (Exception ex) { log.Error(ex, "[Lock] Could not remove prompt guard"); }
            exitListenerOn = false;

            DisposeQuietly(pressedHook);
            DisposeQuietly(downHook);
            DisposeQuietly(heldHook);
            DisposeQuietly(unknownHook);
            DisposeQuietly(padHook);
            DisposeQuietly(mouseMoveHook);
            DisposeQuietly(autoMoveHook);
            DisposeQuietly(useActionHook);
            DisposeQuietly(interactHook);
        }

        private void DisposeQuietly<T>(Hook<T>? h) where T : Delegate
        {
            try { h?.Dispose(); }
            catch (Exception ex) { log.Error(ex, "[Lock] Could not dispose a hook"); }
        }
    }
}
