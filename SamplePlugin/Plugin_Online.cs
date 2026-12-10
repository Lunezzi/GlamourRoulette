using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace SamplePlugin
{
    /// <summary>
    /// Online features: friend pairing with an invite code, encrypted messaging through a relay,
    /// and remote requests. Every request is checked against the permissions YOU set for that friend,
    /// and still needs your own Accept click before anything happens to you.
    /// </summary>
    public sealed partial class Plugin
    {
        private RelayClient? relay;
        private IPluginLog? onlineLog;

        // topic -> which friend it belongs to (and whether it is the temporary pairing channel)
        private readonly Dictionary<string, (Guid FriendId, bool Bootstrap)> topicMap = new Dictionary<string, (Guid, bool)>();
        private readonly Dictionary<string, (string Topic, byte[] Key)> keyCache = new Dictionary<string, (string, byte[])>();
        private readonly HashSet<string> seenIds = new HashSet<string>();
        private readonly Queue<string> seenOrder = new Queue<string>();
        private DateTime nextPingUtc = DateTime.MinValue;
        private DateTime nextHelloUtc = DateTime.MinValue;

        // a House Lock request waiting for your Accept
        private bool hasPendingHouseLock = false;
        private int pendingHouseLockMinutes = 0;
        private string pendingHouseLockFrom = "";
        private DateTime pendingHouseLockAtUtc = DateTime.MinValue;

        // limits the next dare roll to the kinds the requesting friend may roll
        private List<DareType>? remoteDareTypeFilter = null;
        private int remoteDareFilterBase = 0;
        private DateTime remoteDareFilterAtUtc = DateTime.MinValue;
        private int remoteDareMaxSeconds = 0;

        private static readonly JsonSerializerOptions EnvelopeJson = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public bool IsOnline => relay != null;
        public string OnlineStatusText
        {
            get
            {
                if (relay == null) return "Offline";
                if (!relay.Connected) return string.IsNullOrEmpty(relay.LastError) ? "Connecting..." : "Connecting... (" + relay.LastError + ")";
                return "Online";
            }
        }

        // ============================================================ start / stop
        private void InitOnline(IPluginLog log)
        {
            onlineLog = log;
            if (string.IsNullOrEmpty(Config.MyPeerId))
            {
                Config.MyPeerId = Guid.NewGuid().ToString("N");
                Config.Save();
            }
            if (Config.OnlineEnabled) GoOnline();
        }

        private void DisposeOnline()
        {
            try { relay?.Dispose(); } catch { }
            relay = null;
        }

        private void GoOnline()
        {
            if (relay != null) return;
            try
            {
                relay = new RelayClient(Config.RelayServer);
                topicMap.Clear();
                foreach (var f in Config.Friends.ToList()) SubscribeFriend(f);
                nextPingUtc = DateTime.MinValue;
            }
            catch (Exception ex)
            {
                onlineLog?.Error(ex, "[Online] Could not start");
                relay = null;
            }
        }

        private void GoOffline()
        {
            DisposeOnline();
            topicMap.Clear();
        }

        // ============================================================ keys, topics, sending
        private (string Topic, byte[] Key)? KeysFor(FriendEntry f, bool bootstrap)
        {
            string b64 = bootstrap ? f.BootstrapSecretB64 : f.PairKeyB64;
            if (string.IsNullOrEmpty(b64)) return null;
            string cacheKey = f.Id + (bootstrap ? ":b:" : ":p:") + b64.GetHashCode();
            if (keyCache.TryGetValue(cacheKey, out var cached)) return cached;
            try
            {
                var secret = Convert.FromBase64String(b64);
                var result = (GgCrypto.DeriveTopic(secret), GgCrypto.DeriveKey(secret));
                keyCache[cacheKey] = result;
                return result;
            }
            catch { return null; }
        }

        private static bool IsPairingState(PairState s)
            => s == PairState.InviteWaiting || s == PairState.JoinWaiting || s == PairState.AwaitingAccept;

        private void SubscribeFriend(FriendEntry f)
        {
            if (relay == null) return;
            bool bootstrap = IsPairingState(f.State);
            if (!bootstrap && f.State != PairState.Paired) return;
            var keys = KeysFor(f, bootstrap);
            if (keys == null) return;
            topicMap[keys.Value.Topic] = (f.Id, bootstrap);
            relay.Subscribe(keys.Value.Topic, bootstrap ? "1h" : "30m");
        }

        private void UnsubscribeFriend(FriendEntry f)
        {
            foreach (var kv in topicMap.Where(kv => kv.Value.FriendId == f.Id).ToList())
            {
                relay?.Unsubscribe(kv.Key);
                topicMap.Remove(kv.Key);
            }
        }

        private void SendTo(FriendEntry f, bool bootstrap, Envelope env)
        {
            if (relay == null) return;
            var keys = KeysFor(f, bootstrap);
            if (keys == null) return;
            env.Id = Guid.NewGuid().ToString("N");
            env.Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            env.From = Config.MyPeerId;
            env.Name = Config.MyDisplayName ?? "";
            string cipher = GgCrypto.Encrypt(keys.Value.Key, keys.Value.Topic, JsonSerializer.Serialize(env, EnvelopeJson));
            relay.Publish(keys.Value.Topic, cipher);
        }

        private void SendPing(FriendEntry f)
        {
            if (f.State != PairState.Paired) return;
            SendTo(f, false, new Envelope { T = "ping", Perms = f.Permissions });
        }

        private static string CleanName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var chars = name.Where(c => !char.IsControl(c)).Take(24).ToArray();
            return new string(chars).Trim();
        }

        // ============================================================ pairing actions (called from the UI)
        /// <summary>Create an invite. Returns the friend entry; its InviteCode is what you give to your friend.</summary>
        public FriendEntry StartInvite()
        {
            var secret = GgCrypto.RandomBytes(15);   // 120 bits -> a 24 character code
            var f = new FriendEntry
            {
                Name = "New friend",
                State = PairState.InviteWaiting,
                BootstrapSecretB64 = Convert.ToBase64String(secret),
                InviteCode = Base32.Group(Base32.Encode(secret)),
                PairingStartedUtc = DateTime.UtcNow,
            };
            Config.Friends.Add(f);
            Config.Save();
            if (!Config.OnlineEnabled) { Config.OnlineEnabled = true; Config.Save(); }
            GoOnline();
            SubscribeFriend(f);
            return f;
        }

        /// <summary>Join with a code your friend gave you. Returns an error text, or null on success.</summary>
        public string? StartJoin(string code)
        {
            if (!Base32.TryDecode(code, out var secret) || secret.Length != 15)
                return "That code does not look right. It has 24 letters and numbers.";
            if (Config.Friends.Any(x => IsPairingState(x.State) && x.BootstrapSecretB64 == Convert.ToBase64String(secret)))
                return "You are already using that code.";

            var f = new FriendEntry
            {
                Name = "New friend",
                State = PairState.JoinWaiting,
                BootstrapSecretB64 = Convert.ToBase64String(secret),
                PairingStartedUtc = DateTime.UtcNow,
            };
            Config.Friends.Add(f);
            Config.Save();
            if (!Config.OnlineEnabled) { Config.OnlineEnabled = true; Config.Save(); }
            GoOnline();
            SubscribeFriend(f);
            SendTo(f, true, new Envelope { T = "hello" });
            return null;
        }

        public void AcceptPairing(FriendEntry f)
        {
            if (f.State != PairState.AwaitingAccept) return;
            var pairKey = GgCrypto.RandomBytes(32);
            string pairKeyB64 = Convert.ToBase64String(pairKey);

            // Tell the other side the new long-term key (encrypted with the one-time code), then switch to it.
            SendTo(f, true, new Envelope { T = "welcome", Key = pairKeyB64 });
            UnsubscribeFriend(f);

            f.PeerId = f.PendingPeerId;
            if (!string.IsNullOrWhiteSpace(f.PendingPeerName)) f.Name = f.PendingPeerName;
            f.PairKeyB64 = pairKeyB64;
            f.BootstrapSecretB64 = "";
            f.InviteCode = "";
            f.State = PairState.Paired;
            Config.Save();

            SubscribeFriend(f);
            SendPing(f);
            ChatGui.Print($"[Glamour Online] You are now paired with {f.Name}.");
        }

        public void DeclinePairing(FriendEntry f)
        {
            if (f.State == PairState.AwaitingAccept) SendTo(f, true, new Envelope { T = "decline" });
            RemoveFriend(f, false);
        }

        public void RemoveFriend(FriendEntry f, bool notify = true)
        {
            if (notify && f.State == PairState.Paired) SendTo(f, false, new Envelope { T = "unpair" });
            UnsubscribeFriend(f);
            Config.Friends.Remove(f);
            Config.Save();
        }

        // ============================================================ sending requests (you -> friend)
        public void SendRequest(FriendEntry f, RemoteAction action, DareDifficulty difficulty, int minutes)
        {
            if (f.State != PairState.Paired || relay == null) return;
            SendTo(f, false, new Envelope { T = "request", Action = action.ToString(), Diff = difficulty.ToString(), Minutes = minutes });
            f.LastResult = "Request sent. Waiting for an answer...";
            f.LastResultOk = true;
            f.LastResultAtUtc = DateTime.UtcNow;
        }

        // ============================================================ per-frame work
        private bool BusyForRemote()
            => isSpinning || isRevealing || isLocked || Config.IsDareActive || Config.DarePreparationActive
               || isSpinningDare || hasPendingCoopRequest || hasPendingDareRequest || hasPendingHouseLock;

        private void TickOnline()
        {
            // The dare-type limit from a friend's request is dropped if you declined it, or after 15 minutes.
            if (remoteDareTypeFilter != null)
            {
                bool declined = !hasPendingDareRequest && Config.StatDareCoopAccepted == remoteDareFilterBase
                                && (DateTime.UtcNow - remoteDareFilterAtUtc).TotalSeconds > 3;
                if (declined || (DateTime.UtcNow - remoteDareFilterAtUtc).TotalMinutes > 15) remoteDareTypeFilter = null;
            }

            if (relay == null) return;

            int handled = 0;
            while (handled++ < 20 && relay.TryDequeue(out var msg))
            {
                if (msg == null) break;
                try { HandleRelayMessage(msg); }
                catch (Exception ex) { onlineLog?.Error(ex, "[Online] Could not handle a message"); }
            }

            var now = DateTime.UtcNow;

            if (now >= nextHelloUtc)
            {
                nextHelloUtc = now.AddSeconds(20);
                foreach (var f in Config.Friends.ToList())
                {
                    // An invite that nobody used (or accepted) within 30 minutes is removed.
                    if ((f.State == PairState.InviteWaiting || f.State == PairState.AwaitingAccept)
                        && (now - f.PairingStartedUtc).TotalMinutes > 30)
                    {
                        ChatGui.Print("[Glamour Online] An invite code expired unused.");
                        RemoveFriend(f, false);
                        continue;
                    }

                    if (f.State == PairState.JoinWaiting)
                    {
                        if ((now - f.PairingStartedUtc).TotalMinutes > 15)
                        {
                            ChatGui.Print("[Glamour Online] The invite code was not accepted in time. Ask for a new one.");
                            RemoveFriend(f, false);
                        }
                        else SendTo(f, true, new Envelope { T = "hello" });
                    }
                }
            }

            if (now >= nextPingUtc)
            {
                nextPingUtc = now.AddMinutes(10);
                foreach (var f in Config.Friends.Where(x => x.State == PairState.Paired).ToList()) SendPing(f);
            }
        }

        // ============================================================ receiving
        private void HandleRelayMessage(RelayMessage msg)
        {
            if (!topicMap.TryGetValue(msg.Topic, out var entry)) return;
            var f = Config.Friends.FirstOrDefault(x => x.Id == entry.FriendId);
            if (f == null) return;

            var keys = KeysFor(f, entry.Bootstrap);
            if (keys == null) return;
            if (!GgCrypto.TryDecrypt(keys.Value.Key, keys.Value.Topic, msg.Body, out var json)) return;   // not for us / tampered

            Envelope? env;
            try { env = JsonSerializer.Deserialize<Envelope>(json, EnvelopeJson); }
            catch { return; }
            if (env == null || string.IsNullOrEmpty(env.Id) || string.IsNullOrEmpty(env.T)) return;
            if (env.From == Config.MyPeerId) return;                       // our own message coming back
            if (!seenIds.Add(env.Id)) return;                              // already handled
            seenOrder.Enqueue(env.Id);
            while (seenOrder.Count > 600) seenIds.Remove(seenOrder.Dequeue());

            long age = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - env.Ts);
            if (age > 24 * 3600) return;

            if (entry.Bootstrap) HandlePairingMessage(f, env);
            else HandlePairedMessage(f, env, age);
        }

        private void HandlePairingMessage(FriendEntry f, Envelope env)
        {
            switch (env.T)
            {
                case "hello":
                    if (f.State == PairState.InviteWaiting)
                    {
                        f.PendingPeerId = env.From;
                        f.PendingPeerName = CleanName(env.Name);
                        f.State = PairState.AwaitingAccept;
                        Config.Save();
                        ChatGui.Print($"[Glamour Online] {(f.PendingPeerName.Length > 0 ? f.PendingPeerName : "Someone")} wants to pair with you. Open Friends to accept or decline.");
                    }
                    break;

                case "welcome":
                    if (f.State == PairState.JoinWaiting && !string.IsNullOrEmpty(env.Key))
                    {
                        try { if (Convert.FromBase64String(env.Key).Length != 32) return; } catch { return; }
                        UnsubscribeFriend(f);
                        f.PeerId = env.From;
                        string name = CleanName(env.Name);
                        if (name.Length > 0) f.Name = name;
                        f.PairKeyB64 = env.Key;
                        f.BootstrapSecretB64 = "";
                        f.State = PairState.Paired;
                        Config.Save();
                        SubscribeFriend(f);
                        SendPing(f);
                        ChatGui.Print($"[Glamour Online] You are now paired with {f.Name}.");
                    }
                    break;

                case "decline":
                    if (f.State == PairState.JoinWaiting)
                    {
                        ChatGui.Print("[Glamour Online] Your friend declined the pairing.");
                        RemoveFriend(f, false);
                    }
                    break;
            }
        }

        private void HandlePairedMessage(FriendEntry f, Envelope env, long ageSeconds)
        {
            if (f.State != PairState.Paired) return;
            f.LastSeenUtc = DateTime.UtcNow;

            switch (env.T)
            {
                case "ping":
                    if (env.Perms != null)
                    {
                        env.Perms.MaxLockMinutes = Math.Clamp(env.Perms.MaxLockMinutes, 1, 240);
                        env.Perms.AllowedDareTypes ??= new List<DareType>();
                        f.GrantedToMe = env.Perms;
                    }
                    break;

                case "request":
                    if (ageSeconds <= 120) HandleRequest(f, env);   // old requests are ignored
                    break;

                case "response":
                    f.LastResult = env.Message ?? (env.Ok ? "Delivered." : "Declined.");
                    f.LastResultOk = env.Ok;
                    f.LastResultAtUtc = DateTime.UtcNow;
                    ChatGui.Print($"[Glamour Online] {f.Name}: {f.LastResult}");
                    break;

                case "unpair":
                    ChatGui.Print($"[Glamour Online] {f.Name} has removed the pairing.");
                    RemoveFriend(f, false);
                    break;
            }
        }

        // ============================================================ a friend asks something of you
        private void SendResponse(FriendEntry f, bool ok, string message)
            => SendTo(f, false, new Envelope { T = "response", Ok = ok, Message = message });

        private void HandleRequest(FriendEntry f, Envelope env)
        {
            if (!Enum.TryParse<RemoteAction>(env.Action, out var action)) { SendResponse(f, false, "Unknown request."); return; }
            DareDifficulty diff = DareDifficulty.Medium;
            if (!string.IsNullOrEmpty(env.Diff)) Enum.TryParse(env.Diff, out diff);
            int minutes = Math.Clamp(env.Minutes, 0, 1440);

            var request = new RemoteRequest(action, diff, minutes);
            var result = RemotePolicy.Check(Config, f, request, BusyForRemote());
            if (!result.Allowed) { SendResponse(f, false, result.Reason); return; }

            switch (action)
            {
                case RemoteAction.StripRoulette:
                    if (!isGlamourerConnected) { SendResponse(f, false, "Glamourer is not available for them right now."); return; }
                    pendingRequesterName = f.Name;
                    pendingReqH = minutes / 60; pendingReqM = minutes % 60; pendingReqS = 0;
                    hasPendingCoopRequest = true;
                    break;

                case RemoteAction.DareRoulette:
                    if (!isGlamourerConnected) { SendResponse(f, false, "Glamourer is not available for them right now."); return; }
                    pendingDareRequesterName = f.Name;
                    pendingDareReqDifficulty = diff;
                    hasPendingDareRequest = true;
                    remoteDareTypeFilter = RemotePolicy.GetEffectiveDareTypes(Config, f);
                    remoteDareFilterBase = Config.StatDareCoopAccepted;
                    remoteDareFilterAtUtc = DateTime.UtcNow;
                    remoteDareMaxSeconds = f.Permissions.MaxLockMinutes * 60;
                    break;

                case RemoteAction.HouseLock:
                    pendingHouseLockFrom = f.Name;
                    pendingHouseLockMinutes = minutes;
                    pendingHouseLockAtUtc = DateTime.UtcNow;
                    hasPendingHouseLock = true;
                    break;
            }

            SendResponse(f, true, "Delivered. Waiting for them to accept.");
            ChatGui.Print($"[Glamour Online] {f.Name} sent you a {action} request.");
        }

        // ============================================================ House Lock request prompt
        private void DrawHouseLockRequestOverlay()
        {
            if (!hasPendingHouseLock) return;
            if ((DateTime.UtcNow - pendingHouseLockAtUtc).TotalMinutes > 5) { hasPendingHouseLock = false; return; }

            PushTheme();
            if (ImGui.Begin("House Lock Request", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
            {
                ImGui.TextColored(UiGold, "[ INCOMING HOUSE LOCK ]");
                ImGui.TextColored(UiAccentLt, $"{pendingHouseLockFrom} wants to lock you in your house!");
                ImGui.Separator();
                ImGui.TextColored(UiDanger, $"Length: {pendingHouseLockMinutes} minutes");
                ImGui.TextWrapped("You will not be able to leave through the door, and Teleport and Return will be disabled until the time is up (or you use the Safeword).");
                ImGui.TextColored(UiDim, "You must be standing inside your house to accept.");
                ImGui.Spacing();

                if (UiGlowButton("##acceptHL", "Accept", new Vector2(130, 36), new Vector4(0.2f, 0.6f, 0.3f, 1f)))
                {
                    hasPendingHouseLock = false;
                    StartHouseLock(pendingHouseLockMinutes);
                }
                ImGui.SameLine();
                if (UiGlowButton("##declineHL", "Decline", new Vector2(130, 36), new Vector4(0.55f, 0.2f, 0.2f, 1f)))
                    hasPendingHouseLock = false;
            }
            ImGui.End();
            PopTheme();
        }
    }
}
