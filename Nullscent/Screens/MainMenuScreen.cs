#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.UI;
using System;
using System.Collections.Generic;

namespace Nullscent.Screens
{
    /// <summary>
    /// Menú principal con navegación por teclado y ratón.
    /// </summary>
    public class MainMenuScreen : IGameScreen
    {
        private static UiPalette Palette => UiPalette.Current;
        private readonly Game1 _game;
        private readonly InputManager _inputManager;
        private readonly TrueTypeFontRenderer _fontRenderer;

        private readonly List<MenuButton> _buttons = new();
        private UiAnimation[] _buttonHoverProgress = Array.Empty<UiAnimation>();
        private int _selectedButtonIndex = 0;


        private KeyboardState _previousKeyState;
        private MouseState _prevMouseState;

        // Estructura de partícula para fondo premium
        private struct MenuParticle
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public float Size;
            public float Alpha;
            public int Tint;
        }
        private readonly List<MenuParticle> _particles = new();
        private readonly Random _random = new();

        private bool _showExitConfirmation = false;
        private float _exitOverlayAlpha = 0f;
        private float _entranceProgress = 0f;
        private float EaseOutCubic(float x) => 1f - (float)Math.Pow(1f - x, 3);

        public MainMenuScreen(Game1 game, InputManager inputManager, TrueTypeFontRenderer fontRenderer)
        {
            _game = game;
            _inputManager = inputManager;
            _fontRenderer = fontRenderer;
        }

        public void Initialize()
        {
            Console.WriteLine("[MainMenuScreen] Initializing main menu...");
            _game.UpdateScreenRichPresence(new Core.Discord.RichPresenceContext(Core.Discord.RichPresenceStateKind.MainMenu));

            _buttons.Clear();
            _buttons.Add(new MenuButton(_buttons.Count, "PLAY", OnPlayClicked));
            _buttons.Add(new MenuButton(_buttons.Count, "AJUSTES", OnSettingsClicked));
            _buttons.Add(new MenuButton(_buttons.Count, "EXIT", OnExitClicked));

            _buttonHoverProgress = new UiAnimation[_buttons.Count];

            _selectedButtonIndex = 0;
            _previousKeyState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();
            _entranceProgress = 0f;

            // Inicializar partículas de fondo flotantes
            _particles.Clear();
            int particleCount = 45;

            for (int i = 0; i < particleCount; i++)
            {
                _particles.Add(new MenuParticle
                {
                    Position = new Vector2(_random.Next(0, _game.WindowWidth), _random.Next(0, _game.WindowHeight)),
                    Velocity = new Vector2((float)(_random.NextDouble() * 30 - 15), (float)(_random.NextDouble() * 30 - 15)),
                    Size = _random.Next(6, 22),
                    Alpha = (float)(_random.NextDouble() * 0.12f + 0.04f),
                    Tint = _random.Next(4)
                });
            }

            Console.WriteLine("[MainMenuScreen] Main menu initialized");
        }

