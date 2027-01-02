#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Gameplay;
using Nullscent.Rulesets.Mania.Beatmaps;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Replays;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Screens;
using Nullscent.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Nullscent.Rulesets.Mania.UI
{
    public class ManiaResultsScreen : IGameScreen
    {
        private readonly Game1 _game;
        private readonly GraphicsDevice _graphicsDevice;
        private readonly SpriteBatch _spriteBatch;
        private readonly GameStateManager _stateManager;
        private readonly AudioEngine _audioEngine;
        private readonly InputManager _inputManager;
        private readonly GameSettings _settings;

        private readonly ManiaScoreProcessor? _scoreProcessor;
        private readonly Beatmap.Beatmap? _beatmap;
        private readonly ManiaBeatmap? _maniaBeatmap;
        private readonly List<ManiaMod> _activeMods;
        private readonly LocalScore? _savedScore;
        private readonly string _displayTitle;
        private readonly string _displayArtist;
        private readonly string _displayVersion;
        private readonly int _displayKeyCount;
        private readonly string? _backgroundDirectory;
        private string? _scoreSaveNotice;
        internal IReadOnlyList<HitErrorSample>? HitErrorSamples { get; set; }
        internal string? NonScoringNotice { get; set; }
        internal List<ManiaReplayFrame>? RecordedReplayFrames { get; set; }
        internal ManiaReplay? PlaybackReplay { get; set; }
        private string? _savedReplayPath;
        private string? _savedBeatmapPath;
        private HitTimingStats _timingStats;
        private Core.Analytics.NoteKindTimingBreakdown? _noteKindBreakdown;
        private string? _noteKindSummaryLine;

        private TrueTypeFontRenderer? _fontRenderer;
        private KeyboardState _previousKeyboardState;
        private Texture2D? _bgTexture;
        private Texture2D? _pixel;
        private double _animTime;

        public ManiaResultsScreen(
            Game1 game,
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            GameStateManager stateManager,
            AudioEngine audioEngine,
            InputManager inputManager,
            GameSettings settings,
            ManiaScoreProcessor scoreProcessor,
            Beatmap.Beatmap beatmap,
            ManiaBeatmap maniaBeatmap,
            List<ManiaMod> activeMods)
        {
            _game = game;
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _stateManager = stateManager;
            _audioEngine = audioEngine;
            _inputManager = inputManager;
            _settings = settings;
            _scoreProcessor = scoreProcessor;
            _beatmap = beatmap;
            _maniaBeatmap = maniaBeatmap;
            _activeMods = activeMods;
            _displayTitle = beatmap.Metadata.Title;
            _displayArtist = beatmap.Metadata.Artist;
            _displayVersion = beatmap.Metadata.Version;
            _displayKeyCount = maniaBeatmap.KeyCount;
            _backgroundDirectory = beatmap.Directory;
        }

        public ManiaResultsScreen(
            Game1 game,
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            GameStateManager stateManager,
            AudioEngine audioEngine,
            InputManager inputManager,
            GameSettings settings,
            LocalScore savedScore,
            BeatmapSet set,
            BeatmapDifficulty difficulty)
        {
            _game = game;
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _stateManager = stateManager;
            _audioEngine = audioEngine;
            _inputManager = inputManager;
            _settings = settings;
            _savedScore = savedScore;
            _activeMods = new List<ManiaMod>();
            _displayTitle = set.DisplayTitle;
            _displayArtist = set.DisplayArtist;
            _displayVersion = difficulty.DifficultyName;
            _displayKeyCount = difficulty.KeyCount;
            _backgroundDirectory = set.Directory;
            _savedReplayPath = savedScore.ReplayFile;
            _savedBeatmapPath = difficulty.FilePath;
        }

        public void Initialize()
        {
            _fontRenderer = _game.FontRenderer;
            _previousKeyboardState = Keyboard.GetState();
            _game.IsMouseVisible = false;
            _animTime = 0.0;

            _pixel = new Texture2D(_graphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
            LoadBackground();

            double effectiveRate = ManiaModRate.From(_activeMods);
            _game.UpdateScreenRichPresence(new Core.Discord.RichPresenceContext(
                Core.Discord.RichPresenceStateKind.Results,
                BeatmapTitle: _displayTitle,
                BeatmapArtist: _displayArtist,
                DifficultyName: _displayVersion,
                KeyCount: _displayKeyCount,
                Ruleset: _settings.GameplayRuleset,
                Rate: effectiveRate,
                ModsSummary: _savedScore?.Mods ?? (_activeMods.Count > 0 ? string.Join(",", _activeMods.Select(m => m.Acronym)) : "None")));
            _timingStats = HitTimingStats.Compute(HitErrorSamples, effectiveRate);
            if (HitErrorSamples != null && HitErrorSamples.Count > 0)
            {
                _noteKindBreakdown = Core.Analytics.PlayerAnalyticsEngine.ComputeNoteKindBreakdown(HitErrorSamples, effectiveRate);
                var tap = _noteKindBreakdown.Tap;
                var head = _noteKindBreakdown.LongNoteHead;
                var tail = _noteKindBreakdown.LongNoteTail;
                if (head.HitCount + head.MissCount + tail.HitCount + tail.MissCount > 0)
                {
                    static string FormatKind(string label, Core.Analytics.NoteKindTimingEntry e)
                    {
                        if (e.HitCount <= 0) return $"{label} N/A";
                        string urPart = e.HitCount >= 2 ? $"UR {e.UnstableRate:F0}" : "UR N/A";
                        return $"{label} {e.MeanOffsetMs:+0.0;-0.0;0.0}ms ({urPart})";
                    }
                    _noteKindSummaryLine =
                        $"{FormatKind("Tap", tap)}  ·  {FormatKind("LN Head", head)}  ·  {FormatKind("LN Tail", tail)}";
                }
            }

            if (_savedScore != null)
            {
                string modeLabel = _savedScore.IsScoreV1 ? "ScoreV1" : "Normalized";
                _scoreSaveNotice = $"Registro guardado ({modeLabel})  ·  {_savedScore.Date:yyyy-MM-dd HH:mm}";
                return;
            }

            if (_scoreProcessor == null || _beatmap == null)
                return;

            if (_scoreProcessor.Rank >= ScoreRank.B)
                _game.HitSoundPlayer.PlayApplause();

            if (!string.IsNullOrWhiteSpace(NonScoringNotice))
            {
                _scoreSaveNotice = NonScoringNotice;
                return;
            }

            if (_activeMods.Any(mod => mod is ManiaModAutoplay))
            {
                _scoreSaveNotice = "Autoplay · not saved to local records";
                return;
            }

            // Guardar puntuación localmente
            string modsText = "None";
            if (_activeMods != null && _activeMods.Count > 0)
            {
                modsText = string.Join(",", _activeMods.Select(m => m.Acronym));
            }

            string? replayFilePath = null;
            if (RecordedReplayFrames != null && RecordedReplayFrames.Count > 0)
            {
                try
                {
                    var replay = new ManiaReplay
                    {
                        FormatVersion = ManiaReplay.CurrentFormatVersion,
                        SourceFormat = "nsr",
                        BeatmapHash = _beatmap.Hash,
                        BeatmapTitle = _displayTitle,
                        BeatmapArtist = _displayArtist,
                        DifficultyName = _displayVersion,
                        KeyCount = _displayKeyCount,
                        PlayerName = "Guest",
                        Mods = modsText,
                        Rate = effectiveRate,
                        Ruleset = _settings.GameplayRuleset.ToString(),
                        OverallDifficulty = _beatmap.OverallDifficulty,
                        IsScoreV1 = _scoreProcessor.UsesScoreV1,
                        Score = _scoreProcessor.Score,
                        MaxCombo = _scoreProcessor.MaxCombo,
                        Accuracy = _scoreProcessor.AccuracyPercent,
                        Grade = _scoreProcessor.Rank.ToString(),
                        PerfectCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Perfect),
                        GreatCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Great),
                        GoodCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Good),
                        OkCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Ok),
                        MehCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Meh),
                        MissCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss),
                        UnstableRate = _timingStats.HasData ? _timingStats.UnstableRate : null,
                        MeanOffsetMs = _timingStats.HasData ? _timingStats.MeanMs : null,
                        PlayedAtUtc = DateTime.UtcNow,
                        Frames = RecordedReplayFrames,
                        Markers = ReplayMarkerBuilder.BuildFromSamples(HitErrorSamples, effectiveRate),
                        TimingSnapshot = HitErrorSamples != null && HitErrorSamples.Count > 0
                            ? Core.Analytics.CompactTimingSnapshot.FromSamples(Guid.NewGuid(), _beatmap.Hash, HitErrorSamples, _displayKeyCount, effectiveRate)
                            : null
                    };
                    string fileName = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{(_beatmap.Hash.Length >= 8 ? _beatmap.Hash[..8] : "map")}.nsr";
                    replayFilePath = Path.Combine(NsrReplayCodec.GetReplaysDirectory(), fileName);
                    NsrReplayCodec.Save(replayFilePath, replay);
                    _savedReplayPath = replayFilePath;
                    PlaybackReplay = replay;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ManiaResultsScreen] Failed to save .nsr replay: {ex.Message}");
                }
            }

            var localScore = new LocalScore
            {
                PlayerName = "Guest",
                Score = (int)_scoreProcessor.Score,
                MaxCombo = _scoreProcessor.MaxCombo,
                Accuracy = _scoreProcessor.AccuracyPercent,
                IsScoreV1 = _scoreProcessor.UsesScoreV1,
                Rate = ManiaModRate.From(_activeMods),
                PerfectCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Perfect),
                GreatCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Great),
                GoodCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Good),
                OkCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Ok),
                MehCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Meh),
                MissCount = _scoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss),
                UnstableRate = _timingStats.HasData ? _timingStats.UnstableRate : null,
                MeanOffsetMs = _timingStats.HasData ? _timingStats.MeanMs : null,
                ReplayFile = replayFilePath,
                Grade = _scoreProcessor.Rank.ToString(),
                Mods = modsText,
                Date = System.DateTime.Now
            };

            if (!LocalScoreManager.AddScore(_beatmap.FilePath, localScore, _beatmap.Hash))
                _scoreSaveNotice = "Unable to save this score locally";
        }

        private Task<PreparedManiaMap>? _retry;
        public void Update(GameTime gameTime)
        {
            _animTime += Math.Max(0.0, gameTime.ElapsedGameTime.TotalSeconds);

            if (_retry != null)
            {
                if (_retry.IsCompleted) CompleteRetry();
                return;
            }
            var currentKeyboardState = Keyboard.GetState();

            if (IsKeyPressed(currentKeyboardState, Keys.Escape) || (IsKeyPressed(currentKeyboardState, Keys.Enter) &&
                currentKeyboardState.IsKeyUp(Keys.LeftAlt) && currentKeyboardState.IsKeyUp(Keys.RightAlt)))
            {
                ReturnToSongSelect();
            }

            if (IsKeyPressed(currentKeyboardState, Keys.R) && _beatmap != null)
            {
                RetryBeatmap();
            }
            if (IsKeyPressed(currentKeyboardState, Keys.W))
                WatchReplay();
            if (IsKeyPressed(currentKeyboardState, Keys.G))
                PlayAgainstGhost();
            if (IsKeyPressed(currentKeyboardState, Keys.E))
                ExportReplay();
            if (IsKeyPressed(currentKeyboardState, Keys.F9))
            {
                string? bKey = !string.IsNullOrWhiteSpace(_beatmap?.Hash)
                    ? _beatmap.Hash
                    : (!string.IsNullOrWhiteSpace(_savedBeatmapPath) ? _savedBeatmapPath : null);
                _game.OpenAnalyticsOverlay(
                    beatmapKey: bKey,
                    liveSamples: HitErrorSamples,
                    keyCount: _displayKeyCount,
                    rate: ManiaModRate.From(_activeMods),
                    contextLabel: $"{_displayTitle} [{_displayVersion}]",
                    initialTab: HitErrorSamples != null && HitErrorSamples.Count > 0
                        ? PlayerAnalyticsOverlay.AnalyticsTab.ColumnsAndTiming
                        : PlayerAnalyticsOverlay.AnalyticsTab.Dashboard);
            }

            _previousKeyboardState = currentKeyboardState;
        }

        public void Draw(GameTime gameTime)
        {
            if (_fontRenderer == null) return;

            int screenWidth = _graphicsDevice.Viewport.Width;
            int screenHeight = _graphicsDevice.Viewport.Height;
            float uiScale = Math.Clamp(Math.Min(screenWidth / 1024f, screenHeight / 768f), 0.68f, 1.8f);

            _graphicsDevice.Clear(new Color(12, 12, 18));

            // Smooth osu!-style staggered entrance curves
            float screenFade = EaseOutCubic(Progress(0.00, 0.35));
            float headerP = EaseOutCubic(Progress(0.02, 0.42));
            float scoreRoll = EaseOutExpo(Progress(0.08, 0.72));
            float scoreAlpha = EaseOutCubic(Progress(0.08, 0.40));
            float accRoll = EaseOutExpo(Progress(0.14, 0.72));
            float statsP = EaseOutCubic(Progress(0.20, 0.62));
            float rankAlpha = EaseOutCubic(Progress(0.28, 0.56));
            float rankScaleP = EaseOutBack(Progress(0.28, 0.68));
            float footerAlpha = EaseOutCubic(Progress(0.45, 0.80));

            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Dimmed beatmap background with subtle zoom settle
            if (_bgTexture != null)
            {
                float bgZoom = 1.0f + 0.03f * (1f - screenFade);
                int bgW = (int)MathF.Round(screenWidth * bgZoom);
                int bgH = (int)MathF.Round(screenHeight * bgZoom);
                var bgRect = new Rectangle((screenWidth - bgW) / 2, (screenHeight - bgH) / 2, bgW, bgH);
                byte bgBright = (byte)Math.Clamp((int)MathF.Round(68f * screenFade), 0, 255);
                _spriteBatch.Draw(_bgTexture, bgRect, new Color(bgBright, bgBright, bgBright, (byte)255));
            }

            // Soft dark panel backdrop
            if (_pixel != null)
            {
                int panelW = Math.Min(screenWidth - 80, (int)MathF.Round(860f * uiScale));
                int panelH = Math.Min(screenHeight - 120, (int)MathF.Round(500f * uiScale));
                int panelX = (screenWidth - panelW) / 2;
                int panelY = (screenHeight - panelH) / 2 + (int)MathF.Round((1f - headerP) * 18f);
                byte panelA = (byte)Math.Clamp((int)MathF.Round(185f * screenFade), 0, 255);
                byte borderA = (byte)Math.Clamp((int)MathF.Round(140f * screenFade), 0, 255);
                var panelRect = new Rectangle(panelX, panelY, panelW, panelH);
                _spriteBatch.Draw(_pixel, panelRect, new Color((byte)16, (byte)16, (byte)26, panelA));
                _fontRenderer.DrawBoxBorder(panelRect, new Color(UiPalette.Current.Accent, (int)borderA), 2);
            }

            // Header: Title & beatmap metadata
            int headerOffsetY = (int)MathF.Round((1f - headerP) * -22f);
            _fontRenderer.SetFontSize(Math.Max(26, (int)MathF.Round(40f * uiScale)));
            _fontRenderer.DrawTextCentered("RESULTS", screenWidth / 2, (int)MathF.Round(44f * uiScale) + headerOffsetY,
                WithAlpha(UiPalette.Current.Accent, headerP), 1.0f);

            _fontRenderer.SetFontSize(Math.Max(14, (int)MathF.Round(18f * uiScale)));
            string modsLabel = _savedScore != null ? (_savedScore.Mods != "None" && !string.IsNullOrWhiteSpace(_savedScore.Mods) ? $"  +{_savedScore.Mods}" : "") : (_activeMods.Count > 0 ? $"  +{string.Join("", _activeMods.Select(m => m.Acronym))}" : "");
            string titleLine = _fontRenderer.FitText($"{_displayTitle} - {_displayArtist}", Math.Max(120, screenWidth - 60));
            _fontRenderer.DrawTextCentered(titleLine,
                screenWidth / 2, (int)MathF.Round(84f * uiScale) + headerOffsetY, WithAlpha(Color.White, headerP), 1.0f);
            _fontRenderer.SetFontSize(Math.Max(13, (int)MathF.Round(15f * uiScale)));
            string diffLine = _fontRenderer.FitText($"[{_displayVersion}]  {_displayKeyCount}K{modsLabel}", Math.Max(120, screenWidth - 60));
            _fontRenderer.DrawTextCentered(diffLine,
                screenWidth / 2, (int)MathF.Round(108f * uiScale) + headerOffsetY, WithAlpha(new Color(185, 185, 210), headerP), 1.0f);

            // Left/center block: Animated score, accuracy, max combo, and judgement counts
            int leftCenterX = (int)MathF.Round(screenWidth * 0.38f);
            int centerY = screenHeight / 2;

            long finalScore = _savedScore?.Score ?? (long)(_scoreProcessor?.Score ?? 0);
            double finalAcc = _savedScore?.Accuracy ?? (_scoreProcessor?.AccuracyPercent ?? 0);
            int finalMaxCombo = _savedScore?.MaxCombo ?? (_scoreProcessor?.MaxCombo ?? 0);
            ScoreRank finalRank = _savedScore != null ? ParseRank(_savedScore.Grade) : (_scoreProcessor?.Rank ?? ScoreRank.D);
            long displayScore = (long)Math.Round(finalScore * scoreRoll);
            double displayAcc = finalAcc * accRoll;

            _fontRenderer.SetFontSize(Math.Max(34, (int)MathF.Round(56f * uiScale)));
            _fontRenderer.DrawTextCentered($"{displayScore:N0}", leftCenterX, centerY - (int)MathF.Round(110f * uiScale),
                WithAlpha(Color.White, scoreAlpha), 1.0f);

            _fontRenderer.SetFontSize(Math.Max(22, (int)MathF.Round(34f * uiScale)));
            _fontRenderer.DrawTextCentered($"{displayAcc:F2}%", leftCenterX, centerY - (int)MathF.Round(48f * uiScale),
                WithAlpha(UiPalette.Current.Accent, scoreAlpha), 1.0f);

            _fontRenderer.SetFontSize(Math.Max(16, (int)MathF.Round(22f * uiScale)));
            _fontRenderer.DrawTextCentered($"Max Combo: {finalMaxCombo}x",
                leftCenterX, centerY - (int)MathF.Round(8f * uiScale), WithAlpha(Color.Cyan, statsP), 1.0f);

            // Judgement breakdown (2 columns x 3 rows)
            var breakdown = new (string Label, int Count, Color Colour)[]
            {
                ("MAX", _savedScore?.PerfectCount ?? _scoreProcessor?.Statistics.GetValueOrDefault(HitResult.Perfect) ?? 0, new Color(160, 235, 255)),
                ("300", _savedScore?.GreatCount ?? _scoreProcessor?.Statistics.GetValueOrDefault(HitResult.Great) ?? 0, new Color(255, 225, 90)),
                ("200", _savedScore?.GoodCount ?? _scoreProcessor?.Statistics.GetValueOrDefault(HitResult.Good) ?? 0, new Color(110, 235, 140)),
                ("100", _savedScore?.OkCount ?? _scoreProcessor?.Statistics.GetValueOrDefault(HitResult.Ok) ?? 0, new Color(100, 175, 255)),
                ("50",  _savedScore?.MehCount ?? _scoreProcessor?.Statistics.GetValueOrDefault(HitResult.Meh) ?? 0, new Color(210, 150, 255)),
                ("MISS", _savedScore?.MissCount ?? _scoreProcessor?.Statistics.GetValueOrDefault(HitResult.Miss) ?? 0, new Color(255, 95, 95)),
            };

            int gridStartY = centerY + (int)MathF.Round(38f * uiScale);
            int rowStep = (int)MathF.Round(34f * uiScale);
            int colOffset = (int)MathF.Round(115f * uiScale);
            _fontRenderer.SetFontSize(Math.Max(15, (int)MathF.Round(20f * uiScale)));
            for (int i = 0; i < breakdown.Length; i++)
            {
                float itemP = EaseOutCubic(Progress(0.22 + i * 0.04, 0.56 + i * 0.04));
                int col = i % 2;
                int row = i / 2;
                int itemX = leftCenterX + (col == 0 ? -colOffset : colOffset);
                int itemY = gridStartY + row * rowStep + (int)MathF.Round((1f - itemP) * 12f);
                var entry = breakdown[i];
                _fontRenderer.DrawTextCentered($"{entry.Label}: {entry.Count}", itemX, itemY,
                    WithAlpha(entry.Colour, itemP), 1.0f);
            }

            // Right block: Rank stamp with osu!-style scale-down impact
            int rankCenterX = (int)MathF.Round(screenWidth * 0.72f);
            int rankCenterY = centerY - (int)MathF.Round(10f * uiScale);
            float stampScale = Math.Max(0.2f, 1.85f - 0.85f * rankScaleP);

            string rankTexName = RankTextureName(finalRank);
            Texture2D? rankTex = _game.SkinManager.GetTexture(rankTexName);
            if (rankTex != null && !_game.SkinManager.IsIntentionalBlank(rankTex))
            {
                Vector2 logical = _game.SkinManager.GetLogicalSize(rankTex);
                float maxRankDim = 220f * uiScale;
                float baseFit = Math.Min(1f, maxRankDim / Math.Max(1f, Math.Max(logical.X, logical.Y)));
                float drawW = logical.X * baseFit * stampScale;
                float drawH = logical.Y * baseFit * stampScale;
                var dest = new Rectangle(
                    (int)MathF.Round(rankCenterX - drawW * 0.5f),
                    (int)MathF.Round(rankCenterY - drawH * 0.5f),
                    Math.Max(1, (int)MathF.Round(drawW)),
                    Math.Max(1, (int)MathF.Round(drawH)));
                byte a = (byte)Math.Clamp((int)MathF.Round(rankAlpha * 255f), 0, 255);
                _spriteBatch.Draw(rankTex, dest, new Color((byte)255, (byte)255, (byte)255, a));
            }
            else
            {
                string rankText = finalRank == ScoreRank.X ? "SS" : finalRank.ToString();
                _fontRenderer.SetFontSize(Math.Max(48, (int)MathF.Round(124f * uiScale * stampScale)));
                _fontRenderer.DrawTextCentered(rankText, rankCenterX, rankCenterY,
                    WithAlpha(RankColour(finalRank), rankAlpha), 1.0f);
            }

            // Precision analytics (UR, Mean early/late, MA:PA ratio) + temporal error scatter graph
            int perfectCount = breakdown[0].Count;
            int greatCount = breakdown[1].Count;
            string maPa = HitTimingStats.FormatMaPaRatio(perfectCount, greatCount);
            double? urVal = _savedScore?.UnstableRate ?? (_timingStats.HasData ? _timingStats.UnstableRate : (double?)null);
            double? meanVal = _savedScore?.MeanOffsetMs ?? (_timingStats.HasData ? _timingStats.MeanMs : (double?)null);
            string urText = urVal.HasValue ? $"UR: {urVal.Value:F1}" : "UR: —";
            string meanText = meanVal.HasValue
                ? $"Media: {(meanVal.Value >= 0 ? "+" : "")}{meanVal.Value:F1} ms ({(Math.Abs(meanVal.Value) < 0.5 ? "Exacto" : meanVal.Value < 0 ? "Early" : "Late")})"
                : "Media: —";
            string analyticsLine = $"{urText}   ·   {meanText}   ·   MA:PA {maPa}";

            int graphY = gridStartY + 3 * rowStep + (int)MathF.Round(8f * uiScale);
            int graphBottomLimit = screenHeight - (int)MathF.Round(86f * uiScale);
            if (graphY + 20 < graphBottomLimit)
            {
                _fontRenderer.SetFontSize(Math.Max(12, (int)MathF.Round(14f * uiScale)));
                _fontRenderer.DrawTextCentered(analyticsLine, screenWidth / 2, graphY,
                    WithAlpha(UiPalette.Current.AccentText, statsP), 1.0f);
                graphY += (int)MathF.Round(20f * uiScale);
            }

            if (!string.IsNullOrEmpty(_noteKindSummaryLine) && graphY + 18 < graphBottomLimit)
            {
                _fontRenderer.SetFontSize(Math.Max(11, (int)MathF.Round(12f * uiScale)));
                _fontRenderer.DrawTextCentered(_fontRenderer.FitText(_noteKindSummaryLine, Math.Max(140, screenWidth - 80)),
                    screenWidth / 2, graphY, WithAlpha(UiPalette.Current.Muted, statsP), 1.0f);
                graphY += (int)MathF.Round(18f * uiScale);
            }

            if (_pixel != null && HitErrorSamples != null && HitErrorSamples.Count > 0 && graphY + 36 < graphBottomLimit)
            {
                int graphW = Math.Min(screenWidth - 120, (int)MathF.Round(760f * uiScale));
                int graphH = Math.Min(78, graphBottomLimit - graphY);
                var graphRect = new Rectangle((screenWidth - graphW) / 2, graphY, graphW, graphH);
                _spriteBatch.Draw(_pixel, graphRect, WithAlpha(UiPalette.Current.Canvas, 0.80f * statsP));
                _fontRenderer.DrawBoxBorder(graphRect, WithAlpha(UiPalette.Current.Outline, 0.7f * statsP), 1);

                int midY = graphRect.Y + graphRect.Height / 2;
                _spriteBatch.Draw(_pixel, new Rectangle(graphRect.X + 1, midY, graphRect.Width - 2, 1),
                    WithAlpha(UiPalette.Current.Accent, 0.55f * statsP));

                double minT = HitErrorSamples[0].TimeMs;
                double maxT = HitErrorSamples[HitErrorSamples.Count - 1].TimeMs;
                double spanT = Math.Max(1.0, maxT - minT);
                double rate = ManiaModRate.From(_activeMods);
                const double maxRangeMs = 120.0;

                for (int i = 0; i < HitErrorSamples.Count; i++)
                {
                    var sample = HitErrorSamples[i];
                    float fx = (float)Math.Clamp((sample.TimeMs - minT) / spanT, 0.0, 1.0);
                    int px = graphRect.X + 4 + (int)MathF.Round(fx * Math.Max(1, graphRect.Width - 8));
                    if (sample.Result == HitResult.Miss)
                    {
                        _spriteBatch.Draw(_pixel, new Rectangle(px, graphRect.Y + 2, 2, graphRect.Height - 4),
                            WithAlpha(UiPalette.Current.Error, 0.65f * statsP));
                        continue;
                    }
                    double realOffset = double.IsFinite(sample.OffsetMs) ? sample.OffsetMs / rate : 0.0;
                    float fy = (float)Math.Clamp(realOffset / maxRangeMs, -1.0, 1.0);
                    int py = midY + (int)MathF.Round(fy * (graphRect.Height / 2f - 4f));
                    Color dotColor = sample.Result switch
                    {
                        HitResult.Perfect => new Color(160, 235, 255),
                        HitResult.Great => new Color(255, 225, 90),
                        HitResult.Good => new Color(110, 235, 140),
                        HitResult.Ok => new Color(100, 175, 255),
                        _ => new Color(210, 150, 255)
                    };
                    _spriteBatch.Draw(_pixel, new Rectangle(px - 1, py - 1, 3, 3), WithAlpha(dotColor, 0.9f * statsP));
                }
            }

            // Footer notice & instructions
            if (_scoreSaveNotice != null)
            {
                _fontRenderer.SetFontSize(Math.Max(13, (int)MathF.Round(15f * uiScale)));
                _fontRenderer.DrawTextCentered(_scoreSaveNotice, screenWidth / 2,
                    screenHeight - (int)MathF.Round(64f * uiScale), WithAlpha(new Color(220, 220, 235), footerAlpha), 1.0f);
            }

            _fontRenderer.SetFontSize(Math.Max(13, (int)MathF.Round(16f * uiScale)));
            _fontRenderer.DrawTextCentered("Enter/Esc: Volver  |  R: Reintentar  |  W: Ver Replay  |  G: Jugar vs Ghost  |  E: Exportar .nsr  |  F9: Analítica",
                screenWidth / 2, screenHeight - (int)MathF.Round(32f * uiScale),
                WithAlpha(new Color(180, 180, 200), footerAlpha), 1.0f);

            // Smooth fade-in curtain from the gameplay outro dark veil
            if (_pixel != null && screenFade < 0.999f)
            {
                byte curtainA = (byte)Math.Clamp((int)MathF.Round((1f - screenFade) * 255f), 0, 255);
                _spriteBatch.Draw(_pixel, new Rectangle(0, 0, screenWidth, screenHeight),
                    new Color((byte)12, (byte)12, (byte)18, curtainA));
            }

            _spriteBatch.End();
        }

        private float Progress(double startSec, double endSec) =>
            (float)Math.Clamp((_animTime - startSec) / Math.Max(0.001, endSec - startSec), 0.0, 1.0);

        private static float EaseOutCubic(float t)
        {
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        private static float EaseOutExpo(float t) => t >= 1f ? 1f : 1f - MathF.Pow(2f, -10f * t);

        private static float EaseOutBack(float t)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float inv = t - 1f;
            return 1f + c3 * inv * inv * inv + c1 * inv * inv;
        }

        private static Color WithAlpha(Color color, float alpha) =>
            new(color.R, color.G, color.B, (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255));

        private static string RankTextureName(ScoreRank rank) => rank switch
        {
            ScoreRank.X => "ranking-X",
            ScoreRank.S => "ranking-S",
            ScoreRank.A => "ranking-A",
            ScoreRank.B => "ranking-B",
            ScoreRank.C => "ranking-C",
            _ => "ranking-D"
        };

        private static Color RankColour(ScoreRank rank) => rank switch
        {
            ScoreRank.X => new Color(255, 225, 100),
            ScoreRank.S => new Color(255, 210, 75),
            ScoreRank.A => new Color(100, 235, 130),
            ScoreRank.B => new Color(100, 185, 255),
            ScoreRank.C => new Color(210, 130, 255),
            _ => new Color(255, 100, 100)
        };

        private void LoadBackground()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_backgroundDirectory) || !Directory.Exists(_backgroundDirectory))
                    return;
                string? bgPath = null;
                foreach (string ext in new[] { "*.jpg", "*.jpeg", "*.png" })
                {
                    var files = Directory.GetFiles(_backgroundDirectory, ext);
                    if (files.Length > 0)
                    {
                        bgPath = files[0];
                        break;
                    }
                }
                if (bgPath == null) return;
                using var stream = File.OpenRead(bgPath);
                _bgTexture = Texture2D.FromStream(_graphicsDevice, stream);
            }
            catch
            {
                _bgTexture = null;
            }
        }

        private void ReturnToSongSelect()
        {
            var songSelect = new SongSelectScreen(
                _game,
                _graphicsDevice,
                _spriteBatch,
                _stateManager,
                _audioEngine,
                _inputManager,
                _game.HitSoundPlayer,
                _settings
            );

            _stateManager.ChangeState(GameState.SongSelect, songSelect);
        }

        internal PreparedManiaMap? SessionMap { get; set; }

        private static ScoreRank ParseRank(string grade) => grade?.ToUpperInvariant() switch { "SS" or "X" or "XH" => ScoreRank.X, "S" or "SH" => ScoreRank.S, "A" => ScoreRank.A, "B" => ScoreRank.B, "C" => ScoreRank.C, _ => ScoreRank.D };

        private ManiaReplay? ResolveReplayForPlayback()
        {
            if (PlaybackReplay != null && PlaybackReplay.Frames.Count > 0)
                return PlaybackReplay;
            if (!string.IsNullOrWhiteSpace(_savedReplayPath) && File.Exists(_savedReplayPath))
            {
                try { return PlaybackReplay = NsrReplayCodec.Load(_savedReplayPath); }
                catch (Exception ex) { _game.Notify("No se pudo cargar el replay .nsr.", NoticeKind.Warning, ex); }
            }
            return null;
        }

        private void PlayAgainstGhost()
        {
            var ghost = ResolveReplayForPlayback();
            if (ghost == null)
            {
                _game.Notify("No hay un replay guardado para usar como Ghost.", NoticeKind.Warning);
                return;
            }
            string? mapPath = _beatmap?.FilePath ?? _savedBeatmapPath;
            if (string.IsNullOrWhiteSpace(mapPath) || !File.Exists(mapPath))
            {
                _game.Notify("No se encontró el archivo .osu para jugar contra el Ghost.", NoticeKind.Warning);
                return;
            }
            try
            {
                var mods = _activeMods.Count > 0
                    ? _activeMods.Where(m => m is not ManiaModAutoplay).ToList()
                    : BuildModsFromReplay(ghost);
                var parsed = Beatmap.BeatmapParser.Parse(mapPath);
                parsed.UseLegacyTempo = _settings.GameplayRuleset == ManiaGameplayRuleset.Stable;
                var prepared = SessionMap?.Retry(mods) ?? PreparedManiaMap.From(parsed, mods);
                var gameplay = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager,
                    _audioEngine, _inputManager, _game.HitSoundPlayer, _settings, prepared, mods)
                {
                    ExternalGhostReplay = ghost
                };
                _stateManager.ChangeState(GameState.Gameplay, gameplay);
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo iniciar la partida con Ghost Replay.", NoticeKind.Error, ex);
            }
        }

        private void WatchReplay()
        {
            var replay = ResolveReplayForPlayback();
            if (replay == null)
            {
                _game.Notify("No hay un replay guardado para este registro.", NoticeKind.Warning);
                return;
            }
            string? mapPath = _beatmap?.FilePath ?? _savedBeatmapPath;
            if (string.IsNullOrWhiteSpace(mapPath) || !File.Exists(mapPath))
            {
                _game.Notify("No se encontró el archivo .osu para reproducir el replay.", NoticeKind.Warning);
                return;
            }
            try
            {
                var mods = BuildModsFromReplay(replay);
                var parsed = Beatmap.BeatmapParser.Parse(mapPath);
                parsed.UseLegacyTempo = _settings.GameplayRuleset == ManiaGameplayRuleset.Stable;
                var prepared = SessionMap?.Retry(mods) ?? PreparedManiaMap.From(parsed, mods);
                var gameplay = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager,
                    _audioEngine, _inputManager, _game.HitSoundPlayer, _settings, prepared, mods)
                {
                    ExternalReplay = replay
                };
                _stateManager.ChangeState(GameState.Gameplay, gameplay);
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo iniciar el reproductor de replay.", NoticeKind.Error, ex);
            }
        }

        private void ExportReplay()
        {
            var replay = ResolveReplayForPlayback();
            if (replay == null)
            {
                _game.Notify("No hay replay disponible para exportar.", NoticeKind.Warning);
                return;
            }
            try
            {
                using var sfd = new System.Windows.Forms.SaveFileDialog
                {
                    Title = "Exportar Replay Nullscent (.nsr)",
                    Filter = "Nullscent Replay (*.nsr)|*.nsr",
                    FileName = $"{_displayArtist} - {_displayTitle} [{_displayVersion}].nsr"
                };
                foreach (char bad in Path.GetInvalidFileNameChars())
                    sfd.FileName = sfd.FileName.Replace(bad, '_');
                if (sfd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    NsrReplayCodec.Save(sfd.FileName, replay);
                    _game.Notify($"Replay exportado: {Path.GetFileName(sfd.FileName)}");
                }
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo exportar el replay .nsr.", NoticeKind.Error, ex);
            }
        }

        internal static List<ManiaMod> BuildModsFromReplay(ManiaReplay replay)
        {
            var mods = new List<ManiaMod>();
            var tokens = (replay.Mods ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string token in tokens)
            {
                switch (token.ToUpperInvariant())
                {
                    case "EZ": mods.Add(new ManiaModEasy()); break;
                    case "NF": mods.Add(new ManiaModNoFail()); break;
                    case "HR": mods.Add(new ManiaModHardRock()); break;
                    case "HD": mods.Add(new ManiaModHidden()); break;
                    case "FL": mods.Add(new ManiaModFlashlight()); break;
                    case "MR": mods.Add(new ManiaModMirror()); break;
                    case "DT": mods.Add(new ManiaModDoubleTime()); break;
                    case "HT": mods.Add(new ManiaModHalfTime()); break;
                }
            }
            if (Math.Abs(replay.Rate - 1.0) >= 0.005 && !mods.Exists(m => m is ManiaModDoubleTime or ManiaModHalfTime or ManiaModRateAdjust))
                mods.Add(new ManiaModRateAdjust(replay.Rate));
            return mods;
        }

        private void RetryBeatmap() => _retry ??= _beatmap == null ? null : Task.Run(() =>
            SessionMap?.Retry(_activeMods) ?? PreparedManiaMap.From(_beatmap, _activeMods));

        private void CompleteRetry()
        {
            var retry = _retry!;
            _retry = null;
            try
            {
                var gameplay = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager,
                    _audioEngine, _inputManager, _game.HitSoundPlayer, _settings, retry.GetAwaiter().GetResult(), _activeMods);
                _stateManager.ChangeState(GameState.Gameplay, gameplay);
            }
            catch (System.Exception ex) { _game.Notify("No se pudo reiniciar el mapa.", NoticeKind.Error, ex); }
        }

        private bool IsKeyPressed(KeyboardState currentState, Keys key)
        {
            return currentState.IsKeyDown(key) && _previousKeyboardState.IsKeyUp(key);
        }

        public void Cleanup()
        {
            _game.HitSoundPlayer.StopApplause();
            _audioEngine.Stop();
            _bgTexture?.Dispose();
            _bgTexture = null;
            _pixel?.Dispose();
            _pixel = null;
        }
    }
}
