#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    public enum HudAnchor
    {
        TopLeft,
        TopCenter,
        TopRight,
        MiddleLeft,
        Center,
        MiddleRight,
        BottomLeft,
        BottomCenter,
        BottomRight
    }

    [Flags]
    public enum HudVisibilityScope
    {
        None = 0,
        Gameplay = 1,
        Replay = 2,
        Autoplay = 4,
        All = Gameplay | Replay | Autoplay
    }

    /// <summary>
    /// Contrato serializable de layout para cada widget del HUD.
    /// Basado en anclajes y desplazamientos en espacio lógico (768p) para adaptarse a cualquier relación
    /// de aspecto y preparar el futuro Editor Visual de HUD (Fase 4).
    /// </summary>
    public sealed class HudWidgetLayoutConfig
    {
        public string WidgetId { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public HudVisibilityScope VisibilityScope { get; set; } = HudVisibilityScope.All;
        public HudAnchor Anchor { get; set; } = HudAnchor.TopLeft;
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float Scale { get; set; } = 1.0f;
        public float Opacity { get; set; } = 1.0f;
        public int RenderOrder { get; set; }
        public double UpdateIntervalMs { get; set; }

        public bool MatchesSource(KeyOverlayInputSource source) => source switch
        {
            KeyOverlayInputSource.Player => (VisibilityScope & HudVisibilityScope.Gameplay) != 0,
            KeyOverlayInputSource.Replay => (VisibilityScope & HudVisibilityScope.Replay) != 0,
            KeyOverlayInputSource.Autoplay => (VisibilityScope & HudVisibilityScope.Autoplay) != 0,
            _ => false
        };

        /// <summary>
        /// Proyecta el anclaje + desplazamiento lógico (768p) a coordenadas de pantalla reales,
        /// acotando el rectángulo al viewport para evitar clipping en 4:3 o ultrawide.
        /// </summary>
        public Point ResolvePosition(int screenWidth, int screenHeight, int widgetWidth, int widgetHeight, int margin = 8)
        {
            float unit = Math.Clamp(screenHeight / 768f, 0.65f, 1.5f);
            int baseX = Anchor switch
            {
                HudAnchor.TopCenter or HudAnchor.Center or HudAnchor.BottomCenter => (screenWidth - widgetWidth) / 2,
                HudAnchor.TopRight or HudAnchor.MiddleRight or HudAnchor.BottomRight => screenWidth - widgetWidth - margin,
                _ => margin
            };
            int baseY = Anchor switch
            {
                HudAnchor.MiddleLeft or HudAnchor.Center or HudAnchor.MiddleRight => (screenHeight - widgetHeight) / 2,
                HudAnchor.BottomLeft or HudAnchor.BottomCenter or HudAnchor.BottomRight => screenHeight - widgetHeight - margin,
                _ => margin
            };

            int x = baseX + (int)MathF.Round(OffsetX * unit);
            int y = baseY + (int)MathF.Round(OffsetY * unit);
            return new Point(
                Math.Clamp(x, margin, Math.Max(margin, screenWidth - widgetWidth - margin)),
                Math.Clamp(y, margin, Math.Max(margin, screenHeight - widgetHeight - margin)));
        }
    }

    /// <summary>
    /// Fuente única de datos de solo lectura compartida por todos los widgets del HUD en cada frame (0 asignaciones).
    /// </summary>
    internal readonly struct GameplayHudSnapshot
    {
        public int ScreenWidth { get; init; }
        public int ScreenHeight { get; init; }
        public Rectangle? StageBounds { get; init; }
        public double CurrentTimeMs { get; init; }
        public double FirstNoteTimeMs { get; init; }
        public double LastObjectEndTimeMs { get; init; }
        public double AudioLengthMs { get; init; }
        public double PlaybackRate { get; init; }
        public bool IsPaused { get; init; }
        public KeyOverlayInputSource InputSource { get; init; }
        public int KeyCount { get; init; }
        public ManiaGameplayRuleset Ruleset { get; init; }
        public double CurrentBpm { get; init; }
        public double CurrentSv { get; init; }
        public string ModsLabel { get; init; }
        public int Score { get; init; }
        public double AccuracyPercent { get; init; }
        public int Combo { get; init; }
        public int MaxCombo { get; init; }
        public double Health { get; init; }
        public string CurrentGrade { get; init; }
        public int PerfectCount { get; init; }
        public int GreatCount { get; init; }
        public int GoodCount { get; init; }
        public int OkCount { get; init; }
        public int MehCount { get; init; }
        public int MissCount { get; init; }
        public int TotalObjects { get; init; }
        public KeyOverlayTracker? KeyOverlay { get; init; }
        public PracticeSessionCounters? PracticeCounters { get; init; }
        public LiveGameplayStatsTracker? LiveStats { get; init; }
        public double? PersonalBestAccuracy { get; init; }
        public double CurrentFps { get; init; }
        public double CurrentFrameTimeMs { get; init; }
    }

    internal interface IHudWidget
    {
        string Id { get; }
        int RenderOrder { get; }
        bool IsEnabled(GameSettings settings, KeyOverlayInputSource source);
        void Draw(SpriteBatch spriteBatch, Texture2D pixel, TrueTypeFontRenderer font, in GameplayHudSnapshot snapshot, GameSettings settings);
    }

    /// <summary>
    /// Orquestador modular de widgets HUD. Comparte una sola textura 1x1 y evita cualquier trabajo
    /// para widgets desactivados. Coexiste con ManiaHUD sin duplicar Score/Accuracy/Combo/Health.
    /// </summary>
    internal sealed class HudWidgetHost : IDisposable
    {
        private readonly List<IHudWidget> _widgets = new();
        private readonly Texture2D _pixel;
        private bool _disposed;

        public HudWidgetHost(GraphicsDevice graphicsDevice)
        {
            _pixel = new Texture2D(graphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        public void Register(IHudWidget widget)
        {
            _widgets.Add(widget);
            _widgets.Sort((a, b) => a.RenderOrder.CompareTo(b.RenderOrder));
        }

        public int Count => _widgets.Count;

        public void Draw(SpriteBatch spriteBatch, TrueTypeFontRenderer font, in GameplayHudSnapshot snapshot, GameSettings settings)
        {
            if (_disposed || _widgets.Count == 0)
                return;

            for (int i = 0; i < _widgets.Count; i++)
            {
                var widget = _widgets[i];
                if (!widget.IsEnabled(settings, snapshot.InputSource))
                    continue;
                widget.Draw(spriteBatch, _pixel, font, in snapshot, settings);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _pixel.Dispose();
        }
    }
}
