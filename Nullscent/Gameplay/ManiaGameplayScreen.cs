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
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Skin;
using Nullscent.UI;
using System;
using System.Collections.Generic;
using System.Linq;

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
        private LoadingScreen? _loadingScreen;
        private GameplayClock? _gameplayClock;
        private ManiaAutoplay? _autoplay;

        // Recurso optimizado para primitivas 2D
        private Texture2D? _whitePixel;
        private Texture2D? _bgTexture;

        private readonly List<ManiaMod> _activeMods = new();
        private bool _isPaused;
        private bool _settingsSuspended;
        private double _firstNoteTime;
        public bool ShowsMenuCursor => _isPaused || _isFailed;
        public bool NeedsGameplayPolling => !ShowsMenuCursor && _loadingScreen?.IsActive != true;
        private bool _isInitialized;
        private bool _wasEscapePressed;
        private KeyboardState _previousLaneKeyboard;
        private double _currentTime;
        private double? _endDelayTimer;
        private string? _scrollNotificationText;
        private double _scrollNotificationTimer;
        private bool _isCleanedUp;

        // Registro de estado de teclas
        private KeyboardState _previousKeyboardState;
        private readonly Dictionary<int, Keys> _columnBindings = new();

        public ManiaGameplayScreen(
            Game1 game,
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            GameStateManager stateManager,
            AudioEngine audioEngine,
            InputManager inputManager,
            HitSoundPlayer hitSoundPlayer,
            GameSettings settings,
            Beatmap.Beatmap beatmap,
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
            _originalBeatmap = beatmap;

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

            // Convertir el formato del mapa base al formato nativo de Mania
            var converter = new ManiaBeatmapConverter(_originalBeatmap);
            _maniaBeatmap = converter.Convert();

            ApplyMods();
            if (_activeMods.Any(m => m is ManiaModAutoplay))
                _autoplay = new ManiaAutoplay(_maniaBeatmap.HitObjects, _maniaBeatmap.KeyCount);

            // Configurar procesador de puntuaciones (Soporte ScoreV2 activo para LNs)
            int totalNotes = _maniaBeatmap.Notes.Count();
            int totalLongNotes = _maniaBeatmap.HoldNotes.Count();
            _scoreProcessor = new ManiaScoreProcessor(
                totalNotes,
                totalLongNotes,
                _originalBeatmap.HPDrainRate,
                _settings.HealthDrainEnabled,
                _activeMods,
                isScoreV2: true 
            );

            // Initialize loading screen
            _loadingScreen = new LoadingScreen(_graphicsDevice, _spriteBatch, _game.FontRenderer, 150);
            _loadingScreen.SetScreenDimensions(_game.WindowWidth, _game.WindowHeight);

            // ==========================================
            // PREVENCIÓN DE FUGAS DE MEMORIA: Textura global
            // ==========================================
            _whitePixel = new Texture2D(_graphicsDevice, 1, 1);
            _whitePixel.SetData(new[] { Color.White });

            // Aplicar modificaciones de dificultad según los mods activos (EZ/HR)
            double adjustedDifficulty = _originalBeatmap.OverallDifficulty;
            if (_activeMods.Any(m => m is ManiaModEasy))
            {
                adjustedDifficulty *= 0.5;
            }
            else if (_activeMods.Any(m => m is ManiaModHardRock))
            {
                adjustedDifficulty = Math.Min(10.0, adjustedDifficulty * 1.4);
            }

            // Inicialización del entorno de juego (Playfield)
            _playfield = new ManiaPlayfield(
                _graphicsDevice,
                _spriteBatch,
                _maniaBeatmap.KeyCount,
                _game.WindowWidth,
                _game.WindowHeight,
                _game.FontRenderer, 
                adjustedDifficulty,
                _hitSoundPlayer,
                isScoreV2: true,
                activeMods: _activeMods,
                skinManager: _game.SkinManager
            );
            _playfield.Beatmap = _originalBeatmap;

            // Poblar las columnas con las notas del mapa
            foreach (var hitObject in _maniaBeatmap.HitObjects)
            {
                _playfield.AddHitObject(hitObject);
            }

            // Componentes de interfaz (HUD, Pausa y Fallo)
            _fontRenderer = _game.FontRenderer;
            _hud = new ManiaHUD(_graphicsDevice, _spriteBatch, _fontRenderer, _maniaConfig);
            _pauseOverlay = new ManiaPauseOverlay(_game, _fontRenderer);
            _failOverlay = new ManiaFailOverlay(_graphicsDevice, _spriteBatch, _fontRenderer);

            // Keep collecting samples even when the user hides the meter.
            if (_playfield.JudgementDisplayManager is { } judgementDisplay)
            {
                _hitErrorBar = new HitErrorBar(new ScoreV2HitWindows(adjustedDifficulty));
                judgementDisplay.JudgementOccurred += OnJudgementOccurred;
            }

            SetupColumnBindings(_maniaBeatmap.KeyCount);

            // Configuración del track de audio relativo a la ruta del mapa
            string audioPath = System.IO.Path.Combine(_originalBeatmap!.Directory ?? "", _originalBeatmap.Metadata.AudioFilename ?? "");
            
            if (System.IO.File.Exists(audioPath))
            {
                _audioEngine.LoadTrack(audioPath);
                _audioEngine.GlobalOffsetMs = Core.SettingsService.Instance.GlobalOffsetMs;
                _audioEngine.Volume = Core.SettingsService.Instance.MasterVolume;
                ApplyRateMods();
            }
            else
            {
                Console.WriteLine($"[ManiaGameplayScreen] ERROR CRÍTICO: Archivo de audio no encontrado en la ruta {audioPath}");
            }

            _firstNoteTime = _maniaBeatmap.HitObjects.Count > 0 ? _maniaBeatmap.HitObjects.Min(note => note.StartTime) : 0;
            double leadIn = CalculateLeadIn(_originalBeatmap.Metadata.AudioLeadIn, _firstNoteTime,
                ManiaModRate.From(_activeMods), _audioEngine.GlobalOffsetMs);
            _gameplayClock = new GameplayClock(_audioEngine, leadIn);
            _gameplayClock.Start();
            _currentTime = _gameplayClock.CurrentTime;

            _previousKeyboardState = Keyboard.GetState();
            _previousLaneKeyboard = _previousKeyboardState;
            Core.SettingsService.Instance.SettingChanged += OnSettingChanged; 

            // Cargar fondo de pantalla del mapa
            LoadBackgroundTexture();
            
            // Ocultar el cursor del mouse durante el gameplay
            _game.IsMouseVisible = false;
            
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

        private void ApplyMods()
        {
            if (_maniaBeatmap == null) return;

            foreach (var mod in _activeMods)
            {
                mod.Apply();

                // Lógica especial para mods que alteran la disposición de las notas
                if (mod is ManiaModRandom)
                {
                    var converter = new ManiaBeatmapConverter(_originalBeatmap!);
                    converter.ApplyRandomization(_maniaBeatmap.HitObjects);
                }
                else if (mod is ManiaModMirror)
                {
                    var converter = new ManiaBeatmapConverter(_originalBeatmap!);
                    converter.ApplyMirror(_maniaBeatmap.HitObjects);
                }
            }
        }

        private void ApplyRateMods()
        {
            _audioEngine.RateMultiplier = ManiaModRate.From(_activeMods);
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

            var keyboardState = Keyboard.GetState();

            HandleScrollSpeedInput(keyboardState);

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
                _failOverlay.Update(gameTime);

                if (_failOverlay.ShouldRetry) { Retry(); return; }
                else if (_failOverlay.ShouldQuit) { QuitToSongSelect(); return; }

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

            _gameplayClock?.Update(gameTime.ElapsedGameTime.TotalMilliseconds);
            _currentTime = _gameplayClock?.CurrentTime ?? 0;
            _maniaConfig.ScrollSpeed = Core.SettingsService.Instance.ScrollSpeed;

            // Age the HUD in real milliseconds while leaving offsets in beatmap
            // time, the same domain as the hit windows.
            _hitErrorBar?.Update(_currentTime / (_gameplayClock?.Rate ?? 1));

            if (_autoplay != null)
            {
                _autoplay.Advance(_currentTime, HandleAutoplayInput);
            }
            else
            {
                HandleInput(keyboardState);
            }

            float? receptorPositionOverride = _maniaConfig.UseSkinReceptorPosition ? null : (float)_maniaConfig.ReceptorPosition;
            _playfield.Update(_currentTime, _scoreProcessor, _maniaConfig.ScrollSpeed, receptorPositionOverride, EffectiveDownScroll,
                _settings.SkinNoteHeightScale, _settings.SkinReceptorHeightScale, _game.WindowWidth, _game.WindowHeight);

            if (_scrollNotificationTimer > 0)
            {
                _scrollNotificationTimer -= gameTime.ElapsedGameTime.TotalMilliseconds;
            }

            // Nota: Solo fallamos si el modo NoFail no está activo
            if (_scoreProcessor.HasFailed && !_activeMods.Any(m => m is ManiaModNoFail))
            {
                HandleFail();
            }

            // Evaluar condición de fin de nivel: audio terminado y todas las notas juzgadas
            bool allObjectsJudged = _scoreProcessor.TotalJudgements >= _scoreProcessor.TotalHitObjects;
            bool audioFinished = !_audioEngine.IsPlaying && _currentTime >= _audioEngine.LengthMs - 300;

            if (audioFinished && allObjectsJudged && !_isPaused && _scoreProcessor.TotalHitObjects > 0)
            {
                if (_endDelayTimer == null)
                {
                    _endDelayTimer = 1500.0; // 1.5 segundos de retraso tras la última nota
                }
                else
                {
                    _endDelayTimer -= gameTime.ElapsedGameTime.TotalMilliseconds;
                    if (_endDelayTimer <= 0)
                    {
                        TransitionToResults();
                    }
                }
            }

            _previousKeyboardState = keyboardState;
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
                    _playfield.HandleKeyPress(column, _currentTime, _scoreProcessor);
                }
                else if (!isPressed && wasPressed)
                {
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
            _playfield.Draw(_currentTime, _maniaConfig.ScrollSpeed, receptorPositionOverride, EffectiveDownScroll,
                _settings.SkinNoteHeightScale, _settings.SkinReceptorHeightScale);

            _hud.Draw(_scoreProcessor, _originalBeatmap!, _currentTime, _activeMods, _game.SkinManager,
                _playfield.StageBounds, EffectiveDownScroll);

            // Draw hit error bar if enabled (only when loading screen is not active)
            if (_loadingScreen?.IsActive != true && _settings.ShowHitErrorBar && _whitePixel != null)
            {
                _hitErrorBar?.Draw(_spriteBatch, _whitePixel, _fontRenderer, _settings.HitErrorBarStyle, _settings.ScoreMeterScale);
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
                if (remaining > 300)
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
                _fontRenderer.DrawBoxBorder(new Rectangle(panelX, panelY, panelW, panelH), Color.HotPink * alpha, 2);
                _fontRenderer.DrawTextCentered(_scrollNotificationText, panelX + panelW / 2, panelY + panelH / 2, Color.White * alpha);
                _spriteBatch.End();
            }

            if (_isPaused && _pauseOverlay != null)
            {
                _pauseOverlay.Draw(gameTime);
            }

            if (_isFailed && _failOverlay != null)
            {
                _failOverlay.Draw(gameTime);
            }
        }

        private void Pause()
        {
            _isPaused = true;
            _gameplayClock?.Pause();
            _pauseOverlay?.Show();
        }

        private void Resume()
        {
            _isPaused = false;
            _gameplayClock?.Resume();
            _previousKeyboardState = Keyboard.GetState(); 
        }

        private void Retry()
        {
            var newGameplay = new ManiaGameplayScreen(
                _game, _graphicsDevice, _spriteBatch, _stateManager, _audioEngine, _inputManager,
                _hitSoundPlayer, _settings, _originalBeatmap!, _activeMods
            );
            _stateManager.ChangeState(GameState.Gameplay, newGameplay);
        }

        private void QuitToSongSelect()
        {
            var songSelect = new SongSelectScreen(
                _game, _graphicsDevice, _spriteBatch, _stateManager, _audioEngine, _inputManager,
                _hitSoundPlayer, _settings
            );
            _stateManager.ChangeState(GameState.SongSelect, songSelect);
        }

        private void HandleAutoplayInput(int column, double time, bool pressed)
        {
            if (_playfield == null || _scoreProcessor == null) return;
            if (pressed)
                _playfield.HandleKeyPress(column, time, _scoreProcessor);
            else
                _playfield.HandleKeyRelease(column, time, _scoreProcessor);
        }

        private void HandleFail()
        {
            if (_isFailed) return;

            _isFailed = true;
            _failOverlay?.Show();
            _audioEngine.Pause(); // Pause the music on failure
            Console.WriteLine("[ManiaGameplayScreen] Jugador eliminado (Failed)");
        }

        private void TransitionToResults()
        {
            var resultsScreen = new ManiaResultsScreen(
                _game, _graphicsDevice, _spriteBatch, _stateManager, _audioEngine, _inputManager,
                _settings, _scoreProcessor!, _originalBeatmap!, _maniaBeatmap!, _activeMods
            );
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

            // 3. Limpiar listeners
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
                    _playfield.JudgementDisplayManager.JudgementOccurred -= OnJudgementOccurred;
                }
            }
            catch { }

            if (_hitSoundPlayer != null)
            {
                try
                {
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
            SafeDispose(ref _loadingScreen, nameof(_loadingScreen));

            _isInitialized = false;
        }

        private void LoadBackgroundTexture()
        {
            if (string.IsNullOrEmpty(_originalBeatmap!.Directory) || !System.IO.Directory.Exists(_originalBeatmap.Directory))
                return;

            var extensions = new[] { "*.jpg", "*.jpeg", "*.png" };
            string? bgPath = null;
            foreach (var ext in extensions)
            {
                try
                {
                    var files = System.IO.Directory.GetFiles(_originalBeatmap.Directory, ext);
                    if (files.Length > 0)
                    {
                        bgPath = files[0];
                        break;
                    }
                }
                catch { }
            }

            if (bgPath != null && System.IO.File.Exists(bgPath))
            {
                try
                {
                    using (var stream = new System.IO.FileStream(bgPath, System.IO.FileMode.Open, System.IO.FileAccess.Read))
                    {
                        _bgTexture = Texture2D.FromStream(_graphicsDevice, stream);
                    }
                    Console.WriteLine($"[ManiaGameplayScreen] Loaded gameplay background: {System.IO.Path.GetFileName(bgPath)}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ManiaGameplayScreen] Failed to load gameplay bg: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Delegado suscrito a los juicios del Playfield para mapearlos hacia el HitErrorBar.
        /// </summary>
        private void OnJudgementOccurred(HitResult result, double offsetMs, double _)
        {
            _hitErrorBar?.RecordHit(offsetMs, result);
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