        public void Update(GameTime gameTime)
        {
            var currentKeyState = Keyboard.GetState();
            var currentMouseState = _game.GetUiMouseState();

            if (!_game.IsActive)
            {
                _previousKeyState = currentKeyState;
                _prevMouseState = currentMouseState;
                return;
            }

            float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
            float blend = UiTheme.Current.Motion.Blend(UiMotion.Menu, dt);
            if (_showExitConfirmation)
            {
                _exitOverlayAlpha += (1.0f - _exitOverlayAlpha) * blend;
                
                // Atajos de teclado para confirmación
                if (IsKeyPressed(currentKeyState, Keys.Escape) || IsKeyPressed(currentKeyState, Keys.N))
                {
                    _showExitConfirmation = false;
                }
                else if (IsConfirmPressed(currentKeyState) || IsKeyPressed(currentKeyState, Keys.Y))
                {
                    _game.Exit();
                }
                
                // Detección de clics en YES / NO
                int centerX = _game.WindowWidth / 2;
                int centerY = _game.WindowHeight / 2;
                var yesRect = new Rectangle(centerX - 130, centerY + 15, 105, 34);
                var noRect = new Rectangle(centerX + 25, centerY + 15, 105, 34);
                
                if (UiInputRouter.Pressed(_prevMouseState, currentMouseState))
                {
                    if (yesRect.Contains(currentMouseState.X, currentMouseState.Y))
                    {
                        _game.Exit();
                        return;
                    }
                    else if (noRect.Contains(currentMouseState.X, currentMouseState.Y))
                    {
                        _showExitConfirmation = false;
                    }
                }
                
                _previousKeyState = currentKeyState;
                _prevMouseState = currentMouseState;
                return;
            }

            _exitOverlayAlpha += (0f - _exitOverlayAlpha) * blend;

            if (UiTheme.Current.ReducedMotion) dt = 0;
            _entranceProgress = UiTheme.Current.ReducedMotion ? 1 : Math.Min(1.0f, _entranceProgress + (float)gameTime.ElapsedGameTime.TotalSeconds * 2.5f);

            // Actualizar partículas
            for (int i = 0; i < _particles.Count; i++)
            {
                var p = _particles[i];
                p.Position += p.Velocity * dt;

                // Envolver partículas al salir de pantalla
                if (p.Position.X < -50) p.Position.X = _game.WindowWidth + 50;
                if (p.Position.X > _game.WindowWidth + 50) p.Position.X = -50;
                if (p.Position.Y < -50) p.Position.Y = _game.WindowHeight + 50;
                if (p.Position.Y > _game.WindowHeight + 50) p.Position.Y = -50;

                _particles[i] = p;
            }

            // Interactividad de mouse
            if (!_game.SettingsOverlay.IsOpen)
            {
                for (int i = 0; i < _buttons.Count; i++)
                {
                    var button = _buttons[i];
                    var activeBounds = ButtonBounds(i);

                    if (activeBounds.Contains(currentMouseState.X, currentMouseState.Y))
                    {
                        if (currentMouseState.Position != _prevMouseState.Position)
                        {
                            _selectedButtonIndex = i;
                        }

                        if (UiInputRouter.Pressed(_prevMouseState, currentMouseState))
                        {
                            _selectedButtonIndex = i;
                            button.OnClick?.Invoke();
                            _previousKeyState = currentKeyState;
                            _prevMouseState = currentMouseState;
                            return;
                        }
                    }
                }

                // Navegación con teclado
                if (IsKeyPressed(currentKeyState, Keys.Down) || IsKeyPressed(currentKeyState, Keys.S))
                {
                    _selectedButtonIndex = (_selectedButtonIndex + 1) % _buttons.Count;
                }

                if (IsKeyPressed(currentKeyState, Keys.Up) || IsKeyPressed(currentKeyState, Keys.W))
                {
                    _selectedButtonIndex--;
                    if (_selectedButtonIndex < 0)
                        _selectedButtonIndex = _buttons.Count - 1;
                }

                if (IsKeyPressed(currentKeyState, Keys.Enter) || IsKeyPressed(currentKeyState, Keys.Space))
                {
                    _buttons[_selectedButtonIndex].OnClick?.Invoke();
                }

                if (IsKeyPressed(currentKeyState, Keys.Escape))
                {
                    _showExitConfirmation = true;
                }
            }

            // Interpolación de animación hover suave
            for (int i = 0; i < _buttons.Count; i++)
            {
                float target = (i == _selectedButtonIndex) ? 1f : 0f;
                _buttonHoverProgress[i].Approach(target, blend);
            }

            _previousKeyState = currentKeyState;
            _prevMouseState = currentMouseState;

            _inputManager.Update(gameTime.TotalGameTime.TotalMilliseconds);
        }

        private float UiScale => new UiScale(_game.WindowWidth, _game.WindowHeight).Menu;

        private Rectangle ButtonBounds(int index)
        {
            float uiScale = UiScale;
            float progress = _buttonHoverProgress[index].Value;
            int padding = (int)MathF.Round(progress * 4f * uiScale);
            int entranceOffset = (int)MathF.Round(-180f * uiScale * (1f - EaseOutCubic(_entranceProgress)));
            int btnW = (int)MathF.Round(360f * uiScale);
            int btnH = (int)MathF.Round(74f * uiScale);
            int rowStep = (int)MathF.Round(UiTheme.Current.Metrics.MenuStep * uiScale);
            int hoverShift = (int)MathF.Round(progress * 12f * uiScale);
            int x = (int)MathF.Round(_game.WindowWidth * 0.08f) + entranceOffset + hoverShift - padding;
            int y = (int)MathF.Round(_game.WindowHeight * 0.38f) + index * rowStep - padding;
            return new Rectangle(x, y, btnW + 2 * padding, btnH + 2 * padding);
        }

