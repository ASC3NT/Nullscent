#nullable enable

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace Nullscent.Core
{
    internal readonly record struct PendingUpdateDescriptor(
        string TargetVersion,
        bool IsDowngrade,
        bool HasDeltas,
        object NativePayload);

    internal interface IUpdateBackend
    {
        bool IsInstalled { get; }
        bool IsPortable { get; }
        string CurrentVersion { get; }
        Task<PendingUpdateDescriptor?> CheckForUpdatesAsync(UpdateChannel channel, CancellationToken cancellationToken = default);
        Task DownloadUpdatesAsync(UpdateChannel channel, PendingUpdateDescriptor update, Action<int> progress, CancellationToken cancellationToken);
        void WaitExitThenApplyUpdates(UpdateChannel channel, PendingUpdateDescriptor update);
    }

    /// <summary>
    /// Adaptador ligero de IFileDownloader que enlaza un CancellationToken externo a DownloadString/DownloadBytes
    /// (usados por Velopack CheckForUpdatesAsync) para cancelar la solicitud HTTP al entrar en gameplay.
    /// </summary>
    internal sealed class CancelableHttpFileDownloader : HttpClientFileDownloader
    {
        private readonly CancellationToken _checkCancellation;

        public CancelableHttpFileDownloader(CancellationToken checkCancellation)
        {
            _checkCancellation = checkCancellation;
        }

        public override async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            _checkCancellation.ThrowIfCancellationRequested();
            using var client = CreateHttpClient(headers, timeout);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _checkCancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(_checkCancellation).ConfigureAwait(false);
        }

        public override async Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            _checkCancellation.ThrowIfCancellationRequested();
            using var client = CreateHttpClient(headers, timeout);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _checkCancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(_checkCancellation).ConfigureAwait(false);
        }
    }

    internal sealed class VelopackUpdateBackend : IUpdateBackend
    {
        private readonly string _repoUrl;

        public VelopackUpdateBackend(string repoUrl = AppBuildInfo.GitHubRepositoryUrl)
        {
            _repoUrl = repoUrl;
        }

        private Velopack.UpdateManager CreateManager(UpdateChannel channel, CancellationToken checkCancellation = default)
        {
            // Se habilita AllowVersionDowngrade=true en UpdateOptions únicamente para que CheckForUpdatesAsync
            // informe update.IsDowngrade y podamos validar compatibilidad de esquema de datos ANTES de descargar.
            IFileDownloader? downloader = checkCancellation.CanBeCanceled
                ? new CancelableHttpFileDownloader(checkCancellation)
                : null;
            var source = new GithubSource(_repoUrl, accessToken: null, prerelease: AppBuildInfo.IncludesPrereleases(channel), downloader: downloader);
            var options = new UpdateOptions
            {
                ExplicitChannel = AppBuildInfo.ChannelId(channel),
                AllowVersionDowngrade = true
            };
            return new Velopack.UpdateManager(source, options);
        }

        public bool IsInstalled
        {
            get
            {
                try { return CreateManager(UpdateChannel.Alpha).IsInstalled; }
                catch { return false; }
            }
        }

        public bool IsPortable
        {
            get
            {
                try { return CreateManager(UpdateChannel.Alpha).IsPortable; }
                catch { return true; }
            }
        }

        public string CurrentVersion
        {
            get
            {
                try { return CreateManager(UpdateChannel.Alpha).CurrentVersion?.ToString() ?? AppBuildInfo.Version; }
                catch { return AppBuildInfo.Version; }
            }
        }

        public async Task<PendingUpdateDescriptor?> CheckForUpdatesAsync(UpdateChannel channel, CancellationToken cancellationToken = default)
        {
            var manager = CreateManager(channel, cancellationToken);
            if (!manager.IsInstalled) return null;

            UpdateInfo? info = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info == null) return null;

            return new PendingUpdateDescriptor(
                info.TargetFullRelease.Version.ToString(),
                info.IsDowngrade,
                info.DeltasToTarget != null && info.DeltasToTarget.Length > 0,
                info);
        }

        public async Task DownloadUpdatesAsync(UpdateChannel channel, PendingUpdateDescriptor update,
            Action<int> progress, CancellationToken cancellationToken)
        {
            if (update.NativePayload is not UpdateInfo info)
                throw new InvalidOperationException("Payload de actualización inválido.");

            var manager = CreateManager(channel);
            await manager.DownloadUpdatesAsync(info, progress, cancellationToken).ConfigureAwait(false);
        }

        public void WaitExitThenApplyUpdates(UpdateChannel channel, PendingUpdateDescriptor update)
        {
            if (update.NativePayload is not UpdateInfo info)
                return;

            var manager = CreateManager(channel);
            manager.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: false, restart: true);
        }
    }

    internal enum UpdateServiceState
    {
        Disabled,
        Idle,
        Checking,
        Downloading,
        ReadyToRestart
    }

    /// <summary>
    /// Orquestador de actualizaciones con Velopack + GithubSource para los canales Stable, Alpha y Tester.
    /// Garantiza cero actividad de red/disco durante gameplay o preparación de mapas, cancelación inmediata
    /// de descargas al entrar en gameplay, validación de compatibilidad de datos antes de downgrades y
    /// protección contra concurrencia, descargas duplicadas y múltiples reinicios.
    /// </summary>
    internal sealed class NullscentUpdateService : IDisposable
    {
        private const double InitialCheckDelaySeconds = 8.0;
        private const double PeriodicCheckIntervalSeconds = 30.0 * 60.0;

        private readonly NullscentPaths _paths;
        private readonly IUpdateBackend _backend;
        private readonly ClientNotifications _notifications;
        private readonly Func<UpdateChannel> _getChannel;
        private readonly Func<int> _getPersistedSchemaVersion;
        private readonly Action _requestCleanExit;

        private readonly object _gate = new();
        private CancellationTokenSource? _activeCheckCts;
        private CancellationTokenSource? _activeDownloadCts;
        private PendingUpdateDescriptor? _downloadedUpdate;
        private UpdateChannel _downloadedChannel;
        private int _restartRequested;
        private int _disposed;
        private bool _gameplayBusy;
        private double _nextAutoCheckTimer = InitialCheckDelaySeconds;

        public UpdateServiceState State { get; private set; }
        public bool IsEnabled { get; }
        public string? PendingVersion => _downloadedUpdate?.TargetVersion;

        internal NullscentUpdateService(
            NullscentPaths paths,
            IUpdateBackend backend,
            ClientNotifications notifications,
            Func<UpdateChannel> getChannel,
            Func<int> getPersistedSchemaVersion,
            Action requestCleanExit)
        {
            _paths = paths;
            _backend = backend;
            _notifications = notifications;
            _getChannel = getChannel;
            _getPersistedSchemaVersion = getPersistedSchemaVersion;
            _requestCleanExit = requestCleanExit;

            // Modo Portable y builds no instaladas por Velopack quedan libres de actualizaciones automáticas.
            IsEnabled = paths.Mode != NullscentRuntimeMode.Portable
                && paths.Mode != NullscentRuntimeMode.Custom
                && backend.IsInstalled
                && !backend.IsPortable;

            State = IsEnabled ? UpdateServiceState.Idle : UpdateServiceState.Disabled;
            ClientNotifications.ActiveDiagnosticChannel = getChannel();
        }

        public string StatusSummary
        {
            get
            {
                if (!IsEnabled)
                    return _paths.Mode == NullscentRuntimeMode.Portable ? "Modo portable" : "Sin instalador";

                return State switch
                {
                    UpdateServiceState.Checking => "Comprobando…",
                    UpdateServiceState.Downloading => "Descargando…",
                    UpdateServiceState.ReadyToRestart => $"Lista v{PendingVersion}",
                    _ => "Buscar ahora"
                };
            }
        }

        /// <summary>
        /// Informa si el cliente está en gameplay o preparando un mapa.
        /// Al entrar en gameplay/preparación, cancela de inmediato cualquier descarga en curso.
        /// </summary>
        public void SetGameplayBusy(bool busy)
        {
            CancellationTokenSource? checkToCancel = null;
            CancellationTokenSource? downloadToCancel = null;
            lock (_gate)
            {
                if (_gameplayBusy == busy) return;
                _gameplayBusy = busy;
                if (busy)
                {
                    if (_activeCheckCts != null)
                    {
                        checkToCancel = _activeCheckCts;
                        _activeCheckCts = null;
                    }
                    if (_activeDownloadCts != null)
                    {
                        downloadToCancel = _activeDownloadCts;
                        _activeDownloadCts = null;
                    }
                }
            }

            if (checkToCancel != null)
            {
                try { checkToCancel.Cancel(); } catch { }
                Console.WriteLine("[Updater] Gameplay/map preparation started — active update check cancelled.");
            }
            if (downloadToCancel != null)
            {
                try { downloadToCancel.Cancel(); } catch { }
                Console.WriteLine("[Updater] Gameplay/map preparation started — active update download cancelled.");
            }
        }

        /// <summary>
        /// Tick liviano llamado desde Game1.Update (sin I/O ni asignaciones en el hilo principal).
        /// </summary>
        public void Update(double elapsedSeconds)
        {
            if (!IsEnabled || Volatile.Read(ref _disposed) != 0)
                return;

            bool shouldStartAutoCheck = false;
            lock (_gate)
            {
                if (_gameplayBusy || State != UpdateServiceState.Idle)
                    return;

                _nextAutoCheckTimer -= elapsedSeconds;
                if (_nextAutoCheckTimer <= 0.0)
                {
                    _nextAutoCheckTimer = PeriodicCheckIntervalSeconds;
                    shouldStartAutoCheck = true;
                }
            }

            if (shouldStartAutoCheck)
                _ = CheckAndDownloadAsync(manual: false);
        }

        /// <summary>
        /// Permite disparar una comprobación manual desde Ajustes (respetando gameplay y concurrencia).
        /// </summary>
        public Task CheckForUpdatesManualAsync() => CheckAndDownloadAsync(manual: true);

        /// <summary>
        /// Valida si un downgrade hacia targetVersion es compatible con el esquema de datos persistentes actual.
        /// </summary>
        internal static bool IsDowngradeCompatible(string targetVersion, int persistedDataSchemaVersion)
        {
            if (persistedDataSchemaVersion > AppBuildInfo.CurrentDataSchemaVersion)
                return false;

            if (!TryParseSemVerCore(targetVersion, out var targetCore))
                return false;

            if (!TryParseSemVerCore(AppBuildInfo.MinDowngradeCompatibleVersion, out var minCore))
                return false;

            return targetCore >= minCore;
        }

        private static bool TryParseSemVerCore(string version, out Version core)
        {
            core = new Version(0, 0, 0);
            if (string.IsNullOrWhiteSpace(version)) return false;
            string clean = version.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) clean = clean[..dash];
            return Version.TryParse(clean, out core!);
        }

        internal async Task CheckAndDownloadAsync(bool manual)
        {
            UpdateChannel channel = _getChannel();
            ClientNotifications.ActiveDiagnosticChannel = channel;

            if (!IsEnabled)
            {
                if (manual)
                {
                    string reason = _paths.Mode == NullscentRuntimeMode.Portable
                        ? "Modo portable activo: las actualizaciones automáticas están desactivadas."
                        : "Esta ejecución no está instalada con el instalador de Nullscent.";
                    _notifications.Post(reason, NoticeKind.Info);
                }
                return;
            }

            // Si ya hay una actualización descargada para este mismo canal, no duplicar descarga.
            lock (_gate)
            {
                if (_gameplayBusy)
                {
                    if (manual)
                        _notifications.Post("No se pueden buscar actualizaciones durante una partida.", NoticeKind.Warning);
                    return;
                }

                if (State == UpdateServiceState.ReadyToRestart && _downloadedUpdate != null && _downloadedChannel == channel)
                {
                    if (manual)
                    {
                        var ready = _downloadedUpdate.Value;
                        _notifications.Post(
                            $"Actualización v{ready.TargetVersion} lista para instalar.",
                            NoticeKind.Info,
                            actionLabel: "Clic para reiniciar y aplicar",
                            action: RequestRestartToApply);
                    }
                    return;
                }

                // Protección contra comprobaciones o descargas simultáneas
                if (State is UpdateServiceState.Checking or UpdateServiceState.Downloading)
                    return;

                _activeCheckCts?.Dispose();
                _activeCheckCts = new CancellationTokenSource();
                State = UpdateServiceState.Checking;
            }

            CancellationToken checkToken;
            lock (_gate) checkToken = _activeCheckCts!.Token;

            Console.WriteLine($"[Updater] Checking updates for {AppBuildInfo.FormatBuildTag(channel)} (manual={manual})...");

            PendingUpdateDescriptor? update;
            try
            {
                update = await Task.Run(() => _backend.CheckForUpdatesAsync(channel, checkToken), checkToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ResetToIdle();
                Console.WriteLine("[Updater] Update check cancelled cleanly (gameplay/disposal).");
                return;
            }
            catch (Exception ex)
            {
                ResetToIdle();
                Console.WriteLine($"[Updater] Check failed ({AppBuildInfo.FormatBuildTag(channel)}): {ex.Message}");
                ClientNotifications.WriteDiagnostic(NoticeKind.Warning,
                    $"Error al comprobar actualizaciones ({AppBuildInfo.ChannelId(channel)})", ex);
                if (manual)
                    _notifications.Post("No se pudo comprobar actualizaciones. Revisa tu conexión.", NoticeKind.Warning);
                return;
            }
            finally
            {
                lock (_gate)
                {
                    _activeCheckCts?.Dispose();
                    _activeCheckCts = null;
                }
            }

            // Re-verificar si el jugador entró a gameplay mientras la consulta HTTP estaba en vuelo
            if (IsGameplayBusySnapshot() || Volatile.Read(ref _disposed) != 0)
            {
                ResetToIdle();
                Console.WriteLine("[Updater] Gameplay became active during update check; deferring download.");
                return;
            }

            if (update == null)
            {
                ResetToIdle();
                Console.WriteLine($"[Updater] Up to date on channel {AppBuildInfo.ChannelId(channel)}.");
                if (manual)
                    _notifications.Post($"Nullscent {AppBuildInfo.Version} ({AppBuildInfo.ChannelDisplayName(channel)}) está al día.", NoticeKind.Info);
                return;
            }

            var target = update.Value;

            // Validar compatibilidad de datos antes de permitir cualquier downgrade
            if (target.IsDowngrade)
            {
                int schemaVersion = _getPersistedSchemaVersion();
                if (!IsDowngradeCompatible(target.TargetVersion, schemaVersion))
                {
                    ResetToIdle();
                    string msg = $"Downgrade a v{target.TargetVersion} bloqueado: incompatible con los datos locales (esquema v{schemaVersion}).";
                    Console.WriteLine($"[Updater] {msg}");
                    _notifications.Post(msg, NoticeKind.Warning);
                    return;
                }
            }

            // Evitar descarga duplicada si ya se había descargado exactamente esta versión
            lock (_gate)
            {
                if (_downloadedUpdate is { } prev &&
                    string.Equals(prev.TargetVersion, target.TargetVersion, StringComparison.OrdinalIgnoreCase) &&
                    _downloadedChannel == channel)
                {
                    State = UpdateServiceState.ReadyToRestart;
                    return;
                }

                if (_gameplayBusy)
                {
                    State = UpdateServiceState.Idle;
                    return;
                }

                _activeDownloadCts?.Dispose();
                _activeDownloadCts = new CancellationTokenSource();
                State = UpdateServiceState.Downloading;
            }

            CancellationToken token;
            lock (_gate) token = _activeDownloadCts!.Token;

            string modeLabel = target.HasDeltas ? "Parche diferencial" : "Paquete completo";
            var progressHandle = _notifications.PostProgress(
                $"Descargando Nullscent v{target.TargetVersion}…",
                initialProgress: 0f,
                detail: $"{AppBuildInfo.ChannelDisplayName(channel)} · {modeLabel}",
                cancelLabel: "Clic para cancelar",
                onCancel: CancelActiveDownload);

            try
            {
                await Task.Run(() => _backend.DownloadUpdatesAsync(
                    channel,
                    target,
                    pct => progressHandle.Report(pct / 100f),
                    token), token).ConfigureAwait(false);

                // Si se canceló justo al terminar (p. ej. al entrar a gameplay), no promocionar ni aplicar
                token.ThrowIfCancellationRequested();

                lock (_gate)
                {
                    _downloadedUpdate = target;
                    _downloadedChannel = channel;
                    _activeDownloadCts?.Dispose();
                    _activeDownloadCts = null;
                    State = UpdateServiceState.ReadyToRestart;
                }

                Console.WriteLine($"[Updater] Update v{target.TargetVersion} downloaded and verified ({modeLabel}).");
                progressHandle.Complete(
                    $"Actualización v{target.TargetVersion} lista",
                    actionLabel: "Clic para reiniciar y aplicar",
                    onAction: RequestRestartToApply,
                    detail: $"Canal {AppBuildInfo.ChannelDisplayName(channel)}");
            }
            catch (OperationCanceledException)
            {
                CleanupDownloadState();
                Console.WriteLine("[Updater] Update download cancelled cleanly.");
                progressHandle.Cancel("Descarga de actualización cancelada.");
            }
            catch (Exception ex)
            {
                CleanupDownloadState();
                Console.WriteLine($"[Updater] Download failed ({AppBuildInfo.FormatBuildTag(channel)}): {ex.Message}");
                progressHandle.Fail("Error al descargar la actualización.", ex);
            }
        }

        public void CancelActiveDownload()
        {
            CancellationTokenSource? cts;
            lock (_gate)
            {
                cts = _activeDownloadCts;
                _activeDownloadCts = null;
            }
            try { cts?.Cancel(); } catch { }
        }

        /// <summary>
        /// Solicita un cierre limpio para aplicar la actualización descargada.
        /// Protegido contra múltiples invocaciones simultáneas.
        /// </summary>
        public void RequestRestartToApply()
        {
            if (IsGameplayBusySnapshot())
            {
                _notifications.Post("Termina o sal de la partida antes de reiniciar para actualizar.", NoticeKind.Warning);
                return;
            }

            PendingUpdateDescriptor? ready;
            lock (_gate) ready = _downloadedUpdate;
            if (ready == null) return;

            if (Interlocked.Exchange(ref _restartRequested, 1) != 0)
                return;

            Console.WriteLine($"[Updater] Clean exit requested to apply v{ready.Value.TargetVersion}...");
            _requestCleanExit();
        }

        /// <summary>
        /// Ejecutado al finalizar limpiamente Game1 (después de liberar audio/input y guardar ajustes).
        /// </summary>
        public void ApplyPendingOnExitIfRequested()
        {
            if (Volatile.Read(ref _restartRequested) == 0)
                return;

            PendingUpdateDescriptor? ready;
            UpdateChannel channel;
            lock (_gate)
            {
                ready = _downloadedUpdate;
                channel = _downloadedChannel;
            }

            if (ready == null) return;

            try
            {
                Console.WriteLine($"[Updater] Invoking Velopack WaitExitThenApplyUpdates for v{ready.Value.TargetVersion}...");
                _backend.WaitExitThenApplyUpdates(channel, ready.Value);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Updater] Failed to apply update on exit: {ex.Message}");
                ClientNotifications.WriteDiagnostic(NoticeKind.Error, "No se pudo iniciar la aplicación de la actualización", ex);
            }
        }

        private bool IsGameplayBusySnapshot()
        {
            lock (_gate) return _gameplayBusy;
        }

        private void ResetToIdle()
        {
            lock (_gate)
            {
                if (State != UpdateServiceState.Disabled)
                    State = _downloadedUpdate != null ? UpdateServiceState.ReadyToRestart : UpdateServiceState.Idle;
            }
        }

        private void CleanupDownloadState()
        {
            lock (_gate)
            {
                _activeDownloadCts?.Dispose();
                _activeDownloadCts = null;
                if (State != UpdateServiceState.Disabled)
                    State = _downloadedUpdate != null ? UpdateServiceState.ReadyToRestart : UpdateServiceState.Idle;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            CancellationTokenSource? checkCts;
            lock (_gate)
            {
                checkCts = _activeCheckCts;
                _activeCheckCts = null;
            }
            try { checkCts?.Cancel(); } catch { }
            CancelActiveDownload();
        }
    }
}
