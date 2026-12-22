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
    /// Menú principal del juego con navegación por botones en arco,
    /// fondo de partículas neon interactivas y pulsación musical.
    /// Opciones: Play, Settings, Exit
    /// </summary>
    public class MainMenuScreen : IGameScreen
    {
        private readonly Game1 _game;
        private readonly InputManager _inputManager;
        private readonly TrueTypeFontRenderer _fontRenderer;

        private readonly List<MenuButton> _buttons = new();
        private readonly List<float> _buttonHoverProgress = new();
        private int _selectedButtonIndex = 0;
        private readonly Color _dimTextColor = new(180, 180, 200);

        private KeyboardState _previousKeyState;
        private MouseState _prevMouseState;

        // Estructura de partícula para fondo premium
        private struct MenuParticle
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public float Size;
            public float Alpha;
            public Color Color;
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

            _buttons.Clear();
            _buttons.Add(new MenuButton("PLAY", OnPlayClicked));
            _buttons.Add(new MenuButton("SETTINGS", OnSettingsClicked));
            _buttons.Add(new MenuButton("EXIT", OnExitClicked));

            _buttonHoverProgress.Clear();
            for (int i = 0; i < _buttons.Count; i++)
            {
                _buttonHoverProgress.Add(0f);
            }

            _selectedButtonIndex = 0;
            _previousKeyState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();
            _entranceProgress = 0f;

            // Inicializar partículas de fondo flotantes
            _particles.Clear();
            int particleCount = 45;
            Color[] neonColors = new[] {
                new Color(60, 190, 130), // Green
                new Color(38, 150, 125), // Teal
                new Color(90, 200, 170), // Mint
                new Color(70, 160, 190) // Blue
            };

            for (int i = 0; i < particleCount; i++)
            {
                _particles.Add(new MenuParticle
                {
                    Position = new Vector2(_random.Next(0, _game.WindowWidth), _random.Next(0, _game.WindowHeight)),
                    Velocity = new Vector2((float)(_random.NextDouble() * 30 - 15), (float)(_random.NextDouble() * 30 - 15)),
                    Size = _random.Next(6, 22),
                    Alpha = (float)(_random.NextDouble() * 0.12f + 0.04f),
                    Color = neonColors[_random.Next(neonColors.Length)]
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

            if (_showExitConfirmation)
            {
                _exitOverlayAlpha += (1.0f - _exitOverlayAlpha) * 0.15f;
                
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
                
                if (currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released)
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

            _exitOverlayAlpha += (0f - _exitOverlayAlpha) * 0.15f;

            _entranceProgress = Math.Min(1.0f, _entranceProgress + (float)gameTime.ElapsedGameTime.TotalSeconds * 2.5f);

            // Actualizar partículas
            float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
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
                        if (_selectedButtonIndex != i)
                        {
                            _selectedButtonIndex = i;
                            // Opcional: Sonido de hover
                        }

                        if (currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released)
                        {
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
                _buttonHoverProgress[i] += (target - _buttonHoverProgress[i]) * 0.15f;
            }

            _previousKeyState = currentKeyState;
            _prevMouseState = currentMouseState;

            _inputManager.Update(gameTime.TotalGameTime.TotalMilliseconds);
        }

        private float UiScale => Math.Clamp(Math.Min(_game.WindowWidth / 1280f, _game.WindowHeight / 720f), 0.65f, 1.0f);

        private Rectangle ButtonBounds(int index)
        {
            float uiScale = UiScale;
            float progress = _buttonHoverProgress[index];
            int padding = (int)MathF.Round(progress * 4f * uiScale);
            int entranceOffset = (int)MathF.Round(200f * uiScale * (1f - EaseOutCubic(_entranceProgress)));
            int arcOffset = (int)MathF.Round((float)Math.Cos((index - 1) * 0.35f) * 45f * uiScale);
            int btnW = (int)MathF.Round(320f * uiScale);
            int btnH = (int)MathF.Round(70f * uiScale);
            int rowStep = (int)MathF.Round(90f * uiScale);
            int hoverShift = (int)MathF.Round(progress * 30f * uiScale);
            int x = (int)MathF.Round(_game.WindowWidth * 0.72f) + entranceOffset + arcOffset - btnW / 2 - hoverShift - padding;
            x = Math.Min(x, _game.WindowWidth - btnW - 2 * padding - 16);
            int y = _game.WindowHeight / 2 - (int)MathF.Round(120f * uiScale) + index * rowStep - padding;
            return new Rectangle(x, y, btnW + 2 * padding, btnH + 2 * padding);
        }

        public void Draw(GameTime gameTime)
        {
            var spriteBatch = _game.SpriteBatch;
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Fondo negro / azul profundo
            _fontRenderer.DrawBox(new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight), new Color(10, 10, 15));

            // Dibujar partículas neon flotantes
            foreach (var p in _particles)
            {
                var rect = new Rectangle((int)p.Position.X, (int)p.Position.Y, (int)p.Size, (int)p.Size);
                _fontRenderer.DrawBox(rect, p.Color * p.Alpha);
                _fontRenderer.DrawBoxBorder(rect, p.Color * (p.Alpha * 1.5f), 1);
            }

            // Calcular pulsación basada en tiempo (ritmo del menú)
            float pulse = 1.0f + 0.04f * (float)Math.Sin(gameTime.TotalGameTime.TotalSeconds * 3.5 * Math.PI);
            float ease = EaseOutCubic(_entranceProgress);
            int leftOffset = (int)(-200f * (1f - ease));

            float uiScale = UiScale;
            // LOGO CENTRAL (LADO IZQUIERDO)
            Vector2 logoCenter = new Vector2(_game.WindowWidth * 0.28f + leftOffset, _game.WindowHeight / 2 - (int)MathF.Round(20f * uiScale));

            // Cajas neón decorativas concéntricas en el logo
            int ring1Half = (int)MathF.Round(160f * uiScale);
            int ring2Half = (int)MathF.Round(120f * uiScale);
            var ring1 = new Rectangle((int)logoCenter.X - ring1Half, (int)logoCenter.Y - ring1Half, ring1Half * 2, ring1Half * 2);
            var ring2 = new Rectangle((int)logoCenter.X - ring2Half, (int)logoCenter.Y - ring2Half, ring2Half * 2, ring2Half * 2);
            
            _fontRenderer.DrawBoxBorder(ring1, Color.MediumVioletRed * 0.12f * pulse, 2);
            _fontRenderer.DrawBoxBorder(ring2, Color.DeepSkyBlue * 0.22f * (2.0f - pulse), 3);

            // Título principal con brillo neón
            _fontRenderer.SetFontSize(Math.Max(42, (int)MathF.Round(80f * uiScale)));
            _fontRenderer.DrawTextCentered("NULLSCENT", logoCenter, Color.DeepSkyBlue * 0.15f, 1.0f); // Sombra de brillo
            _fontRenderer.DrawTextCentered("NULLSCENT", logoCenter - new Vector2(2, 2), new Color(60, 190, 130), pulse);

            // Subtítulo
            _fontRenderer.SetFontSize(Math.Max(14, (int)MathF.Round(22f * uiScale)));
            _fontRenderer.DrawTextCentered("osu!mania Practice Client", logoCenter + new Vector2(0, 75f * uiScale), Color.Gray * 0.8f, 1.0f);

            // Pulso visual decorativo, independiente del audio.
            for (int bar = 0; bar < 13; bar++)
            {
                float wave = 0.5f + 0.5f * (float)Math.Sin(gameTime.TotalGameTime.TotalSeconds * 3.0 + bar * 0.65);
                int barHeight = Math.Max(2, (int)MathF.Round((4f + wave * 12f) * uiScale));
                int barWidth = Math.Max(2, (int)MathF.Round(3f * uiScale));
                int barX = (int)MathF.Round(logoCenter.X + (bar - 6) * 9f * uiScale - barWidth / 2f);
                int barY = (int)MathF.Round(logoCenter.Y + 112f * uiScale - barHeight / 2f);
                _fontRenderer.DrawBox(new Rectangle(barX, barY, barWidth, barHeight), new Color(60, 190, 130) * (0.35f + wave * 0.35f));
            }

            // BOTONES EN ARCO (LADO DERECHO)
            for (int i = 0; i < _buttons.Count; i++)
            {
                var button = _buttons[i];
                float progress = _buttonHoverProgress[i];

                var animBounds = ButtonBounds(i);

                // Colores estilizados
                Color bgNormal = i == 0 ? new Color(28, 68, 52, 220) : new Color(25, 25, 35, 180);
                Color bgHover = new Color(60, 190, 130, 55); // Magenta translúcido en hover
                Color bgColor = Color.Lerp(bgNormal, bgHover, progress);

                Color borderNormal = i == 0 ? new Color(60, 190, 130) * 0.55f : Color.White * 0.12f;
                Color borderHover = new Color(60, 190, 130);
                Color borderColor = Color.Lerp(borderNormal, borderHover, progress);

                Color textNormal = i == 0 ? Color.White : _dimTextColor;
                Color textHover = Color.White;
                Color textColor = Color.Lerp(textNormal, textHover, progress);

                // Fondo y borde del botón
                _fontRenderer.DrawBox(animBounds, bgColor);
                int markerWidth = Math.Max(2, (int)MathF.Round(4 * uiScale));
                _fontRenderer.DrawBox(new Rectangle(animBounds.X, animBounds.Y, markerWidth, animBounds.Height), new Color(60, 190, 130) * (i == 0 ? 0.65f : 0.18f + progress * 0.62f));
                _fontRenderer.DrawBoxBorder(animBounds, borderColor, progress > 0.5f ? 3 : 1);

                // Dibujar texto
                _fontRenderer.SetFontSize(28);
                var textSize = _fontRenderer.MeasureText(button.Text, 1.0f);
                var textPos = new Vector2(
                    animBounds.X + (animBounds.Width - textSize.X) / 2,
                    animBounds.Y + (animBounds.Height - textSize.Y) / 2
                );

                if (progress > 0.1f)
                {
                    // Pequeña sombra neón de fondo para el texto hovered
                    _fontRenderer.DrawText(button.Text, textPos + new Vector2(1, 1), new Color(60, 190, 130) * (progress * 0.5f), 1.0f);
                }
                _fontRenderer.DrawText(button.Text, textPos, textColor, 1.0f);
            }

            // Pie de página de controles
            _fontRenderer.SetFontSize(16);
            string footer = "UP/DOWN/WS: Navigate  |  ENTER: Select  |  ESC: Exit";
            _fontRenderer.DrawTextCentered(footer, new Vector2(_game.WindowWidth / 2, _game.WindowHeight - 35), new Color(100, 100, 110), 1.0f);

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
                _fontRenderer.DrawBox(dialogRect, new Color(20, 20, 25, 240) * _exitOverlayAlpha);
                _fontRenderer.DrawBoxBorder(dialogRect, new Color(60, 190, 130) * _exitOverlayAlpha, 2);
                
                // Texto
                _fontRenderer.SetFontSize(16);
                _fontRenderer.DrawTextCentered("REALLY EXIT NULLSCENT?", centerX, centerY - 30, Color.White * _exitOverlayAlpha);
                
                // Botón YES
                var yesRect = new Rectangle(centerX - 130, centerY + 15, 105, 34);
                var mouseState = _game.GetUiMouseState();
                bool yesHover = yesRect.Contains(mouseState.X, mouseState.Y);
                Color yesBg = yesHover ? new Color(60, 190, 130) * 0.3f : new Color(35, 35, 45) * 0.7f;
                _fontRenderer.DrawBox(yesRect, yesBg * _exitOverlayAlpha);
                _fontRenderer.DrawBoxBorder(yesRect, (yesHover ? new Color(60, 190, 130) : Color.Gray) * _exitOverlayAlpha, 1);
                _fontRenderer.DrawTextCentered("YES (Y)", centerX - 77, centerY + 30, Color.White * _exitOverlayAlpha);
                
                // Botón NO
                var noRect = new Rectangle(centerX + 25, centerY + 15, 105, 34);
                bool noHover = noRect.Contains(mouseState.X, mouseState.Y);
                Color noBg = noHover ? new Color(60, 190, 130) * 0.3f : new Color(35, 35, 45) * 0.7f;
                _fontRenderer.DrawBox(noRect, noBg * _exitOverlayAlpha);
                _fontRenderer.DrawBoxBorder(noRect, (noHover ? new Color(60, 190, 130) : Color.Gray) * _exitOverlayAlpha, 1);
                _fontRenderer.DrawTextCentered("NO (N)", centerX + 77, centerY + 30, Color.White * _exitOverlayAlpha);
            }

            spriteBatch.End();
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
            Console.WriteLine("[MainMenuScreen] Settings button clicked");
            _game.ToggleSettingsOverlay();
        }

        private void OnExitClicked()
        {
            Console.WriteLine("[MainMenuScreen] Exit button clicked");
            _showExitConfirmation = true;
        }
    }

    /// <summary>
    /// Clase auxiliar para representar un botón del menú.
    /// </summary>
    internal class MenuButton
    {
        public string Text { get; }
        public Action? OnClick { get; }

        public MenuButton(string text, Action? onClick = null)
        {
            Text = text;
            OnClick = onClick;
        }
    }
}