        public void Draw(GameTime gameTime)
        {
            var ui = _game.Ui;
            var spriteBatch = _game.SpriteBatch;
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Fondo negro / azul profundo
            _fontRenderer.DrawBox(new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight), Palette.Canvas);

            // Dibujar partículas neon flotantes
            foreach (var p in _particles)
            {
                var rect = new Rectangle((int)p.Position.X, (int)p.Position.Y, (int)p.Size, (int)p.Size);
                Color tint = p.Tint switch { 0 => Palette.BrandAccent, 1 => Palette.Selected, 2 => Palette.Highlight, _ => Palette.SoftText };
                _fontRenderer.DrawBox(rect, tint * p.Alpha);
                _fontRenderer.DrawBoxBorder(rect, tint * (p.Alpha * 1.5f), 1);
            }

            float uiScale = ui.Scale.Menu;
            float ease = EaseOutCubic(_entranceProgress);
            int w = _game.WindowWidth;
            int h = _game.WindowHeight;
            int left = (int)(w * 0.08f - 140f * uiScale * (1f - ease));
            Color accent = Palette.CanvasAccent;
            Color pale = Palette.Highlight;
            ui.Use(UiType.Body, uiScale, 12);
            _fontRenderer.DrawText("NULLSCENT  /  PRACTICE CLIENT", new Vector2(left, h * 0.09f), accent, 1f);
            ui.Use(UiType.Display, uiScale, 30);
            _fontRenderer.DrawText("NULLSCENT", new Vector2(left, h * 0.14f), Palette.CanvasText, 1f);
            ui.Use(UiType.Subtitle, uiScale, 13);
            _fontRenderer.DrawText("osu!mania  /  practice your rhythm", new Vector2(left, h * 0.26f), Palette.CanvasText, 1f);
            _fontRenderer.DrawBox(new Rectangle(left, (int)(h * 0.32f), (int)(250f * uiScale), 2), accent * 0.55f);
            int laneX = (int)(w * 0.55f);
            int laneY = (int)(h * 0.15f);
            int laneW = (int)(w * 0.36f);
            int laneH = (int)(h * 0.68f);
            ui.Use(UiType.Body, uiScale, 12);
            string library = _game.LibraryIndex.Summary ?? "Cargando biblioteca…";
            _fontRenderer.DrawText(_fontRenderer.FitText(library, laneW), new Vector2(laneX, laneY - 24f * uiScale), accent, 1f);
            _fontRenderer.DrawBox(new Rectangle(laneX, laneY, laneW, laneH), Palette.Canvas);
            _fontRenderer.DrawBoxBorder(new Rectangle(laneX, laneY, laneW, laneH), accent * 0.45f, 1);
            DrawPracticeLanes(new Rectangle(laneX, laneY, laneW, laneH), UiTheme.Current.ReducedMotion ? .7 : gameTime.TotalGameTime.TotalSeconds, accent, pale);
            ui.Use(UiType.Hint, uiScale, 12);
            _fontRenderer.DrawText("FOCUS  /  REPEAT  /  IMPROVE", new Vector2(laneX, laneY + laneH + 10f * uiScale), Palette.CanvasAccent, 1f);

