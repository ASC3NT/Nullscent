#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Core;
using Nullscent.Core.Analytics;
using Nullscent.Core.Scores;
using System;
using System.Collections.Generic;

namespace Nullscent.UI.SongSelect
{
    /// <summary>
    /// Callbacks del componente del panel izquierdo hacia SongSelectScreen (coordinador).
    /// </summary>
    internal sealed class SongSelectLeftPanelCallbacks
    {
        public required Action<UnifiedScoreEntry> OpenScoreDetails { get; init; }
        public required Action OpenExpandedHistory { get; init; }
        public required Action ToggleFavorite { get; init; }
        public required Action TogglePracticeList { get; init; }
        public required Action<double> ApplySuggestedRate { get; init; }
        public required Action<string> SelectBeatmapByPath { get; init; }
        public required Action<string> DismissRecommendation { get; init; }
    }

    /// <summary>
    /// Componente independiente y modular del panel izquierdo de Song Select (Fase 9N-B / 9N-J).
    /// - Portada adaptable al espacio disponible (800x600 hasta ultrawide).
    /// - Dificultad seleccionada vs dificultad máxima del conjunto claramente diferenciadas.
    /// - Barra visual de proporción Tap/LN.
    /// - Botones de Favorito y Lista de práctica.
    /// - Historial unificado virtualizado y desplazable (rueda + clic + teclado), con filtros de origen,
    ///   ordenamiento, badges de cliente (NS/STABLE/LAZER/OSR) e indicador de replay disponible.
    /// - Tarjeta opcional de recomendación inteligente de práctica (descartable).
    /// - 100% localizado al español y libre de truncamientos innecesarios.
    /// </summary>
    internal sealed class SongSelectLeftPanelComponent
    {
        private readonly SongSelectLeftPanelState _state;
        private readonly SongSelectLeftPanelCallbacks _callbacks;

        // Geometría interactiva calculada en Draw y reutilizada en HandleInput
        private Rectangle _panelBounds;
        private Rectangle _favBtn;
        private Rectangle _practiceBtn;
        private Rectangle _originFilterBtn;
        private Rectangle _sortBtn;
        private Rectangle _replayFilterBtn;
        private Rectangle _expandHistoryBtn;
        private Rectangle _emptyConnectBtn;
        private Rectangle _scoreListViewport;
        private Rectangle _recCardBounds;
        private Rectangle _recActionBtn;
        private Rectangle _recDismissBtn;
        private PracticeRecommendation? _visibleRec;

        private readonly List<(Rectangle Bounds, int ScoreIndex)> _visibleScoreRows = new(32);

        public SongSelectLeftPanelState State => _state;

        public SongSelectLeftPanelComponent(SongSelectLeftPanelState state, SongSelectLeftPanelCallbacks callbacks)
        {
            _state = state;
            _callbacks = callbacks;
        }

