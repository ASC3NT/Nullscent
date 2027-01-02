#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Beatmap;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Rulesets.Mania.Beatmaps;
using Nullscent.Rulesets.Mania.Configuration;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Replays;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Skin;
using Nullscent.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Nullscent.Gameplay
{
    /// <summary>
    /// Pantalla de juego principal para el modo Mania.
    /// Coordina el playfield, la lógica de entrada, el audio y la interfaz (HUD).
    /// </summary>
    public class ManiaGameplayScreen : IGameScreen
    {
        private readonly Game1 _game;
        private readonly GraphicsDevice _graphicsDevice;
        private readonly SpriteBatch _spriteBatch;
        private readonly GameStateManager _stateManager;
        private readonly AudioEngine _audioEngine;
        private readonly InputManager _inputManager;
        private readonly HitSoundPlayer _hitSoundPlayer;
        private readonly GameSettings _settings;
        private readonly ManiaConfig _maniaConfig;

        private Beatmap.Beatmap? _originalBeatmap;
        private ManiaBeatmap? _maniaBeatmap;
        private ManiaPlayfield? _playfield;
        private ManiaScoreProcessor? _scoreProcessor;
        private ManiaHUD? _hud;
        private ManiaPauseOverlay? _pauseOverlay;
        private ManiaFailOverlay? _failOverlay;
        private bool _isFailed;
        private TrueTypeFontRenderer? _fontRenderer;
        private HitErrorBar? _hitErrorBar;
        private readonly List<HitErrorSample> _hitErrorSamples = new(1024);
        private LoadingScreen? _loadingScreen;
        private GameplayClock? _gameplayClock;
        private ManiaReplayPlayer? _replayPlayer;
        private ReplayPlaybackController? _replayController;
        private DeterministicManiaSimulator? _replaySimulator;
        private GhostReplayTimeline? _ghostTimeline;
        private MouseState _prevReplayMouse;
        private readonly ManiaReplayRecorder _replayRecorder = new();
        internal ManiaReplay? ExternalReplay { get; set; }
        internal ManiaReplay? ExternalGhostReplay { get; set; }
        private KeyOverlayTracker? _keyOverlayTracker;
        private ManiaKeyOverlayRenderer? _keyOverlayRenderer;
        private HudWidgetHost? _hudWidgetHost;
        internal PracticeSessionCounters? SessionCounters { get; set; }
        private LiveGameplayStatsTracker? _liveStatsTracker;
        private double? _personalBestAccuracy;
        private readonly Guid _currentAttemptId = Guid.NewGuid();
        private double _initialRate = 1.0;
        private bool _attemptPersisted;
        private bool _wasWindowActive = true;

        // Fase 9: Advanced Practice System (coste nulo cuando están desactivados)
        private Core.Practice.MetronomeEngine? _metronomeEngine;
        private readonly Core.Practice.CountdownTracker _countdownTracker = new();
        private Core.Practice.SmartAutoRetryGuard? _smartRetryGuard;
        internal Core.Practice.ProgressiveRateSession? ProgressiveRateSession { get; set; }
        private bool _isModifiedColumnPractice;
        private double _gameplayWallMs;

        // Recurso optimizado para primitivas 2D
        private Texture2D? _whitePixel;
        private Texture2D? _bgTexture;

        private readonly List<ManiaMod> _activeMods = new();
        private bool _isPaused;
        private bool _settingsSuspended;
        private double _firstNoteTime;
        private double _lastObjectEndTime;
        private double _fullMapEndTime;
        internal PracticeSectionConfig? PracticeSection { get; set; }
        private double[] _noteStartTimes = Array.Empty<double>();
        private SkipWindow? _activeSkipWindow;
        private double _skipFade;
        private double _skipIdleSeconds;
        private double _skipHoverFactor;
        private Rectangle _lastSkipBounds;
        private Point _previousSkipMousePos;
        private bool _previousSkipLeftDown;
        public bool ShowsMenuCursor => _isPaused || _isFailed || _replayPlayer != null;
        public bool IsActiveGameplay => !_isPaused && !_isFailed && !_settingsSuspended &&
            _retry == null && _loadingScreen?.IsActive != true && _replayPlayer == null;
        private bool _isInitialized;
        private bool _wasEscapePressed;
        private KeyboardState _previousLaneKeyboard;
        private double _currentTime;
        private double? _outroElapsedMs;
        private float _outroInitialMusicVolume = 1f;
        private string? _scrollNotificationText;
        private double _scrollNotificationTimer;
        private bool _isCleanedUp;

        // Registro de estado de teclas
        private KeyboardState _previousKeyboardState;
        private readonly Dictionary<int, Keys> _columnBindings = new();
        private Core.RawKeyboardInput? _rawKeyboardInput;
        private readonly List<Core.RawKeyEvent> _rawEventBuffer = new(32);
        private readonly List<(int Column, double Time, bool Pressed, long Sequence)> _scheduledInputs = new(32);

        private readonly PreparedManiaMap _prepared;
        private long _previousDraw;
        private int _frames, _over16, _over33, _over50, _initialLookups;
        private double _worstFrameMs, _worstAtMs;

        internal ManiaGameplayScreen(
            Game1 game,
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            GameStateManager stateManager,
            AudioEngine audioEngine,
            InputManager inputManager,
            HitSoundPlayer hitSoundPlayer,
            GameSettings settings,
            PreparedManiaMap prepared,
            List<ManiaMod>? mods = null)
        {
            _game = game;
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _stateManager = stateManager;
            _audioEngine = audioEngine;
            _inputManager = inputManager;
            _hitSoundPlayer = hitSoundPlayer;
            _settings = settings;
            _prepared = prepared;
            _originalBeatmap = prepared.Original;

            _maniaConfig = LoadManiaConfig();

            if (mods != null)
                _activeMods.AddRange(mods);

            Console.WriteLine($"[ManiaGameplayScreen] Inicializado con {_activeMods.Count} modificadores activos");
        }

        public void Initialize()
        {
            if (_originalBeatmap == null)
            {
                Console.WriteLine("[ManiaGameplayScreen] Error: Ningún beatmap cargado");
                return;
            }

            // Establecer el directorio base para los hitsounds
            _hitSoundPlayer.BaseDirectory = _originalBeatmap.Directory;

            Console.WriteLine($"[ManiaGameplayScreen] Iniciando mapa: {_originalBeatmap.Metadata.Title} [{_originalBeatmap.Metadata.Version}]");

            var initSw = System.Diagnostics.Stopwatch.StartNew();
            _maniaBeatmap = _prepared.Converted;
            var activeReplay = ExternalReplay ?? _prepared.AutoReplay;
            _replayPlayer = activeReplay != null ? new ManiaReplayPlayer(activeReplay, _maniaBeatmap.KeyCount) : null;
            // Ensure active keymode textures are ready before the first Draw frame (no lazy decode in Draw).
            _game.SkinManager.GetResolvedKeymode(_maniaBeatmap.KeyCount);

            // Un replay externo conserva su ruleset original independientemente del perfil global del usuario (F9N-B).
            var gameplayRuleset = activeReplay != null && !activeReplay.IsAutoplay
                ? (activeReplay.IsScoreV1 ? ManiaGameplayRuleset.Stable : ManiaGameplayRuleset.Lazer)
                : _settings.GameplayRuleset;
            bool useSeparateHoldJudgements = gameplayRuleset == ManiaGameplayRuleset.Lazer;
            double speedMultiplier = ManiaModRate.From(_activeMods);
            double difficultyMultiplier = _activeMods.Any(m => m is ManiaModHardRock)
                ? 1.4
                : _activeMods.Any(m => m is ManiaModEasy) ? 1.0 / 1.4 : 1.0;

            _fullMapEndTime = _maniaBeatmap.HitObjects.Count > 0
                ? _maniaBeatmap.HitObjects.Max(h => h is Rulesets.Mania.Objects.HoldNote hold ? Math.Max(hold.StartTime, hold.EndTime) : h.StartTime)
                : 0.0;
            if (_replayPlayer != null)
                _replayController = new ReplayPlaybackController(_replayPlayer.Replay, _fullMapEndTime, speedMultiplier);
            IReadOnlyList<Rulesets.Mania.Objects.ManiaHitObject> activeObjects = PracticeSection?.IsActive == true
                ? PracticeSection.FilterObjects(_maniaBeatmap.HitObjects)
                : _maniaBeatmap.HitObjects;

            // Fase 9H: si Column Practice tiene ExcludeFromEvaluation activo en gameplay humano, filtrar columnas excluidas
            _isModifiedColumnPractice = _replayPlayer == null && _settings.ColumnPractice.IsModifiedGameplayRules(_maniaBeatmap.KeyCount);
            if (_isModifiedColumnPractice)
            {
                ulong activeMask = _settings.ColumnPractice.ResolveActiveMask(_maniaBeatmap.KeyCount);
                var filteredCols = new List<Rulesets.Mania.Objects.ManiaHitObject>(activeObjects.Count);
                for (int i = 0; i < activeObjects.Count; i++)
                {
                    if ((activeMask & (1UL << activeObjects[i].Column)) != 0)
                        filteredCols.Add(activeObjects[i]);
                }
                activeObjects = filteredCols;
            }

            // Fase 9I / 9E / 9G / 9D: inicializar motores opcionales de práctica fuera del hot path
            _metronomeEngine = new Core.Practice.MetronomeEngine(_originalBeatmap.TimingPoints);
            if (_settings.SmartAutoRetry.Enabled && _replayPlayer == null)
                _smartRetryGuard = new Core.Practice.SmartAutoRetryGuard(_settings.SmartAutoRetry);
            if (_settings.ProgressiveRate.Enabled && _replayPlayer == null)
            {
                ProgressiveRateSession ??= PracticeSection?.ProgressiveSession
                    ?? new Core.Practice.ProgressiveRateSession(_settings.ProgressiveRate);
                if (PracticeSection != null)
                    PracticeSection.ProgressiveSession = ProgressiveRateSession;
            }
            if (_settings.Countdown.DurationSeconds > 0 && _replayPlayer == null &&
                (PracticeSection?.IsActive == true || _settings.Countdown.ShowOnSegmentStart))
                _countdownTracker.Start(_settings.Countdown.DurationSeconds * 1000.0);
            int activeHoldCount = 0;
            for (int i = 0; i < activeObjects.Count; i++)
                if (activeObjects[i] is Rulesets.Mania.Objects.HoldNote) activeHoldCount++;
            int activeNoteCount = activeObjects.Count - activeHoldCount;

            _scoreProcessor = new ManiaScoreProcessor(
                activeNoteCount,
                activeHoldCount,
                _originalBeatmap.HPDrainRate,
                _settings.HealthDrainEnabled,
                _activeMods,
                isScoreV2: useSeparateHoldJudgements,
                ruleset: gameplayRuleset
            );

            // Fase 7B: construir checkpoints compactos una sola vez si estamos en modo Replay
            if (_replayPlayer != null)
            {
                _replaySimulator = new DeterministicManiaSimulator(
                    activeObjects, _maniaBeatmap.KeyCount, _originalBeatmap.OverallDifficulty,
                    _originalBeatmap.HPDrainRate, _settings.HealthDrainEnabled, _activeMods,
                    gameplayRuleset, speedMultiplier, difficultyMultiplier, _replayPlayer.Replay);
                double cpMs = _replaySimulator.BuildCheckpoints();
                Console.WriteLine($"[Replay7B] Checkpoints built: {_replaySimulator.CheckpointCount} ({_replaySimulator.EstimateCheckpointMemoryBytes() / 1024.0:F1} KiB) in {cpMs:F1}ms");
            }

            // Fase 7C: precalcular Ghost Replay compacto una sola vez si se solicitó (0 coste cuando es null)
            if (ExternalGhostReplay != null && _replayPlayer == null)
            {
                _ghostTimeline = GhostReplayTimeline.Build(
                    ExternalGhostReplay, activeObjects, _originalBeatmap.Hash, _maniaBeatmap.KeyCount,
                    _originalBeatmap.OverallDifficulty, _originalBeatmap.HPDrainRate, _activeMods,
                    gameplayRuleset, speedMultiplier, difficultyMultiplier);
                if (_ghostTimeline != null && !_ghostTimeline.Compatibility.IsFullyComparable)
                    Console.WriteLine($"[GhostReplay] Warnings: {string.Join(" | ", _ghostTimeline.Compatibility.Warnings)}");
            }

            // Initialize loading screen
            _loadingScreen = new LoadingScreen(_graphicsDevice, _spriteBatch, _game.FontRenderer, 150);
            _loadingScreen.SetScreenDimensions(_game.WindowWidth, _game.WindowHeight);

            // ==========================================
            // PREVENCIÓN DE FUGAS DE MEMORIA: Textura global
            // ==========================================
            _whitePixel = new Texture2D(_graphicsDevice, 1, 1);
            _whitePixel.SetData(new[] { Color.White });

            // Inicialización del entorno de juego (Playfield)
            // HR/EZ aplican DifficultyMultiplier (1.4 / 1/1.4) y DT/HT aplican SpeedMultiplier
            // directamente en ManiaHitWindows, exactamente como en osu!stable y osu!lazer.
            _playfield = new ManiaPlayfield(
                _graphicsDevice,
                _spriteBatch,
                _maniaBeatmap.KeyCount,
                _game.WindowWidth,
                _game.WindowHeight,
                _game.FontRenderer,
                _originalBeatmap.OverallDifficulty,
                _hitSoundPlayer,
                isScoreV2: useSeparateHoldJudgements,
                activeMods: _activeMods,
                skinManager: _game.SkinManager,
                ruleset: gameplayRuleset,
                speedMultiplier: speedMultiplier,
                difficultyMultiplier: difficultyMultiplier
            );
            _playfield.Beatmap = _originalBeatmap;

            // Poblar las columnas con las notas del mapa (o de la sección A-B si está activa)
            _noteStartTimes = activeObjects.Select(h => h.StartTime).OrderBy(t => t).ToArray();
            _lastObjectEndTime = activeObjects.Count > 0
                ? activeObjects.Max(h => h is Rulesets.Mania.Objects.HoldNote hold ? Math.Max(hold.StartTime, hold.EndTime) : h.StartTime)
                : 0.0;
            foreach (var hitObject in activeObjects)
            {
                _playfield.AddHitObject(hitObject);
            }

            _initialLookups = _hitSoundPlayer.SampleLookups;
            // Precargar SFX de gameplay antes de iniciar (0 I/O durante gameplay)
            _comboBreakSfxHandle = _hitSoundPlayer.PrepareGameplaySfx("combobreak");
            _failSfxHandle = _hitSoundPlayer.PrepareGameplaySfx("failsound");
            _lastObservedCombo = 0;
            _initialLookups = _hitSoundPlayer.SampleLookups;
            // Componentes de interfaz (HUD, Pausa y Fallo)
            _fontRenderer = _game.FontRenderer;
            _hud = new ManiaHUD(_graphicsDevice, _spriteBatch, _fontRenderer, _maniaConfig);
            _pauseOverlay = new ManiaPauseOverlay(_game, _fontRenderer);
            _failOverlay = new ManiaFailOverlay(_game, _fontRenderer);

            // Keep collecting samples even when the user hides the meter.
            if (_playfield.JudgementDisplayManager is { } judgementDisplay)
            {
                _hitErrorBar = new HitErrorBar(new ManiaHitWindows(
                    _originalBeatmap.OverallDifficulty, true, gameplayRuleset, speedMultiplier, difficultyMultiplier));
                judgementDisplay.DetailedJudgementOccurred += OnDetailedJudgementOccurred;
            }

            SetupColumnBindings(_maniaBeatmap.KeyCount);
            InitializeKeyOverlay(_maniaBeatmap.KeyCount);

            // Configuración del track de audio relativo a la ruta del mapa
            if (_prepared.Audio is { } audio)
                _audioEngine.UseTrack(audio);
            else if (!_audioEngine.LoadTrack(IO.BeatmapMediaPath.Resolve(_originalBeatmap.Directory, _originalBeatmap.Metadata.AudioFilename)))
                throw new System.IO.IOException("No se pudo cargar el audio del mapa.");
            _audioEngine.GlobalOffsetMs = Core.SettingsService.Instance.GlobalOffsetMs;
            _audioEngine.Volume = Core.SettingsService.Instance.MasterVolume;
            ApplyRateMods();

            _previousKeyboardState = Keyboard.GetState();
            _previousLaneKeyboard = _previousKeyboardState;
            _rawKeyboardInput = Core.RawKeyboardInput.TryAttach(_game.Window.Handle);
            if (_rawKeyboardInput != null)
                Console.WriteLine("[ManiaGameplayScreen] High-resolution Win32 WM_INPUT keyboard capture attached.");
            Core.SettingsService.Instance.SettingChanged += OnSettingChanged; 

            // Cargar fondo de pantalla del mapa (subida rápida desde buffer pre-decodificado en segundo plano)
            long bgStart = System.Diagnostics.Stopwatch.GetTimestamp();
            LoadBackgroundTexture();
            double bgMs = (System.Diagnostics.Stopwatch.GetTimestamp() - bgStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Console.WriteLine($"[Perf] ManiaGameplayScreen.Initialize({_maniaBeatmap.KeyCount}K): bgUpload={bgMs:0.0}ms, total={initSw.Elapsed.TotalMilliseconds:0.0}ms");
            
            // Ocultar el cursor del mouse durante el gameplay
            _game.IsMouseVisible = false;
            PublishGameplayRichPresence();
            
            _firstNoteTime = _prepared.FirstNoteTime;
            double leadIn = CalculateLeadIn(_originalBeatmap.Metadata.AudioLeadIn, _firstNoteTime,
                ManiaModRate.From(_activeMods), _audioEngine.GlobalOffsetMs);
            _gameplayClock = new GameplayClock(_audioEngine, leadIn);
            if (!_countdownTracker.IsActive)
                _gameplayClock.Start();
            if (PracticeSection?.StartTimeMs is double sectionStart && sectionStart > 0)
            {
                double preRoll = PracticeSectionConfig.PreRollRealMs * speedMultiplier;
                _gameplayClock.Seek(Math.Max(0.0, sectionStart - preRoll));
                if (_countdownTracker.IsActive)
                    _gameplayClock.Pause();
            }
            _currentTime = _gameplayClock.CurrentTime;

            _isInitialized = true;
        }

        internal const double MinimumReadyTimeMs = 2200;

        internal static double CalculateLeadIn(double authoredLeadIn, double firstNote, double rate, double offset = 0)
        {
            double earliestHit = Math.Min(firstNote, Math.Max(0, firstNote - Math.Max(0, offset)));
            return Math.Max(Math.Max(0, authoredLeadIn), MinimumReadyTimeMs * rate - earliestHit);
        }

        public void SetSettingsSuspended(bool suspended)
        {
            _settingsSuspended = suspended;
            if (_isPaused || _isFailed || _gameplayClock == null) return;
            if (suspended)
                _gameplayClock.Pause();
            else
            {
                _wasEscapePressed = Keyboard.GetState().IsKeyDown(Keys.Escape);
                _gameplayClock.Resume();
            }
        }

        private void ApplyRateMods()
        {
            _audioEngine.RateMultiplier = ProgressiveRateSession != null
                ? ProgressiveRateSession.CurrentRate
                : ManiaModRate.From(_activeMods);
        }

        private void SetupColumnBindings(int keyCount)
        {
            // Intentar cargar keybinds personalizados desde el InputManager
            _inputManager.ActiveKeyCount = keyCount;
            if (_inputManager.Keybinds.TryGetValue(keyCount, out Keys[]? customKeys))
            {
                for (int i = 0; i < customKeys.Length && i < keyCount; i++)
                {
                    _columnBindings[i] = customKeys[i];
                }
                Console.WriteLine($"[ManiaGameplayScreen] Loaded custom keybinds for {keyCount}K from InputManager: {string.Join(", ", _columnBindings.Values)}");
                return;
            }

            // Mapeos de teclas estándar basados en la disposición física estilo osu!mania
            switch (keyCount)
            {
                case 1:
                    _columnBindings[0] = Keys.Space;
                    break;
                case 2:
                    _columnBindings[0] = Keys.D;
                    _columnBindings[1] = Keys.K;
                    break;
                case 3:
                    _columnBindings[0] = Keys.D;
                    _columnBindings[1] = Keys.Space;
                    _columnBindings[2] = Keys.K;
                    break;
                case 4:
                    _columnBindings[0] = Keys.D;
                    _columnBindings[1] = Keys.F;
                    _columnBindings[2] = Keys.J;
                    _columnBindings[3] = Keys.K;
                    break;
                case 5:
                    _columnBindings[0] = Keys.D;
                    _columnBindings[1] = Keys.F;
                    _columnBindings[2] = Keys.Space;
                    _columnBindings[3] = Keys.J;
                    _columnBindings[4] = Keys.K;
                    break;
                case 6:
                    _columnBindings[0] = Keys.S;
                    _columnBindings[1] = Keys.D;
                    _columnBindings[2] = Keys.F;
                    _columnBindings[3] = Keys.J;
                    _columnBindings[4] = Keys.K;
                    _columnBindings[5] = Keys.L;
                    break;
                case 7:
                    _columnBindings[0] = Keys.S;
                    _columnBindings[1] = Keys.D;
                    _columnBindings[2] = Keys.F;
                    _columnBindings[3] = Keys.Space;
                    _columnBindings[4] = Keys.J;
                    _columnBindings[5] = Keys.K;
                    _columnBindings[6] = Keys.L;
                    break;
                case 8:
                    _columnBindings[0] = Keys.A;
                    _columnBindings[1] = Keys.S;
                    _columnBindings[2] = Keys.D;
                    _columnBindings[3] = Keys.F;
                    _columnBindings[4] = Keys.J;
                    _columnBindings[5] = Keys.K;
                    _columnBindings[6] = Keys.L;
                    _columnBindings[7] = Keys.OemSemicolon;
                    break;
                default:
                    for (int i = 0; i < Math.Min(keyCount, 10); i++)
                    {
                        _columnBindings[i] = (Keys)((int)Keys.D1 + i);
                    }
                    break;
            }
        }

        public void Update(GameTime gameTime)
        {
            if (!_isInitialized || _maniaBeatmap == null || _playfield == null || _scoreProcessor == null)
                return;

            if (_retry != null)
            {
                if (_retry.IsCompleted) CompleteRetry();
                return;
            }

            var keyboardState = Keyboard.GetState();

            HandleScrollSpeedInput(keyboardState);

            bool f8Pressed = keyboardState.IsKeyDown(Keys.F8) && _previousKeyboardState.IsKeyUp(Keys.F8);
            bool f9Pressed = keyboardState.IsKeyDown(Keys.F9) && _previousKeyboardState.IsKeyUp(Keys.F9);
            bool backspacePressed = keyboardState.IsKeyDown(Keys.Back) && _previousKeyboardState.IsKeyUp(Keys.Back);
            if (!_isFailed && _loadingScreen?.IsActive != true && _retry == null)
            {
                if (f8Pressed)
                {
                    bool shift = keyboardState.IsKeyDown(Keys.LeftShift) || keyboardState.IsKeyDown(Keys.RightShift);
                    if (shift)
                    {
                        PracticeSection = null;
                        _game.Notify("Sección A–B limpiada");
                    }
                    else
                    {
                        double startA = Math.Max(0.0, _currentTime);
                        PracticeSection = PracticeSectionConfig.Normalize(startA, PracticeSection?.EndTimeMs, _fullMapEndTime, loopEnabled: true);
                        _game.Notify($"Punto A fijado en {TimeSpan.FromMilliseconds(startA):m\\:ss}");
                    }
                }
                else if (f9Pressed)
                {
                    double endB = Math.Max(0.0, _currentTime);
                    PracticeSection = PracticeSectionConfig.Normalize(PracticeSection?.StartTimeMs ?? 0.0, endB, _fullMapEndTime, loopEnabled: true);
                    _game.Notify($"Punto B fijado en {TimeSpan.FromMilliseconds(endB):m\\:ss} (bucle activo)");
                }
                else if (backspacePressed && PracticeSection?.IsActive == true)
                {
                    Retry();
                    _previousKeyboardState = keyboardState;
                    return;
                }

                // Fase 9B / 9I / 9E: atajos rápidos de práctica (Ctrl+B bookmark, Alt+Izq/Der navegar, Shift+M metrónomo, Alt+R cancelar auto-retry)
                bool ctrl = keyboardState.IsKeyDown(Keys.LeftControl) || keyboardState.IsKeyDown(Keys.RightControl);
                bool alt = keyboardState.IsKeyDown(Keys.LeftAlt) || keyboardState.IsKeyDown(Keys.RightAlt);
                bool shiftMod = keyboardState.IsKeyDown(Keys.LeftShift) || keyboardState.IsKeyDown(Keys.RightShift);
                bool bPressed = keyboardState.IsKeyDown(Keys.B) && _previousKeyboardState.IsKeyUp(Keys.B);
                bool mPressed = keyboardState.IsKeyDown(Keys.M) && _previousKeyboardState.IsKeyUp(Keys.M);
                bool rPressed = keyboardState.IsKeyDown(Keys.R) && _previousKeyboardState.IsKeyUp(Keys.R);
                bool leftPressed = keyboardState.IsKeyDown(Keys.Left) && _previousKeyboardState.IsKeyUp(Keys.Left);
                bool rightPressed = keyboardState.IsKeyDown(Keys.Right) && _previousKeyboardState.IsKeyUp(Keys.Right);

                if (ctrl && bPressed && _originalBeatmap != null && !string.IsNullOrWhiteSpace(_originalBeatmap.Hash))
                {
                    double bmTime = Math.Max(0.0, _currentTime);
                    string bmLabel = $"Bookmark {TimeSpan.FromMilliseconds(bmTime):m\\:ss}";
                    _game.PracticeDataStore.AddOrUpdateBookmark(
                        _originalBeatmap.Hash,
                        new Core.Practice.BeatmapBookmark { TimeMs = bmTime, Label = bmLabel },
                        _originalBeatmap.Metadata.Title,
                        _originalBeatmap.Metadata.Version);
                    _game.Notify($"Bookmark guardado en {TimeSpan.FromMilliseconds(bmTime):m\\:ss}");
                }
                else if (alt && (leftPressed || rightPressed) && _originalBeatmap != null && !string.IsNullOrWhiteSpace(_originalBeatmap.Hash))
                {
                    var bm = _game.PracticeDataStore.NavigateBookmark(_originalBeatmap.Hash, _currentTime, forward: rightPressed);
                    if (bm != null)
                    {
                        if (_replayPlayer != null)
                        {
                            PerformReplaySeek(bm.TimeMs);
                            _game.Notify($"Bookmark: {bm.Label}");
                        }
                        else
                        {
                            PracticeSection = PracticeSectionConfig.Normalize(bm.TimeMs, PracticeSection?.EndTimeMs, _fullMapEndTime, loopEnabled: true, _settings.AbLoop.BoundaryPolicy);
                            _game.Notify($"Punto A movido a bookmark: {bm.Label}");
                        }
                    }
                }
                else if (shiftMod && mPressed)
                {
                    _settings.Metronome.Enabled = !_settings.Metronome.Enabled;
                    _metronomeEngine?.ResetAt(_currentTime, _settings.Metronome.Subdivision);
                    _game.Notify(_settings.Metronome.Enabled ? "Metrónomo activado" : "Metrónomo desactivado");
                }
                else if (alt && rPressed && _smartRetryGuard != null)
                {
                    _smartRetryGuard.CancelManually();
                    _game.Notify("Smart Auto Retry cancelado para esta partida");
                }
            }

            bool escapePressed = keyboardState.IsKeyDown(Keys.Escape);
            if (escapePressed && !_wasEscapePressed && !_isPaused && !_isFailed)
                Pause();
            _wasEscapePressed = escapePressed;

            if (_isPaused && _pauseOverlay != null)
            {
                _pauseOverlay.Update(gameTime);

                if (_pauseOverlay.ShouldResume) Resume();
                else if (_pauseOverlay.ShouldRetry) { Retry(); return; }
                else if (_pauseOverlay.ShouldQuit) { QuitToSongSelect(); return; }

                _previousKeyboardState = keyboardState;
                return;
            }


            if (_isFailed && _failOverlay != null)
            {
                bool wasAnimating = _failOverlay.IsAnimating;
                _failOverlay.Update(gameTime);
                if (_failOverlay.IsAnimating)
                    _audioEngine.SetFailSlowdown(_failOverlay.AudioSpeedFactor, _failOverlay.AudioVolumeFactor);
                else if (wasAnimating)
                {
                    _audioEngine.Pause();
                    _audioEngine.ResetFailSlowdown();
                }

                if (_failOverlay.ShouldRetry) { _audioEngine.ResetFailSlowdown(); Retry(); return; }
                else if (_failOverlay.ShouldQuit) { _audioEngine.ResetFailSlowdown(); QuitToSongSelect(); return; }

                _previousKeyboardState = keyboardState;
                return;
            }

            if (_loadingScreen?.IsActive == true)
            {
                _loadingScreen.Update(gameTime);
                _previousKeyboardState = keyboardState;
                return;
            }
            if (_settingsSuspended) return;

            // Fase 9G: mientras el Countdown está activo, mantener reloj/audio en espera sin drift
            if (_countdownTracker.IsActive)
            {
                int tick = _countdownTracker.Update(gameTime.ElapsedGameTime.TotalMilliseconds);
                if (tick > 0 && _settings.Countdown.PlaySound)
                    _hitSoundPlayer.PlayCountdownTick(isFinalGo: false, _settings.Countdown.Volume);
                else if (!_countdownTracker.IsActive)
                {
                    if (_settings.Countdown.PlaySound)
                        _hitSoundPlayer.PlayCountdownTick(isFinalGo: true, _settings.Countdown.Volume);
                    if (_gameplayClock != null)
                    {
                        if (PracticeSection?.StartTimeMs is double s && s > 0) _gameplayClock.Resume();
                        else _gameplayClock.Start();
                        _currentTime = _gameplayClock.CurrentTime;
                    }
                    _metronomeEngine?.ResetAt(_currentTime, _settings.Metronome.Subdivision);
                }
                _previousKeyboardState = keyboardState;
                return;
            }

            _gameplayClock?.Update(gameTime.ElapsedGameTime.TotalMilliseconds);
            _currentTime = _gameplayClock?.CurrentTime ?? 0;
            _maniaConfig.ScrollSpeed = Core.SettingsService.Instance.ScrollSpeed;

            double playbackRate = _gameplayClock?.Rate ?? ManiaModRate.From(_activeMods);
            double scrollTime = Rulesets.Mania.UI.Drawables.DrawableManiaHitObject.CalculateScrollTime(_maniaConfig.ScrollSpeed, playbackRate);
            bool hadSkipWindow = _activeSkipWindow.HasValue;
            _activeSkipWindow = GameplaySkipRules.FindActiveSkip(
                _currentTime, _firstNoteTime,
                _originalBeatmap?.Breaks ?? (IReadOnlyList<Beatmap.BreakPeriod>)Array.Empty<Beatmap.BreakPeriod>(),
                _noteStartTimes, scrollTime, playbackRate);

            double dtSeconds = Math.Max(0.0, gameTime.ElapsedGameTime.TotalSeconds);
            var mouseState = _game.GetUiMouseState();
            Point mousePos = mouseState.Position;
            bool mouseMoved = mousePos != _previousSkipMousePos;
            bool leftDown = mouseState.LeftButton == ButtonState.Pressed;
            bool leftClicked = leftDown && !_previousSkipLeftDown;
            bool skipHovered = _activeSkipWindow.HasValue && _lastSkipBounds.Width > 0 && _lastSkipBounds.Contains(mousePos);

            if (_activeSkipWindow.HasValue)
            {
                bool useModernAutoFade = _settings.GameplayRuleset == ManiaGameplayRuleset.Lazer;
                bool isFullscreenSkip = _lastSkipBounds.Width >= _game.WindowWidth * 0.9 && _lastSkipBounds.Height >= _game.WindowHeight * 0.9;
                if (!hadSkipWindow || mouseMoved || (skipHovered && !isFullscreenSkip))
                    _skipIdleSeconds = 0.0;
                else
                    _skipIdleSeconds += dtSeconds;

                bool wantVisible = !useModernAutoFade || _skipIdleSeconds < 1.5 || (skipHovered && !isFullscreenSkip);
                _skipFade = wantVisible
                    ? Math.Min(1.0, _skipFade + dtSeconds * 3.5)
                    : Math.Max(0.0, _skipFade - dtSeconds * 1.5);
                bool activeHover = skipHovered && (!isFullscreenSkip || _skipIdleSeconds < 1.0);
                _skipHoverFactor = activeHover
                    ? Math.Min(1.0, _skipHoverFactor + dtSeconds * 6.0)
                    : Math.Max(0.0, _skipHoverFactor - dtSeconds * 6.0);
            }
            else
            {
                _skipIdleSeconds = 0.0;
                _skipFade = Math.Max(0.0, _skipFade - dtSeconds * 5.0);
                _skipHoverFactor = Math.Max(0.0, _skipHoverFactor - dtSeconds * 6.0);
                _lastSkipBounds = Rectangle.Empty;
            }

            bool skippedThisFrame = false;
            bool skipBySpace = keyboardState.IsKeyDown(Keys.Space) && !_previousKeyboardState.IsKeyDown(Keys.Space);
            bool skipByClick = leftClicked && skipHovered;
            if (_activeSkipWindow is { } skipWindow && (skipBySpace || skipByClick))
            {
                _gameplayClock?.Seek(skipWindow.TargetTime);
                _currentTime = _gameplayClock?.CurrentTime ?? skipWindow.TargetTime;
                _activeSkipWindow = null;
                _skipFade = 0.0;
                _skipIdleSeconds = 0.0;
                _lastSkipBounds = Rectangle.Empty;
                _previousLaneKeyboard = keyboardState;
                _rawKeyboardInput?.ClearPending();
                skippedThisFrame = true;
            }

            _previousSkipMousePos = mousePos;
            _previousSkipLeftDown = leftDown;

            if (!_game.IsActive && _wasWindowActive)
            {
                _keyOverlayTracker?.OnPauseOrFocusLost(_currentTime);
                SessionCounters?.OnPauseEntered(PracticePauseReason.FocusLost);
            }
            else if (_game.IsActive && !_wasWindowActive && !_isPaused && !_settingsSuspended)
            {
                SessionCounters?.OnPauseExited();
            }
            _wasWindowActive = _game.IsActive;

            SessionCounters?.RecordFrameTime(gameTime.ElapsedGameTime.TotalMilliseconds, IsActiveGameplay);

            // Age the HUD in real milliseconds while leaving offsets in beatmap
            // time, the same domain as the hit windows.
            _hitErrorBar?.Update(_currentTime / playbackRate);
            if (_keyOverlayTracker != null && KeyOverlayTracker.ShouldRender(_settings.KeyOverlayVisibility, _keyOverlayTracker.InputSource))
                _keyOverlayTracker.Update(_currentTime);
            if (_liveStatsTracker != null && _settings.ShowLiveStatsHud)
                _liveStatsTracker.UpdateBeatmapNps(_currentTime, playbackRate);

            if (_replayPlayer != null)
            {
                _rawKeyboardInput?.ClearPending();
                UpdateReplayControls(keyboardState);
                if (_replayController?.IsPaused != true)
                    _replayPlayer.Advance(_currentTime, HandleReplayInput);
            }
            else if (!skippedThisFrame)
            {
                if (_rawKeyboardInput is { IsAttached: true })
                {
                    HandleRawInput();
                    _previousLaneKeyboard = keyboardState;
                }
                else
                {
                    HandleInput(keyboardState);
                }
            }

            float? receptorPositionOverride = _maniaConfig.UseSkinReceptorPosition ? null : (float)_maniaConfig.ReceptorPosition;
            _playfield.Update(_currentTime, _scoreProcessor, _maniaConfig.ScrollSpeed, receptorPositionOverride, EffectiveDownScroll,
                _settings.SkinNoteHeightScale, _settings.SkinReceptorHeightScale, _game.WindowWidth, _game.WindowHeight, playbackRate);

            // Fase 9I / 9E: actualización de sistemas opcionales de práctica (0 coste cuando están desactivados)
            _gameplayWallMs += gameTime.ElapsedGameTime.TotalMilliseconds;
            if (_metronomeEngine != null && _settings.Metronome.Enabled && !_isPaused && !_isFailed)
            {
                var metroTick = _metronomeEngine.Update(_currentTime, _settings.Metronome, _firstNoteTime);
                if (metroTick != Core.Practice.MetronomeTickKind.None)
                    _hitSoundPlayer.PlayMetronomeTick(_settings.Metronome.SoundStyle, metroTick, _settings.Metronome.Volume);
            }
            if (_smartRetryGuard != null && _settings.SmartAutoRetry.Enabled && IsActiveGameplay)
            {
                var sp = _scoreProcessor;
                int pCnt = sp.Statistics.GetValueOrDefault(HitResult.Perfect);
                int gCnt = sp.Statistics.GetValueOrDefault(HitResult.Great);
                int gdCnt = sp.Statistics.GetValueOrDefault(HitResult.Good);
                int okCnt = sp.Statistics.GetValueOrDefault(HitResult.Ok);
                int mCnt = sp.Statistics.GetValueOrDefault(HitResult.Meh);
                int missCnt = sp.Statistics.GetValueOrDefault(HitResult.Miss);
                int rem = Math.Max(0, sp.TotalHitObjects - sp.TotalJudgements);
                double? liveUr = _liveStatsTracker != null && _liveStatsTracker.SampleCount > 1
                    ? _liveStatsTracker.GetAccumulatedUnstableRate(playbackRate) : null;
                double? liveMaPa = gCnt > 0 ? pCnt / (double)gCnt : null;
                var liveSnap = new Core.Practice.SmartRetryLiveSnapshot(
                    ElapsedRealMs: _gameplayWallMs,
                    TotalJudgements: sp.TotalJudgements,
                    Accuracy: sp.AccuracyPercent,
                    MaxAchievableAccuracy: LiveGameplayStatsTracker.ComputeMaxAchievableAccuracy(
                        pCnt, gCnt, gdCnt, okCnt, mCnt, missCnt, rem, _settings.GameplayRuleset),
                    Misses: missCnt,
                    ComboBreaks: SessionCounters?.ComboBreaks ?? 0,
                    UnstableRate: liveUr,
                    MaPaRatio: liveMaPa,
                    HasFailed: sp.HasFailed);
                var retryDecision = _smartRetryGuard.Evaluate(in liveSnap, _gameplayWallMs);
                if (retryDecision.ShouldRetry)
                {
                    _game.Notify($"Auto-retry: {retryDecision.Reason}");
                    Retry();
                    _previousKeyboardState = keyboardState;
                    return;
                }
            }

            if (_scrollNotificationTimer > 0)
            {
                _scrollNotificationTimer -= gameTime.ElapsedGameTime.TotalMilliseconds;
            }

            // Nota: Solo fallamos si el modo NoFail no está activo
            if (_scoreProcessor.HasFailed && !_activeMods.Any(m => m is ManiaModNoFail))
            {
                HandleFail();
            }

            // Evaluar condición de fin de nivel basada en el mapeo (como osu!stable y osu!lazer),
            // sin esperar audio restante sin notas después de la última nota/cola.
            bool audioFinished = !_audioEngine.IsPlaying && _currentTime >= _audioEngine.LengthMs - 300;
            bool mapCompleted = GameplayCompletionRules.ShouldComplete(
                _scoreProcessor.TotalJudgements, _scoreProcessor.TotalHitObjects,
                _currentTime, _lastObjectEndTime, audioFinished);

            if (PracticeSection != null && _scoreProcessor != null && PracticeSection.ShouldLoopAt(_currentTime, _lastObjectEndTime) && !_isPaused && !_isFailed && _retry == null)
            {
                PracticeSection.CompletedRepetitions++;
                int repPerfect = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Perfect);
                int repGreat = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Great);
                int repMiss = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss);
                int repCb = SessionCounters?.ComboBreaks ?? 0;
                double? repUr = _liveStatsTracker != null && _liveStatsTracker.SampleCount > 1
                    ? _liveStatsTracker.GetAccumulatedUnstableRate(_audioEngine.RateMultiplier) : null;
                double? repMaPa = repGreat > 0 ? repPerfect / (double)repGreat : null;

                PracticeSection.RepetitionHistory.Add(new Core.Practice.AbLoopRepetitionStats(
                    PracticeSection.CompletedRepetitions,
                    _audioEngine.RateMultiplier,
                    _scoreProcessor.AccuracyPercent,
                    _scoreProcessor.Score,
                    _scoreProcessor.MaxCombo,
                    repMiss,
                    repCb,
                    repUr,
                    repMaPa,
                    DateTimeOffset.UtcNow));

                if (PracticeSection.ProgressiveSession != null)
                {
                    var pDec = PracticeSection.ProgressiveSession.EvaluateCompletedAttempt(
                        new Core.Practice.ProgressiveRateAttemptMetrics(
                            _scoreProcessor.AccuracyPercent,
                            repMiss,
                            repCb,
                            repUr,
                            repMaPa,
                            _scoreProcessor.HasFailed));
                    _game.Notify(pDec.Summary);
                }

                Retry();
                _previousKeyboardState = keyboardState;
                return;
            }

            if (mapCompleted && !_isPaused && !_isFailed)
            {
                if (_outroElapsedMs == null)
                {
                    _outroElapsedMs = 0.0;
                    _outroInitialMusicVolume = _audioEngine.StreamVolume;
                }
                else
                {
                    // Permitir saltar el tiempo de gracia con Space tras 250ms para pasar directo al fade-out
                    if (_outroElapsedMs.Value >= 250.0 && _outroElapsedMs.Value < GameplayCompletionRules.GraceDelayMs &&
                        keyboardState.IsKeyDown(Keys.Space) && !_previousKeyboardState.IsKeyDown(Keys.Space))
                    {
                        _outroElapsedMs = GameplayCompletionRules.GraceDelayMs;
                    }

                    _outroElapsedMs += gameTime.ElapsedGameTime.TotalMilliseconds;
                    double fade = GameplayCompletionRules.ComputeOutroFade(_outroElapsedMs.Value);
                    if (fade > 0.0)
                    {
                        _audioEngine.StreamVolume = Math.Max(0f, _outroInitialMusicVolume * (1f - (float)fade));
                    }

                    if (_outroElapsedMs.Value >= GameplayCompletionRules.TotalOutroMs)
                    {
                        TransitionToResults();
                        return;
                    }
                }
            }

            _previousKeyboardState = keyboardState;
        }

        private void HandleRawInput()
        {
            if (_playfield == null || _scoreProcessor == null || _gameplayClock == null || _rawKeyboardInput == null)
                return;

            _rawEventBuffer.Clear();
            // Enforce strict frame watermark: only drain events whose arrival timestamp is <= the
            // current clock snapshot; newer events belong strictly to the next frame's time slice.
            if (_rawKeyboardInput.DrainUpTo(_gameplayClock.LastUpdateTicks, _rawEventBuffer) == 0)
                return;

            _scheduledInputs.Clear();
            for (int i = 0; i < _rawEventBuffer.Count; i++)
            {
                var ev = _rawEventBuffer[i];
                int column = FindBoundColumn(ev.Key);
                if (column < 0) continue;

                double eventTime = _gameplayClock.MapStopwatchTicksToMapTime(ev.StopwatchTicks);
                _scheduledInputs.Add((column, eventTime, ev.Pressed, ev.Sequence));
            }

            if (_scheduledInputs.Count == 0)
                return;

            // Strict deterministic temporal ordering: earliest timestamp first; on exact tie, release before press, then capture sequence.
            _scheduledInputs.Sort((a, b) =>
            {
                int cmp = a.Time.CompareTo(b.Time);
                if (cmp != 0) return cmp;
                cmp = a.Pressed.CompareTo(b.Pressed);
                return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
            });

            for (int i = 0; i < _scheduledInputs.Count; i++)
            {
                var input = _scheduledInputs[i];
                if (!_scoreProcessor.UsesScoreV1)
                    _playfield.AdvanceLogicTo(input.Column, input.Time, _scoreProcessor);
                if (input.Pressed)
                {
                    _replayRecorder.Record(input.Column, input.Time, true);
                    NotifyKeyOverlay(input.Column, input.Time, true);
                    _playfield.HandleKeyPress(input.Column, input.Time, _scoreProcessor);
                }
                else
                {
                    _replayRecorder.Record(input.Column, input.Time, false);
                    NotifyKeyOverlay(input.Column, input.Time, false);
                    _playfield.HandleKeyRelease(input.Column, input.Time, _scoreProcessor);
                }
            }
        }

        private int FindBoundColumn(Keys key)
        {
            foreach (var (column, boundKey) in _columnBindings)
            {
                if (boundKey == key) return column;
            }
            return -1;
        }

        private void HandleInput(KeyboardState keyboardState)
        {
            if (_playfield == null || _scoreProcessor == null) return;

            foreach (var (column, key) in _columnBindings)
            {
                bool wasPressed = _previousLaneKeyboard.IsKeyDown(key);
                bool isPressed = keyboardState.IsKeyDown(key);

                if (isPressed && !wasPressed)
                {
                    // Sincronizar el input exactamente con el reloj de audio
                    _replayRecorder.Record(column, _currentTime, true);
                    NotifyKeyOverlay(column, _currentTime, true);
                    _playfield.HandleKeyPress(column, _currentTime, _scoreProcessor);
                }
                else if (!isPressed && wasPressed)
                {
                    _replayRecorder.Record(column, _currentTime, false);
                    NotifyKeyOverlay(column, _currentTime, false);
                    _playfield.HandleKeyRelease(column, _currentTime, _scoreProcessor);
                }
            }
            _previousLaneKeyboard = keyboardState;
        }

        private void HandleScrollSpeedInput(KeyboardState keyboardState)
        {
            // Ajuste de scroll speed en tiempo real (F3: disminuir, F4: aumentar)
            if (keyboardState.IsKeyDown(Keys.F3) && !_previousKeyboardState.IsKeyDown(Keys.F3))
            {
                double currentSpeed = Core.SettingsService.Instance.ScrollSpeed;
                double newSpeed = Math.Clamp(currentSpeed - 1.0, 1.0, 40.0);
                if (newSpeed != currentSpeed)
                {
                    Core.SettingsService.Instance.ScrollSpeed = newSpeed;
                    Core.SettingsService.Instance.SaveSettings();
                    _scrollNotificationText = $"Velocidad: {newSpeed:F0}";
                    _scrollNotificationTimer = 1200.0;
                    Console.WriteLine($"[ManiaGameplayScreen] Scroll speed decreased to {newSpeed}");
                }
            }
            if (keyboardState.IsKeyDown(Keys.F4) && !_previousKeyboardState.IsKeyDown(Keys.F4))
            {
                double currentSpeed = Core.SettingsService.Instance.ScrollSpeed;
                double newSpeed = Math.Clamp(currentSpeed + 1.0, 1.0, 40.0);
                if (newSpeed != currentSpeed)
                {
                    Core.SettingsService.Instance.ScrollSpeed = newSpeed;
                    Core.SettingsService.Instance.SaveSettings();
                    _scrollNotificationText = $"Velocidad: {newSpeed:F0}";
                    _scrollNotificationTimer = 1200.0;
                    Console.WriteLine($"[ManiaGameplayScreen] Scroll speed increased to {newSpeed}");
                }
            }
        }

        public void Draw(GameTime gameTime)
        {
            if (!_isInitialized || _playfield == null || _scoreProcessor == null || _hud == null)
                return;

            // Track actual draw intervals without formatting or writing logs during play.
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            bool active = _game.IsActive && !_isPaused && !_isFailed && !_settingsSuspended &&
                _retry == null && _loadingScreen?.IsActive != true;
            if (active && _previousDraw != 0)
            {
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(_previousDraw, now).TotalMilliseconds;
                _frames++;
                if (ms > 16) _over16++;
                if (ms > 33) _over33++;
                if (ms > 50) _over50++;
                if (ms > _worstFrameMs) { _worstFrameMs = ms; _worstAtMs = _currentTime; }
            }
            _previousDraw = active ? now : 0;
            _graphicsDevice.Clear(Color.Black);

            float brightness = 1f - Math.Clamp(_settings.BackgroundDim, 0f, 1f);
            if (_bgTexture != null && brightness > 0)
            {
                _spriteBatch.Begin();
                _spriteBatch.Draw(_bgTexture, new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight),
                    new Color(brightness, brightness, brightness, 1f));
                _spriteBatch.End();
            }

            float? receptorPositionOverride = _maniaConfig.UseSkinReceptorPosition ? null : (float)_maniaConfig.ReceptorPosition;
            double playbackRate = _gameplayClock?.Rate ?? ManiaModRate.From(_activeMods);
            _playfield.Draw(_currentTime, _maniaConfig.ScrollSpeed, receptorPositionOverride, EffectiveDownScroll,
                _settings.SkinNoteHeightScale, _settings.SkinReceptorHeightScale, playbackRate);

            // Draw skip overlay behind HUD elements (score, HP bar, hit error bar), matching osu!stable / McOsu layering.
            if (_loadingScreen?.IsActive != true && !_isPaused && !_isFailed && !_settingsSuspended &&
                _activeSkipWindow is { } activeSkip && _skipFade > 0.01)
            {
                DrawSkipOverlay(activeSkip, (float)_skipFade);
            }

            _hud.Draw(_scoreProcessor, _playfield.ComboCounter, _currentTime, _game.SkinManager,
                _playfield.StageBounds, EffectiveDownScroll);

            // Draw hit error bar if enabled (only when loading screen is not active)
            if (_loadingScreen?.IsActive != true && _settings.ShowHitErrorBar && _whitePixel != null)
            {
                _hitErrorBar?.Draw(_spriteBatch, _whitePixel, _fontRenderer, _settings.HitErrorBarStyle,
                    _settings.ScoreMeterScale, _game.WindowWidth, _game.WindowHeight);
            }

            // Draw modular key overlay if active for current input source
            if (_loadingScreen?.IsActive != true && _keyOverlayTracker != null && _keyOverlayRenderer != null)
            {
                _keyOverlayRenderer.Draw(_keyOverlayTracker, _settings, _currentTime,
                    _game.WindowWidth, _game.WindowHeight, _playfield.StageBounds, _audioEngine.RateMultiplier);
            }

            // Draw modular HUD widgets (MapProgress, PracticeCounters, LiveStats) sharing a single zero-alloc snapshot
            if (_loadingScreen?.IsActive != true && _hudWidgetHost != null && _fontRenderer != null)
            {
                var hudSnapshot = BuildHudSnapshot();
                _hudWidgetHost.Draw(_spriteBatch, _fontRenderer, in hudSnapshot, _settings);
            }

            // Draw loading screen overlay on top of everything if active
            if (_loadingScreen != null && _loadingScreen.IsActive)
            {
                _loadingScreen.SetScreenDimensions(_game.WindowWidth, _game.WindowHeight);
                _loadingScreen.Draw();
            }
            else if (!_isPaused && !_isFailed && !_settingsSuspended && _fontRenderer != null)
            {
                double remaining = (_firstNoteTime - _currentTime) / (_gameplayClock?.Rate ?? 1);
                if (!_activeSkipWindow.HasValue && remaining > 300 && remaining <= 2200)
                {
                    int x = _playfield.StageBounds?.Center.X ?? _game.WindowWidth / 2;
                    int y = _game.WindowHeight / 2;
                    float alpha = (float)Math.Clamp((remaining - 300) / 250, 0, 1);
                    _spriteBatch.Begin();
                    _fontRenderer.SetFontSize(28);
                    _fontRenderer.DrawTextCentered("Get ready", x, y, Color.White * alpha);
                    _spriteBatch.End();
                }
            }

            // Draw scroll speed notification (ALWAYS draw on top of everything!)
            if (_scrollNotificationTimer > 0 && !string.IsNullOrEmpty(_scrollNotificationText) && _fontRenderer != null)
            {
                double progress = _scrollNotificationTimer / 1200.0;
                float alpha = (float)Math.Min(1.0, progress * 4.0);
                
                int panelW = 280;
                int panelH = 50;
                int panelX = (_game.WindowWidth - panelW) / 2;
                int panelY = (_game.WindowHeight - panelH) / 2 - 50;

                _spriteBatch.Begin();
                _fontRenderer.SetFontSize(24);
                _fontRenderer.DrawBox(new Rectangle(panelX, panelY, panelW, panelH), new Color(15, 15, 20, 220) * alpha);
                _fontRenderer.DrawBoxBorder(new Rectangle(panelX, panelY, panelW, panelH), UiPalette.Current.Accent * alpha, 2);
                _fontRenderer.DrawTextCentered(_scrollNotificationText, panelX + panelW / 2, panelY + panelH / 2, Color.White * alpha);
                _spriteBatch.End();
            }

            if (_countdownTracker.IsActive && _fontRenderer != null && _whitePixel != null && !_isPaused)
            {
                var cdUi = _game.Ui;
                int sec = Math.Max(1, _countdownTracker.CurrentDisplaySecond);
                int boxW = 220;
                int boxH = 128;
                int boxX = (_game.WindowWidth - boxW) / 2;
                int boxY = (_game.WindowHeight - boxH) / 2 - 20;

                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
                _fontRenderer.DrawBox(new Rectangle(boxX, boxY, boxW, boxH), cdUi.Theme.Colors.Panel * 0.92f);
                _fontRenderer.DrawBoxBorder(new Rectangle(boxX, boxY, boxW, boxH), cdUi.Theme.Colors.Accent, 2);
                _fontRenderer.SetFontSize(56);
                _fontRenderer.DrawTextCentered(sec.ToString(), boxX + boxW / 2, boxY + 46, cdUi.Theme.Colors.AccentText);
                cdUi.Use(UiType.Label);
                _fontRenderer.DrawTextCentered("Cuenta regresiva", boxX + boxW / 2, boxY + 90, cdUi.Theme.Colors.Secondary);
                int barW = boxW - 36;
                int fillW = (int)Math.Round(barW * _countdownTracker.Progress01);
                _spriteBatch.Draw(_whitePixel, new Rectangle(boxX + 18, boxY + boxH - 18, barW, 6), cdUi.Theme.Colors.Secondary * 0.35f);
                if (fillW > 0)
                    _spriteBatch.Draw(_whitePixel, new Rectangle(boxX + 18, boxY + boxH - 18, fillW, 6), cdUi.Theme.Colors.Accent);
                _spriteBatch.End();
            }

            if (_isPaused && _pauseOverlay != null)
            {
                _pauseOverlay.Draw(gameTime);
            }


            if (_ghostTimeline != null && _scoreProcessor != null && _fontRenderer != null)
            {
                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
                GhostReplayHud.Draw(_game.Ui, _spriteBatch, _ghostTimeline, _currentTime,
                    _scoreProcessor.Score, _scoreProcessor.AccuracyPercent, _scoreProcessor.Combo, _game.WindowWidth);
                _spriteBatch.End();
            }

            if ((PracticeSection?.IsActive == true || _replayPlayer != null) && _fontRenderer != null)
            {
                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
                var pUi = _game.Ui;
                pUi.Use(UiType.Label);
                string badge = _replayPlayer != null
                    ? (_replayPlayer.Replay.IsAutoplay
                        ? $"AUTOPLAY (REPLAY)  ·  {_audioEngine.RateMultiplier:0.00}x   (→:+5s  F6/F7:Vel  Esc:Pausa)"
                        : $"REPLAY · {_replayPlayer.Replay.PlayerName} ({_replayPlayer.Replay.SourceFormat.ToUpperInvariant()})  ·  {_audioEngine.RateMultiplier:0.00}x   (→:+5s  F6/F7:Vel)")
                    : PracticeSection!.FormatBadge();
                int badgeW = (int)MathF.Ceiling(_fontRenderer.MeasureText(badge).X) + 18;
                var badgeRect = new Rectangle(14, 14, Math.Min(_game.WindowWidth - 28, badgeW), 26);
                _fontRenderer.DrawBox(badgeRect, pUi.Theme.Colors.Panel * 0.88f);
                _fontRenderer.DrawBoxBorder(badgeRect, pUi.Theme.Colors.Accent * 0.85f, 1);
                _fontRenderer.DrawText(_fontRenderer.FitText(badge, badgeRect.Width - 14), badgeRect.X + 9, badgeRect.Y + 5, pUi.Theme.Colors.AccentText);
                if (_replayPlayer != null && _replayController != null)
                    ReplayTimelineBar.Draw(pUi, _spriteBatch, _replayController, _currentTime, _game.WindowWidth, _game.WindowHeight);
                _spriteBatch.End();
            }

            if (_isFailed && _failOverlay != null)
            {
                _failOverlay.Draw(gameTime);
            }

            if (_outroElapsedMs is { } outroMs && _whitePixel != null)
            {
                double fade = GameplayCompletionRules.ComputeOutroFade(outroMs);
                if (fade > 0.001)
                {
                    byte a = (byte)Math.Clamp((int)Math.Round(fade * 255.0), 0, 255);
                    _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
                    _spriteBatch.Draw(_whitePixel, new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight),
                        new Color((byte)12, (byte)12, (byte)18, a));
                    _spriteBatch.End();
                }
            }
        }

        private void DrawSkipOverlay(SkipWindow skip, float alpha)
        {
            if (_fontRenderer == null) return;

            int screenW = _game.WindowWidth;
            int screenH = _game.WindowHeight;
            float uiScale = screenH / 768f;

            // osu!lazer never renders legacy play-skip; it always uses its compact centered SkipOverlay.
            // osu!stable renders play-skip (anchored BottomRight, 0.6 opacity idle -> 1.0 on hover, skin.ini AnimationFramerate).
            bool useLegacySkinSkip = _settings.GameplayRuleset == ManiaGameplayRuleset.Stable;
            Texture2D? skipTex = null;
            if (useLegacySkinSkip)
            {
                if (_game.SkinManager.GetAnimation("play-skip") is { Count: > 0 } frames)
                {
                    int fps = Skin.ResolvedSkinAnimation.ResolveFrameRate(
                        _game.SkinManager.CurrentDefinition.AnimationFramerate ?? -1, frames.Count);
                    int frameIndex = (int)(Math.Max(0.0, _currentTime) * fps / 1000.0) % frames.Count;
                    skipTex = frames[frameIndex];
                }
                else
                {
                    skipTex = _game.SkinManager.GetTexture("play-skip");
                }
            }

            if (skipTex != null)
            {
                // Respect intentional blank play-skip textures (1x1 transparent PNG used to hide skip button).
                if (_game.SkinManager.IsIntentionalBlank(skipTex))
                {
                    _lastSkipBounds = Rectangle.Empty;
                    return;
                }

                Vector2 logical = _game.SkinManager.GetLogicalSize(skipTex);
                int w = Math.Max(1, (int)MathF.Round(logical.X * uiScale));
                int h = Math.Max(1, (int)MathF.Round(logical.Y * uiScale));
                var dest = new Rectangle(screenW - w, screenH - h, w, h);
                _lastSkipBounds = dest;

                // osu!stable draws play-skip with additive blending, semi-transparent (~0.6) by default
                // and full opacity on hover so dark/fullscreen skip animations glow over the stage without obscuring it.
                float legacyAlpha = alpha * (float)(0.6 + 0.4 * _skipHoverFactor);
                byte a = (byte)Math.Clamp((int)MathF.Round(legacyAlpha * 255f), 0, 255);

                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
                _spriteBatch.Draw(skipTex, dest, new Color((byte)255, (byte)255, (byte)255, a));
                _spriteBatch.End();
                return;
            }

            // Modern osu!lazer-style SkipOverlay (also used as fallback when a Stable skin has no play-skip).
            int bandH = Math.Max(56, (int)MathF.Round(84f * uiScale));
            int bandY = (int)MathF.Round(screenH * 0.70f - bandH * 0.5f);
            var bandRect = new Rectangle(0, bandY, screenW, bandH);

            int pillW = Math.Max(150, (int)MathF.Round(210f * uiScale));
            int pillH = Math.Max(36, (int)MathF.Round(50f * uiScale));
            var pillRect = new Rectangle((screenW - pillW) / 2, bandRect.Center.Y - pillH / 2 - 2, pillW, pillH);
            _lastSkipBounds = pillRect;

            byte bandA = (byte)Math.Clamp((int)MathF.Round(alpha * (0.20f + 0.15f * (float)_skipHoverFactor) * 255f), 0, 255);
            byte pillA = (byte)Math.Clamp((int)MathF.Round(alpha * 235f), 0, 255);
            byte textA = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);

            int r = (int)MathF.Round(235 + 20 * (float)_skipHoverFactor);
            int g = (int)MathF.Round(130 + 25 * (float)_skipHoverFactor);
            int b = (int)MathF.Round(35 + 20 * (float)_skipHoverFactor);
            var orangeFill = new Color((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), pillA);
            var orangeBar = new Color((byte)255, (byte)165, (byte)55, textA);

            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            _fontRenderer.DrawBox(bandRect, new Color((byte)0, (byte)0, (byte)0, bandA));
            _fontRenderer.DrawBox(pillRect, orangeFill);
            _fontRenderer.DrawBoxBorder(pillRect, new Color((byte)255, (byte)210, (byte)140, textA), 2);
            _fontRenderer.SetFontSize(Math.Max(14, (int)MathF.Round(18f * uiScale)));
            string label = skip.IsBreak ? ">>> SKIP BREAK  [SPACE]" : ">>> SKIP  [SPACE]";
            _fontRenderer.DrawTextCentered(label, pillRect.Center.X, pillRect.Center.Y, new Color((byte)255, (byte)255, (byte)255, textA));

            // Shrinking RemainingTimeBox bar (5px high, centered at bottom of SkipOverlay)
            double span = Math.Max(1.0, skip.WindowEnd - skip.WindowStart);
            double progress = Math.Clamp((skip.WindowEnd - _currentTime) / span, 0.0, 1.0);
            int barW = (int)Math.Round(screenW * progress);
            int barH = Math.Max(3, (int)MathF.Round(5f * uiScale));
            if (barW > 0)
                _fontRenderer.DrawBox(new Rectangle((screenW - barW) / 2, bandRect.Bottom - barH, barW, barH), orangeBar);
            _spriteBatch.End();
        }

        private void Pause()
        {
            _isPaused = true;
            PublishGameplayRichPresence();
            _keyOverlayTracker?.OnPauseOrFocusLost(_currentTime);
            SessionCounters?.OnPauseEntered(PracticePauseReason.Voluntary);
            _gameplayClock?.Pause();
            _pauseOverlay?.Show();
        }

        private void Resume()
        {
            _isPaused = false;
            PublishGameplayRichPresence();
            SessionCounters?.OnPauseExited();
            _gameplayClock?.Resume();
            _previousKeyboardState = Keyboard.GetState();
            _previousLaneKeyboard = _previousKeyboardState;
            _rawKeyboardInput?.ResetKeyStates();
        }

        private Task<PreparedManiaMap>? _retry;
        private void Retry()
        {
            var outcome = PracticeSection != null ? PracticeAttemptOutcome.AutoRestart : PracticeAttemptOutcome.ManualRestart;
            SessionCounters?.EndAttempt(outcome);
            PersistAttemptOnce(outcome);
            _retry ??= Task.Run(() => _prepared.Retry(_activeMods));
        }

        private void CompleteRetry()
        {
            var retry = _retry!;
            _retry = null;
            try
            {
                var next = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager, _audioEngine,
                    _inputManager, _hitSoundPlayer, _settings, retry.GetAwaiter().GetResult(), _activeMods)
                {
                    PracticeSection = PracticeSection?.Clone(),
                    ProgressiveRateSession = ProgressiveRateSession,
                    ExternalReplay = ExternalReplay,
                    SessionCounters = SessionCounters
                };
                _stateManager.ChangeState(GameState.Gameplay, next);
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo reiniciar el mapa.", Core.NoticeKind.Error, ex);
                _pauseOverlay?.Show();
                _failOverlay?.Show();
            }
        }

        private void QuitToSongSelect()
        {
            SessionCounters?.EndAttempt(PracticeAttemptOutcome.Abandoned);
            PersistAttemptOnce(PracticeAttemptOutcome.Abandoned);
            var songSelect = new SongSelectScreen(
                _game, _graphicsDevice, _spriteBatch, _stateManager, _audioEngine, _inputManager,
                _hitSoundPlayer, _settings
            );
            _stateManager.ChangeState(GameState.SongSelect, songSelect);
        }

        private void UpdateReplayControls(KeyboardState kb)
        {
            if (_replayPlayer == null || _replayController == null || _gameplayClock == null)
                return;

            bool Pressed(Keys k) => kb.IsKeyDown(k) && _previousKeyboardState.IsKeyUp(k);
            bool shift = kb.IsKeyDown(Keys.LeftShift) || kb.IsKeyDown(Keys.RightShift);
            double stepMs = shift ? 1000.0 : 5000.0;

            if (Pressed(Keys.Space))
            {
                bool paused = _replayController.TogglePause();
                if (paused) _gameplayClock.Pause();
                else _gameplayClock.Resume();
                PublishGameplayRichPresence();
            }
            else if (Pressed(Keys.Right))
            {
                PerformReplaySeek(_replayController.ComputeRelativeSeek(_currentTime, stepMs));
            }
            else if (Pressed(Keys.Left))
            {
                PerformReplaySeek(_replayController.ComputeRelativeSeek(_currentTime, -stepMs));
            }
            else if (_replayController.IsPaused && Pressed(Keys.OemPeriod))
            {
                PerformReplaySeek(_replayController.ComputeFrameStep(_currentTime, +1));
            }
            else if (_replayController.IsPaused && Pressed(Keys.OemComma))
            {
                PerformReplaySeek(_replayController.ComputeFrameStep(_currentTime, -1));
            }
            else if (Pressed(Keys.N))
            {
                if (_replayController.FindNextMarkerTime(_currentTime) is double nextT)
                    PerformReplaySeek(nextT);
            }
            else if (Pressed(Keys.P))
            {
                if (_replayController.FindPreviousMarkerTime(_currentTime) is double prevT)
                    PerformReplaySeek(prevT);
            }
            else if (Pressed(Keys.F6))
            {
                double next = shift ? 1.0 : _replayController.AdjustSpeed(-0.10);
                _audioEngine.RateMultiplier = next;
                _replayController.SetSpeed(_audioEngine.RateMultiplier);
                PublishGameplayRichPresence();
            }
            else if (Pressed(Keys.F7))
            {
                double next = _replayController.AdjustSpeed(+0.10);
                _audioEngine.RateMultiplier = next;
                _replayController.SetSpeed(_audioEngine.RateMultiplier);
                PublishGameplayRichPresence();
            }

            var mouse = _game.GetUiMouseState();
            if (mouse.LeftButton == ButtonState.Pressed && _prevReplayMouse.LeftButton == ButtonState.Released)
            {
                var barRect = ReplayTimelineBar.ComputeBarRect(_game.WindowWidth, _game.WindowHeight);
                if (ReplayTimelineBar.TryHitSeek(barRect, mouse.Position, _replayController.DurationMs, out double clickTarget))
                    PerformReplaySeek(clickTarget);
            }
            _prevReplayMouse = mouse;
        }

        private void PerformReplaySeek(double targetTimeMs)
        {
            if (_replayPlayer == null || _gameplayClock == null) return;
            if (_replaySimulator != null && _playfield != null && _scoreProcessor != null)
            {
                _replaySimulator.SeekTo(targetTimeMs);
                _replaySimulator.ApplyToLiveGameplay(_playfield, _scoreProcessor, _hitErrorSamples, _liveStatsTracker);
                _isFailed = _replaySimulator.HasFailed;
            }
            _replayPlayer.SeekTo(targetTimeMs);
            _gameplayClock.Seek(targetTimeMs);
            _currentTime = _gameplayClock.CurrentTime;
            _keyOverlayTracker?.OnTimeDiscontinuity(_currentTime);
            PublishGameplayRichPresence();
        }

        private void PublishGameplayRichPresence()
        {
            bool replayPaused = _replayController?.IsPaused == true;
            var kind = (_isPaused || replayPaused)
                ? Core.Discord.RichPresenceStateKind.GameplayPaused
                : _replayPlayer != null
                    ? (_replayPlayer.Replay.IsAutoplay ? Core.Discord.RichPresenceStateKind.Autoplay : Core.Discord.RichPresenceStateKind.Replay)
                    : _ghostTimeline != null
                        ? Core.Discord.RichPresenceStateKind.GhostReplay
                        : Core.Discord.RichPresenceStateKind.Gameplay;

            double rate = _audioEngine.RateMultiplier;
            double remaining = Math.Max(0.0, _lastObjectEndTime - _currentTime);
            string mods = _activeMods.Count > 0 ? string.Join(",", _activeMods.Select(m => m.Acronym)) : "None";
            var practiceMode = (ProgressiveRateSession != null || PracticeSection?.ProgressiveSession != null)
                ? Core.Discord.PracticePresenceMode.ProgressiveRate
                : PracticeSection?.IsActive == true
                    ? (PracticeSection.LoopEnabled ? Core.Discord.PracticePresenceMode.AbLoop : Core.Discord.PracticePresenceMode.SegmentPractice)
                    : Core.Discord.PracticePresenceMode.None;

            _game.UpdateScreenRichPresence(new Core.Discord.RichPresenceContext(
                kind,
                BeatmapTitle: _originalBeatmap?.Metadata.Title,
                BeatmapArtist: _originalBeatmap?.Metadata.Artist,
                DifficultyName: _originalBeatmap?.Metadata.Version,
                KeyCount: _maniaBeatmap?.KeyCount ?? 4,
                StarRating: null,
                Ruleset: _settings.GameplayRuleset,
                Rate: rate,
                ModsSummary: mods,
                RemainingMs: remaining,
                IsTimelineLinear: !_isPaused && !replayPaused && Math.Abs(rate - 1.0) < 0.01,
                PracticeMode: practiceMode));
        }

        private void HandleReplayInput(int column, double time, bool pressed)
        {
            if (_playfield == null || _scoreProcessor == null) return;
            if (!_scoreProcessor.UsesScoreV1) _playfield.AdvanceLogicTo(column, time, _scoreProcessor);
            NotifyKeyOverlay(column, time, pressed);
            if (pressed)
                _playfield.HandleKeyPress(column, time, _scoreProcessor);
            else
                _playfield.HandleKeyRelease(column, time, _scoreProcessor);
        }

        private void InitializeKeyOverlay(int keyCount)
        {
            var labels = new string[keyCount];
            for (int col = 0; col < keyCount; col++)
                labels[col] = _columnBindings.TryGetValue(col, out var k) ? FormatKeyLabel(k) : $"K{col + 1}";

            var source = _replayPlayer != null
                ? (_replayPlayer.Replay.IsAutoplay ? KeyOverlayInputSource.Autoplay : KeyOverlayInputSource.Replay)
                : KeyOverlayInputSource.Player;

            _keyOverlayTracker = new KeyOverlayTracker(keyCount, labels, source);
            _keyOverlayRenderer = new ManiaKeyOverlayRenderer(_graphicsDevice, _spriteBatch, _fontRenderer!);

            SessionCounters ??= new PracticeSessionCounters();
            if (source == KeyOverlayInputSource.Player)
                SessionCounters.BeginAttempt();
            _initialRate = _audioEngine.RateMultiplier;

            _liveStatsTracker = new LiveGameplayStatsTracker(_noteStartTimes);
            if (source == KeyOverlayInputSource.Player && PracticeSection?.IsActive != true && _originalBeatmap != null)
            {
                try
                {
                    bool scoreV1 = _settings.GameplayRuleset == ManiaGameplayRuleset.Stable;
                    var bestScores = Core.LocalScoreManager.GetScores(_originalBeatmap.FilePath, string.Empty, scoreV1);
                    if (bestScores.Count > 0)
                        _personalBestAccuracy = bestScores.Max(s => s.Accuracy);
                }
                catch { _personalBestAccuracy = null; }
            }

            _hudWidgetHost = new HudWidgetHost(_graphicsDevice);
            _hudWidgetHost.Register(new MapProgressWidget());
            _hudWidgetHost.Register(new PracticeCountersWidget());
            _hudWidgetHost.Register(new LiveStatsWidget());
            _hudWidgetHost.ApplyLayout(_game.HudPresetManager?.ActiveLayout);
        }

        private GameplayHudSnapshot BuildHudSnapshot()
        {
            var sp = _scoreProcessor!;
            double bpm = _originalBeatmap != null && _originalBeatmap.TimingPoints.Count > 0
                ? _originalBeatmap.MostCommonBPM
                : 120.0;
            double sv = _originalBeatmap != null
                ? _originalBeatmap.GetScrollVelocityAt(_currentTime)
                : 1.0;

            int perfect = sp.Statistics.GetValueOrDefault(HitResult.Perfect);
            int great = sp.Statistics.GetValueOrDefault(HitResult.Great);
            int good = sp.Statistics.GetValueOrDefault(HitResult.Good);
            int ok = sp.Statistics.GetValueOrDefault(HitResult.Ok);
            int meh = sp.Statistics.GetValueOrDefault(HitResult.Meh);
            int miss = sp.Statistics.GetValueOrDefault(HitResult.Miss);

            return new GameplayHudSnapshot
            {
                ScreenWidth = _game.WindowWidth,
                ScreenHeight = _game.WindowHeight,
                StageBounds = _playfield?.StageBounds,
                CurrentTimeMs = _currentTime,
                FirstNoteTimeMs = _firstNoteTime,
                LastObjectEndTimeMs = _lastObjectEndTime,
                AudioLengthMs = _audioEngine.LengthMs,
                PlaybackRate = _audioEngine.RateMultiplier,
                IsPaused = _isPaused,
                InputSource = _keyOverlayTracker?.InputSource ?? KeyOverlayInputSource.Player,
                KeyCount = _maniaBeatmap?.KeyCount ?? 4,
                Ruleset = _settings.GameplayRuleset,
                CurrentBpm = bpm,
                CurrentSv = sv,
                ModsLabel = string.Empty,
                Score = (int)sp.Score,
                AccuracyPercent = sp.AccuracyPercent,
                Combo = sp.Combo,
                MaxCombo = sp.MaxCombo,
                Health = sp.Health,
                CurrentGrade = LiveGameplayStatsTracker.ComputeGradeFromAccuracy(
                    sp.AccuracyPercent, good, ok, meh, miss, sp.TotalJudgements),
                PerfectCount = perfect,
                GreatCount = great,
                GoodCount = good,
                OkCount = ok,
                MehCount = meh,
                MissCount = miss,
                TotalObjects = sp.TotalHitObjects,
                KeyOverlay = _keyOverlayTracker,
                PracticeCounters = SessionCounters,
                LiveStats = _liveStatsTracker,
                PersonalBestAccuracy = _personalBestAccuracy
            };
        }

        private void NotifyKeyOverlay(int column, double timeMs, bool pressed)
        {
            if (_keyOverlayTracker == null)
                return;
            if (!KeyOverlayTracker.ShouldRender(_settings.KeyOverlayVisibility, _keyOverlayTracker.InputSource))
                return;

            if (pressed)
                _keyOverlayTracker.OnKeyPress(column, timeMs);
            else
                _keyOverlayTracker.OnKeyRelease(column, timeMs);
        }

        private static string FormatKeyLabel(Keys key) => key switch
        {
            Keys.Space => "SPC",
            Keys.OemSemicolon => ";",
            Keys.OemComma => ",",
            Keys.OemPeriod => ".",
            Keys.OemQuestion => "/",
            Keys.OemQuotes => "'",
            Keys.LeftShift or Keys.RightShift => "SHF",
            Keys.D0 => "0", Keys.D1 => "1", Keys.D2 => "2", Keys.D3 => "3", Keys.D4 => "4",
            Keys.D5 => "5", Keys.D6 => "6", Keys.D7 => "7", Keys.D8 => "8", Keys.D9 => "9",
            _ => key.ToString().Length > 3 ? key.ToString()[..3].ToUpperInvariant() : key.ToString().ToUpperInvariant()
        };

        private void HandleFail()
        {
            if (_isFailed) return;

            _isFailed = true;
            _hitSoundPlayer.PlayPreparedGameplaySfx(_failSfxHandle);
            SessionCounters?.EndAttempt(PracticeAttemptOutcome.Failed);
            PersistAttemptOnce(PracticeAttemptOutcome.Failed);
            string? summary = null;
            if (_scoreProcessor != null)
            {
                int pct = _lastObjectEndTime > 0 ? Math.Clamp((int)Math.Round(_currentTime / _lastObjectEndTime * 100.0), 0, 100) : 0;
                summary = $"Progreso: {pct}%  ·  {_scoreProcessor.AccuracyPercent:F2}%  ·  Max {_scoreProcessor.MaxCombo}x";
            }
            _failOverlay?.Show(summary);
            if (_failOverlay?.IsAnimating != true)
                _audioEngine.Pause();
            Console.WriteLine("[ManiaGameplayScreen] Jugador eliminado (Failed)");
        }

        private void TransitionToResults()
        {
            SessionCounters?.EndAttempt(PracticeAttemptOutcome.Completed);
            PersistAttemptOnce(PracticeAttemptOutcome.Completed);
            var resultsScreen = new ManiaResultsScreen(
                _game, _graphicsDevice, _spriteBatch, _stateManager, _audioEngine, _inputManager,
                _settings, _scoreProcessor!, _originalBeatmap!, _maniaBeatmap!, _activeMods
            );
            resultsScreen.SessionMap = _prepared;
            resultsScreen.HitErrorSamples = _hitErrorSamples;
            if (PracticeSection?.IsActive == true)
                resultsScreen.NonScoringNotice = "Modo Práctica A–B · no guardado en récords";
            else if (_isModifiedColumnPractice)
                resultsScreen.NonScoringNotice = "Práctica por columnas (reglas modificadas) · no guardado en récords";
            else if (_replayPlayer != null)
            {
                resultsScreen.NonScoringNotice = _replayPlayer.Replay.IsAutoplay
                    ? "Autoplay (Replay) · no guardado en récords"
                    : $"Replay · {_replayPlayer.Replay.PlayerName} ({_replayPlayer.Replay.SourceFormat.ToUpperInvariant()}) · no guardado";
                resultsScreen.PlaybackReplay = _replayPlayer.Replay;
            }
            else if (_replayRecorder.Frames.Count > 0)
            {
                resultsScreen.RecordedReplayFrames = _replayRecorder.ToFrameList();
            }
            _stateManager.ChangeState(GameState.Results, resultsScreen);
        }

        private ManiaConfig LoadManiaConfig()
        {
            return new ManiaConfig
            {
                ScrollSpeed = _settings.ScrollSpeed,
                DownScroll = _settings.DownScroll,
                UseSkinScrollDirection = _settings.UseSkinScrollDirection,
                ReceptorPosition = _settings.ReceptorPosition,
                UseSkinReceptorPosition = _settings.UseSkinReceptorPosition,
                ShowJudgementText = true,
                ShowCombo = true,
                ShowScore = true,
                ShowAccuracy = true,
                ShowHealthBar = true,
                ShowProgressBar = true,
                ShowHitLighting = true,
                ColumnLightBrightness = 1.0,
                BarlineVisibility = 0.5
            };
        }

        private bool EffectiveDownScroll
        {
            get
            {
                bool? skinUpsideDown = _maniaBeatmap != null
                    ? _game.SkinManager.GetUpsideDownPreference(_maniaBeatmap.KeyCount)
                    : null;
                return ManiaSkinRules.ResolveDownScroll(_maniaConfig.DownScroll,
                    _maniaConfig.UseSkinScrollDirection, skinUpsideDown);
            }
        }

        private static void SafeDispose<T>(ref T? resource, string resourceName) where T : class, IDisposable
        {
            if (resource == null) return;
            try
            {
                resource.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ManiaGameplayScreen] Error liberando {resourceName}: {ex.Message}");
            }
            finally
            {
                resource = null;
            }
        }

        public void Cleanup()
        {
            if (_isCleanedUp) return;
            _isCleanedUp = true;
            if (!_attemptPersisted && _isInitialized)
            {
                SessionCounters?.EndAttempt(PracticeAttemptOutcome.Abandoned);
                PersistAttemptOnce(PracticeAttemptOutcome.Abandoned);
            }
            Console.WriteLine($"[Perf] Gameplay frames={_frames} >16ms={_over16} >33ms={_over33} >50ms={_over50} " +
                $"worst={_worstFrameMs:F1}ms at {_worstAtMs:F0}ms, sampleLookupsAfterInit={_hitSoundPlayer.SampleLookups - _initialLookups}");

            Console.WriteLine("[ManiaGameplayScreen] Limpieza de recursos iniciada...");

            // 1. Restaurar propiedades de mouse de forma segura
            if (_game != null)
            {
                try
                {
                    _game.IsMouseVisible = false;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ManiaGameplayScreen] Error al restaurar cursor del mouse: {ex.Message}");
                }
            }

            // 2. Detener audio engine de forma segura
            try
            {
                if (_audioEngine != null)
                {
                    _audioEngine.RateMultiplier = 1.0;
                    _audioEngine.Stop();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ManiaGameplayScreen] Error al detener audio engine: {ex.Message}");
            }

            // 3. Limpiar listeners y raw input
            try
            {
                _rawKeyboardInput?.Dispose();
                _rawKeyboardInput = null;
            }
            catch { }

            if (_inputManager != null)
            {
                try
                {
                    _inputManager.ClearEventListeners();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ManiaGameplayScreen] Error al limpiar listeners de entrada: {ex.Message}");
                }
            }

            // 4. Desvincular eventos
            try
            {
                Core.SettingsService.Instance.SettingChanged -= OnSettingChanged;
            }
            catch { }

            try
            {
                if (_playfield?.JudgementDisplayManager != null)
                {
                    _playfield.JudgementDisplayManager.DetailedJudgementOccurred -= OnDetailedJudgementOccurred;
                }
            }
            catch { }

            if (_hitSoundPlayer != null)
            {
                try
                {
                    _hitSoundPlayer.StopGameplaySfx();
                    _hitSoundPlayer.BaseDirectory = string.Empty;
                }
                catch { }
            }

            // 5. Liberar recursos secuencialmente aislados de forma segura
            SafeDispose(ref _whitePixel, nameof(_whitePixel));
            SafeDispose(ref _bgTexture, nameof(_bgTexture));
            SafeDispose(ref _pauseOverlay, nameof(_pauseOverlay));
            SafeDispose(ref _failOverlay, nameof(_failOverlay));
            SafeDispose(ref _playfield, nameof(_playfield));
            SafeDispose(ref _hud, nameof(_hud));
            SafeDispose(ref _keyOverlayRenderer, nameof(_keyOverlayRenderer));
            SafeDispose(ref _hudWidgetHost, nameof(_hudWidgetHost));
            SafeDispose(ref _loadingScreen, nameof(_loadingScreen));

            _isInitialized = false;
        }

        private void LoadBackgroundTexture()
        {
            // Fast path: upload background pre-decoded on background thread inside PreparedManiaMap.
            if (_prepared.Background is { } decoded)
            {
                try
                {
                    var tex = new Texture2D(_graphicsDevice, decoded.Width, decoded.Height, false, SurfaceFormat.Color);
                    tex.SetData(decoded.Pixels);
                    _bgTexture = tex;
                    return;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ManiaGameplayScreen] Failed to upload pre-decoded bg: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Delegado suscrito a los juicios del Playfield para HitErrorBar, LiveStats y muestras por columna/LN.
        /// </summary>
        private int _comboBreakSfxHandle;
        private int _failSfxHandle;
        private int _lastObservedCombo;

        private void OnDetailedJudgementOccurred(HitResult result, double offsetMs, double eventTime, int column, HitNoteKind noteKind)
        {
            _hitErrorSamples.Add(new HitErrorSample(eventTime, offsetMs, result, column, noteKind));
            _hitErrorBar?.RecordHit(offsetMs, result, eventTime / ManiaModRate.From(_activeMods));
            if (result != HitResult.Miss)
                _liveStatsTracker?.RecordHitOffset(offsetMs);
            if (_scoreProcessor != null)
            {
                int currentCombo = _scoreProcessor.Combo;
                if (!_isPaused && !_isFailed && currentCombo == 0 && _lastObservedCombo >= 20)
                    _hitSoundPlayer.PlayPreparedGameplaySfx(_comboBreakSfxHandle);
                _lastObservedCombo = currentCombo;
                SessionCounters?.ObserveCombo(currentCombo);
            }
        }

        private void PersistAttemptOnce(PracticeAttemptOutcome outcome)
        {
            if (_attemptPersisted || _scoreProcessor == null || _originalBeatmap == null || _maniaBeatmap == null)
                return;
            _attemptPersisted = true;

            var inputSource = _keyOverlayTracker?.InputSource ?? KeyOverlayInputSource.Player;
            Core.PlayerData.PlaySessionKind sessionKind = inputSource switch
            {
                KeyOverlayInputSource.Autoplay => Core.PlayerData.PlaySessionKind.Autoplay,
                KeyOverlayInputSource.Replay => Core.PlayerData.PlaySessionKind.Replay,
                _ => PracticeSection?.IsActive == true
                    ? Core.PlayerData.PlaySessionKind.SegmentPractice
                    : Core.PlayerData.PlaySessionKind.NormalGameplay
            };

            var sp = _scoreProcessor;
            int perfect = sp.Statistics.GetValueOrDefault(HitResult.Perfect);
            int great = sp.Statistics.GetValueOrDefault(HitResult.Great);
            int good = sp.Statistics.GetValueOrDefault(HitResult.Good);
            int ok = sp.Statistics.GetValueOrDefault(HitResult.Ok);
            int meh = sp.Statistics.GetValueOrDefault(HitResult.Meh);
            int miss = sp.Statistics.GetValueOrDefault(HitResult.Miss);
            double finalRate = _audioEngine.RateMultiplier;
            double? ur = _liveStatsTracker != null && _liveStatsTracker.SampleCount > 1
                ? Math.Round(_liveStatsTracker.GetAccumulatedUnstableRate(finalRate), 2)
                : null;
            double? mean = _liveStatsTracker != null && _liveStatsTracker.SampleCount > 0
                ? Math.Round(_liveStatsTracker.AccumulatedMeanMs / Math.Clamp(finalRate, 0.25, 4.0), 3)
                : null;
            double? mapa = great > 0 ? Math.Round(perfect / (double)great, 3) : null;

            string mods = _activeMods.Count == 0
                ? "None"
                : string.Join(",", _activeMods.Select(m => m.Acronym));

            var record = new Core.PlayerData.PlayAttemptRecord
            {
                AttemptId = _currentAttemptId,
                SessionId = SessionCounters?.SessionId ?? Guid.NewGuid(),
                AttemptNumberInSession = SessionCounters?.AttemptNumber ?? 1,
                TimestampUtc = DateTimeOffset.UtcNow,
                BeatmapId = _originalBeatmap.Metadata.BeatmapID,
                BeatmapHash = _originalBeatmap.Hash ?? string.Empty,
                BeatmapFileName = System.IO.Path.GetFileName(_originalBeatmap.FilePath ?? string.Empty),
                Artist = _originalBeatmap.Metadata.Artist ?? string.Empty,
                Title = _originalBeatmap.Metadata.Title ?? string.Empty,
                DifficultyName = _originalBeatmap.Metadata.Version ?? string.Empty,
                KeyCount = _maniaBeatmap.KeyCount,
                Ruleset = _settings.GameplayRuleset,
                SessionKind = sessionKind,
                Outcome = outcome,
                Mods = mods,
                InitialRate = _initialRate,
                FinalRate = finalRate,
                EffectivePracticeMs = Math.Round(SessionCounters?.EffectivePracticeMs ?? 0.0, 1),
                AccumulatedPauseMs = Math.Round(SessionCounters?.AccumulatedPauseMs ?? 0.0, 1),
                VoluntaryPauseCount = SessionCounters?.VoluntaryPauseCount ?? 0,
                FocusLossPauseCount = SessionCounters?.FocusLossPauseCount ?? 0,
                Score = (int)sp.Score,
                Accuracy = Math.Round(sp.AccuracyPercent, 4),
                MaxCombo = sp.MaxCombo,
                Grade = LiveGameplayStatsTracker.ComputeGradeFromAccuracy(sp.AccuracyPercent, good, ok, meh, miss, sp.TotalJudgements),
                ComboBreaks = SessionCounters?.ComboBreaks ?? 0,
                PeakKps = _keyOverlayTracker?.PeakKps ?? 0,
                PerfectCount = perfect,
                GreatCount = great,
                GoodCount = good,
                OkCount = ok,
                MehCount = meh,
                MissCount = miss,
                UnstableRate = ur,
                MeanOffsetMs = mean,
                MaPaRatio = mapa,
                EarlyCount = _liveStatsTracker?.EarlyCount ?? 0,
                LateCount = _liveStatsTracker?.LateCount ?? 0,
                ColumnSummaries = HitTimingStats.ComputeColumnSummaries(_hitErrorSamples, _maniaBeatmap.KeyCount, finalRate)
            };

            if (Core.PlayerData.PlayerHistoryService.RecordAttempt(record) && _hitErrorSamples.Count > 0)
            {
                var timingSnap = Core.Analytics.CompactTimingSnapshot.FromSamples(
                    record.AttemptId, record.BeatmapIndexKey, _hitErrorSamples, _maniaBeatmap.KeyCount, finalRate);
                Core.Analytics.TimingSnapshotService.Instance.Enqueue(timingSnap);
            }
            _game.InvalidateAnalyticsCache();
        }

        private void OnSettingChanged(string key, object? value)
        {
            switch (key)
            {
                case nameof(Core.SettingsService.ScrollSpeed):
                    if (_maniaConfig != null) _maniaConfig.ScrollSpeed = Core.SettingsService.Instance.ScrollSpeed;
                    break;
                case nameof(Core.SettingsService.ReceptorPosition):
                    if (_maniaConfig != null) _maniaConfig.ReceptorPosition = Core.SettingsService.Instance.ReceptorPosition;
                    break;
                case nameof(Core.SettingsService.UseSkinReceptorPosition):
                    if (_maniaConfig != null) _maniaConfig.UseSkinReceptorPosition = Core.SettingsService.Instance.UseSkinReceptorPosition;
                    break;
                case nameof(Core.SettingsService.UseSkinScrollDirection):
                    if (_maniaConfig != null) _maniaConfig.UseSkinScrollDirection = Core.SettingsService.Instance.UseSkinScrollDirection;
                    break;
                case nameof(Core.SettingsService.DownScroll):
                    if (_maniaConfig != null) _maniaConfig.DownScroll = Core.SettingsService.Instance.DownScroll;
                    break;
                case nameof(Core.SettingsService.GlobalOffsetMs):
                    _audioEngine.GlobalOffsetMs = Core.SettingsService.Instance.GlobalOffsetMs;
                    break;
                case nameof(Core.SettingsService.MasterVolume):
                    _audioEngine.Volume = Core.SettingsService.Instance.MasterVolume;
                    break;
            }
        }
    }
}
