#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    public class ManiaPauseOverlay : IDisposable
    {
        private static readonly string[] Labels = { "Continue", "Retry", "Back to song select" };
        private static readonly string[] Assets = { "pause-continue", "pause-retry", "pause-back" };
        private readonly Game1 _game;
        private readonly TrueTypeFontRenderer _fontRenderer;
        private readonly Texture2D _pixel;

        private int _selectedIndex;
        private KeyboardState _previousKeyboard;
        private MouseState _previousMouse;

        public bool ShouldResume { get; private set; }
        public bool ShouldRetry { get; private set; }
        public bool ShouldQuit { get; private set; }

        public ManiaPauseOverlay(Game1 game, TrueTypeFontRenderer fontRenderer)
        {
            _game = game;
            _fontRenderer = fontRenderer;
            _pixel = new Texture2D(game.GraphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        public void Show()
        {
            _selectedIndex = 0;
            ShouldResume = ShouldRetry = ShouldQuit = false;
            _previousKeyboard = Keyboard.GetState();
            _previousMouse = _game.GetUiMouseState();
        }

        public void Update(GameTime gameTime) =>
            UpdateInput(Keyboard.GetState(), _game.GetUiMouseState(), _game.IsActive);

        internal void UpdateInput(KeyboardState keyboard, MouseState mouse, bool isActive)
        {
            if (!isActive)
            {
                _previousKeyboard = keyboard;
                _previousMouse = mouse;
                return;
            }

            bool clicked = mouse.LeftButton == ButtonState.Pressed && _previousMouse.LeftButton == ButtonState.Released;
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
            if (Pressed(keyboard, Keys.Enter) && keyboard.IsKeyUp(Keys.LeftAlt) && keyboard.IsKeyUp(Keys.RightAlt)) Activate();
            if (Pressed(keyboard, Keys.Escape)) ShouldResume = true;

            _previousKeyboard = keyboard;
            _previousMouse = mouse;
        }

        private void Activate()
        {
            ShouldResume = _selectedIndex == 0;
            ShouldRetry = _selectedIndex == 1;
            ShouldQuit = _selectedIndex == 2;
        }

        private Rectangle ButtonBounds(int index, Texture2D? texture)
        {
            int width = _game.WindowWidth;
            int height = _game.WindowHeight;
            int rowHeight = Math.Clamp(height / 7, 44, 112);
            int maxWidth = Math.Min(width - 24, width * 2 / 3);
            int buttonWidth = Math.Min(maxWidth, 360);
            int buttonHeight = Math.Min(rowHeight - 6, 52);
            if (texture != null)
            {
                var size = _game.SkinManager.GetLogicalSize(texture);
                float scale = Math.Min((float)maxWidth / Math.Max(1f, size.X), (rowHeight - 8f) / Math.Max(1f, size.Y));
                buttonWidth = Math.Max(1, (int)(size.X * scale));
                buttonHeight = Math.Max(1, (int)(size.Y * scale));
            }

            int centreY = height * (224 + 176 * index) / 768;
            return new Rectangle((width - buttonWidth) / 2, centreY - buttonHeight / 2, buttonWidth, buttonHeight);
        }

        public void Draw(GameTime gameTime)
        {
            int width = _game.WindowWidth;
            int height = _game.WindowHeight;
            var spriteBatch = _game.SpriteBatch;
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            var screen = new Rectangle(0, 0, width, height);
            spriteBatch.Draw(_pixel, screen, new Color(0, 0, 0, 160));
            var overlay = _game.SkinManager.GetTexture("pause-overlay");
            if (overlay != null)
            {
                var size = _game.SkinManager.GetLogicalSize(overlay);
                int imageWidth = (int)(size.X * height / 768f);
                int imageHeight = (int)(size.Y * height / 768f);
                var destination = new Rectangle((width - imageWidth) / 2, (height - imageHeight) / 2,
                    imageWidth, imageHeight);
                spriteBatch.Draw(overlay, destination, Color.White);
            }
            else
            {
                _fontRenderer.SetFontSize(32);
                _fontRenderer.DrawTextCentered("Paused", width / 2, height / 5, Color.White);
            }

            for (int i = 0; i < Labels.Length; i++)
            {
                var texture = _game.SkinManager.GetTexture(Assets[i]);
                var bounds = ButtonBounds(i, texture);
                bool selected = i == _selectedIndex;
                if (texture != null)
                    spriteBatch.Draw(texture, bounds, selected ? Color.White : new Color(184, 184, 184));
                else
                {
                    _fontRenderer.DrawBox(bounds, selected ? UiPalette.Current.Selected : UiPalette.Current.Panel);
                    _fontRenderer.SetFontSize(20);
                    _fontRenderer.DrawTextCentered(Labels[i], bounds.Center.X, bounds.Center.Y, UiPalette.Current.Text);
                }
                if (selected)
                    _fontRenderer.DrawBox(new Rectangle(bounds.X - 7, bounds.Y, 3, bounds.Height), Color.White);
            }

            _fontRenderer.SetFontSize(15);
            _fontRenderer.DrawTextCentered("↑ / ↓   Navigate     Enter   Confirm     Esc   Continue",
                width / 2, height * 88 / 100, Color.White);
            spriteBatch.End();
        }

        private bool Pressed(KeyboardState keyboard, Keys key) =>
            keyboard.IsKeyDown(key) && _previousKeyboard.IsKeyUp(key);

        public void Dispose() => _pixel.Dispose();
    }
}
