#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    internal readonly record struct FailAnimationFrame(
        float Progress,
        float AudioSpeedFactor,
        float AudioVolumeFactor,
        float FlashAlpha,
        float CurtainAlpha,
        float OverlayAlpha,
        float PanelOffsetY,
        bool Completed);

    public class ManiaFailOverlay : IDisposable
    {
        public const double AnimationDurationSeconds = 1.85;
        private static readonly string[] Labels = { "Reintentar", "Volver al selector" };
        private static readonly string[] Assets = { "pause-retry", "pause-back" };
        private readonly Game1 _game;
        private readonly TrueTypeFontRenderer _fontRenderer;
        private readonly Texture2D _pixel;

        private int _selectedIndex;
        private KeyboardState _previousKeyboard;
        private MouseState _previousMouse;
        private double _elapsedSeconds;
        private bool _animationCompleted;
        private string? _summaryLine;

        public bool ShouldRetry { get; private set; }
        public bool ShouldQuit { get; private set; }
        public bool IsAnimating => !_animationCompleted;
        public float AudioSpeedFactor { get; private set; } = 1f;
        public float AudioVolumeFactor { get; private set; } = 1f;

        public ManiaFailOverlay(Game1 game, TrueTypeFontRenderer fontRenderer)
        {
            _game = game;
            _fontRenderer = fontRenderer;
            _pixel = new Texture2D(game.GraphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        internal static FailAnimationFrame EvaluateAnimation(double elapsedSeconds, bool reducedMotion)
        {
            if (reducedMotion || elapsedSeconds >= AnimationDurationSeconds)
                return new FailAnimationFrame(1f, 0.10f, 0f, 0f, 0.84f, 1f, 0f, true);

            float t = Math.Clamp((float)(elapsedSeconds / AnimationDurationSeconds), 0f, 1f);
            float easeOut = 1f - MathF.Pow(1f - t, 3f);
            // Pitch slows down smoothly like tape deceleration; volume fades out cleanly.
            float audioSpeed = Math.Clamp(1f - 0.88f * (t * t), 0.10f, 1f);
            float audioVol = Math.Clamp(1f - MathF.Pow(t, 1.35f), 0f, 1f);
            // Brief crimson pulse at fail moment, fading out within the first 45%.
            float flash = t < 0.45f ? MathF.Sin((t / 0.45f) * MathF.PI) * 0.32f : 0f;
            float curtain = 0.20f + 0.64f * easeOut;
            // Overlay panel enters gracefully during the second half of the animation.
            float overlayT = Math.Clamp((t - 0.42f) / 0.58f, 0f, 1f);
            float overlayEase = 1f - MathF.Pow(1f - overlayT, 3f);
            float panelOffsetY = (1f - overlayEase) * 28f;
            return new FailAnimationFrame(t, audioSpeed, audioVol, flash, curtain, overlayEase, panelOffsetY, false);
        }

        public void Show(string? summaryLine = null)
        {
            _selectedIndex = 0;
            ShouldRetry = ShouldQuit = false;
            _summaryLine = summaryLine;
            _elapsedSeconds = 0;
            var frame = EvaluateAnimation(0, UiTheme.Current.ReducedMotion);
            _animationCompleted = frame.Completed;
            AudioSpeedFactor = frame.AudioSpeedFactor;
            AudioVolumeFactor = frame.AudioVolumeFactor;
            _previousKeyboard = Keyboard.GetState();
            _previousMouse = _game.GetUiMouseState();
        }

        public void SkipAnimation()
        {
            _elapsedSeconds = AnimationDurationSeconds;
            _animationCompleted = true;
            AudioSpeedFactor = 0.10f;
            AudioVolumeFactor = 0f;
        }

        public void Update(GameTime gameTime)
        {
            if (!_animationCompleted)
            {
                _elapsedSeconds += Math.Max(0.0, gameTime.ElapsedGameTime.TotalSeconds);
                var frame = EvaluateAnimation(_elapsedSeconds, UiTheme.Current.ReducedMotion);
                _animationCompleted = frame.Completed;
                AudioSpeedFactor = frame.AudioSpeedFactor;
                AudioVolumeFactor = frame.AudioVolumeFactor;
            }

            UpdateInput(Keyboard.GetState(), _game.GetUiMouseState(), _game.IsActive);
        }

        internal void UpdateInput(KeyboardState keyboard, MouseState mouse, bool isActive)
        {
            if (!isActive)
            {
                _previousKeyboard = keyboard;
                _previousMouse = mouse;
                return;
            }

            bool clicked = mouse.LeftButton == ButtonState.Pressed && _previousMouse.LeftButton == ButtonState.Released;

            if (!_animationCompleted)
            {
                if (clicked || Pressed(keyboard, Keys.Escape) || Pressed(keyboard, Keys.Space) ||
                    (Pressed(keyboard, Keys.Enter) && keyboard.IsKeyUp(Keys.LeftAlt) && keyboard.IsKeyUp(Keys.RightAlt)))
                {
                    SkipAnimation();
                }
                _previousKeyboard = keyboard;
                _previousMouse = mouse;
                return;
            }

            if (mouse.Position != _previousMouse.Position || clicked)
            {
                for (int i = 0; i < Labels.Length; i++)
                {
                    var texture = _game.SkinManager.GetTexture(Assets[i]);
                    if (!ButtonBounds(i, texture).Contains(mouse.Position)) continue;
                    _selectedIndex = i;
                    if (clicked) Activate();
                    break;
                }
            }

            if (Pressed(keyboard, Keys.Down)) _selectedIndex = (_selectedIndex + 1) % Labels.Length;
            if (Pressed(keyboard, Keys.Up)) _selectedIndex = (_selectedIndex + Labels.Length - 1) % Labels.Length;
            if (Pressed(keyboard, Keys.R)) ShouldRetry = true;
            if (Pressed(keyboard, Keys.Enter) && keyboard.IsKeyUp(Keys.LeftAlt) && keyboard.IsKeyUp(Keys.RightAlt)) Activate();
            if (Pressed(keyboard, Keys.Escape)) ShouldQuit = true;

            _previousKeyboard = keyboard;
            _previousMouse = mouse;
        }

        private void Activate()
        {
            ShouldRetry = _selectedIndex == 0;
            ShouldQuit = _selectedIndex == 1;
        }

        internal static Rectangle NativePanelBounds(int width, int height, bool hasSummary)
        {
            int panelW = Math.Min(width - 40, 460);
            int panelH = hasSummary ? 316 : 284;
            return new Rectangle((width - panelW) / 2, (height - panelH) / 2, panelW, panelH);
        }

        private Rectangle ButtonBounds(int index, Texture2D? texture)
        {
            int width = _game.WindowWidth;
            int height = _game.WindowHeight;
            bool hasSkinBg = _game.SkinManager.GetTexture("fail-background") != null;

            if (hasSkinBg && texture != null)
            {
                var size = _game.SkinManager.GetLogicalSize(texture);
                float scale = Math.Min((float)Math.Min(width - 24, width * 2 / 3) / Math.Max(1f, size.X),
                    (Math.Clamp(height / 7, 44, 112) - 8f) / Math.Max(1f, size.Y));
                int bw = Math.Max(1, (int)(size.X * scale));
                int bh = Math.Max(1, (int)(size.Y * scale));
                int skinCentreY = height * (340 + 160 * index) / 768;
                return new Rectangle((width - bw) / 2, skinCentreY - bh / 2, bw, bh);
            }

            var panel = NativePanelBounds(width, height, _summaryLine != null);
            int slotTop = panel.Y + (_summaryLine != null ? 132 : 108);
            int slotH = 54;
            int slotGap = 16;
            int maxW = panel.Width - 48;
            int buttonWidth = Math.Min(maxW, 340);
            int buttonHeight = slotH;

            if (texture != null)
            {
                var size = _game.SkinManager.GetLogicalSize(texture);
                float scale = Math.Min((float)maxW / Math.Max(1f, size.X), (float)slotH / Math.Max(1f, size.Y));
                buttonWidth = Math.Max(1, (int)(size.X * scale));
                buttonHeight = Math.Max(1, (int)(size.Y * scale));
            }

            int slotCenterY = slotTop + index * (slotH + slotGap) + slotH / 2;
            return new Rectangle(panel.Center.X - buttonWidth / 2, slotCenterY - buttonHeight / 2, buttonWidth, buttonHeight);
        }

        public void Draw(GameTime gameTime)
        {
            var ui = _game.Ui;
            var palette = ui.Theme.Colors;
            var frame = EvaluateAnimation(_elapsedSeconds, ui.Theme.ReducedMotion);
            int width = _game.WindowWidth;
            int height = _game.WindowHeight;
            var spriteBatch = _game.SpriteBatch;
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            var screen = new Rectangle(0, 0, width, height);
            spriteBatch.Draw(_pixel, screen, palette.Canvas * frame.CurtainAlpha);

            if (frame.FlashAlpha > 0.001f)
                spriteBatch.Draw(_pixel, screen, palette.Error * frame.FlashAlpha);

            // Subtle falling vertical accent bars during the fail transition (original Nullscent motion).
            if (frame.Progress < 1f && !ui.Theme.ReducedMotion)
            {
                float dropY = frame.Progress * frame.Progress * height * 0.45f;
                float barAlpha = (1f - frame.Progress) * 0.28f;
                int barW = Math.Max(2, width / 160);
                for (int i = 0; i < 4; i++)
                {
                    int bx = width / 2 + (i - 2) * 56 + 24;
                    int by = (int)(height * 0.25f + dropY + i * 18);
                    spriteBatch.Draw(_pixel, new Rectangle(bx, by, barW, 48), palette.Error * barAlpha);
                }
            }

            if (frame.OverlayAlpha <= 0.01f)
            {
                spriteBatch.End();
                return;
            }

            int offsetY = (int)MathF.Round(frame.PanelOffsetY);
            var background = _game.SkinManager.GetTexture("fail-background");
            if (background != null)
            {
                var size = _game.SkinManager.GetLogicalSize(background);
                int imageWidth = (int)(size.X * height / 768f);
                int imageHeight = (int)(size.Y * height / 768f);
                var destination = new Rectangle((width - imageWidth) / 2, (height - imageHeight) / 2 + offsetY,
                    imageWidth, imageHeight);
                spriteBatch.Draw(background, destination, Color.White * frame.OverlayAlpha);
            }
            else
            {
                var panel = NativePanelBounds(width, height, _summaryLine != null);
                int panelW = panel.Width;
                panel.Y += offsetY;
                spriteBatch.Draw(_pixel, panel, palette.Panel * (0.94f * frame.OverlayAlpha));
                _fontRenderer.DrawBoxBorder(panel, palette.Error * (0.75f * frame.OverlayAlpha), 2);
                spriteBatch.Draw(_pixel, new Rectangle(panel.X, panel.Y, panel.Width, 3), palette.Error * frame.OverlayAlpha);

                ui.Use(UiType.Display, ui.Scale.Menu, 26);
                _fontRenderer.DrawTextCentered("FALLO", panel.Center.X, panel.Y + 48, palette.Error * frame.OverlayAlpha);

                if (_summaryLine != null)
                {
                    ui.Use(UiType.Hint, ui.Scale.Menu, 13);
                    _fontRenderer.DrawTextCentered(_fontRenderer.FitText(_summaryLine, panelW - 36),
                        panel.Center.X, panel.Y + 90, palette.SoftText * frame.OverlayAlpha);
                }
            }

            for (int i = 0; i < Labels.Length; i++)
            {
                var texture = _game.SkinManager.GetTexture(Assets[i]);
                var bounds = ButtonBounds(i, texture);
                bounds.Y += offsetY;
                bool selected = i == _selectedIndex && _animationCompleted;
                if (texture != null)
                {
                    Color tint = selected ? Color.White : new Color(184, 184, 184);
                    spriteBatch.Draw(texture, bounds, tint * frame.OverlayAlpha);
                }
                else
                {
                    Color fill = selected ? palette.Selected : palette.Panel;
                    Color border = selected ? palette.Error : palette.Outline;
                    spriteBatch.Draw(_pixel, bounds, fill * frame.OverlayAlpha);
                    _fontRenderer.DrawBoxBorder(bounds, border * frame.OverlayAlpha, selected ? 2 : 1);
                    if (selected)
                        spriteBatch.Draw(_pixel, new Rectangle(bounds.X, bounds.Y, 4, bounds.Height), palette.Error * frame.OverlayAlpha);
                    ui.Use(UiType.Body, ui.Scale.Menu, 16);
                    _fontRenderer.DrawTextCentered(Labels[i], bounds.Center.X, bounds.Center.Y, palette.Text * frame.OverlayAlpha);
                }
            }

            if (_animationCompleted)
            {
                ui.Use(UiType.Hint, ui.Scale.Menu, 13);
                _fontRenderer.DrawTextCentered("↑ / ↓  Navegar     Enter  Confirmar     R  Reintentar     Esc  Salir",
                    width / 2, height * 89 / 100, palette.SoftText);
            }
            spriteBatch.End();
        }

        private bool Pressed(KeyboardState keyboard, Keys key) =>
            keyboard.IsKeyDown(key) && _previousKeyboard.IsKeyUp(key);

        public void Dispose() => _pixel.Dispose();
    }
}