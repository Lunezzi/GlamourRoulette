using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SamplePlugin
{
    /// <summary>Crockford base32, used for the friend invite codes (easy to read out loud, no confusing letters).</summary>
    public static class Base32
    {
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        public static string Encode(byte[] data)
        {
            var sb = new StringBuilder();
            int buffer = 0, bits = 0;
            foreach (byte b in data)
            {
                buffer = (buffer << 8) | b;
                bits += 8;
                while (bits >= 5)
                {
                    sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                    bits -= 5;
                }
                buffer &= (1 << bits) - 1;
            }
            if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
            return sb.ToString();
        }

        public static bool TryDecode(string text, out byte[] data)
        {
            data = Array.Empty<byte>();
            var bytes = new List<byte>();
            int buffer = 0, bits = 0;
            foreach (char raw in text)
            {
                char c = char.ToUpperInvariant(raw);
                if (c == '-' || c == ' ') continue;
                if (c == 'O') c = '0';
                else if (c == 'I' || c == 'L') c = '1';
                int v = Alphabet.IndexOf(c);
                if (v < 0) return false;
                buffer = (buffer << 5) | v;
                bits += 5;
                if (bits >= 8)
                {
                    bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                    bits -= 8;
                    buffer &= (1 << bits) - 1;
                }
            }
            data = bytes.ToArray();
            return true;
        }

        /// <summary>Formats a code as XXXX-XXXX-XXXX-XXXX-XXXX-XXXX.</summary>
        public static string Group(string code, int size = 4)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < code.Length; i++)
            {
                if (i > 0 && i % size == 0) sb.Append('-');
                sb.Append(code[i]);
            }
            return sb.ToString();
        }
    }

    /// <summary>Key derivation and authenticated encryption (AES-256-GCM).</summary>
    public static class GgCrypto
    {
        private static readonly byte[] TopicInfo = Encoding.ASCII.GetBytes("glamourgames-topic-v1");
        private static readonly byte[] KeyInfo = Encoding.ASCII.GetBytes("glamourgames-key-v1");

        public static byte[] RandomBytes(int count) => RandomNumberGenerator.GetBytes(count);

        /// <summary>A private channel name derived from the secret. Nobody can guess it without the secret.</summary>
        public static string DeriveTopic(byte[] secret)
        {
            var raw = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 16, null, TopicInfo);
            return "gg-" + Convert.ToHexString(raw).ToLowerInvariant();
        }

        public static byte[] DeriveKey(byte[] secret)
            => HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, null, KeyInfo);

        /// <summary>Returns base64( nonce(12) + tag(16) + ciphertext ). The topic is bound in as associated data.</summary>
        public static string Encrypt(byte[] key, string topic, string plaintext)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var data = Encoding.UTF8.GetBytes(plaintext);
            var cipher = new byte[data.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, data, cipher, tag, Encoding.ASCII.GetBytes(topic));

            var all = new byte[12 + 16 + cipher.Length];
            Buffer.BlockCopy(nonce, 0, all, 0, 12);
            Buffer.BlockCopy(tag, 0, all, 12, 16);
            Buffer.BlockCopy(cipher, 0, all, 28, cipher.Length);
            return Convert.ToBase64String(all);
        }

        public static bool TryDecrypt(byte[] key, string topic, string payload, out string plaintext)
        {
            plaintext = "";
            try
            {
                var all = Convert.FromBase64String(payload);
                if (all.Length < 28) return false;
                var nonce = new byte[12];
                var tag = new byte[16];
                var cipher = new byte[all.Length - 28];
                Buffer.BlockCopy(all, 0, nonce, 0, 12);
                Buffer.BlockCopy(all, 12, tag, 0, 16);
                Buffer.BlockCopy(all, 28, cipher, 0, cipher.Length);
                var data = new byte[cipher.Length];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, data, Encoding.ASCII.GetBytes(topic));
                plaintext = Encoding.UTF8.GetString(data);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>One message. Short property names keep the encrypted message small.</summary>
    public sealed class Envelope
    {
        [JsonPropertyName("t")] public string T { get; set; } = "";          // message type
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("ts")] public long Ts { get; set; }                // unix seconds
        [JsonPropertyName("from")] public string From { get; set; } = "";    // sender's anonymous id
        [JsonPropertyName("name")] public string Name { get; set; } = "";    // sender's display name
        [JsonPropertyName("key")] public string? Key { get; set; }           // pair key (welcome only)
        [JsonPropertyName("action")] public string? Action { get; set; }
        [JsonPropertyName("diff")] public string? Diff { get; set; }
        [JsonPropertyName("min")] public int Minutes { get; set; }
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("msg")] public string? Message { get; set; }
        [JsonPropertyName("perms")] public FriendPermissions? Perms { get; set; }
        [JsonPropertyName("dareid")] public int? DareId { get; set; }       // SendDare: which dare
    }

    public sealed class RelayMessage
    {
        public string Topic { get; }
        public string Id { get; }
        public string Body { get; }
        public RelayMessage(string topic, string id, string body) { Topic = topic; Id = id; Body = body; }
    }

    /// <summary>
    /// Talks to an ntfy-compatible relay (default https://ntfy.sh): publish = HTTP POST, subscribe = a long-running
    /// HTTP stream. Everything sent through it is already encrypted by GgCrypto, so the relay only sees scrambled text.
    /// All network work happens on background threads; received messages wait in a queue for the game thread.
    /// </summary>
    public sealed class RelayClient : IDisposable
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        private readonly string server;
        private readonly ConcurrentQueue<RelayMessage> inbox = new ConcurrentQueue<RelayMessage>();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> subscriptions = new ConcurrentDictionary<string, CancellationTokenSource>();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();

        public volatile string LastError = "";
        public volatile bool Connected = false;
        public int SubscriptionCount => subscriptions.Count;

        public RelayClient(string serverUrl)
        {
            server = (string.IsNullOrWhiteSpace(serverUrl) ? "https://ntfy.sh" : serverUrl.Trim()).TrimEnd('/');
        }

        public bool TryDequeue(out RelayMessage? message) => inbox.TryDequeue(out message);

        /// <summary>Start listening to a channel. since = "10m", "1h", "all" or a message id.</summary>
        public void Subscribe(string topic, string since)
        {
            if (subscriptions.ContainsKey(topic)) return;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            if (!subscriptions.TryAdd(topic, cts)) { cts.Dispose(); return; }
            _ = Task.Run(() => ListenAsync(topic, since, cts.Token));
        }

        public void Unsubscribe(string topic)
        {
            if (subscriptions.TryRemove(topic, out var cts))
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }

        public void Publish(string topic, string body)
        {
            _ = Task.Run(async () =>
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        using var content = new StringContent(body, Encoding.UTF8, "text/plain");
                        using var response = await Http.PostAsync($"{server}/{topic}", content, timeout.Token).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode) { LastError = ""; return; }
                        LastError = $"Relay answered {(int)response.StatusCode}";
                    }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
                    catch (Exception ex) { LastError = ex.Message; }

                    try { await Task.Delay(1500 * (attempt + 1), lifetime.Token).ConfigureAwait(false); }
                    catch { return; }
                }
            });
        }

        private async Task ListenAsync(string topic, string since, CancellationToken ct)
        {
            int delayMs = 2000;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"{server}/{topic}/json?since={Uri.EscapeDataString(since)}");
                    using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    Connected = true;
                    LastError = "";
                    delayMs = 2000;

                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                        if (line == null) break;                 // stream closed: reconnect
                        if (line.Length == 0) continue;

                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var root = doc.RootElement;
                            if (!root.TryGetProperty("event", out var ev) || ev.GetString() != "message") continue;
                            string id = root.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                            string message = root.TryGetProperty("message", out var msgEl) ? (msgEl.GetString() ?? "") : "";
                            if (id.Length > 0) since = id;       // continue after this message when reconnecting
                            if (message.Length > 0) inbox.Enqueue(new RelayMessage(topic, id, message));
                        }
                        catch (JsonException) { /* ignore a malformed line */ }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { LastError = ex.Message; }

                Connected = false;
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
                catch { break; }
                delayMs = Math.Min(delayMs * 2, 60000);
            }
        }

        public void Dispose()
        {
            try { lifetime.Cancel(); } catch { }
            foreach (var kv in subscriptions)
            {
                try { kv.Value.Cancel(); } catch { }
            }
            subscriptions.Clear();
            Connected = false;
        }
    }
}
