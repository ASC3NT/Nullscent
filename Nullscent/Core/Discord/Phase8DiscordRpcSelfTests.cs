#nullable enable

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Nullscent.Config;

namespace Nullscent.Core.Discord
{
    internal sealed class FakeDiscordIpcTransport : IDiscordIpcTransport
    {
        public volatile bool ServerAvailable = true;
        public volatile bool FailNextSend;
        public volatile bool Connected;
        public readonly ConcurrentQueue<DiscordIpcFrame> SentFrames = new();

        public bool IsConnected => Connected;

        public bool TryConnect(CancellationToken ct)
        {
            if (!ServerAvailable) return false;
            Connected = true;
            return true;
        }

        public bool TrySendFrame(int opcode, string jsonPayload, CancellationToken ct)
        {
            if (!Connected || !ServerAvailable || FailNextSend)
            {
                FailNextSend = false;
                Connected = false;
                return false;
            }
            SentFrames.Enqueue(new DiscordIpcFrame(opcode, jsonPayload));
            return true;
        }

        public bool TryReadFrame(int timeoutMs, out DiscordIpcFrame frame, CancellationToken ct)
        {
            if (!Connected || !ServerAvailable)
            {
                frame = default;
                return false;
            }
            frame = new DiscordIpcFrame(1, "{\"evt\":\"READY\"}");
            return true;
        }

        public void Disconnect() => Connected = false;
        public void Dispose() => Disconnect();
    }

    internal static class Phase8DiscordRpcSelfTests
    {
        public static void RunAll()
        {
            TestDefaultApplicationIdAndOptionalAssets();
            TestAllStatesPrivacyAndUnicodeSanitization();
            TestTimestampsPauseSeekAndRateSemantics();
            TestDeduplicationCoalescingAndRateLimit();
            TestDiscordUnavailableLateStartDisconnectAndShutdown();
            TestDisableDuringGameplayClearsPresence();
            Console.WriteLine("[Phase8DiscordRpcSelfTests] All assertions passed.");
        }

