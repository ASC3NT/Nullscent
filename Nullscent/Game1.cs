#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Beatmap;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Core.Profiles;
using Nullscent.Gameplay;
using Nullscent.IO;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Skin;
using Nullscent.UI;
using Nullscent.Screens;
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace Nullscent
{
    /// <summary>
    /// Clase principal del juego (punto de entrada MonoGame).
    /// Inicializa todos los sistemas: AudioEngine, InputManager, GameStateManager, SkinManager, FileDropManager.
    /// Limits frame presentation independently from gameplay updates.
    /// Inspirado en osu!lazer y McOsu - practice client con drag-and-drop de .osz y .osk.
    /// </summary>
    public class Game1 : Game
    {
        private readonly GraphicsDeviceManager _graphics;
        private readonly System.Drawing.Icon? _windowIcon;
        private SpriteBatch? _spriteBatch;

        // Sistemas core
        private AudioEngine? _audioEngine;
        private HitSoundPlayer? _hitSoundPlayer;
        private InputManager? _inputManager;
        private GameStateManager? _stateManager;
        private SkinManager? _skinManager;
        private SkinCatalog? _skinCatalog;
        private StableLibrary? _stableLibrary;
        private readonly BeatmapLibraryIndex _libraryIndex = new();
        internal SongSelectSessionState SongSelectState { get; } = new();
        private readonly ClientNotifications _notifications = new();
        private Task<StableLibrary?>? _openingLibrary;
        private bool _libraryChangeQueued;
        private string? _queuedLibraryPath;
        private bool _menuLibrarySuspended;
        private bool _scanPausedForImport;
        internal async Task SuspendLibraryForGameplay()
        {
            _menuLibrarySuspended = true;
            _catalogCancellation?.Cancel();
            await Task.WhenAll(_libraryIndex.Pause(), _fileDropManager?.ActiveImport ?? Task.CompletedTask,
                _openingLibrary ?? (Task)Task.CompletedTask, WaitForCatalogIdle());
        }

        private async Task WaitForCatalogIdle()
        {
            if (_skinCatalogRefresh is not { } scan) return;
            try { await scan; }
            catch (Exception) when (scan.IsCanceled || scan.IsFaulted) { /* UpdateLibrary handles completion. */ }
        }

        internal void ResumeMenuLibrary()
        {
            _menuLibrarySuspended = false;
            _libraryIndex.SetRatingsPaused(false);
            if (!_scanPausedForImport)
                _libraryIndex.Resume();
        }
        private bool _refreshSkinCatalog;
        private CancellationTokenSource? _catalogCancellation;
        private Task<SkinCatalog>? _skinCatalogRefresh;
        private long _catalogStart;
        private readonly GameSettings _settings;
        private FileDropManager? _fileDropManager;
        private TrueTypeFontRenderer? _fontRenderer;
        private SettingsOverlay? _settingsOverlay;
        private PracticeProfileManager? _profileManager;
        private HudPresetManager? _hudPresetManager;
        private HudEditorOverlay? _hudEditorOverlay;
        private Core.Analytics.AnalyticsQueryService? _analyticsQueryService;
        private PlayerAnalyticsOverlay? _analyticsOverlay;
        private OffsetCalibrationOverlay? _offsetCalibrationOverlay;
        private Core.Analytics.PracticeRecommendationEngine? _practiceRecommendationEngine;
        private UnifiedScoreHistoryOverlay? _unifiedScoreHistoryOverlay;
        private Core.Discord.IRichPresenceService _richPresence = Core.Discord.NullRichPresenceService.Instance;
        private Core.Discord.RichPresenceContext _screenPresenceContext = new(Core.Discord.RichPresenceStateKind.MainMenu);
        private Core.Discord.RichPresenceStateKind? _activeOverlayPresenceKind;

        // Control rápido global de volumen
        private readonly VolumeControlOverlay _volumeOverlay = new();
        private bool _volumeCapturedMouse;
        private KeyboardState _previousKeyboardState;
        private NullscentUpdateService? _updateService;
        private readonly WindowsKeyBlocker _windowsKeyBlocker = new();
        private readonly DxgiFlipPresentation _dxgiFlip = new();
        private PresentationBackendResolution _presentationResolution;
        private enum DisplayFadePhase { None, FadeOut, FadeIn }
        private const double DisplayFadeOutSeconds = 0.11;
        private const double DisplayFadeInSeconds = 0.18;

        private bool _firstFramePresented;
        private bool _resetInProgress;
        private bool _pendingFlipAttach;
        private bool _pendingSpontaneousFlipAttach;
        private double _spontaneousAttachCooldown;
        private double _exclusiveRecoveryCooldown;
        private bool _pendingExclusivePresentRecovery;
        private bool _wasWindowActive = true;
        private long _displayTransitionSeq;
        private long _activeTransitionId;
        private bool _dxgiDiagEnabled;
        private bool _needsFullscreenFlagRecovery;
        private DisplayFadePhase _displayFadePhase;
        private double _displayFadeProgress;
        private DisplayTransitionRequest? _stagedDisplayRequest;
        private string _displayTransitionLabel = string.Empty;
        private bool _deviceLostNotified;

        public PresentationBackend ActivePresentationBackend => _presentationResolution.EffectiveBackend;
        internal Core.Practice.PracticeDataStore PracticeDataStore { get; } = new();
        public bool HasPresentationBackendCliOverride => _presentationResolution.HasCliOverride;
        public bool PresentationBackendRestartRequired =>
            !_presentationResolution.HasCliOverride && _settings.PresentationBackend != _presentationResolution.EffectiveBackend;
        public string ActivePresentationBackendLabel
        {
            get
            {
                if (_dxgiFlip.DeviceLostDetected)
                    return "Dispositivo perdido";
                if (_dxgiFlip.IsDeclinedByHardware && _presentationResolution.EffectiveBackend != PresentationBackend.LegacyDxgi)
                    return "Legacy DXGI (HW sin soporte Flip)";
                if (_dxgiFlip.IsDisabledForSession && _presentationResolution.EffectiveBackend != PresentationBackend.LegacyDxgi)
                    return "Degradado a Legacy DXGI";
                if (_dxgiFlip.IsExclusiveFlipDisabledForSession && _presentationResolution.EffectiveBackend == PresentationBackend.FlipModel)
                    return "Flip Model (Excl. → Sequential)";
                return PresentationBackendPolicy.FormatLabel(_presentationResolution.EffectiveBackend);
            }
        }
        public bool IsDisplayTransitionBusy =>
            _applyingDisplayMode || _displayController.IsTransitioning || _displayController.HasPending ||
            _displayFadePhase != DisplayFadePhase.None || _pendingSpontaneousFlipAttach;

        // Último estado de pantalla válido aplicado con éxito
        private int _lastValidWidth;
        private int _lastValidHeight;
        private bool _lastValidFullscreen;
        private WindowDisplayMode _lastValidDisplayMode;
        private readonly DisplayModeController _displayController = new();
        private System.Drawing.Size _windowChrome;
        private bool _applyingDisplayMode;
        private Point? _pendingWindowSize;
        private double _saveDisplayDelay;
        private bool _settingsWereModal;

        // Transición de fundido de pantalla suave
        private double _transitionAlpha = 1.0;
        private Texture2D? _fadeTexture;
        private MenuCursor? _menuCursor;
        private RenderTarget2D? _fullscreenRenderTarget;

        // Monitor de rendimiento real (Update / Draw / Present / Percentiles / GC)
        private readonly PerformanceMonitor _performanceMonitor = new();
        private readonly MenuFrameSummary _mainFrames = new(), _selectorFrames = new();
        private MenuFrameSummary? _previousMenu;
        private PerformanceOverlay? _performanceOverlay;
        private readonly FramePacing _pacing = new();
        private readonly ThemeManager _themeManager = new(ThemeManager.ResolveDefaultPath());
        private volatile bool _refreshRateDirty = true;
        private readonly GameTime _menuTime = new();
        private int _monitorRefreshRate = 60;
        private double _frameLimit;
        private double _accumulatedMenuSeconds;
        private bool _takeScreenshotRequested = false;

        // Propiedades públicas para acceso desde screens
        public SpriteBatch SpriteBatch => _spriteBatch!;
        public GameStateManager StateManager => _stateManager!;
        public TrueTypeFontRenderer FontRenderer => _fontRenderer!;
        internal SpriteBatch GameSpriteBatch => _spriteBatch!;
        internal UiContext Ui => new(UiTheme.Current, new UiScale(WindowWidth, WindowHeight), FontRenderer);
        internal ThemeManager ThemeManager => _themeManager;
        internal PracticeProfileManager ProfileManager => _profileManager!;
        internal HudPresetManager HudPresetManager => _hudPresetManager!;
        internal bool IsHudEditorOpen => _hudEditorOverlay?.IsOpen == true;
        internal bool IsAnalyticsOverlayOpen => _analyticsOverlay?.IsOpen == true;
        internal bool IsOffsetCalibrationOpen => _offsetCalibrationOverlay?.IsOpen == true;
        internal bool IsUnifiedScoreHistoryOpen => _unifiedScoreHistoryOverlay?.IsOpen == true;
        internal Core.Analytics.PracticeRecommendationEngine RecommendationEngine => _practiceRecommendationEngine!;
        internal Core.Discord.IRichPresenceService RichPresence => _richPresence;
        internal void InvalidateAnalyticsCache() => _analyticsQueryService?.Invalidate();

        internal void ConfigureDiscordRichPresence()
        {
            _richPresence.Configure(_settings.DiscordRpcMode, _settings.DiscordApplicationId);
            PublishEffectiveRichPresence();
        }

        internal void UpdateScreenRichPresence(Core.Discord.RichPresenceContext context)
        {
            _screenPresenceContext = context;
            if (_activeOverlayPresenceKind == null)
                _richPresence.SetContext(context);
        }

        private void PublishEffectiveRichPresence()
        {
            if (_activeOverlayPresenceKind is { } ovKind)
                _richPresence.SetContext(new Core.Discord.RichPresenceContext(ovKind));
            else
                _richPresence.SetContext(_screenPresenceContext);
        }

        private void SyncOverlayRichPresence()
        {
            Core.Discord.RichPresenceStateKind? next =
                IsHudEditorOpen ? Core.Discord.RichPresenceStateKind.HudEditor :
                IsAnalyticsOverlayOpen ? Core.Discord.RichPresenceStateKind.Analytics :
                SettingsOwnInput && _stateManager?.CurrentScreen is not ManiaGameplayScreen ? Core.Discord.RichPresenceStateKind.Settings :
                null;
            if (next != _activeOverlayPresenceKind)
            {
                _activeOverlayPresenceKind = next;
                PublishEffectiveRichPresence();
            }
        }
        public AudioEngine AudioEngine => _audioEngine!;
        public HitSoundPlayer HitSoundPlayer => _hitSoundPlayer!;
        public GameSettings Settings => _settings;
        public FileDropManager FileDropManager => _fileDropManager!;
        public SkinManager SkinManager => _skinManager!;
        public SkinCatalog SkinCatalog => _skinCatalog!;
        public string? StableLibraryPath => _stableLibrary?.Root ?? _settings.StableLibraryPath;
        internal Task<System.Collections.Generic.List<BeatmapSet>> LoadBeatmapIndex() =>
            _libraryIndex.Load(_settings.ResolveSongsDirectory(), _stableLibrary?.Songs, _stableLibrary?.DatabasePath);
        internal Nullscent.UI.BeatmapScanProgress BeatmapScanProgress => _libraryIndex.Progress;
        internal BeatmapLibraryIndex LibraryIndex => _libraryIndex;

        internal void Notify(string message, NoticeKind kind = NoticeKind.Info, Exception? exception = null) =>
            _notifications.Post(message, kind, exception);

        private bool _noticeCapturedMouse;
        private bool CanUseNoticeActions => _stateManager?.CurrentScreen is not ManiaGameplayScreen gameplay || gameplay.ShowsMenuCursor;

        public void SetStableLibrary(string? requestedPath)
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen)
            {
                _queuedLibraryPath = requestedPath;
                _libraryChangeQueued = true;
                Notify("El cambio de biblioteca se aplicará al volver al menú.");
                return;
            }

            if (_openingLibrary != null || _fileDropManager?.IsBusy == true)
            {
                Notify("Espera a que termine la operación de biblioteca.", NoticeKind.Warning);
                return;
            }

            var localSongs = _settings.ResolveSongsDirectory();
            var localSkins = _settings.ResolveSkinPaths().Root;
            _openingLibrary = Task.Run<StableLibrary?>(() =>
            {
                if (string.IsNullOrWhiteSpace(requestedPath)) return null;
                var candidate = StableLibrary.Open(requestedPath);
                if (candidate.Overlaps(localSongs) || candidate.Overlaps(localSkins) ||
                    StableLibrary.Contains(StableLibrary.ResolveLinks(candidate.Root), StableLibrary.ResolveLinks(AppContext.BaseDirectory)))
                    throw new IOException("La biblioteca externa se cruza con una carpeta de escritura de Nullscent.");
                return candidate;
            });
        }

        private void UpdateLibrary()
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen || _menuLibrarySuspended)
            {
                _fileDropManager?.NotifyDeferred();
                return;
            }
            if (_libraryChangeQueued && _openingLibrary == null && _fileDropManager?.IsBusy != true)
            {
                _libraryChangeQueued = false;
                SetStableLibrary(_queuedLibraryPath);
                _queuedLibraryPath = null;
            }

            if (_openingLibrary?.IsCompleted == true)
            {
                var opening = _openingLibrary;
                _openingLibrary = null;
                try
                {
                    var candidate = opening.GetAwaiter().GetResult();
                    if (candidate?.Root != _settings.StableLibraryPath)
                    {
                        string? previous = _settings.StableLibraryPath;
                        _settings.StableLibraryPath = candidate?.Root;
                        if (!_settings.TrySave())
                        {
                            _settings.StableLibraryPath = previous;
                            throw new IOException("No se pudo guardar el ajuste; se conservó la biblioteca anterior.");
                        }
                    }
                    var previousSkins = _stableLibrary?.Skins;
                    _stableLibrary = candidate;
                    if (previousSkins != null && _skinManager is { CurrentSkinDirectory.Length: > 0 } manager &&
                        StableLibrary.Contains(previousSkins, manager.CurrentSkinDirectory) &&
                        (candidate?.Skins == null || !StableLibrary.Contains(candidate.Skins, manager.CurrentSkinDirectory)))
                        SelectSkin(null);
                    _skinCatalog?.SetExternalRoot(candidate?.Skins);
                    // Linking an existing library after an update can reuse its index.
                    // Explicit refresh and package imports still request disk discovery.
                    RefreshLibrary(rescanDisk: false);
                    RefreshExternalScoreSyncConfig();
                    Notify(candidate == null ? "Biblioteca de osu!stable desconectada." :
                        "Biblioteca de osu!stable conectada · solo lectura.");
                }
                catch (Exception ex) { Notify(ex.Message, NoticeKind.Warning, ex); }
            }

            if (_openingLibrary == null && _fileDropManager is { IsBusy: true } imports)
            {
                var lookup = _libraryIndex.HasCompleteSnapshot ? _libraryIndex.Snapshot : null;
                bool startImport = false;
                if (imports.HasPending)
                {
                    _scanPausedForImport = true;
                    startImport = _libraryIndex.Pause().IsCompleted;
                }
                imports.Update(_stableLibrary, startImport, lookup);
                if (_scanPausedForImport && !imports.IsBusy)
                {
                    _scanPausedForImport = false;
                    _libraryIndex.Resume();
                }
            }
            if (_skinCatalogRefresh is { IsCompleted: true } scan)
            {
                _skinCatalogRefresh = null;
                _catalogCancellation?.Dispose();
                _catalogCancellation = null;
                if (scan.IsCanceled) _refreshSkinCatalog = true;
                else if (scan.Exception is { } error)
                    Notify("No se pudo actualizar el catálogo de skins.", NoticeKind.Error, error);
                else if (!_refreshSkinCatalog)
                {
                    _skinCatalog!.Publish(scan.Result);
                    Console.WriteLine($"[Perf] Skin catalog: {_skinCatalog.Entries.Count} entries, elapsed={Stopwatch.GetElapsedTime(_catalogStart).TotalMilliseconds:F0}ms");
                }
            }
            if (_refreshSkinCatalog && _skinCatalogRefresh == null && _skinCatalog != null)
            {
                _refreshSkinCatalog = false;
                _catalogStart = Stopwatch.GetTimestamp();
                _catalogCancellation = new CancellationTokenSource();
                _skinCatalogRefresh = _skinCatalog.ScanAsync(_catalogCancellation.Token);
            }
        }

        internal void RefreshBeatmaps(SongSelectScreen selector)
        {
            if (_libraryIndex.RequestRefresh()) selector.TriggerRescan();
        }

        public void RefreshLibrary(bool rescanDisk = true)
        {
            if (rescanDisk)
            {
                if (!_libraryIndex.RequestRefresh()) return;
            }
            else _libraryIndex.Invalidate();
            _refreshSkinCatalog = true;
            if (_stateManager?.CurrentScreen is SongSelectScreen selector) selector.TriggerRescan();
            else if (_stateManager?.CurrentScreen is MainMenuScreen) _ = LoadBeatmapIndex();
        }

        public bool SetLegacySkinCompatibilityMode(LegacySkinCompatibilityMode compatibilityMode)
        {
            if (_skinManager == null || _skinCatalog == null
                || !Enum.IsDefined(compatibilityMode)) return false;
            if (!LegacySkinCompatibilityWorkflow.TrySet(
                _skinManager,
                _skinCatalog,
                _settings,
                compatibilityMode,
                mode => SettingsService.Instance.LegacySkinCompatibilityMode = mode,
                _settings.TrySave))
            {
                ShowSkinNotice("No se pudo cambiar el perfil de skin legacy; se conservó el anterior.");
                return false;
            }

            ShowSkinNotice(compatibilityMode == LegacySkinCompatibilityMode.Stable
                ? "Perfil de skins legacy Stable activo."
                : "Perfil de skins legacy Lazer experimental activo.");
            return true;
        }

        public bool SetHighResolutionSkinAssets(bool enabled)
        {
            if (_skinManager == null) return false;
            if (!HighResolutionSkinWorkflow.TrySet(
                _skinManager,
                _settings,
                enabled,
                value => SettingsService.Instance.HighResolutionSkins = value,
                _settings.TrySave))
            {
                ShowSkinNotice("No se pudieron recargar los assets de skin; se conservaron los anteriores.");
                return false;
            }

            ShowSkinNotice(enabled ? "Assets HD de skin activos." : "Assets SD de skin activos.");
            return true;
        }

        public bool SelectSkin(string? path)
        {
            if (_skinManager == null || _skinCatalog == null) return false;
            return SkinSelectionWorkflow.TrySelect(
                _skinManager,
                _skinCatalog,
                _settings,
                path,
                _settings.TrySave,
                directory =>
                {
                    if (_hitSoundPlayer == null) return;
                    _hitSoundPlayer.SkinDirectory = directory;
                    _hitSoundPlayer.ClearCache();
                },
                ShowSkinNotice);
        }

        private void ShowSkinNotice(string message) => Notify(message,
            message.StartsWith("No se", StringComparison.OrdinalIgnoreCase) ? NoticeKind.Warning : NoticeKind.Info);

        public GraphicsDeviceManager Graphics => _graphics;
        // WindowsDX always presents borderless fullscreen at desktop resolution.
        // The optional lower-resolution target keeps resolution selection effective in that mode.
        public int WindowWidth => RenderSize.X;
        public int WindowHeight => RenderSize.Y;

        private Point RenderSize
        {
            get
            {
                var presentation = GraphicsDevice.PresentationParameters;
                return _graphics.IsFullScreen && !_graphics.HardwareModeSwitch && _lastValidWidth > 0 && _lastValidHeight > 0
                    ? new Point(Math.Min(presentation.BackBufferWidth, _lastValidWidth),
                        Math.Min(presentation.BackBufferHeight, _lastValidHeight))
                    : new Point(presentation.BackBufferWidth, presentation.BackBufferHeight);
            }
        }
        public bool SettingsOwnInput => _settingsOverlay?.OwnsInput == true;

        public MouseState GetUiMouseState()
        {
            var mouse = GetPointerState();
            if (!_noticeCapturedMouse && !_volumeCapturedMouse)
                return new MouseState(mouse.X, mouse.Y, mouse.ScrollWheelValue - _noticeScrollOffset,
                    mouse.LeftButton, mouse.MiddleButton, mouse.RightButton, mouse.XButton1, mouse.XButton2);
            return new MouseState(-1, -1, mouse.ScrollWheelValue - _noticeScrollOffset, ButtonState.Released,
                ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
        }

        private int _noticeScrollOffset, _previousPointerScroll;
        internal MouseState GetPointerState()
        {
            var mouse = Mouse.GetState(Window);
            var client = Window.ClientBounds.Size;
            var position = MapClientToViewport(mouse.Position, client, RenderSize);
            return new MouseState(position.X, position.Y, mouse.ScrollWheelValue, mouse.LeftButton,
                mouse.MiddleButton, mouse.RightButton, mouse.XButton1, mouse.XButton2);
        }

        internal static Point MapClientToViewport(Point position, Point client, Point viewport) =>
            client.X > 0 && client.Y > 0
                ? new Point((int)Math.Floor((double)position.X * viewport.X / client.X),
                    (int)Math.Floor((double)position.Y * viewport.Y / client.Y))
                : new Point(-1, -1);
        public SettingsOverlay SettingsOverlay => _settingsOverlay!;
        internal NullscentUpdateService? UpdateService => _updateService;
        public void ToggleSettingsOverlay() => _settingsOverlay?.Toggle();

        public Game1(bool legacyDxgi = false, bool experimentalExclusiveFlip = false)
        {
            _graphics = new GraphicsDeviceManager(this);
            _graphics.GraphicsProfile = GraphicsAdapter.DefaultAdapter.IsProfileSupported(GraphicsProfile.HiDef)
                ? GraphicsProfile.HiDef
                : GraphicsProfile.Reach;
            Content.RootDirectory = "Content";
            IsMouseVisible = false;

            // Configure the first device before WindowsDX creates its default 800x600 window.
            _settings = GameSettings.Load();
            _settings.Validate();

            // Resolver backend de presentación (prioridad CLI: --legacy-dxgi > --experimental-exclusive-flip > settings.json)
            // con guardia anti crash-loop para instalaciones con hardware/driver incompatible.
            var preGuardRequested = legacyDxgi
                ? PresentationBackend.LegacyDxgi
                : (experimentalExclusiveFlip ? PresentationBackend.FlipModel : _settings.PresentationBackend);
            bool previousBootCrashed = !legacyDxgi &&
                PresentationBackendPolicy.BeginStartupGuard(NullscentPaths.Current.CacheDirectory, preGuardRequested);
            _presentationResolution = PresentationBackendPolicy.Resolve(
                _settings.PresentationBackend,
                legacyDxgi,
                experimentalExclusiveFlip,
                previousBootCrashed);
            _dxgiDiagEnabled = Array.Exists(Environment.GetCommandLineArgs(),
                a => a.Equals("--dxgi-diag", StringComparison.OrdinalIgnoreCase));
            _dxgiFlip.DiagnosticsEnabled = _dxgiDiagEnabled;
            if (_dxgiDiagEnabled)
                Console.WriteLine("[DisplayDiag] Verbose DXGI transition diagnostics enabled (--dxgi-diag).");

            _dxgiFlip.ConfigureForSession(_presentationResolution.EffectiveBackend);
            _dxgiFlip.OnFallbackNotice = (message, kind) => Notify(message, kind);
            Console.WriteLine(
                $"[Display] Presentation backend: persisted={_presentationResolution.PersistedBackend}, " +
                $"requested={_presentationResolution.RequestedBackend}, active={_presentationResolution.EffectiveBackend}, " +
                $"cliOverride={_presentationResolution.HasCliOverride}, crashGuard={_presentationResolution.StartupCrashGuardTriggered} " +
                $"({_presentationResolution.Reason})");
            if (System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form)
            {
                _windowChrome = form.Size - form.ClientSize;
                // MonoGame's icon lookup uses Assembly.Location, which is empty in single-file builds.
                using var iconStream = typeof(Game1).Assembly.GetManifestResourceStream("Nullscent.WindowIcon.ico");
                if (iconStream != null)
                {
                    _windowIcon = new System.Drawing.Icon(iconStream);
                    form.Icon = _windowIcon;
                }
            }
            int initialWidth = _settings.WindowWidth;
            int initialHeight = _settings.WindowHeight;
            var initialMode = _settings.EffectiveDisplayMode;
            if (initialMode == WindowDisplayMode.ExclusiveFullscreen)
            {
                var supported = GetSupportedAdapterResolutions();
                var currentMode = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
                var resolved = DisplayModeController.ResolveExclusiveResolution(
                    initialWidth, initialHeight, supported, currentMode.Width, currentMode.Height);
                if (resolved.HasValue)
                {
                    initialWidth = resolved.Value.Width;
                    initialHeight = resolved.Value.Height;
                }
                else
                {
                    Console.WriteLine($"[Game1] Initial ExclusiveFullscreen {initialWidth}x{initialHeight} has no supported adapter modes; starting in Borderless.");
                    initialMode = WindowDisplayMode.Borderless;
                }
            }
            initialMode = _displayController.PrepareStartup(initialWidth, initialHeight, initialMode);
            SetDisplayParameters(initialWidth, initialHeight, initialMode);
            _lastValidWidth = initialWidth;
            _lastValidHeight = initialHeight;
            _lastValidDisplayMode = initialMode;
            _lastValidFullscreen = initialMode != WindowDisplayMode.Windowed;
            _graphics.SynchronizeWithVerticalRetrace = FramePacing.UsesVSync(_settings.EffectiveFrameLimiter);

            IsFixedTimeStep = false;
            // Leave time to pump Windows events in the background without a second, competing draw cap.
            InactiveSleepTime = TimeSpan.Zero;

            // Keep AllowUserResizing disabled in fullscreen so MonoGame WinFormsGameWindow.OnResize
            // does not trigger redundant GraphicsDevice.Reset -> SetHardwareFullscreen on OS bounds events.
            Window.AllowUserResizing = initialMode == WindowDisplayMode.Windowed;
        }

        protected override void Initialize()
        {
            Console.WriteLine("==============================================");
            Console.WriteLine("  Nullscent - osu!mania Practice Client");
            Console.WriteLine("  Inspired by osu!lazer & McOsu");
            Console.WriteLine("==============================================");
            Console.WriteLine("[Game1] Initializing...");

            SettingsService.Instance.Initialize(_settings);
            _themeManager.LoadOrDefault(out string? themeWarning);
            if (!string.IsNullOrEmpty(themeWarning))
                Notify(themeWarning, NoticeKind.Warning);
            Window.ClientSizeChanged += OnWindowSizeChanged;
            Activated += InvalidateRefreshRate;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += InvalidateRefreshRate;
            if (System.Windows.Forms.Control.FromHandle(Window.Handle) is { } window)
                window.LocationChanged += InvalidateRefreshRate;
            Console.WriteLine($"[Game1] Window: {WindowWidth}x{WindowHeight} (Fullscreen: {_lastValidFullscreen})");

            if (!string.IsNullOrWhiteSpace(_settings.StableLibraryPath))
            {
                try { _stableLibrary = StableLibrary.Open(_settings.StableLibraryPath); }
                catch (Exception ex) { Notify("Biblioteca de osu!stable no disponible.", NoticeKind.Warning, ex); }
            }

            // Crear directorios necesarios en DataDirectory con salvaguardas para biblioteca externa
            NullscentPaths.Current.EnsureBaseDirectories();
            _profileManager = new PracticeProfileManager(NullscentPaths.Current.ProfilesDirectory);
            _profileManager.Reload();
            _hudPresetManager = new HudPresetManager(NullscentPaths.Current.HudLayoutFilePath, NullscentPaths.Current.HudPresetsDirectory);
            _hudPresetManager.LoadOrDefault();
            string resolvedSongsDir = _settings.ResolveSongsDirectory();
            try
            {
                if (_stableLibrary?.Overlaps(resolvedSongsDir) == true)
                    throw new IOException("SongsDirectory apunta a la biblioteca externa.");
                Directory.CreateDirectory(resolvedSongsDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] Warning: Failed to create Songs directory at {resolvedSongsDir}: {ex.Message}");
                string fallbackSongs = NullscentPaths.Current.SongsDirectory;
                if (_stableLibrary?.Overlaps(fallbackSongs) == true) throw;
                _settings.SongsDirectory = fallbackSongs;
                resolvedSongsDir = fallbackSongs;
                Directory.CreateDirectory(fallbackSongs);
                _settings.Save();
            }

            var (skinsRoot, _) = _settings.ResolveSkinPaths();
            if (_stableLibrary?.Overlaps(skinsRoot) == true)
            {
                skinsRoot = Path.Combine(NullscentPaths.Current.DataDirectory, "LocalSkins");
                if (_stableLibrary.Overlaps(skinsRoot))
                    throw new IOException("No hay un destino local seguro para importar skins.");
                _settings.SkinsRootDirectory = skinsRoot;
            }
            try { Directory.CreateDirectory(skinsRoot); }
            catch (Exception ex) { Console.WriteLine($"[Game1] Skins directory unavailable; using internal skin: {ex.Message}"); }

            Console.WriteLine($"[Game1] Songs: {resolvedSongsDir}");
            Console.WriteLine($"[Game1] Skins: {skinsRoot}");

            // Inicializar AudioEngine (BASS)
            _audioEngine = new AudioEngine();
            if (!_audioEngine.Initialize())
            {
                Console.WriteLine("[Game1] FATAL: Failed to initialize audio engine");
                Exit();
                return;
            }
            _audioEngine.Volume = _settings.MasterVolume;
            Console.WriteLine("[Game1] Audio engine initialized");

            // Inicializar HitSoundPlayer
            _hitSoundPlayer = new HitSoundPlayer();
            _hitSoundPlayer.Initialize();
            Console.WriteLine("[Game1] Hitsound player initialized");

            // Inicializar InputManager
            _inputManager = new InputManager();
            if (!string.IsNullOrEmpty(_settings.CustomKeybinds))
            {
                _inputManager.LoadCustomKeybinds(_settings.CustomKeybinds);
                Console.WriteLine("[Game1] Loaded custom keybinds");
            }
            Console.WriteLine("[Game1] Input manager initialized");

            // Inicializar GameStateManager
            _stateManager = new GameStateManager();
            Console.WriteLine("[Game1] Game state manager initialized");

            // Inicializar servicio de actualizaciones Velopack (solo activo en builds instaladas, nunca en Portable)
            ClientNotifications.ActiveDiagnosticChannel = _settings.UpdateChannel;
            Console.WriteLine($"[Game1] Build: {AppBuildInfo.FormatBuildTag(_settings.UpdateChannel)}");
            _updateService = new NullscentUpdateService(
                NullscentPaths.Current,
                new VelopackUpdateBackend(),
                _notifications,
                () => _settings.UpdateChannel,
                () => _settings.DataSchemaVersion,
                Exit);

            base.Initialize();

            // Actualizar SwapChain a DXGI FlipDiscard + AllowTearing en modos Ventana/Borderless
            _dxgiFlip.AttachWindow(Window);
            GraphicsDevice.DeviceResetting += OnGraphicsDeviceResetting;
            GraphicsDevice.DeviceReset += OnGraphicsDeviceReset;
            _dxgiFlip.TryAttach(GraphicsDevice, _graphics.HardwareModeSwitch, _graphics.SynchronizeWithVerticalRetrace);
            if (_presentationResolution.StartupCrashGuardTriggered)
            {
                Notify("El arranque anterior con Flip Model falló; se usó Hybrid DXGI en esta sesión.", NoticeKind.Warning);
            }

            Console.WriteLine("[Game1] Initialization complete");
        }

        protected override void LoadContent()
        {
            Console.WriteLine("[Game1] Loading content...");
            Console.WriteLine($"[Game1] Graphics profile: {GraphicsDevice.GraphicsProfile}");

            _spriteBatch = new SpriteBatch(GraphicsDevice);

            // Inicializar TrueTypeFontRenderer con fuente.otf desde el directorio de instalación
            _fontRenderer = new TrueTypeFontRenderer(GraphicsDevice, _spriteBatch);
            string fontPath = NullscentPaths.Current.DefaultFontPath;

            // Textura y suscripción para transiciones suaves
            _fadeTexture = new Texture2D(GraphicsDevice, 1, 1);
            _fadeTexture.SetData(new[] { Color.Black });
            _menuCursor = new MenuCursor(GraphicsDevice);
            _performanceOverlay = new PerformanceOverlay(GraphicsDevice);
            _stateManager!.OnStateChanged += (prev, next) =>
            {
                if (next == GameState.SongSelect)
                    ResumeMenuLibrary();
                else if (next == GameState.MainMenu)
                {
                    // Share one index with Song Select. Only metadata is needed for the menu count.
                    _menuLibrarySuspended = false;
                    _libraryIndex.SetRatingsPaused(true);
                    if (!_scanPausedForImport) _libraryIndex.Resume();
                    _ = LoadBeatmapIndex();
                }
                _transitionAlpha = 1.0;
            };

            if (_fontRenderer.LoadFont(fontPath, 24))
            {
                Console.WriteLine($"[Game1] Font loaded successfully from {fontPath}");
            }
            else
            {
                Console.WriteLine($"[Game1] Failed to load font from {fontPath}");
            }

            // Inicializar SkinManager
            _skinManager = new SkinManager(GraphicsDevice);

            var (skinsRoot, selectedSkin) = _settings.ResolveSkinPaths();
            string builtInSkinsRoot = NullscentPaths.Current.BuiltInSkinsDirectory;
            _skinCatalog = new SkinCatalog(skinsRoot, builtInSkinsRoot, _settings.LegacySkinCompatibilityMode);
            _skinCatalog.SetExternalRoot(_stableLibrary?.Skins);
            _refreshSkinCatalog = true;
            if (selectedSkin != null) ActivateStoredSkin(selectedSkin);
            _fileDropManager = new FileDropManager(Window, _settings.ResolveSongsDirectory(), skinsRoot, _skinCatalog);
            _fileDropManager.OnBeatmapImported += path =>
            {
                _libraryIndex.RequestRefresh(imported: true);
                if (_stateManager?.CurrentScreen is SongSelectScreen songSelect)
                    songSelect.TriggerRescan(path);
                else if (_stateManager?.CurrentScreen is MainMenuScreen) _ = LoadBeatmapIndex();
                Notify($"Mapa importado: {Path.GetFileName(path)}");
            };
            _fileDropManager.OnSkinImported += path =>
            {
                _refreshSkinCatalog = true;
                Notify($"Skin importada: {Path.GetFileName(path)}");
            };
            _fileDropManager.OnImportError += error => Notify(error, NoticeKind.Error);
            _fileDropManager.OnImportNotice += message => Notify(message);
            _fileDropManager.OnImportStarted += name => Notify($"Importando: {name}");
            _fileDropManager.OnImportDeferred += () => Notify("Importación en cola. Empezará al volver al menú.");

            Console.WriteLine("[Game1] File drop manager initialized (drag .osz or .osk files to import!)");

            // Iniciar en el Menú Principal
            StartMainMenu();

            // Inicializar SettingsOverlay deslizable global
            _settingsOverlay = new SettingsOverlay(this, _inputManager!, _fontRenderer!);
            _settingsOverlay.Initialize();
            _hudEditorOverlay = new HudEditorOverlay(this, _hudPresetManager!, SyncSettingsFromHudLayout);
            _analyticsQueryService = new Core.Analytics.AnalyticsQueryService(
                Core.PlayerData.PlayerHistoryService.Instance,
                NullscentPaths.Current.PlayerHistoryFilePath);
            _analyticsOverlay = new PlayerAnalyticsOverlay(this, _analyticsQueryService);
            _offsetCalibrationOverlay = new OffsetCalibrationOverlay(this);
            _practiceRecommendationEngine = new Core.Analytics.PracticeRecommendationEngine();
            _unifiedScoreHistoryOverlay = new UnifiedScoreHistoryOverlay(this, _practiceRecommendationEngine);
            RefreshExternalScoreSyncConfig();
            _richPresence = new Core.Discord.DiscordRichPresenceService();
            ConfigureDiscordRichPresence();

            Console.WriteLine("[Game1] Content loaded");
        }

        /// <summary>
        /// Inicia el Menú Principal.
        /// </summary>
        private void StartMainMenu()
        {
            var mainMenuScreen = new Nullscent.Screens.MainMenuScreen(
                this,
                _inputManager!,
                _fontRenderer!
            );

            _stateManager!.ChangeState(GameState.MainMenu, mainMenuScreen);
            Console.WriteLine("[Game1] Started Main Menu");
        }

        /// <summary>
        /// Inicia la pantalla de Song Select.
        /// </summary>
        private void StartSongSelect()
        {
            var songSelectScreen = new SongSelectScreen(
                this,
                GraphicsDevice,
                _spriteBatch!,
                _stateManager!,
                _audioEngine!,
                _inputManager!,
                _hitSoundPlayer!,
                _settings
            );

            _stateManager!.PushState(songSelectScreen);
            Console.WriteLine("[Game1] Started Song Select screen");
        }

        // Finish one activation during loading, never halfway through menu interaction or first play.
        private void ActivateStoredSkin(string selected)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                var validation = _skinCatalog!.ResolveStored(selected);
                if (validation == null)
                    Notify("La skin guardada no está disponible. Se usará la interna.", NoticeKind.Warning);
                else if (!_skinManager!.TryActivate(validation))
                    Notify(validation.Errors.LastOrDefault() ?? "No se pudo activar la skin guardada.", NoticeKind.Warning);
                else
                    _hitSoundPlayer!.SkinDirectory = _skinManager.CurrentSkinDirectory;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Notify("No se pudo leer la skin guardada.", NoticeKind.Warning, ex);
            }
            Console.WriteLine($"[Perf] Stored skin including validation: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1}ms");
        }

        protected override void Update(GameTime gameTime)
        {
            long updateStartTicks = Stopwatch.GetTimestamp();
            try
            {
                double dt = gameTime.ElapsedGameTime.TotalSeconds;
                ProcessPendingDisplayTransition(dt);
                CheckExclusiveFullscreenOcclusionRecovery(dt);
                ApplyPendingWindowSize(dt);
                RefreshFrameLimit();
                UpdateLibrary();
                var pointer = GetPointerState();
                int pointerScrollDelta = pointer.ScrollWheelValue - _previousPointerScroll;
                _previousPointerScroll = pointer.ScrollWheelValue;

                // Informar estado de gameplay/preparación al actualizador (bloqueo estricto y cancelación de descarga)
                bool gameplayOrPreparing = _stateManager?.CurrentScreen is ManiaGameplayScreen
                    || (_stateManager?.CurrentScreen is SongSelectScreen selectorScreen && selectorScreen.IsPreparingGameplay);
                _updateService?.SetGameplayBusy(gameplayOrPreparing);
                if (!gameplayOrPreparing)
                    _updateService?.Update(gameTime.ElapsedGameTime.TotalSeconds);

                // Bloquear tecla Windows exclusivamente en gameplay activo con foco (nunca en Results, Pausa, Fail ni menús)
                bool blockWindowsKey = _settings.DisableWindowsKeyInGameplay
                    && IsActive
                    && !SettingsOwnInput
                    && _stateManager?.CurrentScreen is ManiaGameplayScreen activeGameplayForWinKey
                    && activeGameplayForWinKey.IsActiveGameplay;
                _windowsKeyBlocker.SetActive(blockWindowsKey, Window.Handle);

                _noticeCapturedMouse = _notifications.Update(gameTime.ElapsedGameTime.TotalSeconds,
                    pointer, IsActive, CanUseNoticeActions || SettingsOwnInput);
                if (_noticeCapturedMouse)
                    _noticeScrollOffset += pointerScrollDelta;

                // Exit con Alt+F4 (no con Escape, usado para pause)
                var keyboardState = Keyboard.GetState();
                if (keyboardState.IsKeyDown(Keys.LeftAlt) && keyboardState.IsKeyDown(Keys.F4))
                {
                    Console.WriteLine("[Game1] Exiting via Alt+F4...");
                    Exit();
                    return;
                }

                // Control rápido global de volumen (Alt+Rueda, Alt+Arriba/Abajo, Alt+M o pestaña/dock con cursor)
                bool allowVolumeEdgeTab = !_noticeCapturedMouse &&
                    (_stateManager?.CurrentScreen is not ManiaGameplayScreen activeGameplay || activeGameplay.ShowsMenuCursor || SettingsOwnInput);
                var (volCapturedPointer, volCapturedScroll) = _volumeOverlay.Update(
                    gameTime.ElapsedGameTime.TotalSeconds,
                    pointer,
                    keyboardState,
                    WindowWidth,
                    WindowHeight,
                    IsActive && !_noticeCapturedMouse,
                    allowVolumeEdgeTab,
                    () => _saveDisplayDelay = 0.35);
                _volumeCapturedMouse = volCapturedPointer;
                if ((volCapturedPointer || volCapturedScroll) && !_noticeCapturedMouse)
                    _noticeScrollOffset += pointerScrollDelta;

                // Toggle Fullscreen with Alt+Enter
                if (IsActive && (keyboardState.IsKeyDown(Keys.LeftAlt) || keyboardState.IsKeyDown(Keys.RightAlt)) &&
                    keyboardState.IsKeyDown(Keys.Enter) && !_previousKeyboardState.IsKeyDown(Keys.Enter))
                {
                    ToggleFullscreen();
                }

                // Toggle Settings Panel con Ctrl+O
                if (IsActive && (keyboardState.IsKeyDown(Keys.LeftControl) || keyboardState.IsKeyDown(Keys.RightControl)) &&
                    keyboardState.IsKeyDown(Keys.O) && _previousKeyboardState.IsKeyUp(Keys.O))
                {
                    _settingsOverlay?.Toggle();
                }

                // Toggle Analítica del jugador con F9 (solo fuera de gameplay)
                if (IsActive && keyboardState.IsKeyDown(Keys.F9) && _previousKeyboardState.IsKeyUp(Keys.F9))
                {
                    if (_analyticsOverlay?.IsOpen == true)
                        _analyticsOverlay.Close();
                    else if (_stateManager?.CurrentScreen is not ManiaGameplayScreen and not ManiaResultsScreen)
                        OpenAnalyticsOverlay();
                }

                // Toggle telemetría detallada de rendimiento con F11
                if (IsActive && keyboardState.IsKeyDown(Keys.F11) && _previousKeyboardState.IsKeyUp(Keys.F11))
                {
                    if (_settings.ShowFPS)
                        _performanceOverlay?.ToggleExpanded();
                }

                // Captura de pantalla con F12
                if (IsActive && keyboardState.IsKeyDown(Keys.F12) && _previousKeyboardState.IsKeyUp(Keys.F12))
                {
                    _takeScreenshotRequested = true;
                    Console.WriteLine("[Game1] Screenshot requested (F12)");
                }

                _previousKeyboardState = keyboardState;

                // Actualizar transición de fundido
                if (_transitionAlpha > 0)
                {
                    _transitionAlpha = Math.Max(0.0, _transitionAlpha - gameTime.ElapsedGameTime.TotalSeconds * 4.0); // 250ms de fundido
                }

                if (_hudEditorOverlay?.IsOpen == true)
                {
                    SyncOverlayRichPresence();
                    _hudEditorOverlay.Update(gameTime);
                    _audioEngine?.Update();
                    base.Update(gameTime);
                    return;
                }

                if (_analyticsOverlay?.IsOpen == true)
                {
                    SyncOverlayRichPresence();
                    _analyticsOverlay.Update(gameTime);
                    _audioEngine?.Update();
                    base.Update(gameTime);
                    return;
                }

                if (_offsetCalibrationOverlay?.IsOpen == true)
                {
                    _offsetCalibrationOverlay.Update(gameTime);
                    _audioEngine?.Update();
                    base.Update(gameTime);
                    return;
                }

                if (_unifiedScoreHistoryOverlay?.IsOpen == true)
                {
                    _unifiedScoreHistoryOverlay.Update(gameTime);
                    _audioEngine?.Update();
                    base.Update(gameTime);
                    return;
                }

                // Pausar sincronización externa de disco durante gameplay activo
                Core.Scores.UnifiedScoreLibraryService.Instance.SetGameplayActive(_stateManager?.CurrentScreen is ManiaGameplayScreen);

                bool modalBeforeUpdate = SettingsOwnInput;
                _settingsOverlay?.Update(gameTime);
                SyncOverlayRichPresence();
                bool modal = UiInputRouter.Consumed(modalBeforeUpdate, SettingsOwnInput);
                if (modal != _settingsWereModal && _stateManager?.CurrentScreen is ManiaGameplayScreen gameplay)
                    gameplay.SetSettingsSuspended(modal);
                _settingsWereModal = modal;

                if (modal)
                {
                    if (_stateManager?.CurrentScreen is not ManiaGameplayScreen)
                        _audioEngine?.Update();
                }
                else if (_stateManager?.CurrentScreen is ManiaGameplayScreen)
                    _stateManager.Update(gameTime);
                else
                {
                    _accumulatedMenuSeconds += gameTime.ElapsedGameTime.TotalSeconds;
                    if (_accumulatedMenuSeconds >= .004)
                    {
                        _menuTime.TotalGameTime = gameTime.TotalGameTime;
                        _menuTime.ElapsedGameTime = TimeSpan.FromSeconds(_accumulatedMenuSeconds);
                        _stateManager?.Update(_menuTime);
                        _accumulatedMenuSeconds = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] CRITICAL ERROR in Update: {ex.GetType().Name}: {ex.Message}");
                ClientNotifications.WriteDiagnostic(NoticeKind.Error, "Error crítico de Nullscent", ex);
                Exit();
                return;
            }
            finally
            {
                _performanceMonitor.RecordUpdateTicks(Stopwatch.GetTimestamp() - updateStartTicks);
            }

            base.Update(gameTime);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private bool IsRealForegroundWindow()
        {
            IntPtr hwnd = Window.Handle;
            return hwnd != IntPtr.Zero && IsActive && !IsWindowMinimized() && GetForegroundWindow() == hwnd;
        }

        private void CheckExclusiveFullscreenOcclusionRecovery(double dt)
        {
            if (_exclusiveRecoveryCooldown > 0)
                _exclusiveRecoveryCooldown = Math.Max(0, _exclusiveRecoveryCooldown - dt);

            bool activeNow = IsRealForegroundWindow();
            bool justActivated = activeNow && !_wasWindowActive;
            _wasWindowActive = activeNow;

            if (!activeNow || IsDisplayTransitionBusy || _exclusiveRecoveryCooldown > 0)
                return;

            if (_lastValidDisplayMode != WindowDisplayMode.ExclusiveFullscreen)
            {
                _pendingExclusivePresentRecovery = false;
                return;
            }

            bool needsRecovery = _pendingExclusivePresentRecovery
                || _dxgiFlip.NeedsExclusiveReacquire
                || _dxgiFlip.WasOccluded
                || justActivated;
            if (!needsRecovery)
                return;

            if (!_dxgiFlip.NeedsExclusiveRecovery(GraphicsDevice) && !_pendingExclusivePresentRecovery)
                return;

            if (_dxgiFlip.IsStillOccluded())
                return;

            _exclusiveRecoveryCooldown = 0.50;
            if (_dxgiFlip.IsExclusiveMode)
            {
                if (_dxgiFlip.TryReacquireExclusiveInPlace(GraphicsDevice))
                {
                    _pendingExclusivePresentRecovery = false;
                    return;
                }
                _pendingExclusivePresentRecovery = true;
                return;
            }

            // Solo cuando Win32 confirma que somos realmente la ventana en primer plano (GetForegroundWindow == Handle),
            // re-aplicar ExclusiveFullscreen sin degradar jamás a Borderless.
            _pendingExclusivePresentRecovery = false;
            _dxgiFlip.ClearOccludedFlag();
            _needsFullscreenFlagRecovery = true;
            Console.WriteLine("[Display] Foreground restored; re-applying Exclusive Fullscreen.");
            _displayController.RequestReapply(_lastValidWidth, _lastValidHeight, WindowDisplayMode.ExclusiveFullscreen);
        }

        private void InvalidateRefreshRate(object? sender, EventArgs args) => _refreshRateDirty = true;

        private void RefreshFrameLimit()
        {
            if (_refreshRateDirty)
            {
                _refreshRateDirty = false;
                _monitorRefreshRate = FramePacing.ReadRefreshRate(Window.Handle);
            }

            var limiter = _settings.EffectiveFrameLimiter;
            _frameLimit = FramePacing.Limit(limiter, _monitorRefreshRate, IsActive);
            if (IsActive && _settings.FrameLimiter == null && !_settings.VSync && _settings.FPSLimit > 0)
                _frameLimit = _settings.FPSLimit;
        }

        public void SetFrameLimiter(FrameLimiterMode mode)
        {
            bool vsync = FramePacing.UsesVSync(mode);
            if (_graphics.SynchronizeWithVerticalRetrace != vsync)
            {
                _graphics.SynchronizeWithVerticalRetrace = vsync;
                try
                {
                    ApplyGraphicsChanges();
                    if (_lastValidDisplayMode == WindowDisplayMode.ExclusiveFullscreen &&
                        (!DxgiFlipPresentation.TryReadActualSwapChainState(GraphicsDevice, out var actual) ||
                         !DisplayModeController.ValidateActualDxgiState(
                             _lastValidDisplayMode,
                             actual.HasSwapChain,
                             actual.IsWindowed,
                             actual.Width,
                             actual.Height,
                             _lastValidWidth,
                             _lastValidHeight,
                             _graphics.IsFullScreen,
                             IsFormBorderless(),
                             out _)))
                    {
                        _needsFullscreenFlagRecovery = true;
                        _displayController.TryRequestRecovery(_lastValidWidth, _lastValidHeight, _lastValidDisplayMode, out _);
                    }
                }
                catch (Exception ex) when (DisplayModeController.IsRecoverableDxgiTransitionException(ex))
                {
                    _needsFullscreenFlagRecovery = true;
                    Console.WriteLine($"[Game1] VSync toggle triggered recoverable DXGI error (0x{ex.HResult:X8}): {ex.Message}");
                    _displayController.TryRequestRecovery(_lastValidWidth, _lastValidHeight, _lastValidDisplayMode, out _);
                }
            }
            _dxgiFlip.UpdateVSync(GraphicsDevice, vsync);
            _settings.FrameLimiter = mode;
            _settings.VSync = vsync;
            _settings.FPSLimit = 0;
            RefreshFrameLimit();
            _settings.Save();
        }

        protected override bool BeginDraw()
        {
            long now = Stopwatch.GetTimestamp();
            if (_pacing.ShouldDraw(now, _frameLimit)) return base.BeginDraw();

            // Yield CPU on capped modes while keeping input updates responsive.
            if (!IsActive || _pacing.MillisecondsUntilNextFrame(now) > 1)
                System.Threading.Thread.Sleep(1);
            return false;
        }

        protected override void Draw(GameTime gameTime)
        {
            long drawStartTicks = Stopwatch.GetTimestamp();

            try
            {
                var renderTarget = GetFullscreenRenderTarget();
                if (renderTarget != null)
                    GraphicsDevice.SetRenderTarget(renderTarget);
                else
                    _dxgiFlip.RebindBackBuffer();
                if (_stateManager?.CurrentScreen == null) GraphicsDevice.Clear(Color.Black);

                // Dibujar pantalla actual
                _stateManager?.Draw(gameTime);

                // Dibujar settings overlay deslizable por encima
                _settingsOverlay?.Draw(gameTime);

                // Dibujar editor visual de HUD si está abierto (0 coste cuando está cerrado)
                if (_hudEditorOverlay?.IsOpen == true && _spriteBatch != null)
                    _hudEditorOverlay.Draw(_spriteBatch);

                // Dibujar analítica avanzada del jugador si está abierta (0 coste cuando está cerrada)
                if (_analyticsOverlay?.IsOpen == true && _spriteBatch != null)
                    _analyticsOverlay.Draw(_spriteBatch);

                // Dibujar asistente de calibración de offset si está abierto (0 coste cuando está cerrado)
                if (_offsetCalibrationOverlay?.IsOpen == true && _spriteBatch != null)
                    _offsetCalibrationOverlay.Draw(_spriteBatch);

                // Dibujar historial unificado ampliado si está abierto (0 coste cuando está cerrado)
                if (_unifiedScoreHistoryOverlay?.IsOpen == true && _spriteBatch != null)
                    _unifiedScoreHistoryOverlay.Draw(_spriteBatch);

                // Dibujar transición de fundido
                if (_transitionAlpha > 0 && _fadeTexture != null && _spriteBatch != null)
                {
                    _spriteBatch.Begin();
                    _spriteBatch.Draw(_fadeTexture, new Rectangle(0, 0, WindowWidth, WindowHeight), Color.Black * (float)_transitionAlpha);
                    _spriteBatch.End();
                }

                // Dibujar telemetría de rendimiento (FPS/frametime compacto + panel F11)
                if (_settings.ShowFPS && _fontRenderer != null && _spriteBatch != null && _performanceOverlay != null)
                {
                    double targetFps = _frameLimit > 0 ? _frameLimit : Math.Max(60, _monitorRefreshRate);
                    bool allowHover = _stateManager?.CurrentScreen is not ManiaGameplayScreen gameplayScreen
                        || gameplayScreen.ShowsMenuCursor || SettingsOwnInput;
                    _performanceOverlay.Draw(_spriteBatch, _fontRenderer, _performanceMonitor, targetFps,
                        WindowWidth, WindowHeight, GetUiMouseState().Position, allowHover);
                }

                // Dibujar control rápido global de volumen (consola de 3 canales)
                if (_fontRenderer != null && _spriteBatch != null)
                {
                    bool allowVolumeEdgeTab = _stateManager?.CurrentScreen is not ManiaGameplayScreen gameplayForVol
                        || gameplayForVol.ShowsMenuCursor || SettingsOwnInput;
                    _volumeOverlay.Draw(Ui, _spriteBatch, WindowWidth, WindowHeight, GetPointerState().Position, allowVolumeEdgeTab);
                }

                if (_spriteBatch != null && _fontRenderer != null)
                    _notifications.Draw(_spriteBatch, _fontRenderer, WindowWidth, WindowHeight);

                DrawDisplayTransitionOverlay();

                _menuCursor?.Draw(this, gameTime, SettingsOwnInput || IsHudEditorOpen || IsAnalyticsOverlayOpen ||
                    _stateManager?.CurrentScreen is not ManiaGameplayScreen gameplay || gameplay.ShowsMenuCursor);

                if (renderTarget != null)
                {
                    GraphicsDevice.SetRenderTarget(null);
                    _dxgiFlip.RebindBackBuffer();
                    _spriteBatch!.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp);
                    _spriteBatch.Draw(renderTarget, GraphicsDevice.Viewport.Bounds, Color.White);
                    _spriteBatch.End();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] CRITICAL ERROR in Draw: {ex.GetType().Name}: {ex.Message}");
                ClientNotifications.WriteDiagnostic(NoticeKind.Error, "Error crítico de Nullscent", ex);
                Exit();
                return;
            }

            finally
            {
                _performanceMonitor.RecordDrawTicks(Stopwatch.GetTimestamp() - drawStartTicks);
            }

            if (_takeScreenshotRequested)
            {
                ScreenshotHelper.TakeScreenshot(GraphicsDevice, _settings.CompressScreenshots,
                    path => _notifications.Post($"Captura guardada: {Path.GetFileName(path)}",
                        actionLabel: "Abrir carpeta de capturas",
                        action: () => Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true })),
                    ex => Notify("No se pudo guardar la captura.", NoticeKind.Error, ex));
                _takeScreenshotRequested = false;
            }

            base.Draw(gameTime);
        }

        protected override void EndDraw()
        {
            long presentStartTicks = Stopwatch.GetTimestamp();
            if (_dxgiFlip.DeviceLostDetected)
            {
                if (!_deviceLostNotified)
                {
                    _deviceLostNotified = true;
                    Notify("Se perdió el dispositivo gráfico Direct3D. Reinicia Nullscent si la imagen no responde.", NoticeKind.Error);
                }
                return;
            }

            var presentResult = _dxgiFlip.TryPresent(GraphicsDevice, _graphics.SynchronizeWithVerticalRetrace, out int presentHr);
            bool presentedSuccessfully = false;
            if (presentResult == DxgiPresentResult.DeviceLost)
            {
                if (!_deviceLostNotified)
                {
                    _deviceLostNotified = true;
                    Notify($"Se perdió el dispositivo gráfico Direct3D (0x{presentHr:X8}). Reinicia Nullscent si la imagen no responde.", NoticeKind.Error);
                }
                return;
            }
            else if (presentResult == DxgiPresentResult.FallbackToMonoGame)
            {
                if (presentHr != 0 && _lastValidDisplayMode == WindowDisplayMode.ExclusiveFullscreen)
                {
                    _pendingExclusivePresentRecovery = true;
                    _needsFullscreenFlagRecovery = true;
                }
                base.EndDraw();
                presentedSuccessfully = !_dxgiFlip.DeviceLostDetected;
            }
            else
            {
                presentedSuccessfully = true;
            }

            if (presentedSuccessfully && !_firstFramePresented)
            {
                _firstFramePresented = true;
                PresentationBackendPolicy.MarkFirstFramePresented(NullscentPaths.Current.CacheDirectory);
            }
            double targetFps = _frameLimit > 0 ? _frameLimit : Math.Max(60, _monitorRefreshRate);
            _performanceMonitor.RecordPresentTicks(Stopwatch.GetTimestamp() - presentStartTicks, targetFps);
            MenuFrameSummary? menu = !IsActive || _menuLibrarySuspended || _transitionAlpha > 0 ? null :
                _stateManager?.CurrentScreen switch
                {
                    MainMenuScreen => _mainFrames,
                    SongSelectScreen => _selectorFrames,
                    _ => null
                };
            // Skip the first interval after changing screens or regaining focus.
            if (menu != null && menu == _previousMenu && _performanceMonitor.SampleCount > 0)
                menu.Add(_performanceMonitor.GetChronologicalSample(_performanceMonitor.SampleCount - 1),
                    _libraryIndex.IsWorking || _skinCatalogRefresh is { IsCompleted: false } || _fileDropManager?.IsBusy == true, _frameLimit);
            _previousMenu = menu;
        }

        private RenderTarget2D? GetFullscreenRenderTarget()
        {
            var size = RenderSize;
            var presentation = GraphicsDevice.PresentationParameters;
            if (size.X == presentation.BackBufferWidth && size.Y == presentation.BackBufferHeight)
            {
                _fullscreenRenderTarget?.Dispose();
                _fullscreenRenderTarget = null;
            }
            else if (_fullscreenRenderTarget?.Width != size.X || _fullscreenRenderTarget.Height != size.Y)
            {
                _fullscreenRenderTarget?.Dispose();
                _fullscreenRenderTarget = new RenderTarget2D(GraphicsDevice, size.X, size.Y);
            }

            return _fullscreenRenderTarget;
        }

        public void ApplyResolution(int width, int height, bool fullscreen)
        {
            WindowDisplayMode mode = fullscreen
                ? (_settings.DisplayMode == WindowDisplayMode.Borderless ? WindowDisplayMode.Borderless : WindowDisplayMode.ExclusiveFullscreen)
                : WindowDisplayMode.Windowed;
            ApplyDisplayMode(width, height, mode);
        }

        public void ApplyDisplayMode(int width, int height, WindowDisplayMode mode)
        {
            _pendingWindowSize = null;
            _displayController.Request(width, height, mode);
        }

        internal void OpenHudEditor()
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen || _menuLibrarySuspended)
            {
                Notify("Cierra la partida actual antes de abrir el editor visual de HUD.", NoticeKind.Warning);
                return;
            }
            if (_settingsOverlay?.IsOpen == true)
                _settingsOverlay.Toggle();
            if (_analyticsOverlay?.IsOpen == true)
                _analyticsOverlay.Close();
            _hudEditorOverlay?.Open();
        }

        internal void OpenAnalyticsOverlay(
            string? beatmapKey = null,
            System.Collections.Generic.IReadOnlyList<Nullscent.Rulesets.Mania.Scoring.HitErrorSample>? liveSamples = null,
            int keyCount = 4,
            double rate = 1.0,
            string? contextLabel = null,
            PlayerAnalyticsOverlay.AnalyticsTab? initialTab = null)
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen)
            {
                Notify("Analítica no disponible durante gameplay activo.", NoticeKind.Warning);
                return;
            }
            if (_settingsOverlay?.IsOpen == true)
                _settingsOverlay.Toggle();
            if (_hudEditorOverlay?.IsOpen == true)
                _hudEditorOverlay.CloseWithoutSaving();
            _analyticsOverlay?.Open(beatmapKey, liveSamples, keyCount, rate, contextLabel, initialTab);
        }

        internal void OpenOffsetCalibration()
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen)
            {
                Notify("Cierra o pausa la partida para abrir el asistente de calibración de offset.");
                return;
            }
            if (_settingsOverlay?.IsOpen == true)
                _settingsOverlay.Toggle();
            if (_hudEditorOverlay?.IsOpen == true)
                _hudEditorOverlay.CloseWithoutSaving();
            if (_analyticsOverlay?.IsOpen == true)
                _analyticsOverlay.Close();
            _offsetCalibrationOverlay?.Open();
        }

        internal void RefreshExternalScoreSyncConfig()
        {
            string? stableDir = _stableLibrary?.Root ?? _settings.StableLibraryPath;
            string? lazerDir = string.IsNullOrWhiteSpace(_settings.OsuLazerExportsPath) ? null : _settings.OsuLazerExportsPath;
            Core.Scores.UnifiedScoreLibraryService.Instance.Configure(_settings.EnableExternalScoreSync, stableDir, lazerDir);
        }

        internal void OpenUnifiedScoreHistory(
            BeatmapDifficulty? difficulty,
            double currentRate,
            System.Collections.Generic.IReadOnlyList<BeatmapDifficulty>? libraryCandidates,
            Core.Scores.UnifiedScoreEntry? preselectScore = null,
            UnifiedScoreHistoryOverlay.OverlayTab initialTab = UnifiedScoreHistoryOverlay.OverlayTab.History,
            Action<Core.Scores.UnifiedScoreEntry>? onPlayReplay = null,
            Action<double>? onApplyRate = null,
            Action<string>? onSelectBeatmapPath = null)
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen)
            {
                Notify("Sal de la partida para abrir el historial unificado.");
                return;
            }
            if (_settingsOverlay?.IsOpen == true)
                _settingsOverlay.Toggle();
            if (_hudEditorOverlay?.IsOpen == true)
                _hudEditorOverlay.CloseWithoutSaving();
            if (_analyticsOverlay?.IsOpen == true)
                _analyticsOverlay.Close();
            if (_offsetCalibrationOverlay?.IsOpen == true)
                _offsetCalibrationOverlay.Close();
            _unifiedScoreHistoryOverlay?.Open(difficulty, currentRate, libraryCandidates, preselectScore, initialTab, onPlayReplay, onApplyRate, onSelectBeatmapPath);
        }

        internal void ApplyHudPreset(string presetName)
        {
            if (_hudPresetManager == null) return;
            var preset = HudPresetManager.CreateBuiltInPreset(presetName);
            _hudPresetManager.SaveActiveLayout(preset);
            SyncSettingsFromHudLayout(preset);
            Notify($"Preset de HUD aplicado: {preset.Name}");
        }

        internal void SyncSettingsFromHudLayout(HudLayoutPreset layout)
        {
            var err = layout.FindWidget("hit-error-bar");
            if (err != null) _settings.ShowHitErrorBar = err.Enabled;
            var ko = layout.FindWidget("key-overlay");
            if (ko != null)
            {
                _settings.KeyOverlayVisibility = !ko.Enabled ? KeyOverlayVisibility.Off
                    : (ko.VisibilityScope.HasFlag(HudVisibilityScope.Gameplay) ? KeyOverlayVisibility.Always : KeyOverlayVisibility.ReplaysOnly);
                _settings.KeyOverlayStyle = string.Equals(ko.VisualStyle, "Compact", StringComparison.OrdinalIgnoreCase)
                    ? KeyOverlayStyle.Compact : KeyOverlayStyle.Flow;
                _settings.KeyOverlayScale = Math.Clamp(ko.Scale, 0.5f, 1.5f);
            }
            var pc = layout.FindWidget("practice-counters");
            if (pc != null) _settings.ShowPracticeCounters = pc.Enabled;
            var ls = layout.FindWidget("live-stats");
            if (ls != null) _settings.ShowLiveStatsHud = ls.Enabled;
            var mp = layout.FindWidget("map-progress");
            if (mp != null)
            {
                _settings.MapProgressStyle = !mp.Enabled ? MapProgressStyle.Off
                    : string.Equals(mp.VisualStyle, "BarWithText", StringComparison.OrdinalIgnoreCase) ? MapProgressStyle.BarWithText
                    : string.Equals(mp.VisualStyle, "Circular", StringComparison.OrdinalIgnoreCase) ? MapProgressStyle.Circular
                    : MapProgressStyle.HorizontalBar;
            }
            _settings.Save();
        }

        internal bool ApplyPracticeProfile(string profileName)
        {
            if (_profileManager == null) return false;
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen || _menuLibrarySuspended)
            {
                Notify("No se puede cambiar de perfil durante gameplay o preparación de mapas.", NoticeKind.Warning);
                return false;
            }
            var profile = _profileManager.FindByName(profileName);
            if (profile == null) return false;

            bool ok = _profileManager.TryApplyToSettings(
                profile,
                _settings,
                () => _settings.TrySave(),
                skinDir => { if (!string.IsNullOrWhiteSpace(skinDir)) SelectSkin(skinDir); });
            if (ok)
            {
                if (!string.IsNullOrWhiteSpace(profile.LinkedHudPresetName))
                    ApplyHudPreset(profile.LinkedHudPresetName);
                Notify($"Perfil de práctica aplicado: {profile.Name}");
            }
            else
            {
                Notify("No se pudo guardar la configuración al aplicar el perfil; se conservaron los ajustes previos.", NoticeKind.Error);
            }
            return ok;
        }

        public bool SetPresentationBackend(PresentationBackend backend)
        {
            if (!Enum.IsDefined(backend))
                return false;

            if (_stateManager?.CurrentScreen is ManiaGameplayScreen || _menuLibrarySuspended)
            {
                Notify("No se puede cambiar el backend de presentación durante gameplay o preparación de mapas.", NoticeKind.Warning);
                return false;
            }

            if (_settings.PresentationBackend == backend)
                return true;

            var previous = _settings.PresentationBackend;
            _settings.PresentationBackend = backend;
            if (!_settings.TrySave())
            {
                _settings.PresentationBackend = previous;
                Notify("No se pudo guardar el backend de presentación.", NoticeKind.Error);
                return false;
            }

            string label = PresentationBackendPolicy.FormatLabel(backend);
            Console.WriteLine(
                $"[Game1] Presentation backend preference saved: {backend} (active={_presentationResolution.EffectiveBackend}, " +
                $"cliOverride={_presentationResolution.HasCliOverride}, restartRequired={PresentationBackendRestartRequired})");

            string legacyNote = backend == PresentationBackend.LegacyDxgi
                ? " Aviso: Legacy DXGI puede reportar más FPS sin traducirse necesariamente en menor latencia de presentación o mayor fluidez visible."
                : string.Empty;

            if (_presentationResolution.HasCliOverride)
            {
                Notify($"Preferencia guardada: {label}. Esta sesión usa un argumento CLI temporal; se aplicará al iniciar normalmente.{legacyNote}");
            }
            else if (PresentationBackendRestartRequired)
            {
                _notifications.Post(
                    $"Backend de presentación: {label}. Requiere reiniciar Nullscent para aplicarse.{legacyNote}",
                    backend == PresentationBackend.LegacyDxgi ? NoticeKind.Warning : NoticeKind.Info,
                    actionLabel: "Reiniciar ahora",
                    action: RequestControlledRestart);
            }
            else
            {
                Notify($"Backend de presentación configurado en {label} (ya activo en esta sesión).{legacyNote}",
                    backend == PresentationBackend.LegacyDxgi ? NoticeKind.Warning : NoticeKind.Info);
            }

            return true;
        }

        public void RequestControlledRestart()
        {
            if (_stateManager?.CurrentScreen is ManiaGameplayScreen || _menuLibrarySuspended)
            {
                Notify("Termina o sal del mapa actual antes de reiniciar Nullscent.", NoticeKind.Warning);
                return;
            }

            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    Notify("Cierra y vuelve a abrir Nullscent manualmente para aplicar el cambio.", NoticeKind.Warning);
                    return;
                }

                var psi = new ProcessStartInfo(exePath)
                {
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                    UseShellExecute = true
                };
                if (NullscentPaths.Current.Mode == NullscentRuntimeMode.Portable)
                    psi.ArgumentList.Add("--portable");

                _settings.Save();
                Process.Start(psi);
                Exit();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] Controlled restart failed: {ex.Message}");
                Notify("No se pudo reiniciar automáticamente; cierra y abre Nullscent manualmente.", NoticeKind.Warning, ex);
            }
        }

        internal bool HandleWinFormsThreadException(Exception ex)
        {
            if (DisplayModeController.IsDeviceLostException(ex))
            {
                Console.WriteLine($"[Game1] CRITICAL: Direct3D device lost in WinForms thread (HRESULT 0x{ex.HResult:X8}): {ex.Message}");
                _dxgiFlip.DisableForSession();
                return false;
            }

            if (!DisplayModeController.IsRecoverableDxgiTransitionException(ex))
                return false;

            _needsFullscreenFlagRecovery = true;
            if (_resetInProgress)
            {
                _resetInProgress = false;
                _dxgiFlip.TryRecoverAfterInterruptedReset(GraphicsDevice, _graphics.SynchronizeWithVerticalRetrace);
            }

            bool isMinimized = IsWindowMinimized();
            Console.WriteLine(
                $"[Game1] Recoverable DXGI WinForms exception caught (HRESULT 0x{ex.HResult:X8}, " +
                $"mode={_lastValidDisplayMode}, active={IsActive}, minimized={isMinimized}): {ex.Message}");
            Console.WriteLine(ex.StackTrace);
            ClientNotifications.WriteDiagnostic(NoticeKind.Warning, "Error de transición DXGI recuperado", ex);

            // Si estamos en ExclusiveFullscreen y Windows/DWM (Win+Shift+S, Alt+Tab, UAC) rechazó temporalmente
            // SetFullscreenState durante WM_SIZE (0x887A0022 / 0x887A002A), NO cambiar jamás a Borderless
            // automáticamente: marcar para re-adquirir ExclusiveFullscreen en cuanto la ventana recupere el foco.
            bool transientExclusiveEjection = _lastValidDisplayMode == WindowDisplayMode.ExclusiveFullscreen
                && (ex.HResult == DisplayModeController.DxgiErrorNotCurrentlyAvailable
                    || ex.HResult == DisplayModeController.DxgiErrorModeChangeInProgress
                    || ex.HResult == DisplayModeController.DxgiErrorInvalidCall);
            if (transientExclusiveEjection)
            {
                _pendingExclusivePresentRecovery = true;
                _exclusiveRecoveryCooldown = 0.35;
                Console.WriteLine("[Game1] Transient Exclusive Fullscreen ejection (Win+Shift+S / DWM); keeping ExclusiveFullscreen and deferring re-acquire.");
                return true;
            }

            if (_displayController.TryRequestRecovery(_lastValidWidth, _lastValidHeight, _lastValidDisplayMode, out var fallbackMode))
            {
                string modeLabel = fallbackMode == WindowDisplayMode.Borderless ? "Borderless" : "Ventana";
                Notify($"DirectX rechazó la transición de pantalla completa; recuperando en modo {modeLabel}.", NoticeKind.Warning);
            }
            else
            {
                Console.WriteLine("[Game1] DXGI recovery budget reached; keeping current display state without further retries.");
            }
            return true;
        }

        private bool IsWindowMinimized()
        {
            if (System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form &&
                form.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                return true;

            var bounds = Window.ClientBounds;
            return bounds.Width <= 0 || bounds.Height <= 0;
        }

        private bool IsFormBorderless()
        {
            if (System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form)
                return form.FormBorderStyle == System.Windows.Forms.FormBorderStyle.None;
            return _graphics.IsFullScreen && !_graphics.HardwareModeSwitch;
        }

        private WindowDisplayMode? _cachedResMode;
        private System.Drawing.Rectangle _cachedResMonitorBounds;
        private System.Collections.Generic.List<(int Width, int Height, string Label)>? _cachedResList;

        internal System.Collections.Generic.IReadOnlyList<(int Width, int Height, string Label)> GetAvailableResolutions(WindowDisplayMode mode)
        {
            var screen = System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form
                ? System.Windows.Forms.Screen.FromHandle(form.Handle)
                : System.Windows.Forms.Screen.PrimaryScreen;
            var bounds = screen?.Bounds ?? new System.Drawing.Rectangle(0, 0,
                GraphicsAdapter.DefaultAdapter.CurrentDisplayMode.Width,
                GraphicsAdapter.DefaultAdapter.CurrentDisplayMode.Height);

            if (_cachedResList != null && _cachedResMode == mode && _cachedResMonitorBounds == bounds)
                return _cachedResList;

            int monitorW = Math.Max(800, bounds.Width);
            int monitorH = Math.Max(600, bounds.Height);
            var result = new System.Collections.Generic.List<(int Width, int Height, string Label)>();

            if (mode == WindowDisplayMode.Borderless)
            {
                result.Add((monitorW, monitorH, $"{monitorW}x{monitorH} (Nativa)"));
            }
            else if (mode == WindowDisplayMode.ExclusiveFullscreen)
            {
                // Modos realmente soportados por la salida gráfica activa (incluyendo DSR/VSR si el adaptador los expone).
                var seen = new System.Collections.Generic.HashSet<(int, int)>();
                var supported = new System.Collections.Generic.List<(int W, int H)>();
                foreach (var pair in GetSupportedAdapterResolutions())
                {
                    if (pair.Width >= 800 && pair.Height >= 600 && seen.Add(pair))
                        supported.Add(pair);
                }
                supported.Sort((a, b) =>
                {
                    int cmp = (b.W * b.H).CompareTo(a.W * a.H);
                    return cmp != 0 ? cmp : b.W.CompareTo(a.W);
                });
                foreach (var (w, h) in supported)
                {
                    string tag = (w == monitorW && h == monitorH) ? "Nativa" : FormatAspectTag(w, h);
                    result.Add((w, h, $"{w}x{h} ({tag})"));
                }
                if (result.Count == 0)
                    result.Add((monitorW, monitorH, $"{monitorW}x{monitorH} (Nativa)"));
            }
            else
            {
                // Modo Windowed: resoluciones estándar que caben en el monitor actual (multimonitor/DPI safe).
                var windowedPresets = new (int W, int H)[]
                {
                    (1920, 1080), (1600, 900), (1366, 768), (1360, 768), (1280, 720),
                    (1440, 1080), (1280, 960), (1024, 768), (800, 600)
                };
                bool hasNative = false;
                foreach (var (w, h) in windowedPresets)
                {
                    if (w <= monitorW && h <= monitorH)
                    {
                        if (w == monitorW && h == monitorH) hasNative = true;
                        result.Add((w, h, $"{w}x{h} ({FormatAspectTag(w, h)})"));
                    }
                }
                if (!hasNative)
                    result.Insert(0, (monitorW, monitorH, $"{monitorW}x{monitorH} (Nativa)"));
            }

            _cachedResMode = mode;
            _cachedResMonitorBounds = bounds;
            _cachedResList = result;
            return result;
        }

        private static string FormatAspectTag(int w, int h)
        {
            double ratio = (double)w / Math.Max(1, h);
            if (Math.Abs(ratio - (16.0 / 9.0)) < 0.05) return "16:9";
            if (Math.Abs(ratio - (16.0 / 10.0)) < 0.05) return "16:10";
            if (Math.Abs(ratio - (4.0 / 3.0)) < 0.05) return "4:3";
            if (Math.Abs(ratio - (21.0 / 9.0)) < 0.08) return "21:9";
            return "Personalizada";
        }

        private static System.Collections.Generic.List<(int Width, int Height)> GetSupportedAdapterResolutions()
        {
            var list = new System.Collections.Generic.List<(int Width, int Height)>();
            try
            {
                foreach (var mode in GraphicsAdapter.DefaultAdapter.SupportedDisplayModes)
                {
                    var pair = (mode.Width, mode.Height);
                    if (!list.Contains(pair))
                        list.Add(pair);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] Unable to enumerate SupportedDisplayModes: {ex.Message}");
            }
            return list;
        }

        private static string FormatDisplayModeShort(WindowDisplayMode mode) => mode switch
        {
            WindowDisplayMode.ExclusiveFullscreen => "Pantalla completa",
            WindowDisplayMode.Borderless => "Sin bordes",
            _ => "Ventana"
        };

        private void DrawDisplayTransitionOverlay()
        {
            if (_displayFadePhase == DisplayFadePhase.None || _spriteBatch == null || _fadeTexture == null)
                return;

            double t = Math.Clamp(_displayFadeProgress, 0.0, 1.0);
            float alpha = _displayFadePhase == DisplayFadePhase.FadeOut
                ? (float)(t * t * (3.0 - 2.0 * t))
                : (float)(1.0 - (1.0 - Math.Pow(1.0 - t, 3.0)));
            if (alpha <= 0.005f)
                return;

            var ui = Ui;
            var palette = ui.Theme.Colors;
            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);
            _spriteBatch.Draw(_fadeTexture, new Rectangle(0, 0, WindowWidth, WindowHeight), palette.Canvas * (alpha * 0.96f));

            if (_fontRenderer != null && !string.IsNullOrEmpty(_displayTransitionLabel) && alpha > 0.30f)
            {
                float badgeAlpha = Math.Clamp((alpha - 0.30f) / 0.70f, 0f, 1f);
                ui.Use(UiType.Label);
                var textSize = _fontRenderer.MeasureText(_displayTransitionLabel);
                int padX = 22, padY = 12;
                int boxW = (int)MathF.Ceiling(textSize.X) + padX * 2;
                int boxH = (int)MathF.Ceiling(textSize.Y) + padY * 2;
                var box = new Rectangle((WindowWidth - boxW) / 2, (WindowHeight - boxH) / 2, boxW, boxH);
                _fontRenderer.DrawBox(box, palette.Panel * badgeAlpha);
                _fontRenderer.DrawBoxBorder(box, palette.Accent * (badgeAlpha * 0.85f), 1);
                _fontRenderer.DrawTextCentered(_displayTransitionLabel, box.Center.X, box.Center.Y, palette.Text * badgeAlpha);
            }
            _spriteBatch.End();
        }

        private void ProcessPendingDisplayTransition(double elapsedSeconds)
        {
            double dt = double.IsFinite(elapsedSeconds) && elapsedSeconds > 0 ? Math.Min(elapsedSeconds, 0.05) : 0.016;

            if (_displayFadePhase == DisplayFadePhase.FadeIn)
            {
                _displayFadeProgress += dt / DisplayFadeInSeconds;
                if (_displayFadeProgress >= 1.0)
                {
                    _displayFadePhase = DisplayFadePhase.None;
                    _displayFadeProgress = 0.0;
                    _displayTransitionLabel = string.Empty;
                }
                else
                {
                    return;
                }
            }

            if (_displayFadePhase == DisplayFadePhase.FadeOut && _stagedDisplayRequest.HasValue)
            {
                _displayFadeProgress += dt / DisplayFadeOutSeconds;
                if (_displayFadeProgress < 1.0)
                    return;

                var staged = _stagedDisplayRequest.Value;
                _stagedDisplayRequest = null;

                // Revalidar foco y minimización justo antes de ejecutar la transición DXGI:
                // durante los 110 ms de FadeOut el usuario pudo hacer Alt+Tab o minimizar.
                if (IsWindowMinimized() || (staged.Mode == WindowDisplayMode.ExclusiveFullscreen && !IsActive))
                {
                    if (_dxgiDiagEnabled)
                        Console.WriteLine($"[DisplayDiag] Deferred staged transition after FadeOut (mode={staged.Mode}, active={IsActive}, minimized={IsWindowMinimized()})");
                    _displayController.DeferInFlightTransition(staged);
                    _displayFadePhase = DisplayFadePhase.FadeIn;
                    _displayFadeProgress = 0.0;
                    return;
                }

                bool succeeded = false;
                try
                {
                    succeeded = ExecuteDisplayTransition(staged);
                }
                finally
                {
                    double endSeconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    _displayController.EndTransition(endSeconds, succeeded, staged.IsRecovery);
                    _displayFadePhase = DisplayFadePhase.FadeIn;
                    _displayFadeProgress = 0.0;
                }
                return;
            }

            if (_displayFadePhase == DisplayFadePhase.None && _pendingSpontaneousFlipAttach && !_applyingDisplayMode)
            {
                if (IsWindowMinimized())
                {
                    // No consumir el cooldown mientras está minimizada; esperar a que se restaure.
                    _spontaneousAttachCooldown = 0.06;
                }
                else
                {
                    _spontaneousAttachCooldown -= dt;
                    if (_spontaneousAttachCooldown <= 0.0)
                    {
                        _pendingSpontaneousFlipAttach = false;
                        if (DxgiFlipPresentation.TryReadActualSwapChainState(GraphicsDevice, out var actual) &&
                            actual.HasSwapChain)
                        {
                            _dxgiFlip.TryAttach(GraphicsDevice, !actual.IsWindowed, _graphics.SynchronizeWithVerticalRetrace, _activeTransitionId, "SpontaneousResize");
                        }
                    }
                }
            }

            double nowSeconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            if (!_displayController.TryBeginNextTransition(
                    IsActive,
                    IsWindowMinimized(),
                    _lastValidWidth,
                    _lastValidHeight,
                    _lastValidDisplayMode,
                    nowSeconds,
                    out var request))
            {
                return;
            }

            _displayTransitionLabel = $"{request.Width}×{request.Height} · {FormatDisplayModeShort(request.Mode)}";

            // Recuperaciones de emergencia se ejecutan sin demora y luego hacen FadeIn suave.
            if (request.IsRecovery)
            {
                bool succeeded = false;
                try
                {
                    succeeded = ExecuteDisplayTransition(request);
                }
                finally
                {
                    double endSeconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    _displayController.EndTransition(endSeconds, succeeded, request.IsRecovery);
                    _displayFadePhase = DisplayFadePhase.FadeIn;
                    _displayFadeProgress = 0.0;
                }
                return;
            }

            _stagedDisplayRequest = request;
            _displayFadePhase = DisplayFadePhase.FadeOut;
            _displayFadeProgress = 0.0;
        }

        private void SetDisplayParameters(int width, int height, WindowDisplayMode mode)
        {
            bool fullscreen = mode != WindowDisplayMode.Windowed;
            if (!fullscreen && System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form)
            {
                // A decorated window cannot use the whole desktop as its client area.
                var work = System.Windows.Forms.Screen.FromHandle(form.Handle).WorkingArea;
                if (!_lastValidFullscreen) _windowChrome = form.Size - form.ClientSize;
                var chrome = _windowChrome;
                width = Math.Min(width, Math.Max(1, work.Width - chrome.Width));
                height = Math.Min(height, Math.Max(1, work.Height - chrome.Height));
            }

            _graphics.HardwareModeSwitch = mode == WindowDisplayMode.ExclusiveFullscreen;
            _graphics.PreferredBackBufferWidth = width;
            _graphics.PreferredBackBufferHeight = height;
            _graphics.IsFullScreen = fullscreen;
        }

        private bool ExecuteDisplayTransition(DisplayTransitionRequest request)
        {
            int width = request.Width;
            int height = request.Height;
            WindowDisplayMode mode = request.Mode;

            _activeTransitionId = ++_displayTransitionSeq;
            if (_dxgiDiagEnabled)
                Console.WriteLine($"[DisplayDiag] Begin tx={_activeTransitionId} requested={width}x{height} mode={mode} recovery={request.IsRecovery} prev={_lastValidWidth}x{_lastValidHeight}/{_lastValidDisplayMode} thread={Environment.CurrentManagedThreadId}");

            // Validate hardware fullscreen resolutions before calling DXGI SetFullscreenState.
            // If the current resolution came from a taskbar/chrome-clamped window (e.g. 1360x705),
            // snap to the nearest supported fullscreen display mode (e.g. 1360x768) instead of failing.
            if (mode == WindowDisplayMode.ExclusiveFullscreen)
            {
                var supported = GetSupportedAdapterResolutions();
                var currentMode = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
                var resolved = DisplayModeController.ResolveExclusiveResolution(
                    width, height, supported, currentMode.Width, currentMode.Height);

                if (resolved.HasValue)
                {
                    if (resolved.Value.Width != width || resolved.Value.Height != height)
                    {
                        Console.WriteLine($"[Game1] ExclusiveFullscreen snapped {width}x{height} -> {resolved.Value.Width}x{resolved.Value.Height} (adapter supported mode).");
                        width = resolved.Value.Width;
                        height = resolved.Value.Height;
                    }
                }
                else
                {
                    Console.WriteLine($"[Game1] ExclusiveFullscreen {width}x{height} has no supported adapter modes; degrading to Borderless.");
                    mode = WindowDisplayMode.Borderless;
                    Notify("No se encontraron resoluciones de Fullscreen exclusivo; usando Borderless.", NoticeKind.Warning);
                }
            }

            try
            {
                if (mode != WindowDisplayMode.Windowed)
                    Window.AllowUserResizing = false;

                // Si un SetHardwareFullscreen anterior falló en MonoGame 3.8.4.1, WinFormsGameWindow._switchingFullScreen
                // puede haber quedado en true porque EnterFullScreen no usa try/finally.
                // Para limpiarlo usando solo la API pública de MonoGame, forzamos un cruce real de IsFullScreen
                // cuando el modo destino tiene el mismo booleano IsFullScreen que el estado previo.
                if (_needsFullscreenFlagRecovery)
                {
                    bool targetFullscreen = mode != WindowDisplayMode.Windowed;
                    if (mode == WindowDisplayMode.Borderless)
                    {
                        SetDisplayParameters(Math.Max(640, Math.Min(width, 1280)), Math.Max(480, Math.Min(height, 720)), WindowDisplayMode.Windowed);
                        ApplyGraphicsChanges(attachFlip: false);
                    }
                    else if (!targetFullscreen && !_lastValidFullscreen)
                    {
                        var dm = GraphicsAdapter.DefaultAdapter.CurrentDisplayMode;
                        SetDisplayParameters(dm.Width, dm.Height, WindowDisplayMode.Borderless);
                        ApplyGraphicsChanges(attachFlip: false);
                    }
                }
                else if ((_lastValidDisplayMode == WindowDisplayMode.ExclusiveFullscreen &&
                          (mode == WindowDisplayMode.ExclusiveFullscreen || mode == WindowDisplayMode.Borderless)) ||
                         (_lastValidDisplayMode == WindowDisplayMode.Borderless &&
                          mode == WindowDisplayMode.ExclusiveFullscreen))
                {
                    // En MonoGame 3.8.4.1, cambiar entre modos con IsFullScreen == true (Exclusive <-> Exclusive,
                    // Exclusive <-> Borderless) puede omitir el cruce limpio de Enter/ExitFullScreen o disparar
                    // WM_SIZE con el tamaño previo. Pasar brevemente por Windowed sin adjuntar FlipDiscard
                    // garantiza una transición limpia y evita dobles SwapChains exclusivos.
                    SetDisplayParameters(Math.Max(640, Math.Min(width, 1280)), Math.Max(480, Math.Min(height, 720)), WindowDisplayMode.Windowed);
                    ApplyGraphicsChanges(attachFlip: false);
                }

                SetDisplayParameters(width, height, mode);
                ApplyGraphicsChanges();
                _needsFullscreenFlagRecovery = false;
                Window.AllowUserResizing = mode == WindowDisplayMode.Windowed;

                // Validar estado real del SwapChain DXGI antes de actualizar _lastValid* o persistir settings.json.
                // Si la consulta del SwapChain falla, nunca dar la transición por válida ni persistir ajustes.
                if (!DxgiFlipPresentation.TryReadActualSwapChainState(GraphicsDevice, out var actualState))
                {
                    Console.WriteLine($"[Game1] DXGI state query failed after transition ({mode}, requested {width}x{height}); refusing to persist unverified display state.");
                    _needsFullscreenFlagRecovery = true;
                    if (_displayController.TryRequestRecovery(width, height, mode, out var fallbackMode))
                    {
                        string label = fallbackMode == WindowDisplayMode.Borderless ? "Borderless" : "Ventana";
                        Notify($"No se pudo verificar el estado DXGI para {mode}; recuperando en modo {label}.", NoticeKind.Warning);
                    }
                    return false;
                }

                if (!DisplayModeController.ValidateActualDxgiState(
                        mode,
                        actualState.HasSwapChain,
                        actualState.IsWindowed,
                        actualState.Width,
                        actualState.Height,
                        expectedWidth: mode == WindowDisplayMode.ExclusiveFullscreen ? width : 0,
                        expectedHeight: mode == WindowDisplayMode.ExclusiveFullscreen ? height : 0,
                        actualIsFullScreenFlag: _graphics.IsFullScreen,
                        isBorderlessWindow: IsFormBorderless(),
                        out string? mismatchReason))
                {
                    Console.WriteLine($"[Game1] DXGI state validation mismatch after transition ({mode}): {mismatchReason}");
                    _needsFullscreenFlagRecovery = true;
                    if (_displayController.TryRequestRecovery(width, height, mode, out var fallbackMode))
                    {
                        string label = fallbackMode == WindowDisplayMode.Borderless ? "Borderless" : "Ventana";
                        Notify($"DirectX no confirmó el modo {mode}; recuperando en modo {label}.", NoticeKind.Warning);
                    }
                    return false;
                }

                _lastValidWidth = width;
                _lastValidHeight = height;
                _lastValidDisplayMode = mode;
                _lastValidFullscreen = mode != WindowDisplayMode.Windowed;
                _refreshRateDirty = true;

                if (_settings.WindowWidth != width || _settings.WindowHeight != height ||
                    _settings.EffectiveDisplayMode != mode || _settings.Fullscreen != _lastValidFullscreen)
                {
                    _settings.WindowWidth = width;
                    _settings.WindowHeight = height;
                    _settings.DisplayMode = mode;
                    _settings.Fullscreen = _lastValidFullscreen;
                    _settings.Save();
                }

                Console.WriteLine(
                    $"[Game1] Display applied & verified: {WindowWidth}x{WindowHeight} (requested {width}x{height}, mode: {mode}, " +
                    $"hardwareModeSwitch: {_graphics.HardwareModeSwitch}, flipActive: {_dxgiFlip.IsActive}, recovery: {request.IsRecovery})");
                return true;
            }
            catch (Exception ex)
            {
                if (DisplayModeController.IsDeviceLostException(ex))
                {
                    Console.WriteLine($"[Game1] CRITICAL: Direct3D device lost during display transition (HRESULT 0x{ex.HResult:X8}): {ex.Message}");
                    ClientNotifications.WriteDiagnostic(NoticeKind.Error, "Pérdida de dispositivo Direct3D", ex);
                    _dxgiFlip.DisableForSession();
                    if (!_deviceLostNotified)
                    {
                        _deviceLostNotified = true;
                        Notify($"Se perdió el dispositivo gráfico Direct3D (0x{ex.HResult:X8}). Reinicia Nullscent.", NoticeKind.Error);
                    }
                    return false;
                }

                _needsFullscreenFlagRecovery = true;
                Console.WriteLine($"[Game1] Display transition failed ({width}x{height} Mode={mode}, HRESULT 0x{ex.HResult:X8}): {ex.Message}");
                Console.WriteLine(ex.StackTrace);
                ClientNotifications.WriteDiagnostic(NoticeKind.Warning, $"Error al cambiar modo de pantalla ({mode})", ex);

                // Si ExclusiveFullscreen fue rechazado de forma transitoria (p. ej. Win+Shift+S / overlay DWM aún cerrando),
                // NO degradar automáticamente a Borderless: mantener ExclusiveFullscreen y reintentar al recuperar foreground.
                bool transientExclusive = mode == WindowDisplayMode.ExclusiveFullscreen &&
                    (ex.HResult == DisplayModeController.DxgiErrorNotCurrentlyAvailable ||
                     ex.HResult == DisplayModeController.DxgiErrorModeChangeInProgress ||
                     ex.HResult == DisplayModeController.DxgiErrorInvalidCall);
                if (transientExclusive)
                {
                    _pendingExclusivePresentRecovery = true;
                    _exclusiveRecoveryCooldown = 0.50;
                    Console.WriteLine("[Game1] Transient Exclusive Fullscreen rejection; keeping ExclusiveFullscreen without switching to Borderless.");
                    return false;
                }

                // Ante cualquier fallo no transitorio, no cambiar automáticamente el modo elegido por el usuario.
                Notify($"No se pudo aplicar {mode} (0x{ex.HResult:X8}).", NoticeKind.Warning);
                return false;
            }
        }

        public void ToggleFullscreen()
        {
            WindowDisplayMode next = _lastValidDisplayMode == WindowDisplayMode.Windowed
                ? WindowDisplayMode.ExclusiveFullscreen
                : WindowDisplayMode.Windowed;
            ApplyDisplayMode(_settings.WindowWidth, _settings.WindowHeight, next);
        }

        private void OnGraphicsDeviceResetting(object? sender, EventArgs e)
        {
            _resetInProgress = true;
            string origin = _applyingDisplayMode ? "ApplyChanges" : "WinFormsOnResize";
            _dxgiFlip.DetachBeforeReset(GraphicsDevice, _activeTransitionId, origin);
        }

        private void OnGraphicsDeviceReset(object? sender, EventArgs e)
        {
            _resetInProgress = false;
            if (_applyingDisplayMode)
            {
                // Diferir TryAttach hasta el final de ApplyGraphicsChanges() para evitar adjuntar
                // un SwapChain FlipDiscard intermedio durante los OnResize/Reset internos de MonoGame.
                _pendingFlipAttach = true;
                return;
            }

            // En resets espontáneos dentro de WinForms OnResize/WndProc (p. ej. ráfaga WM_SIZE, Alt+Tab, Win+D),
            // NO destruir ni recrear el SwapChain síncronamente dentro de WndProc (causa SEHException en drivers/HW antiguo).
            // Diferir al siguiente Update() con un breve debounce (60 ms) para coalescer toda la ráfaga en un solo TryAttach.
            if (_dxgiDiagEnabled)
                Console.WriteLine($"[DisplayDiag] Spontaneous DeviceReset from WinForms OnResize (client={Window.ClientBounds.Width}x{Window.ClientBounds.Height}); deferring attach.");
            _pendingSpontaneousFlipAttach = true;
            _spontaneousAttachCooldown = 0.06;
        }

        private void ApplyGraphicsChanges(bool attachFlip = true)
        {
            _applyingDisplayMode = true;
            _pendingFlipAttach = false;
            _fullscreenRenderTarget?.Dispose();
            _fullscreenRenderTarget = null;
            try { _graphics.ApplyChanges(); }
            finally
            {
                _applyingDisplayMode = false;
                if (_resetInProgress)
                {
                    // DeviceResetting se disparó pero Reset() lanzó durante PresentationChanged sin emitir DeviceReset.
                    _resetInProgress = false;
                    _pendingFlipAttach = false;
                    _needsFullscreenFlagRecovery = true;
                    if (attachFlip)
                        _dxgiFlip.TryRecoverAfterInterruptedReset(GraphicsDevice, _graphics.SynchronizeWithVerticalRetrace);
                }
                else if (_pendingFlipAttach)
                {
                    _pendingFlipAttach = false;
                    if (attachFlip)
                        _dxgiFlip.TryAttach(GraphicsDevice, _graphics.HardwareModeSwitch, _graphics.SynchronizeWithVerticalRetrace, _activeTransitionId, "ApplyChanges");
                }
            }
        }

        private void OnWindowSizeChanged(object? sender, EventArgs e)
        {
            if (_applyingDisplayMode || _graphics.IsFullScreen || _stateManager?.CurrentScreen == null)
                return;

            var size = Window.ClientBounds.Size;
            if (size.X > 0 && size.Y > 0)
                _pendingWindowSize = size;
        }

        private void ApplyPendingWindowSize(double elapsedSeconds)
        {
            if (_pendingWindowSize is Point size)
            {
                _pendingWindowSize = null;
                if (!_graphics.IsFullScreen && (size.X != _lastValidWidth || size.Y != _lastValidHeight))
                {
                    // MonoGame WindowsDX already re-created the back buffer for the new client size.
                    _lastValidWidth = _settings.WindowWidth = size.X;
                    _lastValidHeight = _settings.WindowHeight = size.Y;
                    _saveDisplayDelay = 0.35;
                }
            }

            if (_saveDisplayDelay > 0)
            {
                _saveDisplayDelay -= elapsedSeconds;
                if (_saveDisplayDelay <= 0)
                    _settings.Save();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Console.WriteLine("[Game1] Disposing resources...");
                _mainFrames.Report("MainMenu");
                _selectorFrames.Report("SongSelect");

                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= InvalidateRefreshRate;
                _catalogCancellation?.Cancel();
                _catalogCancellation?.Dispose();
                _libraryIndex.Invalidate();
                _stateManager?.Cleanup();
                if (_saveDisplayDelay > 0)
                {
                    _saveDisplayDelay = 0;
                    _settings.Save();
                }
                if (GraphicsDevice != null)
                {
                    GraphicsDevice.DeviceResetting -= OnGraphicsDeviceResetting;
                    GraphicsDevice.DeviceReset -= OnGraphicsDeviceReset;
                }
                _dxgiFlip.Dispose();
                _windowsKeyBlocker.Dispose();
                _updateService?.Dispose();
                _audioEngine?.Dispose();
                _hitSoundPlayer?.Dispose();
                _fullscreenRenderTarget?.Dispose();
                _menuCursor?.Dispose();
                _performanceOverlay?.Dispose();
                _fadeTexture?.Dispose();
                _skinManager?.Dispose();
                _spriteBatch?.Dispose();
                Core.PlayerData.PlayerHistoryService.FlushAndDispose();
                Core.Analytics.TimingSnapshotService.FlushAndDispose();
                _richPresence.Dispose();
                _updateService?.ApplyPendingOnExitIfRequested();

                // Guardar configuración al salir
                _settings.Save();

                Console.WriteLine("[Game1] Goodbye!");
            }

            base.Dispose(disposing);
            if (disposing)
                _windowIcon?.Dispose();
        }
    }
}