        public bool HandleInput(Point mousePos, bool leftClicked, int scrollWheelDelta, KeyboardState key, KeyboardState prevKey)
        {
            if (!_panelBounds.Contains(mousePos))
                return false;

            // Desplazamiento virtualizado del historial de puntuaciones con rueda del mouse
            if (scrollWheelDelta != 0 && _scoreListViewport.Contains(mousePos) && _state.Scores.Count > 0)
            {
                int delta = scrollWheelDelta > 0 ? -1 : 1;
                int visibleRows = Math.Max(1, _scoreListViewport.Height / 42);
                int maxScroll = Math.Max(0, _state.Scores.Count - visibleRows);
                _state.ScoreScrollOffset = Math.Clamp(_state.ScoreScrollOffset + delta, 0, maxScroll);
                return true;
            }

            // Navegación por teclado cuando hay foco en el panel izquierdo (PageUp/PageDown sobre puntuaciones)
            bool Pressed(Keys k) => key.IsKeyDown(k) && prevKey.IsKeyUp(k);
            if (Pressed(Keys.H) && (key.IsKeyDown(Keys.LeftControl) || key.IsKeyDown(Keys.RightControl)))
            {
                _callbacks.OpenExpandedHistory();
                return true;
            }

            if (!leftClicked) return false;

            if (!_favBtn.IsEmpty && _favBtn.Contains(mousePos))
            {
                _callbacks.ToggleFavorite();
                return true;
            }
            if (!_practiceBtn.IsEmpty && _practiceBtn.Contains(mousePos))
            {
                _callbacks.TogglePracticeList();
                return true;
            }
            if (!_originFilterBtn.IsEmpty && _originFilterBtn.Contains(mousePos))
            {
                _state.CycleOriginFilter();
                return true;
            }
            if (!_sortBtn.IsEmpty && _sortBtn.Contains(mousePos))
            {
                _state.CycleSortField();
                return true;
            }
            if (!_replayFilterBtn.IsEmpty && _replayFilterBtn.Contains(mousePos))
            {
                _state.ToggleOnlyWithReplay();
                return true;
            }
            if (!_expandHistoryBtn.IsEmpty && _expandHistoryBtn.Contains(mousePos))
            {
                _callbacks.OpenExpandedHistory();
                return true;
            }
            if (!_emptyConnectBtn.IsEmpty && _emptyConnectBtn.Contains(mousePos))
            {
                _callbacks.OpenExpandedHistory();
                return true;
            }

            // Recomendación inteligente (acción sugerida o descartar)
            if (_visibleRec != null)
            {
                if (!_recDismissBtn.IsEmpty && _recDismissBtn.Contains(mousePos))
                {
                    _callbacks.DismissRecommendation(_visibleRec.Id);
                    _state.Invalidate();
                    return true;
                }
                if (!_recActionBtn.IsEmpty && _recActionBtn.Contains(mousePos))
                {
                    if (_visibleRec.SuggestedRate.HasValue)
                        _callbacks.ApplySuggestedRate(_visibleRec.SuggestedRate.Value);
                    else if (!string.IsNullOrEmpty(_visibleRec.SuggestedBeatmapPath))
                        _callbacks.SelectBeatmapByPath(_visibleRec.SuggestedBeatmapPath);
                    else
                        _callbacks.OpenExpandedHistory();
                    return true;
                }
            }

            // Clic en fila de puntuación virtualizada
            for (int i = 0; i < _visibleScoreRows.Count; i++)
            {
                var (rect, scoreIdx) = _visibleScoreRows[i];
                if (rect.Contains(mousePos) && scoreIdx >= 0 && scoreIdx < _state.Scores.Count)
                {
                    _state.FocusedScoreIndex = scoreIdx;
                    _callbacks.OpenScoreDetails(_state.Scores[scoreIdx]);
                    return true;
                }
            }

            return false;
        }