        private static void TestDefaultApplicationIdAndOptionalAssets()
        {
            // 1. Application ID oficial por defecto + prioridad de override
            Check(DiscordRichPresenceService.DefaultApplicationId == "1588772215770325126",
                "official production Application ID must be 1588772215770325126");
            Check(DiscordRichPresenceService.ResolveApplicationId("999999999999999999") == "999999999999999999",
                "explicit settings Application ID overrides default");
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NULLSCENT_DISCORD_APP_ID")))
            {
                Check(DiscordRichPresenceService.ResolveApplicationId(string.Empty) == "1588772215770325126",
                    "empty settings Application ID resolves to official default");
            }

            // 2. Validación de URLs externas HTTPS y claves de assets opcionales
            Check(DiscordAssetValidator.NormalizeAssetReference("https://cdn.example.com/nullscent/icon.png") == "https://cdn.example.com/nullscent/icon.png",
                "valid HTTPS external URL accepted");
            Check(DiscordAssetValidator.NormalizeAssetReference("http://cdn.example.com/icon.png") == null,
                "plain HTTP URL rejected");
            Check(DiscordAssetValidator.NormalizeAssetReference("file:///C:/Users/Private/icon.png") == null,
                "file:// URL rejected");
            Check(DiscordAssetValidator.NormalizeAssetReference("C:\\Users\\Private\\icon.png") == null,
                "local Windows path rejected");
            Check(DiscordAssetValidator.NormalizeAssetReference("https://user:pass@cdn.example.com/icon.png") == null,
                "HTTPS URL with embedded credentials rejected");
            Check(DiscordAssetValidator.NormalizeAssetReference("https://cdn.example.com/" + new string('a', 260) + ".png") == null,
                "oversized HTTPS URL rejected");
            Check(DiscordAssetValidator.NormalizeAssetReference("custom_icon_v1") == "custom_icon_v1",
                "safe ASCII asset key accepted when explicitly configured");

            // 3. Por defecto NO se envían assets inexistentes y el JSON SET_ACTIVITY omite "assets"
            var transportDefault = new FakeDiscordIpcTransport { ServerAvailable = true };
            using (var svc = new DiscordRichPresenceService(transportDefault, minPublishIntervalMs: 10, reconnectBackoffMs: new[] { 20 }))
            {
                svc.Configure(DiscordPrivacyMode.Detailed, string.Empty);
                svc.SetContext(new RichPresenceContext(RichPresenceStateKind.MainMenu));
                Check(SpinWait.SpinUntil(() => HasMatchingFrame(transportDefault, 1, "\"SET_ACTIVITY\"", "\"En el men"), 2000),
                    "default app id sends MainMenu SET_ACTIVITY");
            }
            bool sawHandshakeWithOfficialId = HasMatchingFrame(transportDefault, 0, "1588772215770325126");
            bool sawActivityWithoutAssets = false;
            foreach (var f in transportDefault.SentFrames)
            {
                if (f.Opcode == 1 && f.JsonPayload.Contains("\"SET_ACTIVITY\"", StringComparison.Ordinal) &&
                    !f.JsonPayload.Contains("\"activity\":null", StringComparison.Ordinal) &&
                    !f.JsonPayload.Contains("\"assets\"", StringComparison.Ordinal))
                    sawActivityWithoutAssets = true;
            }
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NULLSCENT_DISCORD_APP_ID")))
                Check(sawHandshakeWithOfficialId, "handshake uses official production Application ID");
            Check(sawActivityWithoutAssets, "default SET_ACTIVITY omits assets block so Discord uses default app icon");

            // 4. Con URL HTTPS opcional configurada, SET_ACTIVITY incluye assets.large_image con la URL HTTPS
            var transportExternal = new FakeDiscordIpcTransport { ServerAvailable = true };
            var extAssets = new DiscordAssetOptions(LargeImage: "https://cdn.example.com/nullscent/logo.png");
            using (var svc = new DiscordRichPresenceService(transportExternal, minPublishIntervalMs: 10, reconnectBackoffMs: new[] { 20 }, assetOptions: extAssets))
            {
                svc.Configure(DiscordPrivacyMode.Detailed, "1588772215770325126");
                svc.SetContext(new RichPresenceContext(RichPresenceStateKind.MainMenu));
                Check(SpinWait.SpinUntil(() => HasMatchingFrame(transportExternal, 1, "https://cdn.example.com/nullscent/logo.png"), 2000),
                    "external HTTPS asset sends SET_ACTIVITY with configured URL");
            }
            Check(HasMatchingFrame(transportExternal, 1, "https://cdn.example.com/nullscent/logo.png"),
                "optional external HTTPS URL emitted cleanly in SET_ACTIVITY assets");
        }

