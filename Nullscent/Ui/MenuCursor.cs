#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Nullscent.UI
{
    internal sealed class MenuCursor : IDisposable
    {
        private const int Capacity = 96;
        private readonly (Vector2 Position, double Time)[] _trail = new (Vector2, double)[Capacity];
        private readonly Texture2D _fallbackCursor;
        private readonly Texture2D _fallbackTrail;
        private int _head, _count;
        private long _skinVersion = -1;
        private UiPalette _palette = UiPalette.Current;

        public MenuCursor(GraphicsDevice graphics)
        {
            _fallbackCursor = CreateDot(graphics, 21, ring: true);
            _fallbackTrail = CreateDot(graphics, 11, ring: false);
        }

        public void Draw(Game1 game, GameTime time, bool visible)
        {
            var bounds = new Rectangle(0, 0, game.WindowWidth, game.WindowHeight);
            var mouse = game.GetPointerState();
            if (!visible || !game.IsActive || !bounds.Contains(mouse.Position))
            {
                _count = 0;
                return;
            }

            var skin = game.SkinManager;
            if (_palette != UiPalette.Current)
            {
                _palette = UiPalette.Current;
                UpdateDot(_fallbackCursor, ring: true);
                UpdateDot(_fallbackTrail, ring: false);
            }
            if (_skinVersion != skin.Version)
            {
                _skinVersion = skin.Version;
                _count = 0;
            }

            var config = skin.CurrentValidation?.Config;
            var skinCursor = skin.GetCursorTexture();
            var cursor = skinCursor ?? _fallbackCursor;
            var trail = skin.GetTexture("cursortrail") ?? _fallbackTrail;
            var middle = skinCursor != null ? skin.GetTexture("cursormiddle") : null;
            float layoutScale = Math.Clamp(game.WindowHeight / 768f, 0.65f, 1.5f) * game.Settings.CursorSize;
            float angle = (float)(time.TotalGameTime.TotalSeconds % 8 * MathHelper.TwoPi / 8);
            double now = time.TotalGameTime.TotalMilliseconds;
            Vector2 pointer = mouse.Position.ToVector2();

            if (_count == 0)
                Add(pointer, now);
            else
            {
                var last = _trail[(_head + Capacity - 1) % Capacity];
                float distance = Vector2.Distance(last.Position, pointer);
                float spacing = Math.Max(1.5f, (game.Settings.MyPcSucks ? 12 : 5) * layoutScale);
                int steps = Math.Min(48, (int)(distance / spacing));
                for (int i = 1; i <= steps; i++)
                    Add(Vector2.Lerp(last.Position, pointer, i / (float)steps), now);
            }

            var batch = game.SpriteBatch;
            batch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            int duration = middle == null ? 150 : 500;
            var trailDimensions = trail.Bounds.Size.ToVector2();
            var trailScale = skin.GetLogicalSize(trail) * layoutScale / trailDimensions;
            float trailAngle = config?.CursorTrailRotate == false || trail == _fallbackTrail ? 0 : angle;
            for (int i = _count; i > 0; i--)
            {
                var sample = _trail[(_head + Capacity - i) % Capacity];
                float alpha = (float)(1 - (now - sample.Time) / duration);
                if (alpha <= 0) continue;
                batch.Draw(trail, sample.Position, null, new Color(255, 255, 255, (int)(alpha * 170)),
                    trailAngle, trailDimensions / 2, trailScale,
                    SpriteEffects.None, 0);
            }

            var origin = skinCursor != null && config?.CursorCentre == false
                ? Vector2.Zero : cursor.Bounds.Size.ToVector2() / 2;
            batch.Draw(cursor, pointer, null, Color.White,
                config?.CursorRotate == false || skinCursor == null ? 0 : angle, origin,
                skin.GetLogicalSize(cursor) * layoutScale / cursor.Bounds.Size.ToVector2(), SpriteEffects.None, 0);
            if (middle != null)
                batch.Draw(middle, pointer, null, Color.White, 0, middle.Bounds.Size.ToVector2() / 2,
                    skin.GetLogicalSize(middle) * layoutScale / middle.Bounds.Size.ToVector2(), SpriteEffects.None, 0);
            batch.End();
        }

        private void Add(Vector2 position, double time)
        {
            _trail[_head] = (position, time);
            _head = (_head + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
        }

        private Texture2D CreateDot(GraphicsDevice graphics, int size, bool ring)
        {
            var texture = new Texture2D(graphics, size, size);
            UpdateDot(texture, ring);
            return texture;
        }

        private void UpdateDot(Texture2D texture, bool ring)
        {
            int size = texture.Width;
            var data = new Color[size * size];
            float centre = (size - 1) / 2f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float distance = Vector2.Distance(new Vector2(x, y), new Vector2(centre));
                float alpha = Math.Clamp(centre + 0.5f - distance, 0, 1);
                Color colour = !ring || distance < centre - 2 ? _palette.Accent : _palette.OnAccent;
                data[y * size + x] = new Color(colour.R, colour.G, colour.B, (int)(255 * alpha));
            }

            texture.SetData(data);
        }

        public void Dispose()
        {
            _fallbackCursor.Dispose();
            _fallbackTrail.Dispose();
        }
    }
}