            for (int i = 0; i < _buttons.Count; i++)
            {
                var button = _buttons[i];
                float progress = _buttonHoverProgress[i].Value;

                var animBounds = ButtonBounds(i);

                // Colores estilizados
                Color bgNormal = i == 0 ? Palette.Focus : Palette.Panel;
                Color bgHover = Palette.Selected;
                Color bgColor = Color.Lerp(bgNormal, bgHover, progress);

                Color borderNormal = i == 0 ? Palette.Accent * 0.55f : Palette.Text * 0.12f;
                Color borderHover = Palette.Accent;
                Color borderColor = Color.Lerp(borderNormal, borderHover, progress);

                Color textNormal = i == 0 ? Palette.Text : Palette.Secondary;
                Color textHover = Palette.Text;
                Color textColor = Color.Lerp(textNormal, textHover, progress);

                // Fondo y borde del botón
                _fontRenderer.DrawBox(animBounds, bgColor);
                int markerWidth = Math.Max(2, (int)MathF.Round(4 * uiScale));
                _fontRenderer.DrawBox(new Rectangle(animBounds.X, animBounds.Y, markerWidth, animBounds.Height), Palette.Accent * (i == 0 ? 0.65f : 0.18f + progress * 0.62f));
                _fontRenderer.DrawBoxBorder(animBounds, borderColor, progress > 0.5f ? 3 : 1);

                ui.Use(UiType.Body, uiScale, 12);
                _fontRenderer.DrawText(button.Number, new Vector2(animBounds.X + 16f * uiScale, animBounds.Y + 14f * uiScale), Palette.AccentText, 1f);
                ui.Use(UiType.MenuAction, uiScale, 16);
                var labelPos = new Vector2(animBounds.X + 58f * uiScale, animBounds.Y + 8f * uiScale);
                _fontRenderer.DrawText(button.Text, labelPos, textColor, 1f);
                ui.Use(UiType.Section, uiScale, 10);
                string description = i == 0 ? "Browse maps" : i == 1 ? "Personaliza el juego" : "Leave Nullscent";
                _fontRenderer.DrawText(description, new Vector2(animBounds.X + 58f * uiScale, animBounds.Y + 42f * uiScale), Palette.SoftText, 1f);
                _fontRenderer.DrawText(">", new Vector2(animBounds.Right - 26f * uiScale, animBounds.Y + 21f * uiScale), Palette.AccentText, 1f);
            }

            // Pie de página de controles
            ui.Use(UiType.Body, uiScale, 12);
            string footer = "UP/DOWN/WS: Navigate  |  ENTER: Select  |  ESC: Exit";
            _fontRenderer.DrawTextCentered(footer, new Vector2(_game.WindowWidth / 2, _game.WindowHeight - 35), Palette.CanvasText, 1.0f);

            // Etiqueta de versión y canal en esquina inferior izquierda (fácilmente revertible)
            ui.Use(UiType.Micro, uiScale, 11);
            _fontRenderer.DrawText($"Nullscent v{AppBuildInfo.Version} · {AppBuildInfo.ChannelDisplayName(_game.Settings.UpdateChannel)}",
                new Vector2(18, _game.WindowHeight - 26), Palette.AccentText * 0.85f);

            // Dibujar diálogo de confirmación de salida
            if (_exitOverlayAlpha > 0.01f)
            {
                // Fondo atenuado
                _fontRenderer.DrawBox(new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight), Color.Black * 0.6f * _exitOverlayAlpha);
                
                int dialogW = 380;
                int dialogH = 150;
                int centerX = _game.WindowWidth / 2;
                int centerY = _game.WindowHeight / 2;
                var dialogRect = new Rectangle(centerX - dialogW / 2, centerY - dialogH / 2, dialogW, dialogH);
                
                // Marco
                _fontRenderer.DrawBox(dialogRect, Palette.Dialog * _exitOverlayAlpha);
                _fontRenderer.DrawBoxBorder(dialogRect, Palette.Accent * _exitOverlayAlpha, 2);
                
                // Texto
                ui.Use(UiType.Body);
                _fontRenderer.DrawTextCentered("REALLY EXIT NULLSCENT?", centerX, centerY - 30, Palette.Text * _exitOverlayAlpha);
                
                // Botón YES
                var yesRect = new Rectangle(centerX - 130, centerY + 15, 105, 34);
                var mouseState = _game.GetUiMouseState();
                bool yesHover = yesRect.Contains(mouseState.X, mouseState.Y);
                Color yesBg = yesHover ? Palette.Hover : Palette.Control;
                _fontRenderer.DrawBox(yesRect, yesBg * _exitOverlayAlpha);
                _fontRenderer.DrawBoxBorder(yesRect, (yesHover ? Palette.Accent : Palette.Outline) * _exitOverlayAlpha, 1);
                _fontRenderer.DrawTextCentered("YES (Y)", centerX - 77, centerY + 30, Palette.Text * _exitOverlayAlpha);
                
