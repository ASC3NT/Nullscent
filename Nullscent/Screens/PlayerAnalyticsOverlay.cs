#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Core.Analytics;
using Nullscent.Core.PlayerData;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.UI;

namespace Nullscent.Screens
{
    /// <summary>
    /// Panel modal de analítica avanzada del jugador (Fase 5).
    /// 0 coste en Update/Draw cuando está cerrado; consultas asíncronas cancelables sobre AnalyticsQueryService.
    /// </summary>
    public sealed class PlayerAnalyticsOverlay : IDisposable
    {
        public enum AnalyticsTab
        {
            Dashboard = 0,
            BeatmapsAndSessions = 1,
            ColumnsAndTiming = 2,
            CompareAttempts = 3
        }

        internal readonly struct OverlayLayout
        {
            public Rectangle Root { get; init; }
            public Rectangle Header { get; init; }
            public Rectangle FilterBar { get; init; }
            public Rectangle TabBar { get; init; }
            public Rectangle Content { get; init; }
            public Rectangle Footer { get; init; }
            public Rectangle CloseButton { get; init; }
            public Rectangle ExportCsvButton { get; init; }
            public Rectangle ExportJsonButton { get; init; }
            public Rectangle[] TabRects { get; init; }
            public Rectangle[] FilterRects { get; init; }
            public bool Compact { get; init; }
        }

        private static readonly string[] TabLabels =
        {
            "1. Resumen",
            "2. Beatmaps y Sesiones",
            "3. Columnas y Timing",
            "4. Comparar"
        };

        private readonly Game1 _game;
        private readonly AnalyticsQueryService _queryService;
        private readonly AnalyticsFilter _filter = new();

        private AnalyticsTab _activeTab = AnalyticsTab.Dashboard;
        private KeyboardState _prevKey;
        private MouseState _prevMouse;
        private int _scrollOffset;

        private CancellationTokenSource? _queryCts;
        private bool _isLoading;
        private string? _lastError;

        // Snapshot activo (actualizado atómicamente en el hilo de juego al completar la tarea)
        private PlayerDashboardSummary _dashboard = new();
        private List<BeatmapAnalyticsSummary> _beatmaps = new();
        private List<SessionAnalyticsSummary> _sessions = new();
        private List<ColumnAnalyticsSummary> _columns = new();
        private List<ColumnAnalyticsSummary> _liveColumns = new();
        private List<PlayAttemptRecord> _filteredAttempts = new();
        private Task<(PlayerDashboardSummary Dashboard, List<BeatmapAnalyticsSummary> Beatmaps, List<SessionAnalyticsSummary> Sessions, List<ColumnAnalyticsSummary> Columns, List<PlayAttemptRecord> Filtered)>? _pendingTask;

        // Contexto opcional de muestras detalladas (p.ej. desde ManiaResultsScreen o CompactTimingSnapshot persistido)
        private TimingHistogram? _liveHistogram;
        private ErrorHeatmapGrid? _liveHeatmap;
        private NoteKindTimingBreakdown? _liveNoteKinds;
        private string? _liveContextLabel;
        private bool _hasExplicitLiveContext;
        private Task<CompactTimingSnapshot?>? _pendingTimingSnapTask;

        // Comparador de intentos (índices sobre _filteredAttempts)
        private int _baselineIdx = 1;
        private int _candidateIdx = 0;

        public bool IsOpen { get; private set; }
        public AnalyticsTab ActiveTab => _activeTab;

        public PlayerAnalyticsOverlay(Game1 game, AnalyticsQueryService queryService)
        {
            _game = game;
            _queryService = queryService;
        }

        public void Open(
            string? beatmapKey = null,
            IReadOnlyList<HitErrorSample>? liveSamples = null,
            int keyCount = 4,
            double rate = 1.0,
            string? contextLabel = null,
            AnalyticsTab? initialTab = null)
        {
            IsOpen = true;
            _scrollOffset = 0;
            _lastError = null;
            _prevKey = Keyboard.GetState();
            _prevMouse = _game.GetUiMouseState();

            _filter.BeatmapKey = string.IsNullOrWhiteSpace(beatmapKey) ? null : beatmapKey;
            _liveContextLabel = contextLabel;

            if (liveSamples != null && liveSamples.Count > 0)
            {
                _hasExplicitLiveContext = true;
                _liveHistogram = PlayerAnalyticsEngine.ComputeTimingHistogram(liveSamples, rate);
                _liveHeatmap = PlayerAnalyticsEngine.ComputeErrorHeatmap(liveSamples, keyCount, rate, timeBuckets: 24);
                _liveNoteKinds = PlayerAnalyticsEngine.ComputeNoteKindBreakdown(liveSamples, rate);
                _liveColumns = PlayerAnalyticsEngine.ComputeColumnSummariesFromSamples(liveSamples, keyCount, rate);
                _activeTab = initialTab ?? AnalyticsTab.ColumnsAndTiming;
            }
            else
            {
                _hasExplicitLiveContext = false;
                _liveHistogram = null;
                _liveHeatmap = null;
                _liveNoteKinds = null;
                _liveColumns = new List<ColumnAnalyticsSummary>();
                _activeTab = initialTab ?? AnalyticsTab.Dashboard;
            }

            TriggerReload();
        }

        internal void LoadSyntheticForVisualTest(
            IReadOnlyList<PlayAttemptRecord> records,
            IReadOnlyList<HitErrorSample> samples,
            int keyCount,
            AnalyticsTab tab)
        {
            IsOpen = true;
            _isLoading = false;
            _lastError = null;
            _activeTab = tab;
            _dashboard = PlayerAnalyticsEngine.ComputeDashboard(records);
            _beatmaps = PlayerAnalyticsEngine.ComputeBeatmapSummaries(records);
            _sessions = PlayerAnalyticsEngine.ComputeSessionSummaries(records);
            _columns = PlayerAnalyticsEngine.ComputeColumnSummaries(records);
            _filteredAttempts = new List<PlayAttemptRecord>(records);
            _candidateIdx = 0;
            _baselineIdx = _filteredAttempts.Count > 1 ? 1 : 0;
            _hasExplicitLiveContext = true;
            _liveContextLabel = "Synthetic Validation Set [Insane]";
            _liveHistogram = PlayerAnalyticsEngine.ComputeTimingHistogram(samples, 1.0);
            _liveHeatmap = PlayerAnalyticsEngine.ComputeErrorHeatmap(samples, keyCount, 1.0, 24);
            _liveNoteKinds = PlayerAnalyticsEngine.ComputeNoteKindBreakdown(samples, 1.0);
        }