        public void Draw(
            UiContext ui,
            SpriteBatch spriteBatch,
            Rectangle panelRect,
            BeatmapSet selectedSet,
            BeatmapDifficulty? selectedDiff,
            Texture2D? coverTexture,
            double starRate,
            Point mousePos)
        {
            _panelBounds = panelRect;
            _visibleScoreRows.Clear();
            _visibleRec = null;
            _favBtn = Rectangle.Empty;
            _practiceBtn = Rectangle.Empty;
            _originFilterBtn = Rectangle.Empty;
            _sortBtn = Rectangle.Empty;
            _replayFilterBtn = Rectangle.Empty;
            _expandHistoryBtn = Rectangle.Empty;
            _emptyConnectBtn = Rectangle.Empty;
            _scoreListViewport = Rectangle.Empty;
            _recCardBounds = Rectangle.Empty;
            _recActionBtn = Rectangle.Empty;
            _recDismissBtn = Rectangle.Empty;

            var palette = ui.Theme.Colors;
            int pad = panelRect.Width < 340 ? 12 : 16;
            int x = panelRect.X + pad;
            int y = panelRect.Y + 12;
            int innerW = Math.Max(180, panelRect.Width - pad * 2);
            int panelBottom = panelRect.Bottom - 10;

            ui.Font.DrawBox(panelRect, palette.Panel);
            ui.Font.DrawBoxBorder(panelRect, palette.Outline, 1);

            // 1. Portada adaptable (más compacta en 800x600 para maximizar espacio de puntuaciones)
            int coverH = Math.Clamp((int)(panelRect.Height * 0.21f), 84, 156);
            var coverRect = new Rectangle(x, y, innerW, coverH);
            ui.Font.DrawBox(coverRect, palette.Canvas);
            if (coverTexture != null && !coverTexture.IsDisposed)
            {
                float imgAspect = coverTexture.Width / (float)Math.Max(1, coverTexture.Height);
                float boxAspect = coverRect.Width / (float)Math.Max(1, coverRect.Height);
                Rectangle src;
                if (imgAspect > boxAspect)
                {
                    int w = (int)(coverTexture.Height * boxAspect);
                    src = new Rectangle((coverTexture.Width - w) / 2, 0, w, coverTexture.Height);
                }
                else
                {
                    int h = (int)(coverTexture.Width / boxAspect);
                    src = new Rectangle(0, (coverTexture.Height - h) / 2, coverTexture.Width, h);
                }
                spriteBatch.Draw(coverTexture, coverRect, src, Color.White * 0.92f);
            }
            // Degradado inferior sobre portada para título + artista compactos y legibles
            var bannerRect = new Rectangle(coverRect.X, coverRect.Bottom - 46, coverRect.Width, 46);
            ui.Font.DrawBox(bannerRect, Color.Black * 0.70f);
            ui.Use(UiType.Lead);
            ui.Font.DrawText(ui.Font.FitText(selectedSet.DisplayTitle, innerW - 16), bannerRect.X + 8, bannerRect.Y + 4, Color.White);
            ui.Use(UiType.Label);
            ui.Font.DrawText(ui.Font.FitText(selectedSet.DisplayArtist, innerW - 16), bannerRect.X + 8, bannerRect.Y + 26, Color.White * 0.80f);
            ui.Font.DrawBoxBorder(coverRect, palette.Outline, 1);

            y = coverRect.Bottom + 8;

            if (selectedDiff == null) return;

            // 2. Dificultad seleccionada vs Dificultad máxima del conjunto (indicando si es provisional)
            double? selStars = selectedDiff.StarRatings?.AtRate(starRate);
            double? maxSetStars = selectedSet.MaxStarsAt(starRate);
            bool anyUnrated = false;
            for (int d = 0; d < selectedSet.Difficulties.Count; d++)
            {
                if (!selectedSet.Difficulties[d].StarRatings.HasValue) { anyUnrated = true; break; }
            }
            string selStarsStr = selStars.HasValue ? $"{selStars.Value:F2}★" : "…★";
            string maxSetStr = maxSetStars.HasValue && selectedSet.Difficulties.Count > 1
                ? (anyUnrated ? $" (Máx. provisional: {maxSetStars.Value:F2}★)" : $" (Máx. set: {maxSetStars.Value:F2}★)")
                : "";

            ui.Use(UiType.Section);
            string diffTitle = $"{selectedDiff.KeyCount}K · {selectedDiff.DifficultyName}";
            ui.Font.DrawText(ui.Font.FitText(diffTitle, innerW - 115), x, y, palette.AccentText);
            ui.Font.DrawTextRight(selStarsStr, x + innerW, y, palette.Rating);
            y += 20;

            // 3. Metadatos compactos en español (BPM, Duración, Objetos, OD, HP, Máx set)
            double effBpm = selectedDiff.BPM * starRate;
            int effLen = (int)Math.Round(selectedDiff.Length / Math.Max(0.5, starRate));
            string rateStr = Math.Abs(starRate - 1.0) >= 0.005 ? $" · {starRate:0.00}x" : "";
            string metaLine = $"BPM {effBpm:F0} · {FormatTime(effLen)} · {selectedDiff.ObjectCount} obj · OD {selectedDiff.OverallDifficulty:F1} · HP {selectedDiff.HPDrainRate:F1}{rateStr}{maxSetStr}";
            ui.Use(UiType.Label);
            ui.Font.DrawText(ui.Font.FitText(metaLine, innerW), x, y, palette.Secondary);
            y += 18;

            // 4. Barra gráfica de proporción Tap / LN
            if (selectedDiff.TapNoteCount.HasValue && selectedDiff.LongNoteCount.HasValue)
            {
                int taps = selectedDiff.TapNoteCount.Value;
                int lns = selectedDiff.LongNoteCount.Value;
                int total = Math.Max(1, taps + lns);
                float lnRatio = Math.Clamp((float)lns / total, 0f, 1f);
                var barRect = new Rectangle(x, y + 2, innerW, 10);
                ui.Font.DrawBox(barRect, palette.Accent * 0.65f); // Tap
                if (lnRatio > 0.001f)
                {
                    int lnW = Math.Max(2, (int)(barRect.Width * lnRatio));
                    ui.Font.DrawBox(new Rectangle(barRect.Right - lnW, barRect.Y, lnW, barRect.Height), palette.Highlight * 0.85f); // LN
                }
                ui.Font.DrawBoxBorder(barRect, palette.Outline, 1);
                y += 15;
                string compText = $"Tap: {taps} ({(1f - lnRatio) * 100f:0.#}%)   ·   LN: {lns} ({lnRatio * 100f:0.#}%)";
                ui.Font.DrawText(ui.Font.FitText(compText, innerW), x, y, palette.Muted);
                y += 17;
            }

            // 5. Botones Favorito y Lista de práctica
            bool isFav = PracticeCollectionsStore.Instance.IsFavorite(selectedDiff);
            bool inPractice = PracticeCollectionsStore.Instance.IsInList(PracticeCollectionsStore.DefaultPracticeList, selectedDiff);
            int actionGap = 8;
            int actionW = (innerW - actionGap) / 2;
            int actionH = 28;
            if (y + actionH <= panelBottom)
            {
                _favBtn = new Rectangle(x, y, actionW, actionH);
                _practiceBtn = new Rectangle(x + actionW + actionGap, y, innerW - actionW - actionGap, actionH);
                UiButton.Draw(ui, _favBtn, isFav ? "★ Favorito" : "☆ Favorito", active: isFav, hovered: _favBtn.Contains(mousePos), role: UiType.Label);
                UiButton.Draw(ui, _practiceBtn, inPractice ? "✓ En Práctica" : "+ Lista Práctica", active: inPractice, hovered: _practiceBtn.Contains(mousePos), role: UiType.Label);
                y += actionH + 8;
            }

            // 6. Recomendación inteligente compacta (multilínea sin truncamiento brusco, opcional y descartable)
            if (_state.Recommendations.Count > 0 && y + 122 < panelBottom)
            {
                var rec = _state.Recommendations[0];
                _visibleRec = rec;
                int recH = 68;
                _recCardBounds = new Rectangle(x, y, innerW, recH);
                ui.Font.DrawBox(_recCardBounds, palette.Accent * 0.12f);
                ui.Font.DrawBoxBorder(_recCardBounds, palette.Accent * 0.50f, 1);

                _recDismissBtn = new Rectangle(_recCardBounds.Right - 24, _recCardBounds.Y + 4, 20, 20);
                _recActionBtn = new Rectangle(_recCardBounds.Right - 96, _recCardBounds.Bottom - 24, 90, 20);

                ui.Use(UiType.Label);
                ui.Font.DrawText(ui.Font.FitText(rec.Title, innerW - 34), _recCardBounds.X + 8, _recCardBounds.Y + 5, palette.AccentText);

                // Dos líneas limpias para la explicación en panel compacto
                int descW = Math.Max(80, innerW - 108);
                string[] words = rec.WhyGenerated.Split(' ');
                string l1 = "", l2 = "";
                bool onSecond = false;
                for (int wIdx = 0; wIdx < words.Length; wIdx++)
                {
                    string word = words[wIdx];
                    if (!onSecond)
                    {
                        string cand = l1.Length == 0 ? word : $"{l1} {word}";
                        if (ui.Font.MeasureText(cand).X <= descW || l1.Length == 0) l1 = cand;
                        else { onSecond = true; l2 = word; }
                    }
                    else
                    {
                        string cand = l2.Length == 0 ? word : $"{l2} {word}";
                        if (ui.Font.MeasureText(cand).X <= descW) l2 = cand;
                        else break;
                    }
                }
                ui.Font.DrawText(l1, _recCardBounds.X + 8, _recCardBounds.Y + 24, palette.Text * 0.90f);
                if (l2.Length > 0)
                    ui.Font.DrawText(l2, _recCardBounds.X + 8, _recCardBounds.Y + 42, palette.Text * 0.85f);

                ui.Font.DrawBox(_recDismissBtn, _recDismissBtn.Contains(mousePos) ? palette.Hover : palette.Control);
                ui.Font.DrawText("×", _recDismissBtn.X + 6, _recDismissBtn.Y + 2, palette.Secondary);

                string actLabel = rec.SuggestedRate.HasValue ? $"Usar {rec.SuggestedRate.Value:0.00}x"
                    : !string.IsNullOrEmpty(rec.SuggestedBeatmapPath) ? "Ir al mapa"
                    : "Ver detalle";
                UiButton.Draw(ui, _recActionBtn, actLabel, active: true, hovered: _recActionBtn.Contains(mousePos), role: UiType.Label);

                y = _recCardBounds.Bottom + 8;
            }

            // 7. Cabecera de Historial Unificado + filtros rápidos + botón Ampliar
            if (y + 56 > panelBottom) return;

            var syncStatus = UnifiedScoreLibraryService.Instance.GetStatus();
            ui.Use(UiType.Section);
            string headerTxt = $"HISTORIAL ({_state.Scores.Count})";
            ui.Font.DrawText(headerTxt, x, y + 3, palette.AccentText);

            _expandHistoryBtn = new Rectangle(x + innerW - 134, y, 134, 24);
            UiButton.Draw(ui, _expandHistoryBtn, syncStatus.IsSyncing ? "Sincronizando…" : "Historial y osu!",
                active: false, hovered: _expandHistoryBtn.Contains(mousePos), role: UiType.Label);
            y += 28;

            // Barra compacta de filtros: Origen | Orden | Solo Replay
            int fGap = 6;
            int fW = (innerW - fGap * 2) / 3;
            int fH = 24;
            _originFilterBtn = new Rectangle(x, y, fW, fH);
            _sortBtn = new Rectangle(_originFilterBtn.Right + fGap, y, fW, fH);
            _replayFilterBtn = new Rectangle(_sortBtn.Right + fGap, y, innerW - (fW + fGap) * 2, fH);

            UiButton.Draw(ui, _originFilterBtn, $"Origen: {_state.OriginFilterLabel}",
                active: _state.OriginFilter.HasValue, hovered: _originFilterBtn.Contains(mousePos), role: UiType.Label);
            UiButton.Draw(ui, _sortBtn, $"Orden: {_state.SortFieldLabel}",
                active: false, hovered: _sortBtn.Contains(mousePos), role: UiType.Label);
            UiButton.Draw(ui, _replayFilterBtn, _state.OnlyWithReplay ? "Replay: Sí" : "Replay: Todos",
                active: _state.OnlyWithReplay, hovered: _replayFilterBtn.Contains(mousePos), role: UiType.Label);
            y += fH + 6;

            // 8. Lista virtualizada y desplazable de puntuaciones (ocupa todo el resto del panel vertical)
            int availH = panelBottom - y;
            if (availH < 36) return;

            _scoreListViewport = new Rectangle(x, y, innerW, availH);
            if (_state.Scores.Count == 0)
            {
                ui.Font.DrawBox(_scoreListViewport, palette.Canvas * 0.65f);
                ui.Font.DrawBoxBorder(_scoreListViewport, palette.Outline, 1);
                ui.Use(UiType.Label);
                string emptyMsg = _state.OriginFilter.HasValue || _state.OnlyWithReplay
                    ? "Sin puntuaciones con estos filtros."
                    : "Sin puntuaciones aún. Juega este mapa o importa tus partidas de osu!.";
                ui.Font.DrawText(ui.Font.FitText(emptyMsg, innerW - 16), x + 8, y + 10, palette.Muted);
                if (availH >= 66)
                {
                    _emptyConnectBtn = new Rectangle(x + 8, y + 32, Math.Min(230, innerW - 16), 26);
                    UiButton.Draw(ui, _emptyConnectBtn, "Conectar osu! / Importar .osr", active: true, hovered: _emptyConnectBtn.Contains(mousePos), role: UiType.Label);
                }
                return;
            }

            int rowH = 40;
            int rowGap = 4;
            int stride = rowH + rowGap;
            int maxRows = Math.Max(1, availH / stride);
            int maxScroll = Math.Max(0, _state.Scores.Count - maxRows);
            _state.ScoreScrollOffset = Math.Clamp(_state.ScoreScrollOffset, 0, maxScroll);

            int endIdx = Math.Min(_state.Scores.Count, _state.ScoreScrollOffset + maxRows);
            int rowY = y;

            for (int idx = _state.ScoreScrollOffset; idx < endIdx; idx++)
            {
                var sc = _state.Scores[idx];
                var rowRect = new Rectangle(x, rowY, innerW - (maxScroll > 0 ? 8 : 0), rowH);
                _visibleScoreRows.Add((rowRect, idx));

                bool hovered = rowRect.Contains(mousePos);
                bool focused = idx == _state.FocusedScoreIndex;
                ui.Font.DrawBox(rowRect, hovered ? palette.Hover : palette.Control);
                ui.Font.DrawBoxBorder(rowRect, hovered || focused ? palette.Accent : palette.Outline, hovered || focused ? 2 : 1);

                // Badge de origen (NS / STABLE / LAZER / OSR)
                Color originBg = sc.Origin switch
                {
                    ScoreOrigin.Nullscent => palette.Accent * 0.30f,
                    ScoreOrigin.OsuStable => new Color(230, 110, 165) * 0.30f,
                    ScoreOrigin.OsuLazer => new Color(110, 180, 255) * 0.30f,
                    _ => palette.Highlight * 0.25f
                };
                var badgeRect = new Rectangle(rowRect.X + 6, rowRect.Y + 6, 48, 15);
                ui.Font.DrawBox(badgeRect, originBg);
                ui.Use(UiType.Label);
                ui.Font.DrawText(sc.OriginShortTag, badgeRect.X + 4, badgeRect.Y + 1, palette.Text);

                // Grado
                Color gradeCol = sc.Grade.Contains("SS") || sc.Grade.Contains("S") ? palette.Rating : palette.Secondary;
                if (sc.Grade.Contains("XH") || sc.Grade.Contains("SH")) gradeCol = palette.Highlight;
                ui.Use(UiType.Section);
                ui.Font.DrawText(sc.Grade, rowRect.X + 60, rowRect.Y + 4, gradeCol);

                // Línea 1: Puntuación + Precisión + Combo + Mods
                string modsPart = sc.Mods == "None" ? "" : $" +{sc.Mods}";
                string ratePart = Math.Abs(sc.EffectiveRate - 1.0) >= 0.005 ? $" {sc.EffectiveRate:0.00}x" : "";
                string topLine = $"#{idx + 1}  {sc.OriginalScore:N0} · {sc.OriginalAccuracy:F2}% · {sc.MaxCombo}x{modsPart}{ratePart}";
                ui.Use(UiType.Label);
                ui.Font.DrawText(ui.Font.FitText(topLine, Math.Max(60, rowRect.Width - 104)), rowRect.X + 94, rowRect.Y + 4, palette.Text);

                // Línea 2: Sistema de puntuación · Fecha · UR/Replay status
                string urPart = sc.EffectiveUnstableRate.HasValue
                    ? $"UR {sc.EffectiveUnstableRate.Value:F0}{(sc.TimingProvenance == MetricProvenance.Reconstructed || sc.HasReconstruction ? " (rec.)" : "")}"
                    : sc.ReplayStatusLabel;
                string subLine = $"{sc.ScoreSystemLabel} · {sc.PlayedAtUtc.ToLocalTime():dd/MM/yy} · {urPart}";
                ui.Font.DrawText(ui.Font.FitText(subLine, Math.Max(60, rowRect.Width - 14)), rowRect.X + 6, rowRect.Y + 23, palette.Muted);

                rowY += stride;
            }

            // Barra de desplazamiento visual cuando hay más puntuaciones que filas visibles
            if (maxScroll > 0)
            {
                var track = new Rectangle(x + innerW - 5, y, 5, availH);
                ui.Font.DrawBox(track, palette.Track);
                float ratio = (float)maxRows / _state.Scores.Count;
                int thumbH = Math.Max(20, (int)(availH * ratio));
                int thumbY = y + (int)((availH - thumbH) * ((float)_state.ScoreScrollOffset / maxScroll));
                ui.Font.DrawBox(new Rectangle(track.X, thumbY, track.Width, thumbH), palette.Accent);
            }
        }

        private static string FormatTime(int ms)
        {
            if (ms <= 0) return "0:00";
            var ts = TimeSpan.FromMilliseconds(ms);
            return $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
        }
    }
}