                // Botón NO
                var noRect = new Rectangle(centerX + 25, centerY + 15, 105, 34);
                bool noHover = noRect.Contains(mouseState.X, mouseState.Y);
                Color noBg = noHover ? Palette.Hover : Palette.Control;
                _fontRenderer.DrawBox(noRect, noBg * _exitOverlayAlpha);
                _fontRenderer.DrawBoxBorder(noRect, (noHover ? Palette.Accent : Palette.Outline) * _exitOverlayAlpha, 1);
                _fontRenderer.DrawTextCentered("NO (N)", centerX + 77, centerY + 30, Palette.Text * _exitOverlayAlpha);
            }

            spriteBatch.End();
        }

        private void DrawPracticeLanes(Rectangle area, double seconds, Color accent, Color pale)
        {
            int line = area.Bottom - (int)(38 * UiScale);
            int travel = line - area.Top - 2;
            int thickness = Math.Max(4, (int)(9 * UiScale));
            for (int lane = 0; lane < 4; lane++)
            {
                int x = area.X + lane * area.Width / 4;
                int width = area.X + (lane + 1) * area.Width / 4 - x;
                var column = new Rectangle(x + 2, area.Y + 2, width - 4, area.Height - 4);
                _fontRenderer.DrawBox(column, lane % 2 == 0 ? Palette.AlternateLane : Palette.Lane);

                // Two notes per cycle. The receptor lights as the leading edge crosses the line.
                double phase = (seconds / 3.2 + lane * .1875) % 1;
                float pulse = Math.Max(0, 1f - (float)(phase % .5) * 24);
                for (int note = 0; note < 2; note++)
                {
                    int bottom = (int)(((phase + note * .5) % 1) * travel);
                    int height = Math.Min(bottom, note == 0 ? thickness : thickness * 2 / 3);
                    if (height > 0)
                        _fontRenderer.DrawBox(new Rectangle(x + 8, column.Y + bottom - height, width - 16, height),
                            note == 0 ? accent : Palette.SoftText);
                }

                var key = new Rectangle(x + 6, line + (int)(8 * UiScale), width - 12, (int)(20 * UiScale));
                _fontRenderer.DrawBox(key, Color.Lerp(Palette.Receptor, accent, pulse));
                _fontRenderer.DrawBoxBorder(key, Color.Lerp(Palette.Outline, pale, pulse), 1);
            }
            _fontRenderer.DrawBox(new Rectangle(area.X, line, area.Width, Math.Max(2, (int)(3 * UiScale))), accent);
        }

        public void Cleanup()
        {
            Console.WriteLine("[MainMenuScreen] Cleaning up main menu");
            _buttons.Clear();
            _particles.Clear();
        }

        private bool IsConfirmPressed(KeyboardState keyboard) => IsKeyPressed(keyboard, Keys.Enter) &&
            keyboard.IsKeyUp(Keys.LeftAlt) && keyboard.IsKeyUp(Keys.RightAlt);

        private bool IsKeyPressed(KeyboardState currentState, Keys key)
        {
            return currentState.IsKeyDown(key) && _previousKeyState.IsKeyUp(key);
        }

        private void OnPlayClicked()
        {
            _game.HitSoundPlayer.PlayInterfaceSfx("menuhit");
            Console.WriteLine("[MainMenuScreen] Play button clicked");
            var songSelect = new Nullscent.UI.SongSelectScreen(
                _game,
                _game.GraphicsDevice,
                _game.SpriteBatch,
                _game.StateManager,
                _game.AudioEngine,
                _inputManager,
                _game.HitSoundPlayer,
                _game.Settings
            );
            _game.StateManager.ChangeState(GameState.SongSelect, songSelect);
        }

        private void OnSettingsClicked()
        {
            _game.HitSoundPlayer.PlayInterfaceSfx("menuclick");
            Console.WriteLine("[MainMenuScreen] Settings button clicked");
            _game.ToggleSettingsOverlay();
        }

        private void OnExitClicked()
        {
            _game.HitSoundPlayer.PlayInterfaceSfx("menuback");
            Console.WriteLine("[MainMenuScreen] Exit button clicked");
            _showExitConfirmation = true;
        }
    }

    /// <summary>
    /// Clase auxiliar para representar un botón del menú.
    /// </summary>
    internal class MenuButton
    {
        public string Number { get; }
        public string Text { get; }
        public Action? OnClick { get; }

        public MenuButton(int index, string text, Action? onClick = null)
        {
            Number = (index + 1).ToString("D2");
            Text = text;
            OnClick = onClick;
        }
    }
}
