#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Beatmap;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Gameplay;
using Nullscent.IO;
using Nullscent.Skin;
using Nullscent.UI;
using Nullscent.Screens;
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;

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
        private SpriteBatch? _spriteBatch;

        // Sistemas core
        private AudioEngine? _audioEngine;
        private HitSoundPlayer? _hitSoundPlayer;
        private InputManager? _inputManager;
        private GameStateManager? _stateManager;
        private SkinManager? _skinManager;
        private SkinCatalog? _skinCatalog;
        private readonly GameSettings _settings;
        private FileDropManager? _fileDropManager;
        private TrueTypeFontRenderer? _fontRenderer;
        private SettingsOverlay? _settingsOverlay;

        // Control de volumen con scroll
        private int _previousMouseScrollValue = 0;
        private KeyboardState _previousKeyboardState;
        private double _volumeOverlayTimer = 0.0;

        // Último estado de pantalla válido aplicado con éxito
        private int _lastValidWidth;
        private int _lastValidHeight;
        private bool _lastValidFullscreen;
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

        // Variables para contador global de FPS (ShowFPS)
        private int _fpsCounter = 0;
        private int _currentFps = 0;
        private readonly Stopwatch _fpsClock = Stopwatch.StartNew();
        private readonly FramePacing _pacing = new();
        private long _nextRefreshRateCheck;
        private int _monitorRefreshRate = 60;
        private double _frameLimit;
        private double _accumulatedMenuSeconds;
        private bool _takeScreenshotRequested = false;

        // Propiedades públicas para acceso desde screens
        public SpriteBatch SpriteBatch => _spriteBatch!;
        public GameStateManager StateManager => _stateManager!;
        public TrueTypeFontRenderer FontRenderer => _fontRenderer!;
        public AudioEngine AudioEngine => _audioEngine!;
        public HitSoundPlayer HitSoundPlayer => _hitSoundPlayer!;
        public GameSettings Settings => _settings;
        public FileDropManager FileDropManager => _fileDropManager!;
        public SkinManager SkinManager => _skinManager!;
        public SkinCatalog SkinCatalog => _skinCatalog!;
        public string? SkinNotice { get; private set; }
        private double _skinNoticeTimer;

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

        private void ShowSkinNotice(string message)
        {
            SkinNotice = message;
            _skinNoticeTimer = 8.0;
            Console.WriteLine($"[Skin] {message}");
        }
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
                return _graphics.IsFullScreen && _lastValidWidth > 0 && _lastValidHeight > 0
                    ? new Point(Math.Min(presentation.BackBufferWidth, _lastValidWidth),
                        Math.Min(presentation.BackBufferHeight, _lastValidHeight))
                    : new Point(presentation.BackBufferWidth, presentation.BackBufferHeight);
            }
        }
        public bool SettingsOwnInput => _settingsOverlay?.OwnsInput == true;

        public MouseState GetUiMouseState()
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
        public void ToggleSettingsOverlay() => _settingsOverlay?.Toggle();

        public Game1()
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
            if (System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form)
                _windowChrome = form.Size - form.ClientSize;
            SetDisplayParameters(_settings.WindowWidth, _settings.WindowHeight, _settings.Fullscreen);
            _lastValidWidth = _settings.WindowWidth;
            _lastValidHeight = _settings.WindowHeight;
            _lastValidFullscreen = _settings.Fullscreen;
            _graphics.HardwareModeSwitch = false;
            _graphics.SynchronizeWithVerticalRetrace = FramePacing.UsesVSync(_settings.EffectiveFrameLimiter);

            IsFixedTimeStep = false;
            // Leave time to pump Windows events in the background without a second, competing draw cap.
            InactiveSleepTime = TimeSpan.Zero;

            Window.AllowUserResizing = true;
        }

        protected override void Initialize()
        {
            Console.WriteLine("==============================================");
            Console.WriteLine("  Nullscent - osu!mania Practice Client");
            Console.WriteLine("  Inspired by osu!lazer & McOsu");
            Console.WriteLine("==============================================");
            Console.WriteLine("[Game1] Initializing...");

            SettingsService.Instance.Initialize(_settings);
            Window.ClientSizeChanged += OnWindowSizeChanged;
            Console.WriteLine($"[Game1] Window: {WindowWidth}x{WindowHeight} (Fullscreen: {_lastValidFullscreen})");

            // Crear directorios necesarios con salvaguardas para permisos de escritura
            try
            {
                Directory.CreateDirectory(_settings.SongsDirectory);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] Warning: Failed to create Songs directory at {_settings.SongsDirectory}: {ex.Message}");
                string appDataSongs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nullscent", "Songs");
                _settings.SongsDirectory = appDataSongs;
                Directory.CreateDirectory(appDataSongs);
                _settings.Save();
            }

            var (skinsRoot, _) = _settings.ResolveSkinPaths();
            try { Directory.CreateDirectory(skinsRoot); }
            catch (Exception ex) { Console.WriteLine($"[Game1] Skins directory unavailable; using internal skin: {ex.Message}"); }

            Console.WriteLine($"[Game1] Songs: {Path.GetFullPath(_settings.SongsDirectory)}");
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

            base.Initialize();

            Console.WriteLine("[Game1] Initialization complete");
        }

        protected override void LoadContent()
        {
            Console.WriteLine("[Game1] Loading content...");
            Console.WriteLine($"[Game1] Graphics profile: {GraphicsDevice.GraphicsProfile}");

            _spriteBatch = new SpriteBatch(GraphicsDevice);

            // Inicializar TrueTypeFontRenderer con fuente.otf
            _fontRenderer = new TrueTypeFontRenderer(GraphicsDevice, _spriteBatch);
            string fontPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fuente.otf");

            // Textura y suscripción para transiciones suaves
            _fadeTexture = new Texture2D(GraphicsDevice, 1, 1);
            _fadeTexture.SetData(new[] { Color.Black });
            _menuCursor = new MenuCursor(GraphicsDevice);
            _stateManager!.OnStateChanged += (prev, next) =>
            {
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
            string builtInSkinsRoot = Path.Combine(AppContext.BaseDirectory, "Skins");
            _skinCatalog = new SkinCatalog(skinsRoot, builtInSkinsRoot, _settings.LegacySkinCompatibilityMode);
            _skinCatalog.Refresh();
            string? resolvedSelection = selectedSkin;
            if (selectedSkin?.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase) == true)
            {
                string key = selectedSkin["builtin:".Length..];
                resolvedSelection = _skinCatalog.Entries.FirstOrDefault(entry => entry.IsNative
                    && string.Equals(Path.GetFileName(entry.Directory), key, StringComparison.OrdinalIgnoreCase))?.Directory;
                if (resolvedSelection == null)
                    ShowSkinNotice($"La skin interna guardada '{key}' no está disponible; se usa la skin interna predeterminada.");
            }
            if (resolvedSelection != null)
            {
                var validation = _skinCatalog.Validate(resolvedSelection);
                if (!_skinManager.TryActivate(validation)) ShowSkinNotice($"La skin guardada no está disponible. {validation.Summary} Se usa la skin interna.");
                else if (validation.Status == SkinValidity.Partial) ShowSkinNotice(validation.Summary);
            }
            _hitSoundPlayer!.SkinDirectory = _skinManager.CurrentSkinDirectory;

            // Inicializar FileDropManager para drag-and-drop de .osz y .osk
            _fileDropManager = new FileDropManager(Window, _settings.SongsDirectory, skinsRoot, _skinCatalog);
            _fileDropManager.OnBeatmapImported += path =>
            {
                Console.WriteLine($"[FileDropManager] Beatmap imported: {path}");
                // Trigger rescan en SongSelect si está activo
                if (_stateManager != null && _stateManager.CurrentState == GameState.SongSelect && _stateManager.CurrentScreen is SongSelectScreen songSelect)
                {
                    songSelect.TriggerRescan(path);
                }
            };
            _fileDropManager.OnSkinImported += validation =>
            {
                Console.WriteLine($"[FileDropManager] Skin imported: {validation.Directory}");
                SelectSkin(validation.Directory);
            };
            _fileDropManager.OnImportError += error =>
            {
                Console.WriteLine($"[FileDropManager] ERROR: {error}");
                ShowSkinNotice(error);
            };

            Console.WriteLine("[Game1] File drop manager initialized (drag .osz or .osk files to import!)");

            // Iniciar en el Menú Principal
            StartMainMenu();

            // Inicializar SettingsOverlay deslizable global
            _settingsOverlay = new SettingsOverlay(this, _inputManager!, _fontRenderer!);
            _settingsOverlay.Initialize();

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

        protected override void Update(GameTime gameTime)
        {
            try
            {
                ApplyPendingWindowSize(gameTime.ElapsedGameTime.TotalSeconds);
                RefreshFrameLimit();

                // Exit con Alt+F4 (no con Escape, usado para pause)
                var keyboardState = Keyboard.GetState();
                if (keyboardState.IsKeyDown(Keys.LeftAlt) && keyboardState.IsKeyDown(Keys.F4))
                {
                    Console.WriteLine("[Game1] Exiting via Alt+F4...");
                    Exit();
                    return;
                }

                // Control de volumen con Alt + Rueda del mouse (estilo osu!)
                var mouseState = Mouse.GetState();
                if (IsActive && (keyboardState.IsKeyDown(Keys.LeftAlt) || keyboardState.IsKeyDown(Keys.RightAlt)))
                {
                    if (mouseState.ScrollWheelValue != _previousMouseScrollValue)
                    {
                        int scrollDelta = mouseState.ScrollWheelValue - _previousMouseScrollValue;
                        float volumeChange = scrollDelta > 0 ? 0.05f : -0.05f;

                        float newVolume = Math.Clamp(_settings.MasterVolume + volumeChange, 0.0f, 1.0f);
                        Core.SettingsService.Instance.MasterVolume = newVolume;
                        _saveDisplayDelay = 0.35;
                        _volumeOverlayTimer = 2.0;

                        Console.WriteLine($"[Game1] Volume changed to {(int)(newVolume * 100)}% (Alt+Scroll)");
                    }
                }
                _previousMouseScrollValue = mouseState.ScrollWheelValue;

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

                // Captura de pantalla con F12
                if (IsActive && keyboardState.IsKeyDown(Keys.F12) && _previousKeyboardState.IsKeyUp(Keys.F12))
                {
                    _takeScreenshotRequested = true;
                    Console.WriteLine("[Game1] Screenshot requested (F12)");
                }

                _previousKeyboardState = keyboardState;
                
                // Actualizar temporizador de overlay de volumen
                if (_volumeOverlayTimer > 0)
                {
                    _volumeOverlayTimer = Math.Max(0.0, _volumeOverlayTimer - gameTime.ElapsedGameTime.TotalSeconds);
                }
                if (_skinNoticeTimer > 0)
                    _skinNoticeTimer = Math.Max(0.0, _skinNoticeTimer - gameTime.ElapsedGameTime.TotalSeconds);

                // Actualizar transición de fundido
                if (_transitionAlpha > 0)
                {
                    _transitionAlpha = Math.Max(0.0, _transitionAlpha - gameTime.ElapsedGameTime.TotalSeconds * 4.0); // 250ms de fundido
                }

                bool modalBeforeUpdate = SettingsOwnInput;
                _settingsOverlay?.Update(gameTime);
                bool modal = modalBeforeUpdate || SettingsOwnInput;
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
                        _stateManager?.Update(new GameTime(gameTime.TotalGameTime, TimeSpan.FromSeconds(_accumulatedMenuSeconds)));
                        _accumulatedMenuSeconds = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] CRITICAL ERROR in Update: {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine($"[Game1] Stack trace: {ex.StackTrace}");
                Exit();
                return;
            }

            base.Update(gameTime);
        }

        private void RefreshFrameLimit()
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= _nextRefreshRateCheck)
            {
                _monitorRefreshRate = FramePacing.ReadRefreshRate(Window.Handle);
                _nextRefreshRateCheck = now + Stopwatch.Frequency;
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
                ApplyGraphicsChanges();
            }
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
            _fpsCounter++;
            if (_fpsClock.Elapsed.TotalSeconds >= 1)
            {
                _currentFps = (int)Math.Round(_fpsCounter / _fpsClock.Elapsed.TotalSeconds);
                _fpsCounter = 0;
                _fpsClock.Restart();
            }

            try
            {
                var renderTarget = GetFullscreenRenderTarget();
                if (renderTarget != null) GraphicsDevice.SetRenderTarget(renderTarget);
                if (_stateManager?.CurrentScreen == null) GraphicsDevice.Clear(Color.Black);

                // Dibujar pantalla actual
                _stateManager?.Draw(gameTime);

                // Dibujar settings overlay deslizable por encima
                _settingsOverlay?.Draw(gameTime);

                if (_skinNoticeTimer > 0 && SkinNotice != null && _spriteBatch != null && _fontRenderer != null)
                {
                    _spriteBatch.Begin();
                    _fontRenderer.SetFontSize(14);
                    _fontRenderer.DrawBox(new Rectangle(8, WindowHeight - 55, Math.Max(100, WindowWidth - 16), 46), new Color(25, 25, 35, 230));
                    string visibleNotice = SkinNotice;
                    while (visibleNotice.Length > 0 && _fontRenderer.MeasureText(visibleNotice).X > WindowWidth - 36)
                        visibleNotice = visibleNotice[..^1];
                    if (visibleNotice.Length < SkinNotice.Length && visibleNotice.Length > 3)
                        visibleNotice = visibleNotice[..^3] + "...";
                    _fontRenderer.DrawText(visibleNotice, 18, WindowHeight - 41, Color.White);
                    _spriteBatch.End();
                }

                // Dibujar transición de fundido
                if (_transitionAlpha > 0 && _fadeTexture != null && _spriteBatch != null)
                {
                    _spriteBatch.Begin();
                    _spriteBatch.Draw(_fadeTexture, new Rectangle(0, 0, WindowWidth, WindowHeight), Color.Black * (float)_transitionAlpha);
                    _spriteBatch.End();
                }

                // Dibujar FPS si está activo
                if (_settings.ShowFPS && _fontRenderer != null && _spriteBatch != null)
                {
                    _spriteBatch.Begin();
                    _fontRenderer.SetFontSize(14);
                    string fpsText = $"{_currentFps} FPS";
                    var textSize = _fontRenderer.MeasureText(fpsText, 1.0f);
                    _fontRenderer.DrawText(fpsText, new Vector2(WindowWidth - textSize.X - 10, WindowHeight - textSize.Y - 10), Color.LimeGreen, 1.0f);
                    _spriteBatch.End();
                }

                // Dibujar volumen si está activo el overlay
                if (_volumeOverlayTimer > 0 && _fontRenderer != null && _spriteBatch != null)
                {
                    float alpha = Math.Min(1.0f, (float)(_volumeOverlayTimer * 2.0));
                    
                    int width = 240;
                    int height = 45;
                    int x = WindowWidth - width - 20;
                    int y = 20;
                    
                    _spriteBatch.Begin();
                    
                    var bgRect = new Rectangle(x, y, width, height);
                    _fontRenderer.DrawBox(bgRect, new Color(20, 20, 25, 200) * alpha);
                    _fontRenderer.DrawBoxBorder(bgRect, Color.HotPink * alpha, 2);
                    
                    _fontRenderer.SetFontSize(14);
                    string volText = $"VOL: {(int)(_settings.MasterVolume * 100)}%";
                    _fontRenderer.DrawText(volText, new Vector2(x + 12, y + 14), Color.White * alpha);
                    
                    int barX = x + 90;
                    int barY = y + 18;
                    int barW = 130;
                    int barH = 8;
                    
                    var barBgRect = new Rectangle(barX, barY, barW, barH);
                    _fontRenderer.DrawBox(barBgRect, new Color(50, 50, 60, 255) * alpha);
                    
                    int fillW = (int)(_settings.MasterVolume * barW);
                    if (fillW > 0)
                    {
                        var barFillRect = new Rectangle(barX, barY, fillW, barH);
                        _fontRenderer.DrawBox(barFillRect, Color.HotPink * alpha);
                    }
                    
                    _spriteBatch.End();
                }

                _menuCursor?.Draw(this, gameTime, SettingsOwnInput ||
                    _stateManager?.CurrentScreen is not ManiaGameplayScreen gameplay || gameplay.ShowsMenuCursor);

                if (renderTarget != null)
                {
                    GraphicsDevice.SetRenderTarget(null);
                    _spriteBatch!.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp);
                    _spriteBatch.Draw(renderTarget, GraphicsDevice.Viewport.Bounds, Color.White);
                    _spriteBatch.End();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] CRITICAL ERROR in Draw: {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine($"[Game1] Stack trace: {ex.StackTrace}");
                Exit();
                return;
            }

            if (_takeScreenshotRequested)
            {
                ScreenshotHelper.TakeScreenshot(GraphicsDevice, _settings.CompressScreenshots);
                _takeScreenshotRequested = false;
            }

            base.Draw(gameTime);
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

        public void ApplyResolution(int width, int height, bool fullscreen) =>
            ApplyResolutionCore(width, height, fullscreen);

        private void SetDisplayParameters(int width, int height, bool fullscreen)
        {
            if (!fullscreen && System.Windows.Forms.Control.FromHandle(Window.Handle) is System.Windows.Forms.Form form)
            {
                // A decorated window cannot use the whole desktop as its client area.
                var work = System.Windows.Forms.Screen.FromHandle(form.Handle).WorkingArea;
                if (!_lastValidFullscreen) _windowChrome = form.Size - form.ClientSize;
                var chrome = _windowChrome;
                width = Math.Min(width, Math.Max(1, work.Width - chrome.Width));
                height = Math.Min(height, Math.Max(1, work.Height - chrome.Height));
            }

            _graphics.PreferredBackBufferWidth = width;
            _graphics.PreferredBackBufferHeight = height;
            _graphics.IsFullScreen = fullscreen;
        }

        private void ApplyResolutionCore(int width, int height, bool fullscreen)
        {
            _pendingWindowSize = null;
            if (width == _lastValidWidth && height == _lastValidHeight && fullscreen == _lastValidFullscreen)
                return;

            try
            {
                // 1. Intentar aplicar el cambio a nivel de hardware gráfico
                SetDisplayParameters(width, height, fullscreen);
                ApplyGraphicsChanges();

                // 2. Si tiene éxito, registrar nuevo estado de rollback y guardar de forma persistente
                _lastValidWidth = width;
                _lastValidHeight = height;
                _lastValidFullscreen = fullscreen;
                _nextRefreshRateCheck = 0;

                _settings.WindowWidth = width;
                _settings.WindowHeight = height;
                _settings.Fullscreen = fullscreen;
                _settings.Save();

                Console.WriteLine($"[Game1] Resolution applied: {WindowWidth}x{WindowHeight} (requested {width}x{height}, fullscreen: {fullscreen})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Game1] ERROR Gráfico al aplicar resolución ({width}x{height} Fullscreen={fullscreen}): {ex.Message}. Aplicando rollback...");

                // 3. Rollback de hardware al último modo seguro (No sobrescribe settings.json en disco para preservar el deseo del usuario)
                try
                {
                    SetDisplayParameters(_lastValidWidth, _lastValidHeight, _lastValidFullscreen);
                    ApplyGraphicsChanges();
                }
                catch (Exception rollbackEx)
                {
                    Console.WriteLine($"[Game1] Fallback crítico de hardware fallido: {rollbackEx.Message}. Forzando modo ventana.");
                    
                    // Fallback final a ventana segura de emergencia
                    try
                    {
                        _graphics.IsFullScreen = false;
                        _graphics.PreferredBackBufferWidth = 1280;
                        _graphics.PreferredBackBufferHeight = 720;
                        ApplyGraphicsChanges();
                    }
                    catch { }
                }
            }
        }

        public void ToggleFullscreen()
        {
            ApplyResolution(_settings.WindowWidth, _settings.WindowHeight, !_settings.Fullscreen);
        }

        private void ApplyGraphicsChanges()
        {
            _applyingDisplayMode = true;
            _fullscreenRenderTarget?.Dispose();
            _fullscreenRenderTarget = null;
            try { _graphics.ApplyChanges(); }
            finally { _applyingDisplayMode = false; }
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

                _stateManager?.Cleanup();
                _audioEngine?.Dispose();
                _hitSoundPlayer?.Dispose();
                _fullscreenRenderTarget?.Dispose();
                _menuCursor?.Dispose();
                _fadeTexture?.Dispose();
                _skinManager?.Dispose();
                _spriteBatch?.Dispose();

                // Guardar configuración al salir
                _settings.Save();

                Console.WriteLine("[Game1] Goodbye!");
            }

            base.Dispose(disposing);
        }
    }
}
