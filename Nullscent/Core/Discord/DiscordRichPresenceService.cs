#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.Core.Discord
{
    public interface IRichPresenceService : IDisposable
    {
        DiscordPrivacyMode PrivacyMode { get; }
        bool IsConnected { get; }
        bool HasApplicationId { get; }
        string StatusSummary { get; }
        void Configure(DiscordPrivacyMode privacyMode, string? applicationId);
        void SetContext(RichPresenceContext context);
        void Clear();
    }

    public sealed class NullRichPresenceService : IRichPresenceService
    {
        public static readonly NullRichPresenceService Instance = new();
        public DiscordPrivacyMode PrivacyMode => DiscordPrivacyMode.Disabled;
        public bool IsConnected => false;
        public bool HasApplicationId => false;
        public string StatusSummary => "Desactivado";
        public void Configure(DiscordPrivacyMode privacyMode, string? applicationId) { }
        public void SetContext(RichPresenceContext context) { }
        public void Clear() { }
        public void Dispose() { }
    }

    /// <summary>
    /// Servicio desacoplado de Discord Rich Presence (Fase 8):
    /// - 0 IPC, 0 bloqueos y 0 serialización en el hot path de gameplay/renderizado.
    /// - Deduplicación exacta, coalescencia de ráfagas, rate limiting y reconexión con backoff exponencial.
    /// - Configurable en caliente sin reiniciar Nullscent; limpieza explícita al cerrar.
    /// </summary>
    public sealed class DiscordRichPresenceService : IRichPresenceService
    {
        /// <summary>
        /// Application ID oficial de Nullscent en Discord Developer Portal.
        /// </summary>
        public const string DefaultApplicationId = "1588772215770325126";

        private const int OpHandshake = 0;
        private const int OpFrame = 1;
        private const int OpClose = 2;

        private readonly IDiscordIpcTransport _transport;
        private readonly Func<DateTimeOffset> _clock;
        private readonly int _minPublishIntervalMs;
        private readonly int[] _reconnectBackoffMs;
        private readonly int _processId;
        private readonly DiscordAssetOptions _assetOptions;

        private readonly object _gate = new();
        private readonly AutoResetEvent _wake = new(false);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _workerTask;

        private DiscordPrivacyMode _privacyMode = DiscordPrivacyMode.Disabled;
        private string _applicationId = string.Empty;
        private RichPresenceContext? _latestContext;
        private RichPresenceActivity? _lastSentActivity;
        private bool _hasLastSent;
        private bool _clearRequested;
        private bool _configDirty;
        private bool _disposed;

        private int _sentCount;
        private int _dedupSkippedCount;
        private int _reconnectAttempts;
        private string _statusSummary = "Desactivado";

        public DiscordPrivacyMode PrivacyMode { get { lock (_gate) return _privacyMode; } }
        public bool IsConnected => _transport.IsConnected;
        public bool HasApplicationId { get { lock (_gate) return !string.IsNullOrWhiteSpace(_applicationId); } }
        public string StatusSummary { get { lock (_gate) return _statusSummary; } }
        internal int SentCount => Volatile.Read(ref _sentCount);
        internal int DedupSkippedCount => Volatile.Read(ref _dedupSkippedCount);
        internal int ReconnectAttempts => Volatile.Read(ref _reconnectAttempts);

        public DiscordRichPresenceService(
            IDiscordIpcTransport? transport = null,
            Func<DateTimeOffset>? clock = null,
            int minPublishIntervalMs = 2500,
            int[]? reconnectBackoffMs = null,
            DiscordAssetOptions? assetOptions = null)
        {
            _transport = transport ?? new NamedPipeDiscordIpcTransport();
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _minPublishIntervalMs = Math.Max(0, minPublishIntervalMs);
            _reconnectBackoffMs = reconnectBackoffMs ?? new[] { 2000, 4000, 8000, 15000, 30000 };
            _processId = Environment.ProcessId;
            _assetOptions = assetOptions ?? DiscordAssetOptions.Default;
            _workerTask = Task.Factory.StartNew(
                WorkerLoop,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        public static string ResolveApplicationId(string? settingsAppId)
        {
            if (!string.IsNullOrWhiteSpace(settingsAppId))
                return settingsAppId.Trim();
            string? env = Environment.GetEnvironmentVariable("NULLSCENT_DISCORD_APP_ID");
            if (!string.IsNullOrWhiteSpace(env))
                return env.Trim();
            return DefaultApplicationId;
        }

        public void Configure(DiscordPrivacyMode privacyMode, string? applicationId)
        {
            string resolvedId = ResolveApplicationId(applicationId);
            lock (_gate)
            {
                if (_disposed) return;
                bool changed = _privacyMode != privacyMode || !string.Equals(_applicationId, resolvedId, StringComparison.Ordinal);
                _privacyMode = privacyMode;
                _applicationId = resolvedId;
                if (!changed) return;

                _configDirty = true;
                if (privacyMode == DiscordPrivacyMode.Disabled)
                {
                    _clearRequested = true;
                    _statusSummary = "Desactivado";
                }
                else if (string.IsNullOrWhiteSpace(resolvedId))
                {
                    _clearRequested = true;
                    _statusSummary = "Sin Application ID configurado";
                }
                else
                {
                    _clearRequested = false;
                    _statusSummary = "Conectando a Discord...";
                }
            }
            _wake.Set();
        }

        /// <summary>
        /// Publica un nuevo contexto en O(1) sin I/O ni serialización en el hilo llamador.
        /// </summary>
        public void SetContext(RichPresenceContext context)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (Equals(_latestContext, context))
                    return;
                _latestContext = context;
                _clearRequested = false;
                if (_privacyMode == DiscordPrivacyMode.Disabled || string.IsNullOrWhiteSpace(_applicationId))
                    return;
            }
            _wake.Set();
        }

        public void Clear()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _clearRequested = true;
            }
            _wake.Set();
        }

        private void WorkerLoop()
        {
            var ct = _cts.Token;
            var lastSendClock = Stopwatch.StartNew();
            bool hasEverSent = false;
            int backoffStep = 0;
            DateTimeOffset nextReconnectUtc = DateTimeOffset.MinValue;
            string connectedAppId = string.Empty;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    DiscordPrivacyMode mode;
                    string appId;
                    RichPresenceContext? ctx;
                    bool clearReq;
                    bool cfgDirty;

                    lock (_gate)
                    {
                        mode = _privacyMode;
                        appId = _applicationId;
                        ctx = _latestContext;
                        clearReq = _clearRequested;
                        cfgDirty = _configDirty;
                        _configDirty = false;
                    }

                    bool active = mode != DiscordPrivacyMode.Disabled && !string.IsNullOrWhiteSpace(appId);

                    if (!active)
                    {
                        if (_transport.IsConnected)
                        {
                            TrySendActivityPayload(null, ct);
                            TrySendClose(ct);
                            _transport.Disconnect();
                        }
                        _hasLastSent = false;
                        _lastSentActivity = null;
                        backoffStep = 0;
                        connectedAppId = string.Empty;
                        WaitForWake(500, ct);
                        continue;
                    }

                    // Si cambió el Application ID, reconectar con handshake limpio
                    if (_transport.IsConnected && !string.Equals(connectedAppId, appId, StringComparison.Ordinal))
                    {
                        TrySendClose(ct);
                        _transport.Disconnect();
                        _hasLastSent = false;
                    }

                    // Conexión / reconexión con backoff exponencial
                    if (!_transport.IsConnected)
                    {
                        var now = _clock();
                        if (now < nextReconnectUtc)
                        {
                            int waitMs = (int)Math.Clamp((nextReconnectUtc - now).TotalMilliseconds, 50, 500);
                            WaitForWake(waitMs, ct);
                            continue;
                        }

                        Interlocked.Increment(ref _reconnectAttempts);
                        if (_transport.TryConnect(ct) && PerformHandshake(appId, ct))
                        {
                            connectedAppId = appId;
                            backoffStep = 0;
                            _hasLastSent = false;
                            SetStatus("Conectado a Discord");
                        }
                        else
                        {
                            _transport.Disconnect();
                            int delay = _reconnectBackoffMs[Math.Min(backoffStep, _reconnectBackoffMs.Length - 1)];
                            backoffStep++;
                            nextReconnectUtc = _clock().AddMilliseconds(delay);
                            SetStatus("Discord no detectado (reintentando)");
                            WaitForWake(Math.Min(delay, 500), ct);
                            continue;
                        }
                    }

                    // Si recién se configuró sin contexto inicial y no hay limpieza explícita pendiente,
                    // esperar a que el cliente publique un contexto real en lugar de emitir SET_ACTIVITY(null)
                    // y consumir innecesariamente la ventana de rate-limit.
                    if (!clearReq && ctx == null && !_hasLastSent)
                    {
                        WaitForWake(400, ct);
                        continue;
                    }

                    // Formatear actividad objetivo
                    RichPresenceActivity? target = clearReq || ctx == null
                        ? null
                        : RichPresenceActivityFormatter.Format(ctx, mode, _clock(), _assetOptions);

                    // Deduplicación exacta
                    if (_hasLastSent && Equals(_lastSentActivity, target) && !cfgDirty)
                    {
                        if (ctx != null)
                            Interlocked.Increment(ref _dedupSkippedCount);
                        WaitForWake(400, ct);
                        continue;
                    }

                    // Rate limiting y coalescencia de ráfagas rápidas
                    if (hasEverSent && _minPublishIntervalMs > 0)
                    {
                        double elapsed = lastSendClock.Elapsed.TotalMilliseconds;
                        if (elapsed < _minPublishIntervalMs)
                        {
                            int remaining = (int)Math.Ceiling(_minPublishIntervalMs - elapsed);
                            WaitForWake(Math.Min(remaining, 250), ct);
                            continue;
                        }
                    }

                    if (TrySendActivityPayload(target, ct))
                    {
                        _lastSentActivity = target;
                        _hasLastSent = true;
                        hasEverSent = true;
                        lastSendClock.Restart();
                        Interlocked.Increment(ref _sentCount);
                        if (clearReq)
                        {
                            lock (_gate) _clearRequested = false;
                        }
                    }
                    else
                    {
                        _transport.Disconnect();
                        _hasLastSent = false;
                        int delay = _reconnectBackoffMs[Math.Min(backoffStep, _reconnectBackoffMs.Length - 1)];
                        backoffStep++;
                        nextReconnectUtc = _clock().AddMilliseconds(delay);
                        SetStatus("Desconectado de Discord (reintentando)");
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    _transport.Disconnect();
                    _hasLastSent = false;
                    WaitForWake(500, ct);
                }
            }

            // Limpieza explícita de presencia al cerrar Nullscent
            try
            {
                if (_transport.IsConnected)
                {
                    TrySendActivityPayload(null, CancellationToken.None);
                    TrySendClose(CancellationToken.None);
                    _transport.Disconnect();
                }
            }
            catch { }
        }

        private bool PerformHandshake(string appId, CancellationToken ct)
        {
            string handshake = JsonSerializer.Serialize(new { v = 1, client_id = appId });
            if (!_transport.TrySendFrame(OpHandshake, handshake, ct))
                return false;
            return _transport.TryReadFrame(800, out var response, ct) && response.Opcode == OpFrame;
        }

        private bool TrySendActivityPayload(RichPresenceActivity? activity, CancellationToken ct)
        {
            object? activityObj = null;
            if (activity != null)
            {
                var dict = new Dictionary<string, object>
                {
                    ["details"] = activity.Details,
                    ["state"] = activity.State
                };
                var assets = BuildAssetsDictionary(activity);
                if (assets != null)
                    dict["assets"] = assets;

                if (activity.StartTimestampUnix.HasValue || activity.EndTimestampUnix.HasValue)
                {
                    var ts = new Dictionary<string, long>();
                    if (activity.StartTimestampUnix.HasValue) ts["start"] = activity.StartTimestampUnix.Value;
                    if (activity.EndTimestampUnix.HasValue) ts["end"] = activity.EndTimestampUnix.Value;
                    dict["timestamps"] = ts;
                }
                activityObj = dict;
            }

            string payload = JsonSerializer.Serialize(new
            {
                cmd = "SET_ACTIVITY",
                args = new { pid = _processId, activity = activityObj },
                nonce = Guid.NewGuid().ToString("N")
            });

            if (!_transport.TrySendFrame(OpFrame, payload, ct))
                return false;

            // Drenar respuesta sin bloquear si Discord no responde inmediatamente
            _transport.TryReadFrame(150, out _, ct);
            return true;
        }

        private static Dictionary<string, string>? BuildAssetsDictionary(RichPresenceActivity a)
        {
            Dictionary<string, string>? assets = null;
            if (!string.IsNullOrWhiteSpace(a.LargeImageKey))
            {
                assets ??= new Dictionary<string, string>();
                assets["large_image"] = a.LargeImageKey;
                if (!string.IsNullOrWhiteSpace(a.LargeImageText))
                    assets["large_text"] = a.LargeImageText;
            }
            if (!string.IsNullOrWhiteSpace(a.SmallImageKey))
            {
                assets ??= new Dictionary<string, string>();
                assets["small_image"] = a.SmallImageKey;
                if (!string.IsNullOrWhiteSpace(a.SmallImageText))
                    assets["small_text"] = a.SmallImageText;
            }
            return assets;
        }

        private void TrySendClose(CancellationToken ct)
        {
            try { _transport.TrySendFrame(OpClose, "{}", ct); } catch { }
        }

        private void SetStatus(string status)
        {
            lock (_gate) _statusSummary = status;
        }

        private void WaitForWake(int timeoutMs, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return;
            int idx = WaitHandle.WaitAny(new[] { _wake, ct.WaitHandle }, Math.Max(10, timeoutMs));
            _ = idx;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            try { _cts.Cancel(); } catch { }
            _wake.Set();
            try { _workerTask.Wait(1500); } catch { }
            _transport.Dispose();
            _wake.Dispose();
            _cts.Dispose();
        }
    }
}
