#nullable enable

using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Core;

namespace Nullscent.UI
{
    /// <summary>
    /// Renders Nullscent's osu!lazer-inspired compact FPS/frametime counter and F11/hover expanded
    /// microstutter diagnostics panel (percentiles, Update/Draw/Present breakdown, GC, and live frametime graph).
    /// Text snapshots are refreshed at 10 Hz (every 100 ms) to minimize managed allocations.
    /// </summary>
    public sealed class PerformanceOverlay : IDisposable
    {
        private const double TextRefreshIntervalMs = 100.0;

        private readonly Texture2D _pixel;
        private readonly Stopwatch _refreshClock = Stopwatch.StartNew();

        private PerformanceSnapshot _cachedSnapshot;
        private bool _hasSnapshot;

        // Cached formatted strings (updated at 10 Hz, not every frame)
        private string _compactFrameText = "0.0 ms";
        private string _compactFpsText = "0 fps";
        private string _lineFrame = string.Empty;
        private string _linePercentiles = string.Empty;
        private string _lineUpdate = string.Empty;
        private string _lineDraw = string.Empty;
        private string _linePresent = string.Empty;
        private string _lineStability = string.Empty;

        private Rectangle _lastPillBounds;

        public bool IsExpanded { get; set; }

        public PerformanceOverlay(GraphicsDevice graphicsDevice)
        {
            _pixel = new Texture2D(graphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        public void ToggleExpanded() => IsExpanded = !IsExpanded;

        public void Draw(
            SpriteBatch spriteBatch,
            TrueTypeFontRenderer fontRenderer,
            PerformanceMonitor monitor,
            double targetFps,
            int viewportWidth,
            int viewportHeight,
            Point mousePosition,
            bool allowHoverExpand)
        {
            if (!_hasSnapshot || _refreshClock.Elapsed.TotalMilliseconds >= TextRefreshIntervalMs)
            {
                _cachedSnapshot = monitor.ComputeSnapshot(targetFps);
                _hasSnapshot = true;
                _refreshClock.Restart();
                RebuildCachedStrings(_cachedSnapshot);
            }

            if (_cachedSnapshot.SampleCount == 0)
                return;

            var snap = _cachedSnapshot;
            bool hovered = allowHoverExpand && _lastPillBounds.Width > 0 && _lastPillBounds.Contains(mousePosition);
            bool showDetailed = IsExpanded || hovered;

            float pillAlpha = (snap.HighlightActive || showDetailed) ? 1.0f : 0.72f;
            float bgAlpha = (snap.HighlightActive || showDetailed) ? 0.85f : 0.55f;

            // Compact bottom-right pill (osu!lazer style: frametime on top, fps underneath)
            const int pillW = 94;
            const int pillH = 38;
            int pillX = viewportWidth - pillW - 10;
            int pillY = viewportHeight - pillH - 10;
            var pillRect = new Rectangle(pillX, pillY, pillW, pillH);
            _lastPillBounds = pillRect;

            double fpsRatio = snap.TargetFps > 0 ? snap.DisplayedFps / snap.TargetFps : 1.0;
            double ftRatio = snap.DisplayedFrameTimeMs > 0.001 && snap.TargetFps > 0
                ? (1000.0 / snap.DisplayedFrameTimeMs) / snap.TargetFps
                : 1.0;

            Color ftColor = WithAlpha(GetPerformanceColour(ftRatio), pillAlpha);
            Color fpsColor = WithAlpha(GetPerformanceColour(fpsRatio), pillAlpha);
            Color borderColor = snap.HighlightActive
                ? WithAlpha(new Color(255, 130, 60), 0.9f)
                : WithAlpha(new Color(80, 90, 110), bgAlpha);

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            spriteBatch.Draw(_pixel, pillRect, WithAlpha(new Color(14, 15, 22), bgAlpha));
            fontRenderer.DrawBoxBorder(pillRect, borderColor, 1);

            fontRenderer.SetFontSize(14);
            var ftSize = fontRenderer.MeasureText(_compactFrameText, 1.0f);
            fontRenderer.DrawText(_compactFrameText, new Vector2(pillRect.Right - ftSize.X - 7, pillRect.Y + 3), ftColor, 1.0f);

            fontRenderer.SetFontSize(12);
            var fpsSize = fontRenderer.MeasureText(_compactFpsText, 1.0f);
            fontRenderer.DrawText(_compactFpsText, new Vector2(pillRect.Right - fpsSize.X - 7, pillRect.Y + 20), fpsColor, 1.0f);

            if (showDetailed)
            {
                DrawDetailedPanel(spriteBatch, fontRenderer, monitor, snap, viewportWidth, pillY - 8);
            }

            spriteBatch.End();
        }

        private void DrawDetailedPanel(
            SpriteBatch spriteBatch,
            TrueTypeFontRenderer fontRenderer,
            PerformanceMonitor monitor,
            PerformanceSnapshot snap,
            int viewportWidth,
            int bottomY)
        {
            const int panelW = 310;
            const int graphH = 54;
            const int panelH = 198;
            int panelX = Math.Max(10, viewportWidth - panelW - 10);
            int panelY = Math.Max(10, bottomY - panelH);
            var panelRect = new Rectangle(panelX, panelY, panelW, panelH);

            spriteBatch.Draw(_pixel, panelRect, new Color((byte)12, (byte)13, (byte)20, (byte)228));
            fontRenderer.DrawBoxBorder(panelRect, new Color((byte)95, (byte)110, (byte)140, (byte)210), 1);

            int textX = panelX + 10;
            int y = panelY + 8;

            fontRenderer.SetFontSize(12);
            fontRenderer.DrawText("PERFORMANCE TELEMETRY  [F11]", new Vector2(textX, y), new Color(165, 200, 255), 1.0f);
            y += 18;

            fontRenderer.DrawText(_lineFrame, new Vector2(textX, y), Color.White, 1.0f);
            y += 16;

            fontRenderer.DrawText(_linePercentiles, new Vector2(textX, y), new Color(220, 225, 240), 1.0f);
            y += 18;

            fontRenderer.DrawText(_lineUpdate, new Vector2(textX, y), new Color(150, 235, 190), 1.0f);
            y += 16;

            fontRenderer.DrawText(_lineDraw, new Vector2(textX, y), new Color(145, 210, 255), 1.0f);
            y += 16;

            fontRenderer.DrawText(_linePresent, new Vector2(textX, y), new Color(255, 205, 130), 1.0f);
            y += 18;

            Color stabColor = snap.SpikeCount > 0 ? new Color(255, 145, 100) : new Color(175, 225, 180);
            fontRenderer.DrawText(_lineStability, new Vector2(textX, y), stabColor, 1.0f);
            y += 20;

            // Live Frametime Sparkline Graph (last 120 frames, zero allocations)
            int graphX = panelX + 10;
            int graphW = panelW - 20;
            var graphRect = new Rectangle(graphX, y, graphW, graphH);
            spriteBatch.Draw(_pixel, graphRect, new Color((byte)8, (byte)9, (byte)14, (byte)240));
            fontRenderer.DrawBoxBorder(graphRect, new Color((byte)60, (byte)68, (byte)85, (byte)200), 1);

            // Reference line at 16.67 ms (60 FPS budget) on a 0..33.33 ms scale
            const double maxGraphMs = 33.333;
            int refY = graphRect.Bottom - (int)Math.Round((16.667 / maxGraphMs) * (graphH - 2)) - 1;
            spriteBatch.Draw(_pixel, new Rectangle(graphRect.X + 1, refY, graphW - 2, 1), new Color((byte)255, (byte)255, (byte)255, (byte)45));

            int count = monitor.SampleCount;
            int barsToShow = Math.Min(120, count);
            if (barsToShow > 0)
            {
                int startIdx = count - barsToShow;
                float barStep = (graphW - 2) / 120f;
                int barW = Math.Max(1, (int)MathF.Floor(barStep));

                for (int i = 0; i < barsToShow; i++)
                {
                    var sample = monitor.GetChronologicalSample(startIdx + i);
                    double norm = Math.Clamp(sample.FrameMs / maxGraphMs, 0.0, 1.0);
                    int barH = Math.Max(1, (int)Math.Round(norm * (graphH - 2)));
                    int bx = graphRect.X + 1 + (int)MathF.Round((120 - barsToShow + i) * barStep);
                    int by = graphRect.Bottom - 1 - barH;

                    Color barColor = sample.FrameMs >= 25.0 ? new Color(255, 75, 75)
                        : sample.FrameMs >= 16.7 ? new Color(255, 165, 60)
                        : sample.FrameMs >= 8.0 ? new Color(240, 225, 95)
                        : new Color(115, 235, 130);

                    spriteBatch.Draw(_pixel, new Rectangle(bx, by, barW, barH), barColor);

                    // Cyan marker at top of graph when a GC collection happened on this frame
                    if (sample.HadGc)
                        spriteBatch.Draw(_pixel, new Rectangle(bx, graphRect.Y + 1, Math.Max(2, barW), 3), Color.Cyan);
                }
            }
        }

        private void RebuildCachedStrings(PerformanceSnapshot s)
        {
            _compactFrameText = s.DisplayedFrameTimeMs < 5.0
                ? $"{s.DisplayedFrameTimeMs:0.0} ms"
                : $"{s.DisplayedFrameTimeMs:0} ms";
            _compactFpsText = $"{s.DisplayedFps:0} fps";

            _lineFrame = $"Frame: {s.AverageFrameTimeMs:0.00}ms avg | 1%L {s.OnePercentLowFps:0} fps";
            _linePercentiles = $"P95 {s.P95FrameTimeMs:0.0}ms | P99 {s.P99FrameTimeMs:0.0}ms | Max {s.MaxFrameTimeMs:0.0}ms";
            _lineUpdate = $"Update:  {s.AvgUpdateMs:0.00}ms avg  (P99 {s.P99UpdateMs:0.00}ms)";
            _lineDraw = $"Draw:    {s.AvgDrawMs:0.00}ms avg  (P99 {s.P99DrawMs:0.00}ms)";
            _linePresent = $"Present: {s.AvgPresentMs:0.00}ms avg  (P99 {s.P99PresentMs:0.00}ms)";

            string gcTag = s.LastSpikeHadGc ? " [GC!]" : string.Empty;
            _lineStability = $"Jitter {s.JitterStdDevMs:0.00}ms | Spk {s.SpikeCount} | GC {s.WindowGcGen0}/{s.WindowGcGen1}/{s.WindowGcGen2}{gcTag}";
        }

        /// <summary>
        /// Continuous Red -> Orange -> LimeGreen gradient matching osu!lazer's FPSCounter.getColour().
        /// </summary>
        private static Color GetPerformanceColour(double ratio)
        {
            double r = Math.Clamp(ratio, 0.0, 1.0);
            if (r < 0.5)
            {
                float t = (float)(r / 0.5);
                return Color.Lerp(new Color(255, 80, 80), new Color(255, 175, 65), t);
            }
            else
            {
                float t = (float)Math.Clamp((r - 0.5) / 0.4, 0.0, 1.0);
                return Color.Lerp(new Color(255, 175, 65), new Color(135, 240, 115), t);
            }
        }

        private static Color WithAlpha(Color color, float alpha) =>
            new(color.R, color.G, color.B, (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255));

        public void Dispose()
        {
            _pixel.Dispose();
        }
    }
}