        public void Close()
        {
            IsOpen = false;
            CancelPendingQuery();
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        internal static OverlayLayout ComputeLayout(int width, int height)
        {
            bool compact = width < 1024 || height < 660;
            int marginX = compact ? 16 : Math.Clamp(width / 24, 24, 64);
            int marginY = compact ? 14 : Math.Clamp(height / 28, 20, 48);
            int rootW = Math.Max(420, width - marginX * 2);
            int rootH = Math.Max(360, height - marginY * 2);
            var root = new Rectangle((width - rootW) / 2, (height - rootH) / 2, rootW, rootH);

            int pad = compact ? 10 : 14;
            int headerH = compact ? 38 : 44;
            int filterH = compact ? 34 : 38;
            int tabH = compact ? 30 : 34;
            int footerH = compact ? 26 : 30;

            var header = new Rectangle(root.X + pad, root.Y + pad, root.Width - pad * 2, headerH);
            var filterBar = new Rectangle(header.X, header.Bottom + 6, header.Width, filterH);
            var tabBar = new Rectangle(header.X, filterBar.Bottom + 6, header.Width, tabH);
            var footer = new Rectangle(header.X, root.Bottom - pad - footerH, header.Width, footerH);
            int contentTop = tabBar.Bottom + 8;
            int contentH = Math.Max(120, footer.Y - contentTop - 6);
            var content = new Rectangle(header.X, contentTop, header.Width, contentH);

            int btnH = headerH - 8;
            int closeW = compact ? 72 : 88;
            int expW = compact ? 108 : 116;
            var closeBtn = new Rectangle(header.Right - closeW, header.Y + 4, closeW, btnH);
            var expJsonBtn = new Rectangle(closeBtn.X - 8 - expW, header.Y + 4, expW, btnH);
            var expCsvBtn = new Rectangle(expJsonBtn.X - 8 - expW, header.Y + 4, expW, btnH);

            var tabRects = new Rectangle[4];
            int tabGap = 6;
            int tabW = Math.Max(80, (tabBar.Width - tabGap * 3) / 4);
            for (int i = 0; i < 4; i++)
                tabRects[i] = new Rectangle(tabBar.X + i * (tabW + tabGap), tabBar.Y, tabW, tabBar.Height);

            var filterRects = new Rectangle[5];
            int filterGap = 6;
            int filterW = Math.Max(70, (filterBar.Width - filterGap * 4) / 5);
            for (int i = 0; i < 5; i++)
                filterRects[i] = new Rectangle(filterBar.X + i * (filterW + filterGap), filterBar.Y + 2, filterW, filterBar.Height - 4);

            return new OverlayLayout
            {
                Root = root,
                Header = header,
                FilterBar = filterBar,
                TabBar = tabBar,
                Content = content,
                Footer = footer,
                CloseButton = closeBtn,
                ExportCsvButton = expCsvBtn,
                ExportJsonButton = expJsonBtn,
                TabRects = tabRects,
                FilterRects = filterRects,
                Compact = compact
            };
        }

        public void Update(GameTime gameTime)
        {
            if (!IsOpen) return;

            PollPendingQuery();

            var kb = Keyboard.GetState();
            var mouse = _game.GetUiMouseState();
            var layout = ComputeLayout(_game.WindowWidth, _game.WindowHeight);

            if (KeyPressed(kb, Keys.Escape) || KeyPressed(kb, Keys.F9))
            {
                Close();
                _prevKey = kb;
                _prevMouse = mouse;
                return;
            }

            if (KeyPressed(kb, Keys.D1)) { _activeTab = AnalyticsTab.Dashboard; _scrollOffset = 0; }
            else if (KeyPressed(kb, Keys.D2)) { _activeTab = AnalyticsTab.BeatmapsAndSessions; _scrollOffset = 0; }
            else if (KeyPressed(kb, Keys.D3)) { _activeTab = AnalyticsTab.ColumnsAndTiming; _scrollOffset = 0; }
            else if (KeyPressed(kb, Keys.D4)) { _activeTab = AnalyticsTab.CompareAttempts; _scrollOffset = 0; }
            else if (KeyPressed(kb, Keys.Tab))
            {
                _activeTab = (AnalyticsTab)(((int)_activeTab + 1) % 4);
                _scrollOffset = 0;
            }

            int wheelDelta = mouse.ScrollWheelValue - _prevMouse.ScrollWheelValue;
            if (wheelDelta != 0)
                _scrollOffset = Math.Max(0, _scrollOffset - Math.Sign(wheelDelta) * 2);
            if (KeyPressed(kb, Keys.Down)) _scrollOffset++;
            if (KeyPressed(kb, Keys.Up)) _scrollOffset = Math.Max(0, _scrollOffset - 1);

            bool clicked = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
            if (clicked)
            {
                var pt = mouse.Position;
                if (layout.CloseButton.Contains(pt))
                {
                    Close();
                }
                else if (layout.ExportCsvButton.Contains(pt))
                {
                    ExportCsvDialog();
                }
                else if (layout.ExportJsonButton.Contains(pt))
                {
                    ExportJsonDialog();
                }
                else
                {
                    HandleBarClicks(layout, pt);
                    HandleContentClicks(layout, pt);
                }
            }

            _prevKey = kb;
            _prevMouse = mouse;
        }

        private void HandleBarClicks(OverlayLayout layout, Point pt)
        {
            for (int i = 0; i < layout.TabRects.Length; i++)
            {
                if (layout.TabRects[i].Contains(pt))
                {
                    _activeTab = (AnalyticsTab)i;
                    _scrollOffset = 0;
                    return;
                }
            }

            // Filtros cíclicos
            if (layout.FilterRects[0].Contains(pt))
            {
                _filter.KeyCount = _filter.KeyCount switch { null => 4, 4 => 7, _ => null };
                TriggerReload();
            }
            else if (layout.FilterRects[1].Contains(pt))
            {
                _filter.Ruleset = _filter.Ruleset switch
                {
                    null => ManiaGameplayRuleset.Stable,
                    ManiaGameplayRuleset.Stable => ManiaGameplayRuleset.Lazer,
                    _ => null
                };
                TriggerReload();
            }
            else if (layout.FilterRects[2].Contains(pt))
            {
                _filter.SessionKind = _filter.SessionKind switch
                {
                    null => PlaySessionKind.NormalGameplay,
                    PlaySessionKind.NormalGameplay => PlaySessionKind.ModifiedPractice,
                    _ => null
                };
                TriggerReload();
            }
            else if (layout.FilterRects[3].Contains(pt))
            {
                _filter.Outcome = _filter.Outcome switch
                {
                    null => PracticeAttemptOutcome.Completed,
                    PracticeAttemptOutcome.Completed => PracticeAttemptOutcome.Failed,
                    _ => null
                };
                TriggerReload();
            }
            else if (layout.FilterRects[4].Contains(pt))
            {
                _filter.KeyCount = null;
                _filter.Ruleset = null;
                _filter.SessionKind = null;
                _filter.Outcome = null;
                _filter.BeatmapKey = null;
                _filter.SearchQuery = null;
                TriggerReload();
            }
        }

        private void HandleContentClicks(OverlayLayout layout, Point pt)
        {
            if (!layout.Content.Contains(pt)) return;

            if (_activeTab == AnalyticsTab.BeatmapsAndSessions && _beatmaps.Count > 0)
            {
                int leftW = (int)(layout.Content.Width * 0.58f);
                var listRect = new Rectangle(layout.Content.X, layout.Content.Y + 26, leftW - 6, layout.Content.Height - 26);
                if (listRect.Contains(pt))
                {
                    int rowH = layout.Compact ? 34 : 38;
                    int idx = _scrollOffset + (pt.Y - listRect.Y) / rowH;
                    if (idx >= 0 && idx < _beatmaps.Count)
                    {
                        string clickedKey = _beatmaps[idx].BeatmapKey;
                        _filter.BeatmapKey = string.Equals(_filter.BeatmapKey, clickedKey, StringComparison.OrdinalIgnoreCase)
                            ? null : clickedKey;
                        TriggerReload();
                    }
                }
            }
            else if (_activeTab == AnalyticsTab.CompareAttempts && _filteredAttempts.Count >= 2)
            {
                int listW = (int)(layout.Content.Width * 0.44f);
                var listRect = new Rectangle(layout.Content.X, layout.Content.Y + 26, listW - 8, layout.Content.Height - 26);
                if (listRect.Contains(pt))
                {
                    int rowH = layout.Compact ? 30 : 34;
                    int idx = _scrollOffset + (pt.Y - listRect.Y) / rowH;
                    if (idx >= 0 && idx < _filteredAttempts.Count)
                    {
                        bool shift = Keyboard.GetState().IsKeyDown(Keys.LeftShift) || Keyboard.GetState().IsKeyDown(Keys.RightShift);
                        if (shift) _baselineIdx = idx;
                        else _candidateIdx = idx;
                    }
                }
            }
        }

        public void Draw(SpriteBatch sb) => Draw(sb, _game.WindowWidth, _game.WindowHeight);

        internal void Draw(SpriteBatch sb, int viewportWidth, int viewportHeight)
        {
            if (!IsOpen) return;

            var ui = _game.Ui;
            var p = ui.Theme.Colors;
            var font = ui.Font;
            if (font == null) return;

            var layout = ComputeLayout(viewportWidth, viewportHeight);
            var mousePos = _game.GetUiMouseState().Position;

            sb.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Fondo atenuado modal
            font.DrawBox(new Rectangle(0, 0, viewportWidth, viewportHeight), Color.Black * 0.72f);
            font.DrawBox(layout.Root, p.Canvas * 0.98f);
            font.DrawBoxBorder(layout.Root, p.Outline, 2);

            // Header
            font.DrawBox(layout.Header, p.Panel);
            font.SetFontSize(layout.Compact ? 18 : 22);
            string title = string.IsNullOrWhiteSpace(_filter.BeatmapKey)
                ? "ANALÍTICA DEL JUGADOR"
                : "ANALÍTICA · BEATMAP FILTRADO";
            font.DrawText(title, new Vector2(layout.Header.X + 12, layout.Header.Y + (layout.Compact ? 9 : 10)), p.AccentText);

            DrawButton(font, p, layout.ExportCsvButton, "Exportar CSV", mousePos, p.Control, p.Text, layout.Compact ? 12 : 13);
            DrawButton(font, p, layout.ExportJsonButton, "Exportar JSON", mousePos, p.Control, p.Text, layout.Compact ? 12 : 13);
            DrawButton(font, p, layout.CloseButton, "Cerrar", mousePos, p.Control, p.Text, layout.Compact ? 12 : 13);

            // Filter bar
            DrawFilterBar(font, layout, mousePos, p);

            // Tab bar
            for (int i = 0; i < 4; i++)
            {
                bool active = (int)_activeTab == i;
                Color bg = active ? p.Accent : p.Panel;
                Color fg = active ? p.OnAccent : p.Text;
                DrawButton(font, p, layout.TabRects[i], TabLabels[i], mousePos, bg, fg, layout.Compact ? 12 : 13);
            }

            // Content container
            font.DrawBox(layout.Content, p.Panel * 0.85f);
            font.DrawBoxBorder(layout.Content, p.Outline * 0.8f, 1);

            if (_isLoading && _dashboard.TotalAttempts == 0)
            {
                font.SetFontSize(16);
                font.DrawText("Cargando historial y calculando métricas...",
                    new Vector2(layout.Content.X + 20, layout.Content.Y + 24), p.Muted);
            }
            else if (!string.IsNullOrEmpty(_lastError))
            {
                font.SetFontSize(14);
                font.DrawText($"Error al cargar analítica: {_lastError}",
                    new Vector2(layout.Content.X + 20, layout.Content.Y + 24), p.Error);
            }
            else
            {
                switch (_activeTab)
                {
                    case AnalyticsTab.Dashboard:
                        DrawDashboardTab(font, layout, p);
                        break;
                    case AnalyticsTab.BeatmapsAndSessions:
                        DrawBeatmapsAndSessionsTab(font, layout, p);
                        break;
                    case AnalyticsTab.ColumnsAndTiming:
                        DrawColumnsAndTimingTab(font, layout, p);
                        break;
                    case AnalyticsTab.CompareAttempts:
                        DrawCompareTab(font, layout, p);
                        break;
                }
            }

            // Footer
            font.SetFontSize(layout.Compact ? 11 : 12);
            string status = _isLoading
                ? "Actualizando..."
                : (_dashboard.TotalAttempts == 0 && _hasExplicitLiveContext
                    ? "1 partida reconstruida (origen externo) · 0 intentos nativos en este filtro"
                    : $"{_dashboard.TotalAttempts} intentos filtrados · {_dashboard.UniqueBeatmaps} mapas");
            string help = "Esc / F9: Cerrar  |  1-4 / Tab: Pestañas  |  Rueda/↑↓: Desplazar";
            font.DrawText(status, new Vector2(layout.Footer.X + 4, layout.Footer.Y + 6), p.Muted);
            var helpSize = font.MeasureText(help);
            if (layout.Footer.Width > helpSize.X + 260)
                font.DrawText(help, new Vector2(layout.Footer.Right - helpSize.X - 4, layout.Footer.Y + 6), p.Muted);

            sb.End();
        }

        private void DrawFilterBar(TrueTypeFontRenderer font, OverlayLayout layout, Point mousePos, UiPalette p)
        {
            string kLabel = _filter.KeyCount.HasValue ? $"Teclas: {_filter.KeyCount.Value}K" : "Teclas: Todas";
            string rLabel = _filter.Ruleset.HasValue ? $"Ruleset: {_filter.Ruleset.Value}" : "Ruleset: Todos";
            string sLabel = _filter.SessionKind switch
            {
                PlaySessionKind.NormalGameplay => "Sesión: Normal",
                PlaySessionKind.ModifiedPractice => "Sesión: Práctica",
                _ => "Sesión: Todas"
            };
            string oLabel = _filter.Outcome switch
            {
                PracticeAttemptOutcome.Completed => "Estado: Completado",
                PracticeAttemptOutcome.Failed => "Estado: Fallido",
                _ => "Estado: Todos"
            };
            string clearLabel = string.IsNullOrEmpty(_filter.BeatmapKey) ? "Limpiar filtros" : "Quitar filtro mapa";

            string[] labels = { kLabel, rLabel, sLabel, oLabel, clearLabel };
            int fs = layout.Compact ? 11 : 12;
            for (int i = 0; i < 5; i++)
                DrawButton(font, p, layout.FilterRects[i], labels[i], mousePos, p.Control, p.Text, fs);
        }

        private void DrawDashboardTab(TrueTypeFontRenderer font, OverlayLayout layout, UiPalette p)
        {
            var area = new Rectangle(layout.Content.X + 12, layout.Content.Y + 10, layout.Content.Width - 24, layout.Content.Height - 20);
            if (_dashboard.TotalAttempts == 0)
            {
                font.SetFontSize(15);
                font.DrawText("Todavía no hay intentos registrados que coincidan con los filtros actuales.", new Vector2(area.X, area.Y + 10), p.Muted);
                return;
            }

            // 8 tarjetas KPI (4x2)
            int cols = 4;
            int rows = 2;
            int gap = 8;
            int cardW = (area.Width - gap * (cols - 1)) / cols;
            int cardH = layout.Compact ? 58 : 70;

            double completionPct = _dashboard.TotalAttempts > 0 ? 100.0 * _dashboard.CompletedAttempts / _dashboard.TotalAttempts : 0.0;
            TimeSpan practiceTime = TimeSpan.FromMilliseconds(_dashboard.TotalEffectivePracticeMs);
            string timeText = practiceTime.TotalHours >= 1.0
                ? $"{(int)practiceTime.TotalHours}h {practiceTime.Minutes:D2}m"
                : $"{practiceTime.Minutes}m {practiceTime.Seconds:D2}s";

            var cards = new (string Title, string Value, string Sub)[]
            {
                ("Intentos", _dashboard.TotalAttempts.ToString(CultureInfo.InvariantCulture), $"{_dashboard.CompletedAttempts} ok · {_dashboard.FailedAttempts} fail"),
                ("Completado", $"{completionPct:F1}%", $"{_dashboard.UniqueBeatmaps} beatmaps únicos"),
                ("Tiempo Práctica", timeText, "Tiempo efectivo en mapa"),
                ("Precisión Pond.", $"{_dashboard.WeightedMeanAccuracy:F2}%", $"Prom. {_dashboard.MeanAccuracyPerAttempt:F2}% · Mejor {_dashboard.BestAccuracy:F2}%"),
                ("UR Combinada", _dashboard.CombinedUnstableRate.HasValue ? $"{_dashboard.CombinedUnstableRate.Value:F1}" : "—", "Chan/Welford exacto"),
                ("Offset Medio", _dashboard.CombinedMeanOffsetMs.HasValue ? $"{_dashboard.CombinedMeanOffsetMs.Value:+0.0;-0.0;0.0} ms" : "—", $"Early {_dashboard.TotalEarly} / Late {_dashboard.TotalLate}"),
                ("Ratio MA:PA", _dashboard.MaPaRatio.HasValue ? $"{_dashboard.MaPaRatio.Value:F2}:1" : "—", $"MAX {_dashboard.TotalPerfect} / 300 {_dashboard.TotalGreat}"),
                ("Pico KPS", $"{_dashboard.PeakKps}", $"Juicios: {_dashboard.TotalJudgements:N0}")
            };

            for (int i = 0; i < cards.Length; i++)
            {
                int cx = area.X + (i % cols) * (cardW + gap);
                int cy = area.Y + (i / cols) * (cardH + gap);
                var rect = new Rectangle(cx, cy, cardW, cardH);
                font.DrawBox(rect, p.Control * 0.9f);
                font.DrawBoxBorder(rect, p.Outline * 0.7f, 1);

                font.SetFontSize(layout.Compact ? 11 : 12);
                font.DrawText(cards[i].Title, new Vector2(rect.X + 8, rect.Y + 6), p.Muted);
                font.SetFontSize(layout.Compact ? 17 : 21);
                font.DrawText(cards[i].Value, new Vector2(rect.X + 8, rect.Y + (layout.Compact ? 20 : 23)), p.AccentText);
                font.SetFontSize(10);
                font.DrawText(font.FitText(cards[i].Sub, rect.Width - 14), new Vector2(rect.X + 8, rect.Bottom - 16), p.Muted);
            }

            // Gráfica de tendencia cronológica (Accuracy)
            int chartTop = area.Y + rows * (cardH + gap) + 8;
            int chartH = Math.Max(70, area.Bottom - chartTop);
            var chartRect = new Rectangle(area.X, chartTop, area.Width, chartH);
            font.DrawBox(chartRect, p.Canvas * 0.92f);
            font.DrawBoxBorder(chartRect, p.Outline * 0.75f, 1);

            font.SetFontSize(12);
            font.DrawText($"Tendencia reciente de precisión (últimos {_dashboard.RecentTrend.Count} intentos)",
                new Vector2(chartRect.X + 10, chartRect.Y + 6), p.Text);

            var pts = _dashboard.RecentTrend;
            if (pts.Count >= 1 && chartRect.Height > 42)
            {
                var plot = new Rectangle(chartRect.X + 14, chartRect.Y + 26, chartRect.Width - 28, chartRect.Height - 38);
                double minAcc = 100.0, maxAcc = 0.0;
                for (int i = 0; i < pts.Count; i++)
                {
                    if (pts[i].Accuracy < minAcc) minAcc = pts[i].Accuracy;
                    if (pts[i].Accuracy > maxAcc) maxAcc = pts[i].Accuracy;
                }
                minAcc = Math.Max(0.0, Math.Floor(minAcc - 2.0));
                maxAcc = Math.Min(100.0, Math.Ceiling(maxAcc + 1.0));
                double span = Math.Max(1.0, maxAcc - minAcc);

                int barW = Math.Max(3, (plot.Width - pts.Count) / Math.Max(1, pts.Count));
                for (int i = 0; i < pts.Count; i++)
                {
                    float norm = (float)Math.Clamp((pts[i].Accuracy - minAcc) / span, 0.05, 1.0);
                    int bh = Math.Max(3, (int)(plot.Height * norm));
                    int bx = plot.X + (pts.Count == 1 ? plot.Width / 2 : i * (plot.Width - barW) / Math.Max(1, pts.Count - 1));
                    int by = plot.Bottom - bh;
                    font.DrawBox(new Rectangle(bx, by, barW, bh), p.Accent * 0.85f);
                }
            }
        }

        private void DrawBeatmapsAndSessionsTab(TrueTypeFontRenderer font, OverlayLayout layout, UiPalette p)
        {
            int leftW = (int)(layout.Content.Width * 0.58f);
            var left = new Rectangle(layout.Content.X + 10, layout.Content.Y + 8, leftW - 14, layout.Content.Height - 16);
            var right = new Rectangle(left.Right + 12, left.Y, layout.Content.Right - (left.Right + 22), left.Height);

            font.SetFontSize(13);
            font.DrawText($"Beatmaps ({_beatmaps.Count}) · clic para filtrar", new Vector2(left.X, left.Y), p.AccentText);
            font.DrawText($"Sesiones recientes ({_sessions.Count})", new Vector2(right.X, right.Y), p.AccentText);

            int rowH = layout.Compact ? 34 : 38;
            int listTop = left.Y + 22;
            int visible = Math.Max(1, (left.Height - 24) / rowH);
            int maxScroll = Math.Max(0, _beatmaps.Count - visible);
            int start = Math.Clamp(_scrollOffset, 0, maxScroll);

            for (int i = 0; i < visible && start + i < _beatmaps.Count; i++)
            {
                var b = _beatmaps[start + i];
                var r = new Rectangle(left.X, listTop + i * rowH, left.Width, rowH - 3);
                bool selected = string.Equals(_filter.BeatmapKey, b.BeatmapKey, StringComparison.OrdinalIgnoreCase);
                font.DrawBox(r, selected ? p.Accent * 0.35f : p.Control * 0.75f);
                font.DrawBoxBorder(r, selected ? p.Accent : p.Outline * 0.5f, 1);

                font.SetFontSize(layout.Compact ? 11 : 12);
                string header = font.FitText($"{b.Title} [{b.DifficultyName}] ({b.KeyCount}K)", r.Width - 12);
                font.DrawText(header, new Vector2(r.X + 6, r.Y + 3), p.Text);
                font.SetFontSize(10);
                string urStr = b.CombinedUnstableRate.HasValue ? $"UR {b.CombinedUnstableRate.Value:F1}" : "UR —";
                string sub = $"{b.AttemptCount} int. · Mejor {b.BestAccuracy:F2}% · Media {b.MeanAccuracy:F2}% · {urStr}";
                font.DrawText(font.FitText(sub, r.Width - 12), new Vector2(r.X + 6, r.Y + (layout.Compact ? 17 : 20)), p.Muted);
            }

            int sStart = Math.Clamp(_scrollOffset, 0, Math.Max(0, _sessions.Count - visible));
            for (int i = 0; i < visible && sStart + i < _sessions.Count; i++)
            {
                var s = _sessions[sStart + i];
                var r = new Rectangle(right.X, listTop + i * rowH, right.Width, rowH - 3);
                font.DrawBox(r, p.Control * 0.65f);
                font.DrawBoxBorder(r, p.Outline * 0.45f, 1);

                font.SetFontSize(layout.Compact ? 11 : 12);
                font.DrawText($"{s.StartUtc.LocalDateTime:yyyy-MM-dd HH:mm} · {s.AttemptCount} int.", new Vector2(r.X + 6, r.Y + 3), p.Text);
                font.SetFontSize(10);
                string urStr = s.CombinedUnstableRate.HasValue ? $"UR {s.CombinedUnstableRate.Value:F1}" : "UR —";
                string sub = $"Media {s.MeanAccuracy:F2}% · Miss {s.TotalMisses} · {urStr}";
                font.DrawText(font.FitText(sub, r.Width - 12), new Vector2(r.X + 6, r.Y + (layout.Compact ? 17 : 20)), p.Muted);
            }
        }

        private void DrawColumnsAndTimingTab(TrueTypeFontRenderer font, OverlayLayout layout, UiPalette p)
        {
            var area = new Rectangle(layout.Content.X + 12, layout.Content.Y + 10, layout.Content.Width - 24, layout.Content.Height - 20);
            int topH = (int)(area.Height * 0.46f);
            var colRect = new Rectangle(area.X, area.Y, area.Width, topH - 6);
            var bottomLeft = new Rectangle(area.X, area.Y + topH + 4, (area.Width - 12) / 2, area.Height - topH - 4);
            var bottomRight = new Rectangle(bottomLeft.Right + 12, bottomLeft.Y, area.Right - (bottomLeft.Right + 12), bottomLeft.Height);

            // 1. Resumen por columna (prioriza historial filtrado; si está vacío y hay replay reconstruido, usa _liveColumns)
            var activeCols = _columns.Count > 0 ? _columns : _liveColumns;
            bool usingLiveCols = _columns.Count == 0 && _liveColumns.Count > 0;
            font.DrawBox(colRect, p.Canvas * 0.85f);
            font.DrawBoxBorder(colRect, p.Outline * 0.6f, 1);
            font.SetFontSize(13);
            string colHeader = usingLiveCols
                ? "Análisis por columna (reconstruido en Nullscent · UR: menor = más estable · Offset: - temprano / + tarde)"
                : "Análisis por columna (UR: menor = más estable · Offset: - temprano / + tarde · Miss%)";
            font.DrawText(font.FitText(colHeader, colRect.Width - 16), new Vector2(colRect.X + 8, colRect.Y + 6), p.AccentText);

            if (activeCols.Count == 0)
            {
                font.SetFontSize(12);
                font.DrawText("Sin métricas por columna para el filtro actual.", new Vector2(colRect.X + 10, colRect.Y + 32), p.Muted);
            }
            else
            {
                int colGap = 6;
                int cw = Math.Max(46, (colRect.Width - 16 - colGap * (activeCols.Count - 1)) / activeCols.Count);
                int ch = Math.Max(40, colRect.Height - 36);
                for (int i = 0; i < activeCols.Count; i++)
                {
                    var c = activeCols[i];
                    var cr = new Rectangle(colRect.X + 8 + i * (cw + colGap), colRect.Y + 28, cw, ch);
                    font.DrawBox(cr, p.Control * 0.85f);
                    font.DrawBoxBorder(cr, p.Outline * 0.5f, 1);

                    font.SetFontSize(12);
                    font.DrawText($"Col {c.Column + 1}", new Vector2(cr.X + 6, cr.Y + 4), p.AccentText);
                    font.SetFontSize(11);
                    font.DrawText(c.HitCount > 1 ? $"UR {c.UnstableRate:F1}" : "UR N/A", new Vector2(cr.X + 6, cr.Y + 22), p.Text);
                    font.DrawText(c.HitCount > 0 ? $"{c.MeanOffsetMs:+0.0;-0.0;0.0} ms" : "Offset N/A", new Vector2(cr.X + 6, cr.Y + 38), p.Text);
                    font.SetFontSize(10);
                    font.DrawText($"Miss {c.MissRate * 100.0:F1}%", new Vector2(cr.X + 6, cr.Y + 54), c.MissRate > 0.05 ? p.Error : p.Muted);
                    if (ch >= 88)
                        font.DrawText(font.FitText($"Tap:{c.TapCount}  LN-Ini:{c.LnHeadCount}  LN-Fin:{c.LnTailCount}", cr.Width - 10), new Vector2(cr.X + 6, cr.Y + 70), p.Muted);
                }
            }

            // 2. Histograma de timing + Tap / LN Head / LN Tail
            font.DrawBox(bottomLeft, p.Canvas * 0.85f);
            font.DrawBoxBorder(bottomLeft, p.Outline * 0.6f, 1);
            font.SetFontSize(12);
            string histTitle = string.IsNullOrEmpty(_liveContextLabel)
                ? "Histograma de timing (±150 ms) y Tap / LN"
                : $"Histograma (timing reconstruido en Nullscent) · {_liveContextLabel}";
            font.DrawText(font.FitText(histTitle, bottomLeft.Width - 16), new Vector2(bottomLeft.X + 8, bottomLeft.Y + 6), p.AccentText);

            if (_liveHistogram != null && _liveHistogram.TotalSamples > 0)
            {
                var plot = new Rectangle(bottomLeft.X + 10, bottomLeft.Y + 26, bottomLeft.Width - 20, Math.Max(30, bottomLeft.Height - 66));
                int bins = _liveHistogram.Counts.Length;
                int maxCount = Math.Max(1, _liveHistogram.MaxBinCount);
                float bw = plot.Width / (float)Math.Max(1, bins);
                for (int i = 0; i < bins; i++)
                {
                    int h = (int)MathF.Round((_liveHistogram.Counts[i] / (float)maxCount) * plot.Height);
                    if (h <= 0) continue;
                    int bx = plot.X + (int)MathF.Floor(i * bw);
                    int w = Math.Max(1, (int)MathF.Ceiling(bw) - 1);
                    font.DrawBox(new Rectangle(bx, plot.Bottom - h, w, h), p.Accent * 0.88f);
                }
                font.DrawBox(new Rectangle(plot.X + plot.Width / 2, plot.Y, 1, plot.Height), p.AccentText);

                if (_liveNoteKinds != null)
                {
                    font.SetFontSize(10);
                    string tapStr = _liveNoteKinds.Tap.HitCount > 0
                        ? $"Tap: {_liveNoteKinds.Tap.MeanOffsetMs:+0.0;-0.0;0.0}ms (UR {_liveNoteKinds.Tap.UnstableRate:F0})"
                        : "Tap: N/A";
                    string headStr = _liveNoteKinds.LongNoteHead.HitCount > 0
                        ? $"LN Head: {_liveNoteKinds.LongNoteHead.MeanOffsetMs:+0.0;-0.0;0.0}ms"
                        : "LN Head: N/A";
                    string tailStr = _liveNoteKinds.LongNoteTail.HitCount > 0
                        ? $"LN Tail: {_liveNoteKinds.LongNoteTail.MeanOffsetMs:+0.0;-0.0;0.0}ms"
                        : "LN Tail: N/A";
                    string nkLine = $"{tapStr}  |  {headStr}  |  {tailStr}";
                    font.DrawText(font.FitText(nkLine, bottomLeft.Width - 16), new Vector2(bottomLeft.X + 8, bottomLeft.Bottom - 20), p.Text);
                }
            }
            else
            {
                font.SetFontSize(11);
                font.DrawText("Abre Analítica desde Results (F9) tras una partida para ver el histograma detallado y desglose Tap/LN.",
                    new Vector2(bottomLeft.X + 10, bottomLeft.Y + 34), p.Muted);
            }

            // 3. Heatmap de errores (columnas × tiempo)
            font.DrawBox(bottomRight, p.Canvas * 0.85f);
            font.DrawBoxBorder(bottomRight, p.Outline * 0.6f, 1);
            font.SetFontSize(12);
            font.DrawText("Mapa de calor de errores (columnas × progreso)", new Vector2(bottomRight.X + 8, bottomRight.Y + 6), p.AccentText);

            if (_liveHeatmap != null && _liveHeatmap.KeyCount > 0 && _liveHeatmap.BucketCount > 0)
            {
                var grid = new Rectangle(bottomRight.X + 10, bottomRight.Y + 26, bottomRight.Width - 20, Math.Max(30, bottomRight.Height - 40));
                float cellW = grid.Width / (float)_liveHeatmap.BucketCount;
                float cellH = grid.Height / (float)_liveHeatmap.KeyCount;
                for (int c = 0; c < _liveHeatmap.KeyCount; c++)
                {
                    for (int b = 0; b < _liveHeatmap.BucketCount; b++)
                    {
                        float intensity = _liveHeatmap.Intensity[c, b];
                        Color col = Color.Lerp(p.Control * 0.6f, p.Error, intensity);
                        var cell = new Rectangle(
                            grid.X + (int)(b * cellW),
                            grid.Y + (int)(c * cellH),
                            Math.Max(1, (int)MathF.Ceiling(cellW) - 1),
                            Math.Max(1, (int)MathF.Ceiling(cellH) - 1));
                        font.DrawBox(cell, col);
                    }
                }
            }
            else
            {
                font.SetFontSize(11);
                font.DrawText("El mapa de calor se genera automáticamente al inspeccionar un intento desde Results.",
                    new Vector2(bottomRight.X + 10, bottomRight.Y + 34), p.Muted);
            }
        }

        private void DrawCompareTab(TrueTypeFontRenderer font, OverlayLayout layout, UiPalette p)
        {
            int listW = (int)(layout.Content.Width * 0.44f);
            var left = new Rectangle(layout.Content.X + 10, layout.Content.Y + 8, listW - 14, layout.Content.Height - 16);
            var right = new Rectangle(left.Right + 12, left.Y, layout.Content.Right - (left.Right + 22), left.Height);

            font.SetFontSize(12);
            font.DrawText("Clic: Candidato [B] · Shift+Clic: Base [A]", new Vector2(left.X, left.Y), p.AccentText);

            if (_filteredAttempts.Count < 2)
            {
                font.SetFontSize(13);
                font.DrawText("Se necesitan al menos 2 intentos filtrados para comparar.", new Vector2(right.X, right.Y + 26), p.Muted);
                return;
            }

            _candidateIdx = Math.Clamp(_candidateIdx, 0, _filteredAttempts.Count - 1);
            _baselineIdx = Math.Clamp(_baselineIdx, 0, _filteredAttempts.Count - 1);

            int rowH = layout.Compact ? 30 : 34;
            int listTop = left.Y + 22;
            int visible = Math.Max(1, (left.Height - 24) / rowH);
            int start = Math.Clamp(_scrollOffset, 0, Math.Max(0, _filteredAttempts.Count - visible));

            for (int i = 0; i < visible && start + i < _filteredAttempts.Count; i++)
            {
                int idx = start + i;
                var a = _filteredAttempts[idx];
                var r = new Rectangle(left.X, listTop + i * rowH, left.Width, rowH - 3);
                bool isCand = idx == _candidateIdx;
                bool isBase = idx == _baselineIdx;
                Color bg = isCand ? p.Accent * 0.35f : isBase ? p.Accent * 0.22f : p.Control * 0.72f;
                font.DrawBox(r, bg);
                font.DrawBoxBorder(r, (isCand || isBase) ? p.Accent : p.Outline * 0.45f, 1);

                string tag = isCand && isBase ? "[A/B] " : isCand ? "[B] " : isBase ? "[A] " : "";
                font.SetFontSize(11);
                string line = font.FitText($"{tag}{a.TimestampUtc.LocalDateTime:MM-dd HH:mm} · {a.Accuracy:F2}% · {a.Title}", r.Width - 10);
                font.DrawText(line, new Vector2(r.X + 6, r.Y + 7), p.Text);
            }

            // Panel de deltas
            var cmp = PlayerAnalyticsEngine.CompareAttempts(_filteredAttempts[_baselineIdx], _filteredAttempts[_candidateIdx]);
            font.DrawBox(right, p.Canvas * 0.85f);
            font.DrawBoxBorder(right, p.Outline * 0.6f, 1);

            int y = right.Y + 10;
            font.SetFontSize(14);
            font.DrawText("Comparación [B] frente a [A]", new Vector2(right.X + 12, y), p.AccentText);
            y += 28;

            font.SetFontSize(13);
            DrawDeltaLine(font, p, right.X + 12, ref y, "Precisión:", $"{cmp.DeltaAccuracy:+0.00;-0.00;0.00}%", cmp.DeltaAccuracy >= 0 ? p.AccentText : p.Error);
            DrawDeltaLine(font, p, right.X + 12, ref y, "Puntuación:", $"{cmp.DeltaScore:+#,0;-#,0;0}", cmp.DeltaScore >= 0 ? p.AccentText : p.Error);
            DrawDeltaLine(font, p, right.X + 12, ref y, "Combo máx.:", $"{cmp.DeltaMaxCombo:+0;-0;0}x", cmp.DeltaMaxCombo >= 0 ? p.AccentText : p.Error);
            DrawDeltaLine(font, p, right.X + 12, ref y, "Misses:", $"{cmp.DeltaMissCount:+0;-0;0}", cmp.DeltaMissCount <= 0 ? p.AccentText : p.Error);
            if (cmp.DeltaUnstableRate.HasValue)
                DrawDeltaLine(font, p, right.X + 12, ref y, "UR:", $"{cmp.DeltaUnstableRate.Value:+0.0;-0.0;0.0}", cmp.DeltaUnstableRate.Value <= 0 ? p.AccentText : p.Error);
            if (cmp.DeltaMeanOffsetMs.HasValue)
                DrawDeltaLine(font, p, right.X + 12, ref y, "Offset medio:", $"{cmp.DeltaMeanOffsetMs.Value:+0.0;-0.0;0.0} ms", p.Text);

            if (cmp.ColumnDeltas.Count > 0 && y + 36 < right.Bottom)
            {
                y += 10;
                font.SetFontSize(12);
                font.DrawText("Deltas por columna (ΔOffset / ΔStdDev / ΔMiss):", new Vector2(right.X + 12, y), p.Muted);
                y += 20;
                font.SetFontSize(11);
                foreach (var cd in cmp.ColumnDeltas)
                {
                    if (y + 18 > right.Bottom) break;
                    font.DrawText($"Col {cd.Column + 1}: {cd.DeltaMeanOffsetMs:+0.0;-0.0;0.0} ms · σ {cd.DeltaStdDevMs:+0.0;-0.0;0.0} · Miss {cd.DeltaMissCount:+0;-0;0}",
                        new Vector2(right.X + 16, y), p.Text);
                    y += 18;
                }
            }
        }

        private static void DrawDeltaLine(TrueTypeFontRenderer font, UiPalette p, int x, ref int y, string label, string value, Color valueColor)
        {
            font.DrawText(label, new Vector2(x, y), p.Muted);
            font.DrawText(value, new Vector2(x + 120, y), valueColor);
            y += 22;
        }

        private static void DrawButton(TrueTypeFontRenderer font, UiPalette p, Rectangle rect, string label, Point mousePos, Color bg, Color fg, int fontSize)
        {
            bool hover = rect.Contains(mousePos);
            font.DrawBox(rect, hover ? Color.Lerp(bg, Color.White, 0.12f) : bg);
            font.DrawBoxBorder(rect, p.Outline, 1);
            font.SetFontSize(fontSize);
            string fitted = font.FitText(label, Math.Max(20, rect.Width - 10));
            var sz = font.MeasureText(fitted);
            font.DrawText(fitted, new Vector2(rect.X + (rect.Width - sz.X) * 0.5f, rect.Y + (rect.Height - sz.Y) * 0.5f), fg);
        }

        private void TriggerReload()
        {
            CancelPendingQuery();
            _queryCts = new CancellationTokenSource();
            _isLoading = true;
            _lastError = null;
            _pendingTask = _queryService.QueryFullSnapshotAsync(_filter, _queryCts.Token);
            if (!_hasExplicitLiveContext)
            {
                string? bKey = _filter.BeatmapKey;
                _pendingTimingSnapTask = Task.Run(() => TimingSnapshotService.Instance.FindLatest(null, bKey), _queryCts.Token);
            }
        }

        private void PollPendingQuery()
        {
            if (_pendingTimingSnapTask != null && _pendingTimingSnapTask.IsCompleted)
            {
                var snapTask = _pendingTimingSnapTask;
                _pendingTimingSnapTask = null;
                if (!snapTask.IsCanceled && !snapTask.IsFaulted && snapTask.Result != null && !_hasExplicitLiveContext)
                {
                    var snap = snapTask.Result;
                    _liveHistogram = snap.ToHistogram();
                    _liveHeatmap = snap.ToHeatmap();
                    _liveNoteKinds = snap.NoteKinds;
                    _liveContextLabel = "Último snapshot persistido";
                }
            }

            if (_pendingTask == null || !_pendingTask.IsCompleted) return;
            var completed = _pendingTask;
            _pendingTask = null;
            _isLoading = false;

            if (completed.IsCanceled) return;
            if (completed.IsFaulted)
            {
                _lastError = completed.Exception?.GetBaseException().Message ?? "Error desconocido";
                return;
            }

            var res = completed.Result;
            _dashboard = res.Dashboard;
            _beatmaps = res.Beatmaps;
            _sessions = res.Sessions;
            _columns = res.Columns;
            _filteredAttempts = res.Filtered;
            _candidateIdx = 0;
            _baselineIdx = _filteredAttempts.Count > 1 ? 1 : 0;
        }

        private void ExportCsvDialog()
        {
            try
            {
                using var sfd = new System.Windows.Forms.SaveFileDialog
                {
                    Title = "Exportar analítica a CSV",
                    Filter = "CSV (*.csv)|*.csv",
                    FileName = $"nullscent_analytics_{DateTime.Now:yyyyMMdd_HHmm}.csv"
                };
                if (sfd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    AnalyticsExportService.ExportCsvAtomic(sfd.FileName, _filteredAttempts);
                    _game.Notify($"Analítica exportada: {Path.GetFileName(sfd.FileName)}");
                }
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo exportar el archivo CSV.", NoticeKind.Error, ex);
            }
        }

        private void ExportJsonDialog()
        {
            try
            {
                using var sfd = new System.Windows.Forms.SaveFileDialog
                {
                    Title = "Exportar analítica a JSON",
                    Filter = "JSON (*.json)|*.json",
                    FileName = $"nullscent_analytics_{DateTime.Now:yyyyMMdd_HHmm}.json"
                };
                if (sfd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    AnalyticsExportService.ExportJsonAtomic(sfd.FileName, _filteredAttempts, _filter);
                    _game.Notify($"Analítica exportada: {Path.GetFileName(sfd.FileName)}");
                }
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo exportar el archivo JSON.", NoticeKind.Error, ex);
            }
        }

        private void CancelPendingQuery()
        {
            try { _queryCts?.Cancel(); } catch { }
            _queryCts?.Dispose();
            _queryCts = null;
            _pendingTask = null;
            _isLoading = false;
        }

        private bool KeyPressed(KeyboardState current, Keys key) => current.IsKeyDown(key) && _prevKey.IsKeyUp(key);

        public void Dispose() => CancelPendingQuery();
    }
}
