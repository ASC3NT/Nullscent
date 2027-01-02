#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Beatmap;
using Nullscent.Core;
using Nullscent.Core.Analytics;
using Nullscent.Core.Scores;
using Nullscent.Rulesets.Mania.Replays;
using Nullscent.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace Nullscent.Screens
{
    /// <summary>
    /// Vista dedicada ampliada del Historial Unificado de Puntuaciones, Recomendaciones de Práctica
    /// y Asistente de Conexión con osu! (Fases 9N-B, 9N-G, 9N-H, 9N-J).
    /// 0 coste en Update/Draw cuando está cerrada.
    /// </summary>
    internal sealed class UnifiedScoreHistoryOverlay
    {
        public enum OverlayTab { History = 0, Recommendations = 1, ConnectOsu = 2 }

        private readonly Game1 _game;
        private readonly PracticeRecommendationEngine _recEngine;
        private readonly ReplayAnalysisCoordinator _analysisCoordinator = new();

        private bool _isOpen;
        private OverlayTab _tab = OverlayTab.History;
        private BeatmapDifficulty? _difficulty;
        private double _currentRate = 1.0;
        private IReadOnlyList<BeatmapDifficulty>? _libraryCandidates;

        private ScoreOrigin? _originFilter;
        private ScoreSystemKind? _systemFilter;
        private ScoreSortField _sortBy = ScoreSortField.Score;
        private bool _sortDesc = true;
        private bool _onlyReplay;

        private List<UnifiedScoreEntry> _scores = new();
        private IReadOnlyList<PracticeRecommendation> _recs = Array.Empty<PracticeRecommendation>();
        private int _scrollOffset;
        private int _recScrollOffset;
        private int _selectedIndex = -1;
        private string? _reconstructionMessage;
        private UnifiedScoreEntry? _pendingOpenAnalyticsEntry;

        private Action<UnifiedScoreEntry>? _onPlayReplay;
        private Action<double>? _onApplyRate;
        private Action<string>? _onSelectBeatmapPath;

        private KeyboardState _prevKey;
        private MouseState _prevMouse;

        // Geometría compartida
        private Rectangle _root;
        private Rectangle _closeBtn;
        private readonly Rectangle[] _tabBtns = new Rectangle[3];
        private Rectangle _originBtn, _systemBtn, _sortBtn, _replayBtn, _importBtn, _syncBtn;
        private Rectangle _listRect, _detailRect;
        private Rectangle _reconstructBtn, _analyticsBtn, _watchReplayBtn, _attachOsrBtn;
        private Rectangle _detectOsuBtn, _browseOsuBtn, _connectImportBtn, _connectSyncBtn;
        private readonly List<(Rectangle Rect, int Index)> _rowBounds = new(64);
        private readonly List<(Rectangle ApplyRect, Rectangle DismissRect, PracticeRecommendation Rec)> _recBtns = new(16);

        public bool IsOpen => _isOpen;

        public UnifiedScoreHistoryOverlay(Game1 game, PracticeRecommendationEngine recEngine)
        {
            _game = game;
            _recEngine = recEngine;
        }

        public void Open(
            BeatmapDifficulty? difficulty,
            double currentRate,
            IReadOnlyList<BeatmapDifficulty>? libraryCandidates,
            UnifiedScoreEntry? preselectScore = null,
            OverlayTab initialTab = OverlayTab.History,
            Action<UnifiedScoreEntry>? onPlayReplay = null,
            Action<double>? onApplyRate = null,
            Action<string>? onSelectBeatmapPath = null)
        {
            _isOpen = true;
            _difficulty = difficulty;
            _currentRate = currentRate;
            _libraryCandidates = libraryCandidates;
            _tab = initialTab;
            _onPlayReplay = onPlayReplay;
            _onApplyRate = onApplyRate;
            _onSelectBeatmapPath = onSelectBeatmapPath;
            _reconstructionMessage = null;
            _pendingOpenAnalyticsEntry = null;
            _recScrollOffset = 0;
            _analysisCoordinator.CancelActive();

            RefreshData();
            if (preselectScore != null)
            {
                int idx = _scores.FindIndex(s => s.StableId == preselectScore.StableId);
                _selectedIndex = idx >= 0 ? idx : (_scores.Count > 0 ? 0 : -1);
            }
            else
            {
                _selectedIndex = _scores.Count > 0 ? 0 : -1;
            }

            _prevKey = Keyboard.GetState();
            _prevMouse = _game.GetUiMouseState();
        }

        public void Close()
        {
            _isOpen = false;
            _pendingOpenAnalyticsEntry = null;
            _analysisCoordinator.CancelActive();
        }

        private void RefreshData()
        {
            if (_difficulty == null)
            {
                _scores = new List<UnifiedScoreEntry>();
                _recs = Array.Empty<PracticeRecommendation>();
                _selectedIndex = -1;
                return;
            }

            var filter = new UnifiedScoreFilter(
                Origin: _originFilter,
                ScoreSystem: _systemFilter,
                OnlyWithReplay: _onlyReplay ? true : null);

            _scores = UnifiedScoreLibraryService.Instance.QueryForBeatmap(
                _difficulty.FilePath,
                _difficulty.Hash,
                filter,
                _sortBy,
                _sortDesc);

            var allForRec = UnifiedScoreLibraryService.Instance.QueryForBeatmap(
                _difficulty.FilePath,
                _difficulty.Hash);

            _recs = _recEngine.Generate(new PracticeRecommendationContext(
                _difficulty.Hash ?? _difficulty.FilePath,
                _difficulty.DifficultyName,
                _difficulty.KeyCount,
                _difficulty.StarRatings?.AtRate(_currentRate),
                _difficulty.LongNoteRatio,
                _currentRate,
                allForRec,
                LocalLibraryCandidates: _libraryCandidates,
                ObjectCount: _difficulty.ObjectCount,
                LengthMs: _difficulty.Length),
                _game.Settings.EnablePracticeRecommendations);

            if (_selectedIndex >= _scores.Count)
                _selectedIndex = _scores.Count - 1;
            _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _scores.Count - 1));
        }

        private void ComputeLayout(int w, int h)
        {
            int rw = Math.Clamp((int)(w * 0.90f), 740, 1220);
            int rh = Math.Clamp((int)(h * 0.88f), 520, 780);
            rw = Math.Min(rw, w - 20);
            rh = Math.Min(rh, h - 20);
            _root = new Rectangle((w - rw) / 2, (h - rh) / 2, rw, rh);

            _closeBtn = new Rectangle(_root.Right - 104, _root.Y + 12, 90, 28);

            int tabY = _root.Y + 52;
            int tabW = 190;
            for (int i = 0; i < 3; i++)
                _tabBtns[i] = new Rectangle(_root.X + 16 + i * (tabW + 8), tabY, tabW, 28);

            int fY = tabY + 36;
            int fW = Math.Clamp((rw - 32 - 40) / 6, 95, 165);
            int fx = _root.X + 16;
            _originBtn = new Rectangle(fx, fY, fW, 26); fx += fW + 6;
            _systemBtn = new Rectangle(fx, fY, fW, 26); fx += fW + 6;
            _sortBtn = new Rectangle(fx, fY, fW, 26); fx += fW + 6;
            _replayBtn = new Rectangle(fx, fY, fW, 26); fx += fW + 6;
            _importBtn = new Rectangle(fx, fY, fW, 26); fx += fW + 6;
            _syncBtn = new Rectangle(fx, fY, Math.Max(90, _root.Right - 16 - fx), 26);

            int bodyY = _tab == OverlayTab.History ? (fY + 34) : (tabY + 38);
            int bodyH = _root.Bottom - bodyY - 14;
            int listW = (int)((rw - 42) * 0.54f);
            _listRect = new Rectangle(_root.X + 16, bodyY, listW, bodyH);
            _detailRect = new Rectangle(_listRect.Right + 10, bodyY, _root.Right - 16 - (_listRect.Right + 10), bodyH);

            int actY = _detailRect.Bottom - 38;
            int actW = (_detailRect.Width - 28) / 3;
            _reconstructBtn = new Rectangle(_detailRect.X + 10, actY, actW, 28);
            _analyticsBtn = new Rectangle(_reconstructBtn.Right + 4, actY, actW, 28);
            _watchReplayBtn = new Rectangle(_analyticsBtn.Right + 4, actY, _detailRect.Right - 10 - (_analyticsBtn.Right + 4), 28);
            _attachOsrBtn = new Rectangle(_detailRect.X + 10, actY - 34, Math.Min(210, _detailRect.Width - 20), 26);

            int connBtnY = bodyY + 96;
            int connBtnW = Math.Clamp((rw - 36 - 24) / 4, 145, 220);
            int cx = _root.X + 34;
            _detectOsuBtn = new Rectangle(cx, connBtnY, connBtnW, 30); cx += connBtnW + 8;
            _browseOsuBtn = new Rectangle(cx, connBtnY, connBtnW, 30); cx += connBtnW + 8;
            _connectImportBtn = new Rectangle(cx, connBtnY, connBtnW, 30); cx += connBtnW + 8;
            _connectSyncBtn = new Rectangle(cx, connBtnY, connBtnW, 30);
        }

        public void Update(GameTime gameTime)
        {
            if (!_isOpen) return;

            // Publicar apertura de Analítica en el hilo principal si terminó la reconstrucción en segundo plano
            if (_pendingOpenAnalyticsEntry != null)
            {
                var prog = _analysisCoordinator.CurrentProgress;
                if (prog.EntryStableId == _pendingOpenAnalyticsEntry.StableId && prog.Stage == ReplayAnalysisStage.Completed)
                {
                    var target = _pendingOpenAnalyticsEntry;
                    _pendingOpenAnalyticsEntry = null;
                    OpenAnalyticsNow(target, prog.Samples);
                    return;
                }
                if (prog.EntryStableId == _pendingOpenAnalyticsEntry.StableId && (prog.Stage == ReplayAnalysisStage.Failed || prog.Stage == ReplayAnalysisStage.Cancelled))
                {
                    _pendingOpenAnalyticsEntry = null;
                }
            }

            ComputeLayout(_game.WindowWidth, _game.WindowHeight);
            var key = Keyboard.GetState();
            var mouse = _game.GetUiMouseState();
            Point mp = mouse.Position;
            bool leftClick = mouse.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed
                && _prevMouse.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Released;
            int wheel = mouse.ScrollWheelValue - _prevMouse.ScrollWheelValue;
            bool Pressed(Microsoft.Xna.Framework.Input.Keys k) => key.IsKeyDown(k) && _prevKey.IsKeyUp(k);

            if (Pressed(Microsoft.Xna.Framework.Input.Keys.Escape))
            {
                Close();
                _prevKey = key;
                _prevMouse = mouse;
                return;
            }

            if (_tab == OverlayTab.History && _scores.Count > 0)
            {
                if (wheel != 0 && _listRect.Contains(mp))
                {
                    int delta = wheel > 0 ? -2 : 2;
                    _scrollOffset = Math.Clamp(_scrollOffset + delta, 0, Math.Max(0, _scores.Count - 1));
                }
                if (Pressed(Microsoft.Xna.Framework.Input.Keys.Up))
                {
                    _selectedIndex = Math.Max(0, _selectedIndex - 1);
                    if (_selectedIndex < _scrollOffset) _scrollOffset = _selectedIndex;
                }
                else if (Pressed(Microsoft.Xna.Framework.Input.Keys.Down))
                {
                    _selectedIndex = Math.Min(_scores.Count - 1, _selectedIndex + 1);
                    int vis = Math.Max(1, _listRect.Height / 44);
                    if (_selectedIndex >= _scrollOffset + vis) _scrollOffset = _selectedIndex - vis + 1;
                }
            }

            if (_tab == OverlayTab.Recommendations && wheel != 0 && _recs.Count > 0)
            {
                int delta = wheel > 0 ? -1 : 1;
                _recScrollOffset = Math.Clamp(_recScrollOffset + delta, 0, Math.Max(0, _recs.Count - 1));
            }

            if (leftClick)
            {
                if (_closeBtn.Contains(mp) || !_root.Contains(mp))
                {
                    Close();
                }
                else
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (_tabBtns[i].Contains(mp))
                            _tab = (OverlayTab)i;
                    }

                    if (_tab == OverlayTab.History)
                    {
                        if (_importBtn.Contains(mp))
                            ImportOsrDialog();
                        else if (_syncBtn.Contains(mp))
                        {
                            UnifiedScoreLibraryService.Instance.RequestSync(forceFull: true);
                            _game.Notify("Sincronizando puntuaciones externas en segundo plano...");
                        }
                        else if (_originBtn.Contains(mp))
                        {
                            _originFilter = _originFilter switch
                            {
                                null => ScoreOrigin.Nullscent,
                                ScoreOrigin.Nullscent => ScoreOrigin.OsuStable,
                                ScoreOrigin.OsuStable => ScoreOrigin.OsuLazer,
                                ScoreOrigin.OsuLazer => ScoreOrigin.ExternalReplay,
                                _ => null
                            };
                            RefreshData();
                        }
                        else if (_systemBtn.Contains(mp))
                        {
                            _systemFilter = _systemFilter switch
                            {
                                null => ScoreSystemKind.ScoreV1,
                                ScoreSystemKind.ScoreV1 => ScoreSystemKind.ScoreV2,
                                ScoreSystemKind.ScoreV2 => ScoreSystemKind.LazerStandardised,
                                ScoreSystemKind.LazerStandardised => ScoreSystemKind.Classic,
                                _ => null
                            };
                            RefreshData();
                        }
                        else if (_sortBtn.Contains(mp))
                        {
                            _sortBy = (ScoreSortField)(((int)_sortBy + 1) % 6);
                            RefreshData();
                        }
                        else if (_replayBtn.Contains(mp))
                        {
                            _onlyReplay = !_onlyReplay;
                            RefreshData();
                        }
                        else
                        {
                            foreach (var (rect, idx) in _rowBounds)
                            {
                                if (rect.Contains(mp))
                                {
                                    _selectedIndex = idx;
                                    _reconstructionMessage = null;
                                    break;
                                }
                            }

                            if (_selectedIndex >= 0 && _selectedIndex < _scores.Count)
                            {
                                var sel = _scores[_selectedIndex];
                                if (_reconstructBtn.Contains(mp))
                                {
                                    if (_analysisCoordinator.IsBusy)
                                        _analysisCoordinator.CancelActive();
                                    else
                                        ReconstructSelected(sel);
                                }
                                else if (_analyticsBtn.Contains(mp))
                                    OpenSelectedInAnalytics(sel);
                                else if (_watchReplayBtn.Contains(mp) && sel.HasReplay)
                                {
                                    Close();
                                    _onPlayReplay?.Invoke(sel);
                                }
                                else if (!sel.HasReplay && _attachOsrBtn.Contains(mp))
                                {
                                    AttachManualOsrDialog(sel);
                                }
                            }
                        }
                    }
                    else if (_tab == OverlayTab.ConnectOsu)
                    {
                        if (_detectOsuBtn.Contains(mp))
                            DetectAndConnectStable();
                        else if (_browseOsuBtn.Contains(mp))
                            BrowseAndConnectStable();
                        else if (_connectImportBtn.Contains(mp))
                            ImportOsrDialog();
                        else if (_connectSyncBtn.Contains(mp))
                        {
                            _game.RefreshExternalScoreSyncConfig();
                            UnifiedScoreLibraryService.Instance.RequestSync(forceFull: true);
                            _game.Notify("Sincronizando puntuaciones externas en segundo plano...");
                        }
                    }
                    else if (_tab == OverlayTab.Recommendations)
                    {
                        foreach (var (applyR, dismissR, rec) in _recBtns)
                        {
                            if (dismissR.Contains(mp))
                            {
                                _recEngine.Dismiss(rec.Id);
                                RefreshData();
                                break;
                            }
                            if (applyR.Contains(mp))
                            {
                                if (rec.SuggestedRate.HasValue)
                                {
                                    _onApplyRate?.Invoke(rec.SuggestedRate.Value);
                                    _game.Notify($"Velocidad ajustada a {rec.SuggestedRate.Value:0.00}x (puedes cambiarla cuando quieras).");
                                }
                                else if (!string.IsNullOrEmpty(rec.SuggestedBeatmapPath))
                                {
                                    Close();
                                    _onSelectBeatmapPath?.Invoke(rec.SuggestedBeatmapPath);
                                }
                                break;
                            }
                        }
                    }
                }
            }

            _prevKey = key;
            _prevMouse = mouse;
        }

        private void DetectAndConnectStable()
        {
            string? detected = IO.StableLibrary.DetectDefaultPath();
            if (string.IsNullOrWhiteSpace(detected))
            {
                _game.Notify("No se encontró una instalación predeterminada de osu!stable. Usa 'Elegir carpeta osu!stable…'.", NoticeKind.Warning);
                return;
            }
            _game.SetStableLibrary(detected);
            _game.Notify("Instalación de osu!stable detectada. Conectando en modo solo lectura...");
        }

        private void BrowseAndConnectStable()
        {
            try
            {
                using var dlg = new FolderBrowserDialog
                {
                    Description = "Selecciona la carpeta de instalación de osu!stable (donde está osu!.exe o scores.db)",
                    UseDescriptionForTitle = true
                };
                if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    _game.SetStableLibrary(dlg.SelectedPath);
                    _game.Notify("Conectando carpeta de osu!stable en modo solo lectura...");
                }
            }
            catch (Exception ex)
            {
                _game.Notify($"No se pudo abrir el selector de carpetas: {ex.Message}", NoticeKind.Warning);
            }
        }

        private void AttachManualOsrDialog(UnifiedScoreEntry target)
        {
            try
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Asociar replay (.osr) a esta puntuación",
                    Filter = "Replays de osu! (*.osr)|*.osr",
                    Multiselect = false
                };
                if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    bool ok = UnifiedScoreLibraryService.Instance.TryAttachManualOsr(target, dlg.FileName, out string msg);
                    _reconstructionMessage = msg;
                    _game.Notify(msg, ok ? NoticeKind.Info : NoticeKind.Warning);
                    if (ok) RefreshData();
                }
            }
            catch (Exception ex)
            {
                _game.Notify($"Error al asociar replay: {ex.Message}", NoticeKind.Warning);
            }
        }

        private static string FormatOriginLabel(ScoreOrigin? origin) => origin switch
        {
            null => "Todos",
            ScoreOrigin.Nullscent => "Nullscent",
            ScoreOrigin.OsuStable => "osu!stable",
            ScoreOrigin.OsuLazer => "osu!lazer",
            ScoreOrigin.ExternalReplay => "Replays",
            _ => "Todos"
        };

        private static string FormatSystemLabel(ScoreSystemKind? sys) => sys switch
        {
            null => "Todos",
            ScoreSystemKind.ScoreV1 => "ScoreV1",
            ScoreSystemKind.ScoreV2 => "ScoreV2",
            ScoreSystemKind.LazerStandardised => "Lazer",
            ScoreSystemKind.Classic => "Classic",
            _ => "Todos"
        };

        private static string FormatSortLabel(ScoreSortField field) => field switch
        {
            ScoreSortField.Score => "Puntuación",
            ScoreSortField.Accuracy => "Precisión",
            ScoreSortField.Date => "Fecha",
            ScoreSortField.MaxCombo => "Combo",
            ScoreSortField.UnstableRate => "UR",
            ScoreSortField.Rate => "Velocidad",
            _ => "Puntuación"
        };

        private void ImportOsrDialog()
        {
            try
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Importar replays de osu!mania (.osr)",
                    Filter = "Replays de osu! (*.osr)|*.osr",
                    Multiselect = true
                };
                if (dlg.ShowDialog() == DialogResult.OK && dlg.FileNames.Length > 0)
                {
                    var (imp, dup, errs) = UnifiedScoreLibraryService.Instance.ImportOsrFiles(dlg.FileNames);
                    RefreshData();
                    string msg = $"Importados: {imp}" + (dup > 0 ? $" · Ya existentes: {dup}" : "") + (errs.Count > 0 ? $" · Errores: {errs.Count}" : "");
                    _game.Notify(msg);
                }
            }
            catch (Exception ex)
            {
                _game.Notify($"No se pudo abrir el selector de archivos: {ex.Message}", NoticeKind.Warning);
            }
        }

        private void ReconstructSelected(UnifiedScoreEntry entry)
        {
            if (_difficulty == null || !File.Exists(_difficulty.FilePath))
            {
                _reconstructionMessage = "Beatmap local no disponible para reconstruir el replay.";
                return;
            }
            _reconstructionMessage = null;
            _analysisCoordinator.StartAnalysis(entry, _difficulty.FilePath);
        }

        private void OpenSelectedInAnalytics(UnifiedScoreEntry entry)
        {
            if (_difficulty == null) return;
            if (entry.HasReplay && !_analysisCoordinator.TryGetCachedSamples(entry, out _))
            {
                _pendingOpenAnalyticsEntry = entry;
                _analysisCoordinator.StartAnalysis(entry, _difficulty.FilePath);
                return;
            }

            _analysisCoordinator.TryGetCachedSamples(entry, out var readySamples);
            OpenAnalyticsNow(entry, readySamples);
        }

        private void OpenAnalyticsNow(UnifiedScoreEntry entry, IReadOnlyList<Rulesets.Mania.Scoring.HitErrorSample>? liveSamples)
        {
            if (_difficulty == null) return;
            Close();
            _game.OpenAnalyticsOverlay(
                beatmapKey: _difficulty.Hash,
                liveSamples: liveSamples,
                keyCount: _difficulty.KeyCount,
                rate: entry.EffectiveRate,
                contextLabel: $"{entry.OriginShortTag} · {entry.OriginalScore:N0} ({entry.OriginalAccuracy:F2}%)");
        }

        public void Draw(SpriteBatch spriteBatch)
        {
            if (!_isOpen) return;

            var ui = _game.Ui;
            var p = ui.Theme.Colors;
            var font = ui.Font;
            if (font == null) return;

            int vw = _game.WindowWidth;
            int vh = _game.WindowHeight;
            ComputeLayout(vw, vh);
            Point mp = _game.GetUiMouseState().Position;

            _rowBounds.Clear();
            _recBtns.Clear();

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            font.DrawBox(new Rectangle(0, 0, vw, vh), Color.Black * 0.72f);
            font.DrawBox(_root, p.Canvas * 0.98f);
            font.DrawBoxBorder(_root, p.Outline, 2);

            // Cabecera
            font.SetFontSize(20);
            string title = _difficulty != null
                ? $"HISTORIAL UNIFICADO · {_difficulty.KeyCount}K {_difficulty.DifficultyName}"
                : "HISTORIAL UNIFICADO DE PUNTUACIONES";
            font.DrawText(font.FitText(title, _root.Width - 140), new Vector2(_root.X + 16, _root.Y + 14), p.AccentText);
            DrawBtn(font, p, _closeBtn, "Cerrar (Esc)", mp, false);

            // Pestañas
            string[] tabLabels = { $"Puntuaciones ({_scores.Count})", $"Recomendaciones ({_recs.Count})", "Conectar osu!" };
            for (int i = 0; i < 3; i++)
                DrawBtn(font, p, _tabBtns[i], tabLabels[i], mp, (int)_tab == i);

            // Barra de filtros / acciones SOLO visible en la pestaña de Puntuaciones
            if (_tab == OverlayTab.History)
            {
                DrawBtn(font, p, _originBtn, $"Origen: {FormatOriginLabel(_originFilter)}", mp, _originFilter.HasValue);
                DrawBtn(font, p, _systemBtn, $"Sistema: {FormatSystemLabel(_systemFilter)}", mp, _systemFilter.HasValue);
                DrawBtn(font, p, _sortBtn, $"Orden: {FormatSortLabel(_sortBy)}", mp, false);
                DrawBtn(font, p, _replayBtn, _onlyReplay ? "Solo con replay" : "Replay: Todos", mp, _onlyReplay);
                DrawBtn(font, p, _importBtn, "Importar .osr…", mp, false);
                DrawBtn(font, p, _syncBtn, "Sincronizar", mp, false);
            }

            if (_tab == OverlayTab.History)
                DrawHistoryTab(font, p, mp);
            else if (_tab == OverlayTab.Recommendations)
                DrawRecommendationsTab(font, p, mp);
            else
                DrawConnectOsuTab(font, p, mp);

            spriteBatch.End();
        }

        private void DrawHistoryTab(TrueTypeFontRenderer font, UiPalette p, Point mp)
        {
            font.DrawBox(_listRect, p.Panel * 0.90f);
            font.DrawBoxBorder(_listRect, p.Outline, 1);

            if (_scores.Count == 0)
            {
                font.SetFontSize(13);
                font.DrawText("No hay puntuaciones para este mapa con los filtros actuales.", new Vector2(_listRect.X + 14, _listRect.Y + 16), p.Muted);
                font.SetFontSize(11);
                font.DrawText("Usa 'Importar .osr…' o la pestaña 'Conectar osu!' para traer tus jugadas.", new Vector2(_listRect.X + 14, _listRect.Y + 40), p.Muted);
            }
            else
            {
                int rowH = 42;
                int gap = 3;
                int stride = rowH + gap;
                int maxRows = Math.Max(1, (_listRect.Height - 12) / stride);
                int maxScroll = Math.Max(0, _scores.Count - maxRows);
                _scrollOffset = Math.Clamp(_scrollOffset, 0, maxScroll);
                int end = Math.Min(_scores.Count, _scrollOffset + maxRows);
                int y = _listRect.Y + 6;

                for (int i = _scrollOffset; i < end; i++)
                {
                    var s = _scores[i];
                    var r = new Rectangle(_listRect.X + 6, y, _listRect.Width - 12, rowH);
                    _rowBounds.Add((r, i));
                    bool sel = i == _selectedIndex;
                    bool hov = r.Contains(mp);
                    font.DrawBox(r, sel ? p.Accent * 0.22f : (hov ? p.Hover : p.Control));
                    font.DrawBoxBorder(r, sel ? p.Accent : p.Outline, sel ? 2 : 1);

                    font.SetFontSize(11);
                    font.DrawText($"[{s.OriginShortTag}]", new Vector2(r.X + 8, r.Y + 5), p.AccentText);
                    font.SetFontSize(13);
                    font.DrawText(s.Grade, new Vector2(r.X + 64, r.Y + 4), p.Rating);
                    font.SetFontSize(12);
                    string line1 = $"#{i + 1}  {s.OriginalScore:N0} · {s.OriginalAccuracy:F2}% · {s.MaxCombo}x · {s.Mods} ({s.EffectiveRate:0.00}x)";
                    font.DrawText(font.FitText(line1, r.Width - 104), new Vector2(r.X + 94, r.Y + 5), p.Text);

                    font.SetFontSize(10);
                    string urTxt = s.EffectiveUnstableRate.HasValue ? $"UR {s.EffectiveUnstableRate.Value:F1}" : "UR N/A";
                    font.DrawText(font.FitText($"{s.ScoreSystemLabel} · {s.PlayedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {urTxt} · {s.ReplayStatusLabel}", r.Width - 16),
                        new Vector2(r.X + 8, r.Y + 24), p.Muted);

                    y += stride;
                }
            }

            // Panel derecho: detalle original vs reconstruido
            font.DrawBox(_detailRect, p.Panel * 0.90f);
            font.DrawBoxBorder(_detailRect, p.Outline, 1);

            if (_selectedIndex < 0 || _selectedIndex >= _scores.Count)
            {
                font.SetFontSize(13);
                font.DrawText("Selecciona una puntuación para ver su detalle.", new Vector2(_detailRect.X + 14, _detailRect.Y + 16), p.Muted);
                return;
            }

            var sc = _scores[_selectedIndex];
            int dx = _detailRect.X + 14;
            int dy = _detailRect.Y + 12;
            int dw = _detailRect.Width - 28;

            font.SetFontSize(15);
            font.DrawText($"{sc.OriginShortTag} · {sc.ScoreSystemLabel} · Grado {sc.Grade}", new Vector2(dx, dy), p.AccentText);
            dy += 26;

            font.SetFontSize(12);
            font.DrawText($"Puntuación original: {sc.OriginalScore:N0}   ·   Precisión original: {sc.OriginalAccuracy:F2}%", new Vector2(dx, dy), p.Text); dy += 20;
            font.DrawText($"Combo máximo: {sc.MaxCombo}x   ·   Mods: {sc.Mods}   ·   Rate: {sc.EffectiveRate:0.00}x", new Vector2(dx, dy), p.Text); dy += 20;
            font.DrawText($"Juicios: MAX {sc.CountPerfect} · 300 {sc.CountGreat} · 200 {sc.CountGood} · 100 {sc.CountOk} · 50 {sc.CountMeh} · Miss {sc.CountMiss}",
                new Vector2(dx, dy), p.Secondary); dy += 20;
            double? origMapa = sc.ComputeOriginalMaPaRatio();
            font.DrawText($"MA:PA (original): {(origMapa.HasValue ? $"{origMapa.Value:F2}:1" : "N/A")}   ·   Fecha: {sc.PlayedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
                new Vector2(dx, dy), p.Secondary); dy += 26;

            // Sección de métricas de timing y reconstrucción (separadas del original)
            font.SetFontSize(13);
            font.DrawText("MÉTRICAS DE TIMING Y RECONSTRUCCIÓN", new Vector2(dx, dy), p.AccentText); dy += 22;
            font.SetFontSize(12);
            if (sc.HasReconstruction)
            {
                string recComboTxt = sc.ReconstructedMaxCombo.HasValue ? $" · {sc.ReconstructedMaxCombo.Value}x" : "";
                font.DrawText($"Reconstrucción (Nullscent): {sc.ReconstructedScore:N0} · {sc.ReconstructedAccuracy:F2}%{recComboTxt} (original intacto)",
                    new Vector2(dx, dy), p.Text); dy += 20;
                if (sc.ReconstructedCountPerfect.HasValue && sc.ReconstructedCountMiss.HasValue)
                {
                    font.SetFontSize(11);
                    string recMapaTxt = sc.ReconstructedMaPaRatio.HasValue ? $" · MA:PA {sc.ReconstructedMaPaRatio.Value:F2}:1" : "";
                    font.DrawText(font.FitText($"Juicios rec.: MAX {sc.ReconstructedCountPerfect} · 300 {sc.ReconstructedCountGreat} · 200 {sc.ReconstructedCountGood} · 100 {sc.ReconstructedCountOk} · 50 {sc.ReconstructedCountMeh} · Miss {sc.ReconstructedCountMiss}{recMapaTxt}", dw),
                        new Vector2(dx, dy), p.Secondary); dy += 18;
                    font.SetFontSize(12);
                }
                var (fidKind, fidSummary) = sc.EvaluateFidelity();
                if (sc.HasFidelityDiscrepancy)
                {
                    font.SetFontSize(11);
                    dy = DrawWrapped(font, $"Aviso de fidelidad: {fidSummary}", dx, dy, dw, p.Warning, 15) + 4;
                    font.SetFontSize(12);
                }
                else if (fidKind == ReconstructionFidelityKind.RoundingDiscrepancy)
                {
                    font.SetFontSize(11);
                    dy = DrawWrapped(font, fidSummary, dx, dy, dw, p.Muted, 15) + 2;
                    font.SetFontSize(12);
                }
                font.DrawText($"UR: {(sc.ReconstructedUnstableRate.HasValue ? $"{sc.ReconstructedUnstableRate.Value:F1}" : "N/A")}   ·   Offset medio: {(sc.ReconstructedMeanOffsetMs.HasValue ? $"{sc.ReconstructedMeanOffsetMs.Value:+0.0;-0.0;0.0} ms" : "N/A")}",
                    new Vector2(dx, dy), p.Text); dy += 20;
                if (sc.ReconstructedEarlyCount.HasValue && sc.ReconstructedLateCount.HasValue)
                {
                    font.DrawText($"Distribución: Early {sc.ReconstructedEarlyCount.Value} / Late {sc.ReconstructedLateCount.Value}", new Vector2(dx, dy), p.Secondary);
                    dy += 20;
                }
            }
            else if (sc.UnstableRate.HasValue)
            {
                font.DrawText($"UR (original): {sc.UnstableRate.Value:F1}   ·   Offset medio: {(sc.MeanOffsetMs.HasValue ? $"{sc.MeanOffsetMs.Value:+0.0;-0.0;0.0} ms" : "N/A")}",
                    new Vector2(dx, dy), p.Text); dy += 20;
            }
            else
            {
                font.DrawText("UR / Offset / Histograma: N/A", new Vector2(dx, dy), p.Muted); dy += 20;
                font.SetFontSize(11);
                font.DrawText(font.FitText(sc.AnalysisLimitationNote ?? "Sin archivo de replay disponible.", dw), new Vector2(dx, dy), p.Muted);
                dy += 20;
            }

            var prog = _analysisCoordinator.CurrentProgress;
            bool isBusyForSelected = _analysisCoordinator.IsBusy && prog.EntryStableId == sc.StableId;
            if (isBusyForSelected)
            {
                dy += 6;
                font.SetFontSize(11);
                font.DrawText(font.FitText(prog.StatusText, dw), new Vector2(dx, dy), p.AccentText);
                dy += 18;
                var pb = new Rectangle(dx, dy, dw, 8);
                font.DrawBox(pb, p.Track);
                font.DrawBox(new Rectangle(pb.X, pb.Y, (int)(pb.Width * Math.Clamp(prog.Progress01, 0f, 1f)), pb.Height), p.Accent);
            }
            else if (prog.EntryStableId == sc.StableId && !string.IsNullOrEmpty(prog.StatusText))
            {
                dy += 6;
                font.SetFontSize(11);
                DrawWrapped(font, prog.StatusText, dx, dy, dw, prog.Stage == ReplayAnalysisStage.Failed ? p.Warning : p.AccentText, 15);
            }
            else if (!string.IsNullOrEmpty(_reconstructionMessage))
            {
                dy += 6;
                font.SetFontSize(11);
                DrawWrapped(font, _reconstructionMessage, dx, dy, dw, p.AccentText, 15);
            }

            if (!sc.HasReplay)
                DrawBtn(font, p, _attachOsrBtn, "Asociar archivo .osr…", mp, false);

            string recBtnLbl = isBusyForSelected ? "Cancelar" : (sc.HasReplay ? "Reconstruir timing" : "Sin replay");
            DrawBtn(font, p, _reconstructBtn, recBtnLbl, mp, sc.HasReplay || isBusyForSelected);
            DrawBtn(font, p, _analyticsBtn, isBusyForSelected ? "Esperando…" : "Abrir en Analítica", mp, false);
            DrawBtn(font, p, _watchReplayBtn, sc.HasReplay ? "Ver Replay" : "Sin replay", mp, false);
        }

        private void DrawRecommendationsTab(TrueTypeFontRenderer font, UiPalette p, Point mp)
        {
            var area = new Rectangle(_root.X + 16, _listRect.Y, _root.Width - 32, _listRect.Height);
            font.DrawBox(area, p.Panel * 0.90f);
            font.DrawBoxBorder(area, p.Outline, 1);

            int x = area.X + 16;
            int y = area.Y + 14;
            int w = area.Width - 32;

            if (_recs.Count == 0)
            {
                font.SetFontSize(14);
                font.DrawText("Aún no hay suficientes muestras para generar recomendaciones fiables.", new Vector2(x, y), p.Text);
                font.SetFontSize(12);
                font.DrawText("Juega al menos 2–3 veces este mapa (en Nullscent o importando tus jugadas de osu!) para recibir sugerencias basadas en datos reales.",
                    new Vector2(x, y + 26), p.Muted);
                return;
            }

            for (int i = _recScrollOffset; i < _recs.Count && y + 96 <= area.Bottom - 8; i++)
            {
                var rec = _recs[i];
                int textW = Math.Max(220, w - 216);
                font.SetFontSize(11);
                int whyLines = CountWrappedLines(font, $"Por qué: {rec.WhyGenerated}", textW);
                int dataLines = CountWrappedLines(font, $"Datos: {rec.DataUsed}", textW);
                int benLines = CountWrappedLines(font, $"Beneficio: {rec.ExpectedBenefit}", textW);
                int cardH = Math.Max(92, 34 + (whyLines + dataLines + benLines) * 16 + 12);
                if (y + cardH > area.Bottom - 8 && i > _recScrollOffset) break;

                var card = new Rectangle(x, y, w, cardH);
                font.DrawBox(card, p.Control);
                font.DrawBoxBorder(card, p.Accent * 0.45f, 1);

                font.SetFontSize(14);
                int cy = card.Y + 8;
                cy = DrawWrapped(font, rec.Title, card.X + 12, cy, textW, p.AccentText, 18) + 4;
                font.SetFontSize(11);
                cy = DrawWrapped(font, $"Por qué: {rec.WhyGenerated}", card.X + 12, cy, textW, p.Text, 16) + 2;
                cy = DrawWrapped(font, $"Datos: {rec.DataUsed}", card.X + 12, cy, textW, p.Muted, 16) + 2;
                DrawWrapped(font, $"Beneficio: {rec.ExpectedBenefit}", card.X + 12, cy, textW, p.Muted, 16);

                var applyR = new Rectangle(card.Right - 196, card.Y + 14, 112, 28);
                var dismissR = new Rectangle(card.Right - 78, card.Y + 14, 68, 28);
                _recBtns.Add((applyR, dismissR, rec));
                string actLbl = rec.SuggestedRate.HasValue ? $"Usar {rec.SuggestedRate.Value:0.00}x"
                    : !string.IsNullOrEmpty(rec.SuggestedBeatmapPath) ? "Abrir mapa"
                    : "Entendido";
                DrawBtn(font, p, applyR, actLbl, mp, true);
                DrawBtn(font, p, dismissR, "Descartar", mp, false);

                y += cardH + 8;
            }
        }

        private void DrawConnectOsuTab(TrueTypeFontRenderer font, UiPalette p, Point mp)
        {
            var area = new Rectangle(_root.X + 16, _listRect.Y, _root.Width - 32, _listRect.Height);
            font.DrawBox(area, p.Panel * 0.90f);
            font.DrawBoxBorder(area, p.Outline, 1);

            var st = UnifiedScoreLibraryService.Instance.GetStatus();
            int x = area.X + 18;
            int y = area.Y + 14;
            int w = area.Width - 36;

            font.SetFontSize(16);
            font.DrawText("ASISTENTE DE CONEXIÓN CON OSU! (SOLO LECTURA LOCAL)", new Vector2(x, y), p.AccentText); y += 26;

            font.SetFontSize(12);
            string lastSyncTxt = st.LastSyncUtc.HasValue ? st.LastSyncUtc.Value.ToLocalTime().ToString("HH:mm:ss") : "pendiente";
            font.DrawText($"Estado: {st.StatusMessage}   ·   Última sincronización: {lastSyncTxt}", new Vector2(x, y), p.Text); y += 20;
            font.DrawText($"Cargadas: osu!stable = {st.StableCount} ({st.MatchedReplayCount} con replay)  ·  osu!lazer = {st.LazerCount}  ·  Replays .osr = {st.ExternalReplayCount}",
                new Vector2(x, y), p.Secondary); y += 28;

            // Botones directos de conexión, importación y sincronización (sin salir a Ajustes)
            DrawBtn(font, p, _detectOsuBtn, "Detectar osu!stable", mp, _game.StableLibraryPath == null);
            DrawBtn(font, p, _browseOsuBtn, "Elegir carpeta osu!stable…", mp, false);
            DrawBtn(font, p, _connectImportBtn, "Importar replays (.osr)…", mp, false);
            DrawBtn(font, p, _connectSyncBtn, st.IsSyncing ? "Sincronizando…" : "Sincronizar ahora", mp, false);
            y = _detectOsuBtn.Bottom + 18;

            if (!string.IsNullOrEmpty(st.LastError))
            {
                font.SetFontSize(11);
                y = DrawWrapped(font, $"Último aviso: {st.LastError}", x, y, w, p.Warning, 16) + 8;
            }

            font.SetFontSize(13);
            font.DrawText("1. osu!stable (detección automática e incremental)", new Vector2(x, y), p.AccentText); y += 20;
            font.SetFontSize(12);
            y = DrawWrapped(font, "Conecta tu carpeta de osu!stable con los botones superiores. Nullscent lee scores.db y asocia los replays locales en Data/r y Replays en modo solo lectura, incluso con osu! abierto.", x, y, w, p.Text, 17) + 12;

            font.SetFontSize(13);
            font.DrawText("2. osu!lazer (importación segura de replays .osr)", new Vector2(x, y), p.AccentText); y += 20;
            font.SetFontSize(12);
            y = DrawWrapped(font, OsuLazerScoreProvider.RealmLimitationNotice, x, y, w, p.Text, 17) + 12;

            font.SetFontSize(13);
            font.DrawText("3. Restricciones técnicas de acceso y privacidad", new Vector2(x, y), p.AccentText); y += 20;
            font.SetFontSize(12);
            DrawWrapped(font, "Nullscent solo abre archivos locales de beatmaps, scores.db, Data/r y .osr en modo de solo lectura. No lee archivos de sesión ni credenciales, no abre client.realm, no realiza peticiones de red ni modifica archivos de tus instalaciones de osu!.", x, y, w, p.Muted, 17);
        }

        private static int CountWrappedLines(TrueTypeFontRenderer font, string text, int maxWidth)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            string[] words = text.Split(' ');
            string line = string.Empty;
            int lines = 1;
            for (int i = 0; i < words.Length; i++)
            {
                string candidate = line.Length == 0 ? words[i] : $"{line} {words[i]}";
                if (font.MeasureText(candidate).X > maxWidth && line.Length > 0)
                {
                    lines++;
                    line = words[i];
                }
                else
                {
                    line = candidate;
                }
            }
            return lines;
        }

        private static int DrawWrapped(TrueTypeFontRenderer font, string text, int x, int y, int maxWidth, Color color, int lineHeight)
        {
            if (string.IsNullOrWhiteSpace(text)) return y;
            string[] words = text.Split(' ');
            string line = string.Empty;
            for (int i = 0; i < words.Length; i++)
            {
                string candidate = line.Length == 0 ? words[i] : $"{line} {words[i]}";
                if (font.MeasureText(candidate).X > maxWidth && line.Length > 0)
                {
                    font.DrawText(line, new Vector2(x, y), color);
                    y += lineHeight;
                    line = words[i];
                }
                else
                {
                    line = candidate;
                }
            }
            if (line.Length > 0)
            {
                font.DrawText(line, new Vector2(x, y), color);
                y += lineHeight;
            }
            return y;
        }

        private static void DrawBtn(TrueTypeFontRenderer font, UiPalette p, Rectangle rect, string label, Point mp, bool active)
        {
            bool hov = rect.Contains(mp);
            Color bg = active ? p.Accent : (hov ? Color.Lerp(p.Control, Color.White, 0.12f) : p.Control);
            Color fg = active ? p.OnAccent : p.Text;
            font.DrawBox(rect, bg);
            font.DrawBoxBorder(rect, active || hov ? p.Accent : p.Outline, 1);
            font.SetFontSize(11);
            string fitted = font.FitText(label, Math.Max(20, rect.Width - 8));
            var sz = font.MeasureText(fitted);
            font.DrawText(fitted, new Vector2(rect.Center.X - sz.X * 0.5f, rect.Center.Y - sz.Y * 0.5f), fg);
        }
    }
}