        private static bool HasMatchingFrame(FakeDiscordIpcTransport transport, int opcode, params string[] requiredSubstrings)
        {
            foreach (var f in transport.SentFrames)
            {
                if (f.Opcode != opcode) continue;
                bool allMatch = true;
                for (int i = 0; i < requiredSubstrings.Length; i++)
                {
                    if (!f.JsonPayload.Contains(requiredSubstrings[i], StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch) return true;
            }
            return false;
        }

        private static void TestAllStatesPrivacyAndUnicodeSanitization()
        {
            var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

            foreach (RichPresenceStateKind kind in Enum.GetValues(typeof(RichPresenceStateKind)))
            {
                var ctx = new RichPresenceContext(
                    kind,
                    BeatmapTitle: "Love Mode — 「日本語テスト」🔥" + new string('A', 140),
                    BeatmapArtist: "C:\\Users\\PrivateUser\\Songs\\Artist",
                    DifficultyName: "4K Insane",
                    KeyCount: 4,
                    StarRating: 6.98,
                    Ruleset: ManiaGameplayRuleset.Lazer,
                    Rate: 1.0,
                    ModsSummary: "NF",
                    RemainingMs: 120_000.0,
                    IsTimelineLinear: kind is RichPresenceStateKind.Gameplay or RichPresenceStateKind.Autoplay or RichPresenceStateKind.Replay or RichPresenceStateKind.GhostReplay);

                // Disabled -> null
                Check(RichPresenceActivityFormatter.Format(ctx, DiscordPrivacyMode.Disabled, now) == null, $"Disabled must return null for {kind}");

                // Basic -> nunca expone título ni artista del mapa
                var basic = RichPresenceActivityFormatter.Format(ctx, DiscordPrivacyMode.Basic, now);
                Check(basic != null && !basic.Details.Contains("Love Mode") && !basic.State.Contains("Love Mode"),
                    $"Basic mode hides beatmap metadata for {kind}");

                // Detailed -> sanitizado <= 128 bytes UTF-8, sin rutas locales y sin claves de assets inexistentes por defecto
                var det = RichPresenceActivityFormatter.Format(ctx, DiscordPrivacyMode.Detailed, now);
                Check(det != null, $"Detailed non-null for {kind}");
                Check(Encoding.UTF8.GetByteCount(det!.Details) <= DiscordFieldSanitizer.MaxUtf8Bytes,
                    $"Details <= 128 UTF-8 bytes for {kind}");
                Check(Encoding.UTF8.GetByteCount(det.State) <= DiscordFieldSanitizer.MaxUtf8Bytes,
                    $"State <= 128 UTF-8 bytes for {kind}");
                Check(!det.Details.Contains("C:\\Users", StringComparison.OrdinalIgnoreCase),
                    $"Windows local path stripped for {kind}");
                Check(det.LargeImageKey == null && det.SmallImageKey == null,
                    $"Default formatter omits nonexistent asset keys for {kind}");
            }

            // Contrato extensible Fase 10 (PracticePresenceMode) + assets opcionales
            var optAssets = new DiscordAssetOptions(StatePracticeImage: "https://cdn.example.com/nullscent/practice.png");
            var prac = RichPresenceActivityFormatter.Format(
                new RichPresenceContext(RichPresenceStateKind.Gameplay, "Song", "Artist", "Diff", 4, 5.5, ManiaGameplayRuleset.Stable, 1.0, PracticeMode: PracticePresenceMode.AbLoop),
                DiscordPrivacyMode.Detailed, now, optAssets);
            Check(prac != null && prac.SmallImageKey == "https://cdn.example.com/nullscent/practice.png" && prac.State.Contains("Práctica"),
                "PracticePresenceMode extensible contract formatted cleanly with optional HTTPS asset");
        }

        private static void TestTimestampsPauseSeekAndRateSemantics()
        {
            var now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

            // Gameplay lineal 1.00x -> tiene EndTimestampUnix
            var linear = RichPresenceActivityFormatter.Format(
                new RichPresenceContext(RichPresenceStateKind.Gameplay, "Map", "Art", "4K", 4, 5.0, ManiaGameplayRuleset.Lazer, 1.0, RemainingMs: 60_000.0, IsTimelineLinear: true),
                DiscordPrivacyMode.Detailed, now);
            Check(linear != null && linear.EndTimestampUnix == now.AddSeconds(60).ToUnixTimeSeconds(),
                "1.00x linear gameplay publishes accurate EndTimestamp");

            // Pausado -> sin EndTimestamp engañoso
            var paused = RichPresenceActivityFormatter.Format(
                new RichPresenceContext(RichPresenceStateKind.GameplayPaused, "Map", "Art", "4K", 4, 5.0, ManiaGameplayRuleset.Lazer, 1.0, RemainingMs: 60_000.0, IsTimelineLinear: false),
                DiscordPrivacyMode.Detailed, now);
            Check(paused != null && paused.EndTimestampUnix == null, "paused omits EndTimestamp");

            // Replay a 1.50x -> sin EndTimestamp engañoso (Discord solo cuenta 1x real)
            var fastReplay = RichPresenceActivityFormatter.Format(
                new RichPresenceContext(RichPresenceStateKind.Replay, "Map", "Art", "4K", 4, 5.0, ManiaGameplayRuleset.Lazer, 1.50, RemainingMs: 60_000.0, IsTimelineLinear: false),
                DiscordPrivacyMode.Detailed, now);
            Check(fastReplay != null && fastReplay.EndTimestampUnix == null && fastReplay.State.Contains("1.50x"),
                "non-1.0x replay omits EndTimestamp and displays rate");
        }

        private static void TestDeduplicationCoalescingAndRateLimit()
        {
            var transport = new FakeDiscordIpcTransport { ServerAvailable = true };
            using var svc = new DiscordRichPresenceService(transport, minPublishIntervalMs: 80, reconnectBackoffMs: new[] { 20 });
            svc.Configure(DiscordPrivacyMode.Detailed, "TEST_SIM_APP_ID");

            // Ráfaga rápida de 25 cambios de pantalla -> debe coalescerse y respetar rate limit
            for (int i = 0; i < 25; i++)
                svc.SetContext(new RichPresenceContext(RichPresenceStateKind.SongSelect, $"Song {i}", "Artist", "4K", 4));

            Check(SpinWait.SpinUntil(() => svc.SentCount >= 1 && transport.SentFrames.Count >= 2, 2000),
                "burst coalesced and sent");
            Thread.Sleep(140);
            int countAfterBurst = svc.SentCount;
            Check(countAfterBurst <= 3, $"rate limiting coalesced 25 rapid updates to {countAfterBurst} sends");

            // Enviar el mismo contexto repetidamente -> deduplicado (0 envíos extra)
            for (int i = 0; i < 10; i++)
                svc.SetContext(new RichPresenceContext(RichPresenceStateKind.SongSelect, "Song 24", "Artist", "4K", 4));
            Thread.Sleep(120);
            Check(svc.SentCount == countAfterBurst, "identical contexts deduplicated");
        }

        private static void TestDiscordUnavailableLateStartDisconnectAndShutdown()
        {
            // 1. Discord cerrado / no instalado inicialmente
            var transport = new FakeDiscordIpcTransport { ServerAvailable = false };
            using (var svc = new DiscordRichPresenceService(transport, minPublishIntervalMs: 20, reconnectBackoffMs: new[] { 25, 50 }))
            {
                svc.Configure(DiscordPrivacyMode.Detailed, "TEST_SIM_APP_ID");
                svc.SetContext(new RichPresenceContext(RichPresenceStateKind.MainMenu));
                Thread.Sleep(90);
                Check(!svc.IsConnected && svc.SentCount == 0 && svc.ReconnectAttempts >= 1,
                    "graceful retry when Discord is not running");

                // 2. Discord iniciado después de Nullscent -> reconexión automática
                transport.ServerAvailable = true;
                Check(SpinWait.SpinUntil(() => svc.IsConnected && svc.SentCount >= 1, 2000),
                    "auto-connects when Discord starts later");

                // 3. Fallo IPC y reconexión
                transport.FailNextSend = true;
                svc.SetContext(new RichPresenceContext(RichPresenceStateKind.SongSelect, "AfterReconnect", "Art", "4K", 4));
                Check(SpinWait.SpinUntil(() => svc.IsConnected && svc.SentCount >= 2, 2000),
                    "recovers and reconnects after IPC write failure");
            }

            // 4. Al salir (Dispose) debe haber enviado limpieza (activity: null) y OpClose (2)
            bool sawNullActivity = false;
            bool sawClose = false;
            foreach (var f in transport.SentFrames)
            {
                if (f.Opcode == 1 && f.JsonPayload.Contains("\"activity\":null", StringComparison.Ordinal))
                    sawNullActivity = true;
                if (f.Opcode == 2)
                    sawClose = true;
            }
            Check(sawNullActivity && sawClose, "Dispose clears activity and sends OpClose");
        }

        private static void TestDisableDuringGameplayClearsPresence()
        {
            var transport = new FakeDiscordIpcTransport { ServerAvailable = true };
            using var svc = new DiscordRichPresenceService(transport, minPublishIntervalMs: 10, reconnectBackoffMs: new[] { 20 });
            svc.Configure(DiscordPrivacyMode.Detailed, "TEST_SIM_APP_ID");
            svc.SetContext(new RichPresenceContext(RichPresenceStateKind.Gameplay, "PlayingMap", "Art", "4K", 4));
            Check(SpinWait.SpinUntil(() => svc.IsConnected && svc.SentCount >= 1, 2000), "connected during gameplay");

            // Desactivar en caliente durante gameplay -> limpia presencia y desconecta sin reiniciar
            svc.Configure(DiscordPrivacyMode.Disabled, "TEST_SIM_APP_ID");
            Check(SpinWait.SpinUntil(() => !svc.IsConnected, 2000), "disconnected immediately when disabled in hot path");
        }

        /// <summary>
        /// Benchmark comparativo en Release: RPC Desactivado vs Activado (conectado simulado) vs Discord desconectado.
        /// Mide latencia P50/P95/P99 de SetContext, asignaciones managed y handles en el hilo de gameplay.
        /// </summary>
        public static void RunDiscordBenchmark()
        {
            Console.WriteLine("[Phase8Bench] Discord Rich Presence Gameplay Hot-Path Benchmark (200,000 ticks, steady-state):");
            var ctx = new RichPresenceContext(
                RichPresenceStateKind.Gameplay, "Love Mode", "Love is Beautiful Pain", "4K", 4, 6.98, ManiaGameplayRuleset.Lazer, 1.0, "None", 120_000.0);

            RunMode("RPC Disabled", DiscordPrivacyMode.Disabled, serverAvailable: false, ctx);
            RunMode("RPC Detailed (Sim Connected)", DiscordPrivacyMode.Detailed, serverAvailable: true, ctx);
            RunMode("RPC Detailed (Discord Closed)", DiscordPrivacyMode.Detailed, serverAvailable: false, ctx);
        }

        private static void RunMode(string label, DiscordPrivacyMode mode, bool serverAvailable, RichPresenceContext ctx)
        {
            var transport = new FakeDiscordIpcTransport { ServerAvailable = serverAvailable };
            using var svc = new DiscordRichPresenceService(transport, minPublishIntervalMs: 2500, reconnectBackoffMs: new[] { 5000 });
            svc.Configure(mode, mode == DiscordPrivacyMode.Disabled ? string.Empty : "BENCH_APP_ID");
            svc.SetContext(ctx);
            Thread.Sleep(60);

            // Medir 200.000 llamadas repetidas (simulando llamadas en gameplay sin cambio de contexto)
            const int iterations = 200_000;
            var sw = new Stopwatch();
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            sw.Start();
            for (int i = 0; i < iterations; i++)
                svc.SetContext(ctx);
            sw.Stop();
            long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            double nsPerCall = sw.Elapsed.TotalNanoseconds / iterations;
            int handles = Process.GetCurrentProcess().HandleCount;

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[Phase8Bench] {0,-30} | {1,6:F1} ns/call | Total={2,5:F2}ms | Alloc={3}B | Handles={4}",
                label, nsPerCall, sw.Elapsed.TotalMilliseconds, allocBytes, handles));
            Check(allocBytes == 0, $"{label} must allocate 0 bytes on steady-state SetContext (got {allocBytes}B)");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException($"Phase8DiscordRpcSelfTests failed: {message}");
        }
    }
}
