#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI.Drawables;
using Nullscent.Beatmap;
using Nullscent.UI;
using Nullscent.Audio;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Skin;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Rulesets.Mania.UI
{
    /// <summary>
    /// Representa el área de juego principal para Mania. Contiene las columnas y gestiona el renderizado de notas.
    /// </summary>
    public class ManiaPlayfield : IDisposable
    {
        private Nullscent.Beatmap.Beatmap? _beatmap;
        public Nullscent.Beatmap.Beatmap? Beatmap
        {
            get => _beatmap;
            set
            {
                _beatmap = value;
                if (_columns != null)
                {
                    foreach (var col in _columns)
                    {
                        col.Beatmap = value;
                    }
                }
            }
        }
        public System.Collections.Generic.IReadOnlyList<Column> Columns => _columns;
        private readonly GraphicsDevice _graphicsDevice;
        private readonly SpriteBatch _spriteBatch;
        private readonly List<Column> _columns;
        private readonly int _columnCount;
        private readonly HitSoundPlayer? _hitSoundPlayer;
        private double _overallDifficulty = 5.0;
        private readonly bool _isHiddenActive;
        private readonly bool _isFlashlightActive;
        private int _currentCombo;
        private readonly SkinManager? _skinManager;
        private bool _layoutDirty;
        private ManiaLayoutResult? _layoutResult;
        private bool _layoutDownScroll;
        private float? _layoutReceptorPositionOverride;
    private float _layoutNoteHeightScale = 1f;
    private float _layoutReceptorHeightScale = 1f;

        // Propiedades visuales de la pista (stage)
        private int _stageX;
        private int _stageWidth;
        private int _screenHeight;
        private int _screenWidth;
        public int ReceptorY { get; private set; }
        public int ReceptorSpriteY { get; private set; }

        // Recursos compartidos de renderizado
        private Texture2D? _whitePixel;
        private Texture2D? _radialGlow;

        // Renderizador de fuentes y gestor de juicios
        private readonly TrueTypeFontRenderer? _fontRenderer;
        private JudgementDisplayManager? _judgementDisplayManager;

        // Propiedad expuesta para acceder al gestor de juicios desde el exterior
        public JudgementDisplayManager? JudgementDisplayManager => _judgementDisplayManager;
        internal ComboCounterPresentation ComboCounter { get; } = new();
        internal Rectangle? StageBounds => _layoutResult is { } layout
            ? new Rectangle(_stageX, (int)MathF.Round(layout.OffsetY), _stageWidth,
                (int)MathF.Round(ManiaLayoutEngine.DesignHeight * layout.Scale))
            : null;

        private Texture2D CreateRadialGlowTexture(GraphicsDevice graphicsDevice, int size)
        {
            Texture2D texture = new Texture2D(graphicsDevice, size, size);
            Color[] data = new Color[size * size];
            float center = size / 2.0f;
            float maxDistance = size / 2.0f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center;
                    float dy = y - center;
                    float distance = (float)Math.Sqrt(dx * dx + dy * dy);
                    float alpha = 1.0f - Math.Clamp(distance / maxDistance, 0.0f, 1.0f);
                    alpha = alpha * alpha; // Suavizar
                    data[y * size + x] = new Color(255, 255, 255, (int)(255 * alpha));
                }
            }

            texture.SetData(data);
            return texture;
        }



        public ManiaPlayfield(
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            int columnCount,
            int screenWidth,
            int screenHeight,
            TrueTypeFontRenderer? fontRenderer = null,
            double overallDifficulty = 5.0,
            HitSoundPlayer? hitSoundPlayer = null,
            bool isScoreV2 = false,
            List<ManiaMod>? activeMods = null,
            SkinManager? skinManager = null,
            Config.ManiaGameplayRuleset? ruleset = null,
            double speedMultiplier = 1.0,
            double difficultyMultiplier = 1.0)
        {
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _columnCount = columnCount;
            _hitSoundPlayer = hitSoundPlayer;
            _screenHeight = screenHeight;
            _screenWidth = screenWidth;
            _fontRenderer = fontRenderer;
            _overallDifficulty = overallDifficulty;
            _skinManager = skinManager;
            if (_skinManager != null) _skinManager.SkinChanged += OnSkinChanged;
            if (hitSoundPlayer != null) hitSoundPlayer.CacheCleared += OnHitSoundCacheCleared;

            _isHiddenActive = activeMods != null && activeMods.Any(m => m is ManiaModHidden);
            _isFlashlightActive = activeMods != null && activeMods.Any(m => m is ManiaModFlashlight);

            // Inicializar textura base para primitivas y texturas generadas
            _whitePixel = new Texture2D(graphicsDevice, 1, 1);
            _whitePixel.SetData(new[] { Color.White });
            _radialGlow = CreateRadialGlowTexture(graphicsDevice, 64);

            // Inicializar las columnas temporales (serán reposicionadas en CalculateLayout)
            _columns = new List<Column>();
            var effectiveRuleset = ruleset ?? (isScoreV2 ? Config.ManiaGameplayRuleset.Lazer : Config.ManiaGameplayRuleset.Stable);
            for (int i = 0; i < columnCount; i++)
            {
                var col = new Column(i, 0, 80, screenHeight, _whitePixel, overallDifficulty, hitSoundPlayer, isScoreV2, columnCount, skinManager,
                    effectiveRuleset, speedMultiplier, difficultyMultiplier);
                col.IsHiddenActive = _isHiddenActive;
                _columns.Add(col);
            }

            // Crear el gestor central de juicios
            _judgementDisplayManager = new JudgementDisplayManager(_spriteBatch, _fontRenderer);
            _judgementDisplayManager.KeyCount = _columnCount;

            // Calcular layout con anchos y espaciados de la skin
            bool initialDownScroll = ManiaSkinRules.ResolveDownScroll(Core.SettingsService.Instance.DownScroll,
                Core.SettingsService.Instance.UseSkinScrollDirection,
                _skinManager?.GetUpsideDownPreference(columnCount));
            CalculateLayout(screenWidth, screenHeight, initialDownScroll, null,
                Core.SettingsService.Instance.SkinNoteHeightScale, Core.SettingsService.Instance.SkinReceptorHeightScale);

            // Asignar el gestor a todas las columnas
            foreach (var col in _columns)
            {
                col.SetJudgementDisplayManager(_judgementDisplayManager);
            }

            Console.WriteLine($"[ManiaPlayfield] Creadas {columnCount} columnas, ancho pista: {_stageWidth}px en x={_stageX}");
        }

        public void AddHitObject(ManiaHitObject hitObject)
        {
            // Convertir HoldNote genérico a LongNote inyectando el OD del mapa
            if (hitObject is HoldNote holdNote)
            {
                hitObject = new LongNote(holdNote.StartTime, holdNote.EndTime, holdNote.Column, _overallDifficulty)
                {
                    Samples = holdNote.Samples,
                    HitSound = holdNote.HitSound,
                    SampleFileName = holdNote.SampleFileName
                };
            }

            // Distribuir la nota a su columna correspondiente
            if (hitObject.Column >= 0 && hitObject.Column < _columns.Count)
            {
                _columns[hitObject.Column].AddHitObject(hitObject);
            }
        }

        internal static bool IsBeyondVisualLookahead(double startTime, double currentTime, double scrollTime,
            Nullscent.Beatmap.Beatmap? beatmap, bool downScroll, int receptorY, int scrollTop, int scrollBottom, int screenHeight)
        {
            if (startTime <= currentTime + scrollTime + 1000) return false;
            if (beatmap == null) return true;
            // Match the drawable's 100px visibility margin while retaining the
            // existing timing guard for judgement processing. Scroll positions
            // integrate every SV region between now and the object's start.
            double travel = Math.Max(1, downScroll ? receptorY - scrollTop : scrollBottom - receptorY);
            double visibleTravel = Math.Max(0, downScroll ? receptorY + 100 : screenHeight + 100 - receptorY);
            double scrollDistance = beatmap.GetScrollDistance(currentTime, startTime);
            return scrollDistance > scrollTime * visibleTravel / travel;
        }

        private void CalculateLayout(int screenWidth, int screenHeight, bool downScroll, float? receptorPositionOverride,
            float noteHeightScale, float receptorHeightScale)
        {
            if (screenWidth <= 0 || screenHeight <= 0) return;
            _screenHeight = screenHeight;
            _screenWidth = screenWidth;
            _layoutDownScroll = downScroll;
            _layoutReceptorPositionOverride = receptorPositionOverride;
            _layoutNoteHeightScale = noteHeightScale;
            _layoutReceptorHeightScale = receptorHeightScale;
            ManiaKeymodeDefinition? profile = _skinManager?.GetManiaProfile(_columnCount);
            _layoutResult = ManiaLayoutEngine.Calculate(profile, _columnCount, screenWidth, screenHeight, downScroll,
                new ManiaLayoutOverrides(ReceptorPositionRatio: receptorPositionOverride,
                    NoteScale: noteHeightScale, ReceptorScale: receptorHeightScale));
            if (_judgementDisplayManager != null) _judgementDisplayManager.LayoutScale = _layoutResult.Scale;
            _stageX = (int)MathF.Round(_layoutResult.Playfield.X);
            _stageWidth = (int)MathF.Round(_layoutResult.Playfield.Width);
            ReceptorY = (int)MathF.Round(_layoutResult.ReceptorY);
            ReceptorSpriteY = (int)MathF.Round(_layoutResult.ReceptorSpriteY);
            for (int i = 0; i < _columns.Count; i++)
            {
                SkinRect lane = _layoutResult.Lanes[i];
                _columns[i].X = (int)MathF.Round(lane.X);
                _columns[i].Width = Math.Max(1, (int)MathF.Round(lane.Width));
                _columns[i].ScreenHeight = screenHeight;
                _columns[i].LayoutScale = _layoutResult.Scale;
                _columns[i].NoteHeightScale = _layoutResult.NoteScale;
                _columns[i].ReceptorHeightScale = _layoutResult.ReceptorScale;
                _columns[i].ScrollTop = (int)MathF.Round(_layoutResult.OffsetY);
                _columns[i].ScrollBottom = (int)MathF.Round(_layoutResult.OffsetY + ManiaLayoutEngine.DesignHeight * _layoutResult.Scale);
            }
            if (_judgementDisplayManager != null)
            {
                float scoreLogicalY = profile?.ScorePosition ?? 480f;
                float comboLogicalY = profile?.ComboPosition ?? 177.6f;
                if (!downScroll)
                {
                    scoreLogicalY = ManiaLayoutEngine.DesignHeight - scoreLogicalY;
                    comboLogicalY = ManiaLayoutEngine.DesignHeight - comboLogicalY;
                }
                float centerX = _stageX + _stageWidth / 2f;
                _judgementDisplayManager.Position = new Vector2(centerX, _layoutResult.ToViewportY(scoreLogicalY));
                _judgementDisplayManager.ComboPosition = new Vector2(centerX, _layoutResult.ToViewportY(comboLogicalY));
            }
        }

        private void OnSkinChanged(long version) => _layoutDirty = true;

        private void OnHitSoundCacheCleared()
        {
            foreach (Column column in _columns)
                column.RefreshPreparedHitSounds();
        }

        public void Update(double currentTime, ManiaScoreProcessor scoreProcessor, double scrollSpeed, float? receptorPosition, bool downScroll,
            float noteHeightScale = 1f, float receptorHeightScale = 1f, int? viewportWidth = null, int? viewportHeight = null, double playbackRate = 1.0)
        {
            if (scoreProcessor.UsesScoreV1)
                AdvanceClassicLogicTo(currentTime, scoreProcessor);
            int currentWidth = viewportWidth ?? _graphicsDevice.Viewport.Width;
            int currentHeight = viewportHeight ?? _graphicsDevice.Viewport.Height;

            // Check if window was resized and update layout
            if (_layoutDirty || _screenHeight != currentHeight || _screenWidth != currentWidth || _layoutDownScroll != downScroll
                || _layoutReceptorPositionOverride != receptorPosition || _layoutNoteHeightScale != noteHeightScale
                || _layoutReceptorHeightScale != receptorHeightScale)
            {
                _screenWidth = currentWidth;
                CalculateLayout(currentWidth, currentHeight, downScroll, receptorPosition, noteHeightScale, receptorHeightScale);
                _layoutDirty = false;
            }

            float effectiveReceptorRatio = receptorPosition ?? ReceptorY / (float)Math.Max(1, _screenHeight);
            ReceptorY = (int)MathF.Round(_layoutResult?.ReceptorY ?? effectiveReceptorRatio * _screenHeight);
            ReceptorSpriteY = (int)MathF.Round(_layoutResult?.ReceptorSpriteY ?? ReceptorY);

            // Propagar actualización a cada columna
            foreach (var column in _columns)
            {
                int scrollTop = (int)MathF.Round(_layoutResult?.OffsetY ?? 0);
                int scrollBottom = (int)MathF.Round((_layoutResult?.OffsetY ?? 0) + ManiaLayoutEngine.DesignHeight * (_layoutResult?.Scale ?? 1f));
                column.Update(currentTime, scoreProcessor, scrollSpeed, effectiveReceptorRatio, downScroll, ReceptorY, scrollTop, scrollBottom, playbackRate);
            }

            // Actualizar el visualizador de juicios
            _currentCombo = scoreProcessor.Combo;
            ComboCounter.Update(_currentCombo, currentTime / playbackRate, Core.SettingsService.Instance.UseReducedGameplayEffects);
            _judgementDisplayManager?.Update(currentTime);
        }

        public void SetSilentSimulation(bool silent)
        {
            for (int i = 0; i < _columns.Count; i++)
                _columns[i].SuppressEffects = silent;
        }

        public void ResetSimulationState()
        {
            _currentCombo = 0;
            for (int i = 0; i < _columns.Count; i++)
                _columns[i].ResetSimulationState();
        }

        public void HandleKeyPress(int columnIndex, double currentTime, ManiaScoreProcessor scoreProcessor)
        {
            if (columnIndex >= 0 && columnIndex < _columns.Count)
            {
                if (scoreProcessor.UsesScoreV1)
                    AdvanceClassicLogicTo(currentTime, scoreProcessor);
                _columns[columnIndex].OnKeyPress(currentTime, scoreProcessor);
            }
        }

        public void HandleKeyRelease(int columnIndex, double currentTime, ManiaScoreProcessor scoreProcessor)
        {
            if (columnIndex >= 0 && columnIndex < _columns.Count)
            {
                if (scoreProcessor.UsesScoreV1)
                    AdvanceClassicLogicTo(currentTime, scoreProcessor);
                _columns[columnIndex].OnKeyRelease(currentTime, scoreProcessor);
            }
        }

        /// <summary>
        /// Advances hit-object expiry/hold-completion logic up to <paramref name="eventTime"/> before
        /// evaluating a timestamped input event, preserving strict chronological ordering independent of FPS.
        /// </summary>
        public void AdvanceLogicTo(int columnIndex, double eventTime, ManiaScoreProcessor scoreProcessor)
        {
            if (columnIndex >= 0 && columnIndex < _columns.Count)
            {
                _columns[columnIndex].AdvanceLogicTo(eventTime, scoreProcessor);
            }
        }

        private void AdvanceClassicLogicTo(double eventTime, ManiaScoreProcessor scoreProcessor) =>
            AdvanceClassicLogicTo(_columns, eventTime, scoreProcessor);

        internal static void AdvanceClassicLogicTo(IReadOnlyList<Column> columns, double eventTime, ManiaScoreProcessor scoreProcessor)
        {
            // A Miss changes subsequent ScoreV1 points. Resolve overdue objects by
            // deadline across all lanes rather than by column or the end of a frame.
            while (true)
            {
                double next = double.PositiveInfinity;
                for (int lane = 0; lane < columns.Count; lane++)
                    next = Math.Min(next, columns[lane].NextClassicExpiry(eventTime));
                if (!double.IsFinite(next))
                    break;

                for (int lane = 0; lane < columns.Count; lane++)
                    columns[lane].ApplyClassicBodyTicks(next, scoreProcessor);
                for (int lane = 0; lane < columns.Count; lane++)
                    columns[lane].AdvanceLogicTo(next, scoreProcessor);
            }

            for (int lane = 0; lane < columns.Count; lane++)
                columns[lane].ApplyClassicBodyTicks(eventTime, scoreProcessor);
        }

        public void Draw(double currentTime, double scrollSpeed, float? receptorPosition, bool downScroll,
            float noteHeightScale = 1f, float receptorHeightScale = 1f, double playbackRate = 1.0)
        {
            if (_whitePixel == null || _radialGlow == null) return;

            int currentWidth = _graphicsDevice.Viewport.Width;
            int currentHeight = _graphicsDevice.Viewport.Height;
            if (_layoutDirty || _screenWidth != currentWidth || _screenHeight != currentHeight || _layoutDownScroll != downScroll
                || _layoutReceptorPositionOverride != receptorPosition || _layoutNoteHeightScale != noteHeightScale
                || _layoutReceptorHeightScale != receptorHeightScale)
            {
                CalculateLayout(currentWidth, currentHeight, downScroll, receptorPosition, noteHeightScale, receptorHeightScale);
                _layoutDirty = false;
            }

            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            DrawStageBackground(downScroll);

            // Stage background and scrolling notes/keys are separate from
            // top-level effects. osu! draws StageBottom between these layers.
            foreach (var column in _columns)
            {
                column.Draw(_spriteBatch, _whitePixel, currentTime, scrollSpeed, downScroll, ReceptorY, ReceptorSpriteY,
                    _layoutResult?.Scale ?? 1f, (int)MathF.Round(_layoutResult?.OffsetY ?? 0), playbackRate);
            }

            // Fase 9H: atenuación visual opcional de columnas excluidas en Column Practice (0 coste cuando Preset == All)
            var colPrac = Core.SettingsService.Instance.ColumnPractice;
            if (colPrac.HasExcludedColumns(_columns.Count))
            {
                float dimAlpha = Math.Clamp(1.0f - colPrac.ExcludedColumnAlpha, 0.0f, 0.95f);
                var dimColor = new Color(0f, 0f, 0f, dimAlpha);
                ulong mask = colPrac.ResolveActiveMask(_columns.Count);
                for (int i = 0; i < _columns.Count; i++)
                {
                    if ((mask & (1UL << i)) == 0)
                    {
                        var col = _columns[i];
                        _spriteBatch.Draw(_whitePixel, new Rectangle(col.X, 0, col.Width, _screenHeight), dimColor);
                    }
                }
            }

            DrawStageBottom(downScroll, currentTime);

            // Dibujar el desvanecimiento de Flashlight si está activo
            if (_isFlashlightActive)
            {
                DrawFlashlightMask();
            }

            // Dibujar el gestor de juicios por encima de la pista
            Color? holdComboColour = GetHoldComboColour();
            _judgementDisplayManager?.Draw(currentTime, _skinManager, ComboCounter, holdComboColour);

            // osu! places column hit explosions and active LN lighting in the
            // top-level container after the judgement layer.
            foreach (var column in _columns)
                column.DrawForeground(_spriteBatch, _radialGlow, currentTime, ReceptorY, downScroll);

            _spriteBatch.End();
        }

        private Color? GetHoldComboColour()
        {
            if (_skinManager == null) return null;
            Column? holdingColumn = _columns.FirstOrDefault(column => column.IsHolding);
            if (holdingColumn == null) return null;
            var configured = _skinManager.GetColourHold(_columnCount, holdingColumn.Index)
                ?? _skinManager.GetGlobalColourHold(_columnCount) ?? (255, 191, 51, 255);
            return new Color(configured.R, configured.G, configured.B, configured.A);
        }

        internal static (int Top, int Bottom) GetFlashlightOpening(int fieldTop, int fieldBottom)
        {
            int height = Math.Max(0, fieldBottom - fieldTop);
            int halfOpening = Math.Max(1, (int)MathF.Round(height * 0.1f));
            int center = fieldTop + height / 2;
            return (Math.Max(fieldTop, center - halfOpening), Math.Min(fieldBottom, center + halfOpening));
        }

        private void DrawFlashlightMask()
        {
            if (_whitePixel == null) return;
            int top = Math.Max(0, (int)MathF.Round(_layoutResult?.OffsetY ?? 0));
            int bottom = Math.Min(_graphicsDevice.Viewport.Height,
                (int)MathF.Round((_layoutResult?.OffsetY ?? 0) + ManiaLayoutEngine.DesignHeight * (_layoutResult?.Scale ?? 1)));
            if (bottom <= top) return;
            var opening = GetFlashlightOpening(top, bottom);
            if (opening.Top > top)
                _spriteBatch.Draw(_whitePixel, new Rectangle(_stageX, top, _stageWidth, opening.Top - top), Color.Black);
            if (opening.Bottom < bottom)
                _spriteBatch.Draw(_whitePixel, new Rectangle(_stageX, opening.Bottom, _stageWidth, bottom - opening.Bottom), Color.Black);
        }

        private void DrawStageBackground(bool downScroll)
        {
            if (_whitePixel == null || _spriteBatch == null) return;
            ManiaKeymodeDefinition? profile = _skinManager?.GetManiaProfile(_columnCount);
            ManiaLayoutResult? layout = _layoutResult;
            float layoutScale = layout?.Scale ?? 1f;

            // Fondo oscuro para la pista
            int fieldTop = (int)MathF.Round(layout?.OffsetY ?? 0f);
            int fieldHeight = Math.Max(1, (int)MathF.Round(ManiaLayoutEngine.DesignHeight * layoutScale));
            var stageRect = new Rectangle(_stageX, fieldTop, _stageWidth, fieldHeight);
            if (profile == null)
                _spriteBatch.Draw(_whitePixel, stageRect, new Color(15, 15, 20, 220));

            ManiaStageStyleDefinition stageStyle = profile?.StageStyle ?? ManiaStageStyleDefinition.Default;
            Texture2D? stageLeft = _skinManager?.GetStageTexture(_columnCount, "left");
            Texture2D? stageRight = _skinManager?.GetStageTexture(_columnCount, "right");

            // Legacy stage pieces are composed back-to-front: side artwork, lane
            // backgrounds/lines, then the centered hit target. See osu!'s legacy
            // StageBackground child order:
            // https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Skinning/Legacy/LegacyStageBackground.cs
            if (layout != null && _skinManager != null && stageLeft != null)
            {
                Vector2 size = _skinManager.GetLogicalSize(stageLeft);
                SkinRect rect = ManiaLayoutEngine.GetStageSideRect(layout, size.X, isRight: false, stageStyle);
                _spriteBatch.Draw(stageLeft, ToRectangle(rect), Color.White);
            }
            if (layout != null && _skinManager != null && stageRight != null)
            {
                Vector2 size = _skinManager.GetLogicalSize(stageRight);
                SkinRect rect = ManiaLayoutEngine.GetStageSideRect(layout, size.X, isRight: true, stageStyle);
                _spriteBatch.Draw(stageRight, ToRectangle(rect), Color.White);
            }

            foreach (var column in _columns)
                column.DrawBackground(_spriteBatch, _whitePixel);

            // Dibujar lineas de columna (Column Lines)
            if (profile != null && _skinManager != null)
            {
                float[]? widths = _skinManager.GetColumnLineWidths(_columnCount);
                bool[]? enabled = _skinManager.GetColumnLines(_columnCount);
                var colour = _skinManager.GetColourColumnLine(_columnCount);
                Color lineColor = colour.HasValue
                    ? new Color(colour.Value.R, colour.Value.G, colour.Value.B, colour.Value.A) : Color.White;
                bool drawBothEdges = profile.DrawColumnEdgesBothSides;
                float unscaledSpriteScale = layoutScale;
                for (int i = 0; i < _columns.Count; i++)
                {
                    if (enabled != null && i < enabled.Length && !enabled[i]) continue;
                    float leftWidth = widths != null && i < widths.Length && float.IsFinite(widths[i]) ? widths[i] : 2f;
                    int leftPixels = (int)MathF.Round(leftWidth * unscaledSpriteScale);
                    if (leftPixels > 0)
                        _spriteBatch.Draw(_whitePixel, new Rectangle(_columns[i].X, fieldTop, leftPixels, fieldHeight), lineColor);

                    if (i == _columns.Count - 1 || drawBothEdges)
                    {
                        if (enabled != null && i + 1 < enabled.Length && !enabled[i + 1]) continue;
                        float rightWidth = widths != null && i + 1 < widths.Length && float.IsFinite(widths[i + 1]) ? widths[i + 1] : 2f;
                        int rightPixels = (int)MathF.Round(rightWidth * unscaledSpriteScale);
                        if (rightPixels > 0)
                            _spriteBatch.Draw(_whitePixel, new Rectangle(_columns[i].X + _columns[i].Width - rightPixels,
                                fieldTop, rightPixels, fieldHeight), lineColor);
                    }
                }
            }
            else if (stageLeft == null && stageRight == null)
            {
                // Dibujar separadores predeterminados si no hay texturas de borde ni configuración específica
                for (int i = 1; i < _columnCount; i++)
                {
                    int separatorX = _columns[i].X;
                    var separatorRect = new Rectangle(separatorX, fieldTop, 2, fieldHeight);
                    _spriteBatch.Draw(_whitePixel, separatorRect, new Color(40, 40, 50, 255));
                }
            }

            if (stageLeft == null && stageRight == null)
            {
                // Dibujar bordes laterales de pista predeterminados (Stage Sidebars) - estilo neón
                var leftBorderRect = new Rectangle(_stageX - 4, fieldTop, 4, fieldHeight);
                var rightBorderRect = new Rectangle(_stageX + _stageWidth, fieldTop, 4, fieldHeight);
                Color neonColor = UiPalette.Current.Accent;

                _spriteBatch.Draw(_whitePixel, leftBorderRect, neonColor);
                _spriteBatch.Draw(_whitePixel, rightBorderRect, neonColor);
            }

            // osu! places the hit target after stage/column backgrounds and before
            // StageLight, notes and keys. StageHint is centered on the judgement line.
            Texture2D? stageHint = _skinManager?.GetStageTexture(_columnCount, "hint");
            if (layout != null && _skinManager != null && stageHint != null)
            {
                Vector2 size = _skinManager.GetLogicalSize(stageHint);
                SkinRect rect = ManiaLayoutEngine.GetStageHintRect(layout, size.X, size.Y, stageStyle);
                _spriteBatch.Draw(stageHint, ToRectangle(rect), Color.White);
            }

            bool drawJudgementLine = profile?.JudgementLine ?? true;
            if (drawJudgementLine)
            {
                int lineHeight = Math.Max(1, (int)MathF.Round(layoutScale));
                var lineRect = new Rectangle(_stageX, ReceptorY - lineHeight / 2, _stageWidth, lineHeight);
                Color lineColor = Color.White;
                var customJudgementColor = _skinManager?.GetColourJudgementLine(_columnCount);
                if (customJudgementColor.HasValue)
                    lineColor = new Color(customJudgementColor.Value.R, customJudgementColor.Value.G,
                        customJudgementColor.Value.B, customJudgementColor.Value.A);
                _spriteBatch.Draw(_whitePixel, lineRect, lineColor);
            }
        }

        private void DrawStageBottom(bool downScroll, double currentTime)
        {
            ResolvedManiaKeymode? mode = _skinManager?.GetResolvedKeymode(_columnCount);
            if (mode == null || !mode.StageAssets.TryGetValue("bottom", out ResolvedSkinAnimation? bottomAnimation)) return;
            Texture2D? stageBottom = bottomAnimation.FrameAt(currentTime);
            if (stageBottom == null || _layoutResult == null) return;
            Vector2 size = _skinManager!.GetLogicalSize(stageBottom);
            SkinRect rect = ManiaLayoutEngine.GetStageBottomRect(_layoutResult, size.X, size.Y, downScroll,
                mode.Definition.StageStyle);
            _spriteBatch.Draw(stageBottom, ToRectangle(rect), Color.White);
        }

        private static Rectangle ToRectangle(SkinRect rect) => new(
            (int)MathF.Round(rect.X), (int)MathF.Round(rect.Y),
            Math.Max(1, (int)MathF.Round(rect.Width)), Math.Max(1, (int)MathF.Round(rect.Height)));

        internal static Color GetDoubledAlphaColour(Color color)
        {
            byte alpha = (byte)Math.Clamp((int)MathF.Round(color.A * (color.A / 255f)), 0, 255);
            return new Color(color.R, color.G, color.B, alpha);
        }

        public void Dispose()
        {
            if (_hitSoundPlayer != null) _hitSoundPlayer.CacheCleared -= OnHitSoundCacheCleared;
            if (_skinManager != null) _skinManager.SkinChanged -= OnSkinChanged;
            _whitePixel?.Dispose();
            _radialGlow?.Dispose();
            foreach (var column in _columns)
            {
                column.Dispose();
            }
        }
    }

    /// <summary>
    /// Representa una única columna dentro del playfield.
    /// Gestiona de forma individual el ciclo de vida de los objetos interactuables que caen por ella.
    /// </summary>
    public class Column : IDisposable
    {
        private static readonly BlendState StageLightBlend = new()
        {
            ColorSourceBlend = Blend.DestinationColor,
            ColorDestinationBlend = Blend.InverseSourceAlpha,
            AlphaSourceBlend = Blend.One,
            AlphaDestinationBlend = Blend.InverseSourceAlpha
        };
        public Nullscent.Beatmap.Beatmap? Beatmap { get; set; }
        private readonly int _index;
        private int _x;
        private int _width;
        private int _screenHeight;
        private readonly Texture2D _pixel;

        // Contenedores de elementos visuales (drawables)
        private readonly List<DrawableManiaHitObject> _allDrawables = new();
        private readonly List<DrawableManiaHitObject> _drawableHitObjects = new();
        private readonly List<HitExplosion> _explosions = new();
        private readonly List<HitExplosion> _explosionPool = new();
        private JudgementDisplayManager? _judgementDisplayManager;

        private readonly ManiaHitWindows _hitWindows;

        private bool _isPressed;
        private bool _isHolding;
        private double _lightingEndTime;
        private double _stageLightEndTime;
        private readonly HoldLightingTimeline _holdLightingTimeline = new();
        private int _totalColumnCount;
        private readonly HitSoundPlayer? _hitSoundPlayer;
        private int _defaultHitSound;
        private readonly Dictionary<ManiaHitObject, PreparedNoteAudio> _preparedHitSounds = new();

        public int X { get => _x; set => _x = value; }
        public int Index => _index;
        public int Width { get => _width; set => _width = value; }
        public int ScreenHeight { get => _screenHeight; set => _screenHeight = value; }
        public float LayoutScale { get; set; } = 1f;
        public float NoteHeightScale { get; set; } = 1f;
        public float ReceptorHeightScale { get; set; } = 1f;
        public int ScrollTop { get; set; }
        public int ScrollBottom { get; set; }
        public bool IsHiddenActive { get; set; }
        public bool IsPressed => _isPressed;
        public bool IsHolding => _isHolding;
        internal bool SuppressEffects { get; set; }
        internal IReadOnlyList<DrawableManiaHitObject> DrawableHitObjects => _drawableHitObjects;
        internal IReadOnlyList<DrawableManiaHitObject> AllDrawables => _allDrawables;

        internal void ResetSimulationState()
        {
            _isPressed = false;
            _isHolding = false;
            _lightingEndTime = 0;
            _stageLightEndTime = 0;
            _holdLightingTimeline.ClearReleaseFade();
            _explosions.Clear();
            _drawableHitObjects.Clear();
            for (int i = 0; i < _allDrawables.Count; i++)
            {
                _allDrawables[i].ResetState();
                _drawableHitObjects.Add(_allDrawables[i]);
            }
        }

        internal void BeginRebuildActiveDrawables(bool isPressed, bool isHolding)
        {
            _isPressed = isPressed;
            _isHolding = isHolding;
            _lightingEndTime = 0;
            _stageLightEndTime = 0;
            _holdLightingTimeline.ClearReleaseFade();
            _explosions.Clear();
            _drawableHitObjects.Clear();
        }

        internal void ActivateRestoredDrawable(DrawableManiaHitObject drawable) =>
            _drawableHitObjects.Add(drawable);

        internal void SetPressedStateDirect(bool pressed) => _isPressed = pressed;

        private void AddExplosion(HitResult result, double currentTime)
        {
            if (SuppressEffects) return;
            bool showHitLighting = Core.SettingsService.Instance.DrawHitLighting;
            bool isLightingEnabled = _skinManager?.IsLightingEnabled(_totalColumnCount) ?? true;
            if (!showHitLighting || !isLightingEnabled)
                return;

            HitExplosion? pooled = null;
            for (int i = 0; i < _explosionPool.Count; i++)
            {
                if (!_explosionPool[i].IsActive)
                {
                    pooled = _explosionPool[i];
                    break;
                }
            }

            if (pooled == null)
            {
                pooled = new HitExplosion(result, currentTime);
                _explosionPool.Add(pooled);
            }
            else
            {
                pooled.Reset(result, currentTime);
            }

            _explosions.Add(pooled);
        }

        private readonly SkinManager? _skinManager;

        public Column(int index, int x, int width, int screenHeight, Texture2D pixel, double overallDifficulty, HitSoundPlayer? hitSoundPlayer = null, bool isScoreV2 = false, int totalColumnCount = 4, SkinManager? skinManager = null,
            Config.ManiaGameplayRuleset? ruleset = null, double speedMultiplier = 1.0, double difficultyMultiplier = 1.0)
        {
            _index = index;
            _x = x;
            _width = width;
            _screenHeight = screenHeight;
            _pixel = pixel;
            var effectiveRuleset = ruleset ?? (isScoreV2 ? Config.ManiaGameplayRuleset.Lazer : Config.ManiaGameplayRuleset.Stable);
            _hitWindows = new ManiaHitWindows(overallDifficulty, true, effectiveRuleset, speedMultiplier, difficultyMultiplier);
            _totalColumnCount = totalColumnCount;
            _hitSoundPlayer = hitSoundPlayer;
            _defaultHitSound = hitSoundPlayer?.PrepareSample("normal-hitnormal") ?? 0;
            _skinManager = skinManager;
        }

        public void SetJudgementDisplayManager(JudgementDisplayManager? manager)
        {
            _judgementDisplayManager = manager;
        }

        internal void RefreshDefaultHitSound() =>
            _defaultHitSound = _hitSoundPlayer?.PrepareSample("normal-hitnormal") ?? 0;

        internal void RefreshPreparedHitSounds()
        {
            RefreshDefaultHitSound();
            foreach (DrawableManiaHitObject drawable in _drawableHitObjects)
                _preparedHitSounds[drawable.HitObject] = PrepareHitSounds(drawable.HitObject);
        }

        private PreparedNoteAudio PrepareHitSounds(ManiaHitObject hitObject)
        {
            if (_hitSoundPlayer == null) return new PreparedNoteAudio(Array.Empty<int>(), 1f);
            return _hitSoundPlayer.PrepareNoteAudio(hitObject);
        }

        public void AddHitObject(ManiaHitObject hitObject)
        {
            DrawableManiaHitObject? drawable = null;

            // Envolver la lógica del HitObject puro en una clase Drawable según su tipo
            if (hitObject is LongNote longNote)
            {
                drawable = new DrawableLongNote(longNote);
            }
            else if (hitObject is Note note)
            {
                drawable = new DrawableNote(note);
            }

            if (drawable != null)
            {
                drawable.Beatmap = this.Beatmap;
                drawable.IsHiddenActive = this.IsHiddenActive;
                _allDrawables.Add(drawable);
                _drawableHitObjects.Add(drawable);
                _preparedHitSounds[drawable.HitObject] = PrepareHitSounds(drawable.HitObject);
            }
        }

        public void Update(double currentTime, ManiaScoreProcessor scoreProcessor, double scrollSpeed, float receptorPosition,
            bool downScroll, int receptorY, int scrollTop, int scrollBottom, double playbackRate = 1.0)
        {
            double playfieldHeight = scrollBottom > scrollTop ? (scrollBottom - scrollTop) : Math.Max(1, _screenHeight);
            double travel = Math.Max(1, downScroll ? receptorY - scrollTop : scrollBottom - receptorY);
            double scrollTime = DrawableManiaHitObject.CalculateEffectiveScrollTime(scrollSpeed, playbackRate, travel, playfieldHeight);
            _isHolding = false;

            for (int i = 0; i < _drawableHitObjects.Count; i++)
            {
                var drawable = _drawableHitObjects[i];
                if (ManiaPlayfield.IsBeyondVisualLookahead(drawable.HitObject.StartTime, currentTime, scrollTime,
                    Beatmap, downScroll, receptorY, scrollTop, scrollBottom, _screenHeight))
                {
                    break;
                }

                drawable.PlaybackRate = playbackRate;
                drawable.CurrentCombo = scoreProcessor.Combo;

                // Manejo especial para el estado de presión de las notas largas (LN)
                if (drawable is DrawableLongNote drawableLN)
                {
#if DEBUG
                    LongNoteState stateBeforeFrameChecks = ((LongNote)drawableLN.HitObject).State;
                    bool tailJudgedBeforeFrameChecks = ((LongNote)drawableLN.HitObject).TailJudged;
#endif
                    drawableLN.UpdateHold(_isPressed);
                    drawableLN.CheckAutoMiss(currentTime, _hitWindows);
                    // Presentation must observe the result from this tick, including
                    // a tail completed automatically without a physical release.
                    drawableLN.Update(currentTime, scrollSpeed, receptorPosition, downScroll, _screenHeight, receptorY, scrollTop, scrollBottom);

                    if (drawableLN.HitObject is LongNote ln)
                    {
#if DEBUG
                        if (stateBeforeFrameChecks != ln.State || tailJudgedBeforeFrameChecks != ln.TailJudged)
                            LongNoteRenderDiagnostics.TraceStateEvent("playfield-update", ln, _index, currentTime,
                                stateBeforeFrameChecks, tailJudgedBeforeFrameChecks, drawableLN.IsJudged, _isPressed);
#endif
                        if (ln.State == LongNoteState.Holding)
                        {
                            _isHolding = true;
                        }

                        ApplyLongNoteJudgements(drawableLN, ln, currentTime, scoreProcessor);

                        // Remove and dispose only when drawableLN.IsJudged is true (after scrolling past)
                        if (drawableLN.IsJudged)
                        {
#if DEBUG
                            LongNoteRenderDiagnostics.TraceStateEvent("drawable-removed", ln, _index, currentTime,
                                ln.State, ln.TailJudged, drawableLN.IsJudged, _isPressed);
#endif
                            _drawableHitObjects.RemoveAt(i);
                            i--;
                            continue;
                        }
                    }
                }
                else
                {
                    drawable.Update(currentTime, scrollSpeed, receptorPosition, downScroll, _screenHeight, receptorY, scrollTop, scrollBottom);
                    // Check for auto-miss for regular notes (and other non-LN drawable hit objects)
                    drawable.CheckForResult(currentTime, _hitWindows);

                    if (drawable.HasResult)
                    {
                        if (drawable.Result.HasValue && drawable.Result.Value == HitResult.Miss)
                        {
                            _judgementDisplayManager?.EnqueueJudgement(drawable.Result.Value, 0, currentTime, Index, Scoring.HitNoteKind.Tap);
                        }

                        OnHitObjectJudged(drawable, currentTime, scoreProcessor);
                        _drawableHitObjects.RemoveAt(i);
                        i--;
                        continue;
                    }
                }
            }

            _holdLightingTimeline.ObserveHoldState(currentTime, _isHolding);

            // Actualizar ciclo de vida de explosiones visuales sin usar .ToList() para evitar recolector de basura (GC)
            for (int i = 0; i < _explosions.Count; i++)
            {
                var explosion = _explosions[i];
                explosion.Update(currentTime);
                if (!explosion.IsActive)
                {
                    _explosions.RemoveAt(i);
                    i--;
                }
            }
        }

        private void ApplyLongNoteJudgements(DrawableLongNote drawableLN, LongNote ln, double eventTime, ManiaScoreProcessor scoreProcessor)
        {
            if (scoreProcessor.UsesScoreV1)
            {
                // Stable ScoreV1: 1 combined score/accuracy judgement per LN (emitted at tail completion).
                if (ln.HeadJudged && !drawableLN.IsHeadApplied)
                {
                    if (ln.HeadResult == HitResult.Miss)
                    {
                        scoreProcessor.ApplyHoldBreak();
                        drawableLN.AppliedHoldBreakCount = ln.HoldBreakCount;
                    }
                    else
                    {
                        scoreProcessor.ApplyHoldComboTicks(1);
                        AddExplosion(ln.HeadResult, eventTime);
                    }
                    drawableLN.IsHeadApplied = true;
                }

                if (ln.HoldBreakCount != drawableLN.AppliedHoldBreakCount)
                {
                    scoreProcessor.ApplyHoldBreak();
                    drawableLN.AppliedHoldBreakCount = ln.HoldBreakCount;
                }

                if (ln.TailJudged && !drawableLN.IsTailApplied)
                {
                    scoreProcessor.ApplyResult(ln.TailResult, isHoldPart: false, incrementCombo: ln.ShouldIncrementComboOnTail(scoreProcessor.UsesScoreV1));
                    if (ln.TailResult != HitResult.Miss)
                        AddExplosion(ln.TailResult, eventTime);

                    double tailOffset = ln.TailReleaseTime - ln.EndTime;
                    _judgementDisplayManager?.EnqueueJudgement(ln.TailResult, tailOffset, eventTime, Index, Scoring.HitNoteKind.LongNoteTail);
                    drawableLN.IsTailApplied = true;
                }
                return;
            }

            // Lazer / ScoreV2: head and tail are judged and scored independently.
            if (ln.HeadJudged && !drawableLN.IsHeadApplied)
            {
                scoreProcessor.ApplyResult(ln.HeadResult, isHoldPart: true);
                if (ln.HeadResult != HitResult.Miss)
                    AddExplosion(ln.HeadResult, eventTime);

                double headOffset = ln.HeadHitTime - ln.StartTime;
                _judgementDisplayManager?.EnqueueJudgement(ln.HeadResult, headOffset, eventTime, Index, Scoring.HitNoteKind.LongNoteHead);
                drawableLN.IsHeadApplied = true;
            }

            if (ln.TailJudged && !drawableLN.IsTailApplied)
            {
                scoreProcessor.ApplyResult(ln.TailResult, isHoldPart: true);
                if (ln.TailResult != HitResult.Miss)
                    AddExplosion(ln.TailResult, eventTime);

                double tailOffset = ln.TailReleaseTime - ln.EndTime;
                _judgementDisplayManager?.EnqueueJudgement(ln.TailResult, tailOffset, eventTime, Index, Scoring.HitNoteKind.LongNoteTail);
                drawableLN.IsTailApplied = true;
            }
        }

        /// <summary>
        /// Evaluates pending hold updates and auto-misses up to <paramref name="eventTime"/>
        /// without mutating presentation state, ensuring deterministic temporal ordering between
        /// timestamped input events and note/tail expirations regardless of frame rate.
        /// </summary>
        internal void AdvanceLogicTo(double eventTime, ManiaScoreProcessor scoreProcessor)
        {
            double missWindow = _hitWindows.WindowFor(HitResult.Miss);
            for (int i = 0; i < _drawableHitObjects.Count; i++)
            {
                var drawable = _drawableHitObjects[i];
                if (drawable.HitObject.StartTime > eventTime + missWindow)
                    break;

                if (drawable is DrawableLongNote drawableLN)
                {
                    drawableLN.UpdateHold(_isPressed);
                    drawableLN.CheckAutoMiss(eventTime, _hitWindows);

                    if (drawableLN.HitObject is LongNote ln)
                    {
                        ApplyLongNoteJudgements(drawableLN, ln, eventTime, scoreProcessor);
                        if (drawableLN.IsJudged)
                        {
                            _drawableHitObjects.RemoveAt(i);
                            i--;
                        }
                    }
                }
                else
                {
                    drawable.CheckForResult(eventTime, _hitWindows);
                    if (drawable.HasResult)
                    {
                        if (drawable.Result.HasValue && drawable.Result.Value == HitResult.Miss)
                            _judgementDisplayManager?.EnqueueJudgement(drawable.Result.Value, 0, eventTime, Index, Scoring.HitNoteKind.Tap);
                        OnHitObjectJudged(drawable, eventTime, scoreProcessor);
                        _drawableHitObjects.RemoveAt(i);
                        i--;
                    }
                }
            }
        }

        internal double NextClassicExpiry(double throughTime)
        {
            double next = double.PositiveInfinity;
            foreach (var drawable in _drawableHitObjects)
            {
                double start = drawable.HitObject.StartTime;
                if (start > throughTime)
                    break;

                double time = drawable.HitObject is LongNote { HeadJudged: true } hold
                    ? (hold.TailJudged ? double.PositiveInfinity : hold.EndTime)
                    : start;
                double expiry = ClassicExpiry(time);
                if (expiry <= throughTime)
                    next = Math.Min(next, expiry);
            }
            return next;
        }

        private double ClassicExpiry(double objectTime)
        {
            double expiry = objectTime + _hitWindows.AutoMissWindow;
            return expiry - objectTime < _hitWindows.AutoMissWindow ? Math.BitIncrement(expiry) : expiry;
        }

        internal void ApplyClassicBodyTicks(double eventTime, ManiaScoreProcessor scoreProcessor)
        {
            foreach (var drawable in _drawableHitObjects)
            {
                if (drawable.HitObject.StartTime > eventTime)
                    break;
                if (drawable.HitObject is LongNote hold)
                    scoreProcessor.ApplyHoldComboTicks(hold.TakeStableBodyTicks(eventTime, _hitWindows.SpeedMultiplier));
            }
        }

        private void PlayNoteHitsound(ManiaHitObject hitObject)
        {
            if (SuppressEffects || _hitSoundPlayer == null) return;
            if (!_preparedHitSounds.TryGetValue(hitObject, out var prepared)) return;
            _hitSoundPlayer.PlayPreparedNote(in prepared);
        }

        public void OnKeyPress(double currentTime, ManiaScoreProcessor scoreProcessor)
        {
            _isPressed = true;
            _stageLightEndTime = 0;
            _holdLightingTimeline.ClearReleaseFade();
            bool hitSuccess = false;

            if (scoreProcessor.UsesScoreV1)
            {
                foreach (var drawable in _drawableHitObjects)
                {
                    if (drawable.HitObject.StartTime > currentTime)
                        break;
                    if (drawable is DrawableLongNote && drawable.HitObject is LongNote hold
                        && hold.TryResumeStableHold(currentTime))
                    {
                        hitSuccess = true;
                        break;
                    }
                }
            }

            // Encontrar la primera nota pendiente (o candidata válida para LN)
            DrawableManiaHitObject? candidate = null;
            foreach (var drawable in _drawableHitObjects)
            {
                if (drawable.HitObject.StartTime > currentTime + 500)
                {
                    break;
                }

                if (drawable.HasResult) continue;

                if (drawable is DrawableLongNote drawableLN)
                {
                    if (drawableLN.HitObject is LongNote ln && !ln.HeadJudged)
                    {
                        candidate = drawable;
                        break;
                    }
                }
                else
                {
                    candidate = drawable;
                    break;
                }
            }

            // Si hay una nota candidata, intentar juzgarla
            if (candidate != null)
            {
                if (candidate is DrawableLongNote drawableLN)
                {
                    if (drawableLN.HitObject is LongNote ln)
                    {
                        double offset = currentTime - ln.StartTime;
                        var result = _hitWindows.JudgeHit(offset);

                        // Si aún no ha entrado en la ventana de juicio, la pulsación no hace nada (se ignora)
                        if (result == HitResult.None)
                        {
                            if (!SuppressEffects) _hitSoundPlayer?.PlayPreparedSample(_defaultHitSound);
                            return;
                        }

                        // Procesar la pulsación de la cabeza de la LN
#if DEBUG
                        LongNoteState stateBeforeHeadInput = ln.State;
                        bool tailJudgedBeforeHeadInput = ln.TailJudged;
#endif
                        drawableLN.CheckForResult(currentTime, _hitWindows);
                        if (scoreProcessor.UsesScoreV1)
                            ApplyLongNoteJudgements(drawableLN, ln, currentTime, scoreProcessor);
#if DEBUG
                        LongNoteRenderDiagnostics.TraceStateEvent("key-press", ln, _index, currentTime,
                            stateBeforeHeadInput, tailJudgedBeforeHeadInput, drawableLN.IsJudged, _isPressed);
#endif

                        if (ln.HeadJudged && ln.HeadResult != HitResult.Miss)
                        {
                            _holdLightingTimeline.RecordHoldStart(currentTime);
                            _lightingEndTime = currentTime + 150;
                            PlayNoteHitsound(ln);
                            hitSuccess = true;
                        }
                    }
                }
                else
                {
                    double offset = currentTime - candidate.HitObject.StartTime;
                    var result = _hitWindows.JudgeHit(offset);

                    // Si aún no ha entrado en la ventana de juicio, la pulsación no hace nada (se ignora)
                    if (result == HitResult.None)
                    {
                        if (!SuppressEffects) _hitSoundPlayer?.PlayPreparedSample(_defaultHitSound);
                        return;
                    }

                    // Consumir el juicio de la nota normal
                    candidate.OnJudged(result);

                    if (candidate.HasResult)
                    {
                        if (candidate.Result.HasValue)
                        {
                            _judgementDisplayManager?.EnqueueJudgement(candidate.Result.Value, offset, currentTime, Index, Scoring.HitNoteKind.Tap);
                        }

                        OnHitObjectJudged(candidate, currentTime, scoreProcessor);

                        if (candidate.Result != HitResult.Miss)
                        {
                            PlayNoteHitsound(candidate.HitObject);
                            hitSuccess = true;
                        }

                        _drawableHitObjects.Remove(candidate);
                        _lightingEndTime = currentTime + 150;
                    }
                }
            }

            // Si no se golpeó ninguna nota con éxito, reproducir hitsound de feedback por defecto
            if (!hitSuccess)
            {
                if (!SuppressEffects) _hitSoundPlayer?.PlayPreparedSample(_defaultHitSound);
            }
        }

        public void OnKeyRelease(double currentTime, ManiaScoreProcessor scoreProcessor)
        {
            _holdLightingTimeline.RecordKeyRelease(currentTime, HasActiveLongNoteHold());
            _isPressed = false;
            _stageLightEndTime = currentTime + 250;

            // Evaluar los resultados de soltar el teclado para las colas de las LN
            for (int i = 0; i < _drawableHitObjects.Count; i++)
            {
                var drawable = _drawableHitObjects[i];
                if (drawable.HitObject.StartTime > currentTime + 500)
                {
                    break;
                }

                if (drawable is DrawableLongNote drawableLN)
                {
                    if (drawableLN.HitObject is LongNote ln && !ln.TailJudged)
                    {
#if DEBUG
                        LongNoteState stateBeforeRelease = ln.State;
                        bool tailJudgedBeforeRelease = ln.TailJudged;
#endif
                        drawableLN.OnKeyRelease(currentTime, _hitWindows);
                        if (scoreProcessor.UsesScoreV1)
                            ApplyLongNoteJudgements(drawableLN, ln, currentTime, scoreProcessor);
#if DEBUG
                        LongNoteRenderDiagnostics.TraceStateEvent("key-release", ln, _index, currentTime,
                            stateBeforeRelease, tailJudgedBeforeRelease, drawableLN.IsJudged, _isPressed);
#endif
                        // En osu!mania nativo las colas de LN no reproducen hitsound al soltarse
                        // (solo ocurría históricamente en mapas convertidos de osu!standard).
                    }
                }
            }
        }

        private bool HasActiveLongNoteHold()
        {
            foreach (DrawableManiaHitObject drawable in _drawableHitObjects)
            {
                if (drawable is DrawableLongNote longNote
                    && longNote.HitObject is LongNote note
                    && note.State == LongNoteState.Holding)
                    return true;
            }

            return false;
        }

        private void OnHitObjectJudged(DrawableManiaHitObject drawable, double currentTime, ManiaScoreProcessor scoreProcessor)
        {
            if (!drawable.Result.HasValue) return;

            var result = drawable.Result.Value;

            scoreProcessor.ApplyResult(result);
            if (result != HitResult.Miss)
            {
                AddExplosion(result, currentTime);
            }

        }

        private Color GetLaneColor(int index)
        {
            if (_totalColumnCount == 4)
            {
                if (index == 0 || index == 3) return new Color(84, 200, 255); // Cyan
                return new Color(255, 102, 171); // Pink
            }
            else if (_totalColumnCount == 7)
            {
                if (index == 3) return Color.White;
                if (index == 1 || index == 5) return new Color(84, 200, 255); // Cyan
                return new Color(255, 102, 171); // Pink
            }
            else
            {
                return index % 2 == 0 ? new Color(255, 102, 171) : new Color(84, 200, 255);
            }
        }

        public void DrawBackground(SpriteBatch spriteBatch, Texture2D pixel)
        {
            // Fondo de la columna alternando colores para distinguir separación
            Color columnBg = _index % 2 == 0 ? new Color(20, 20, 25, 180) : new Color(25, 25, 30, 180);
            if (_skinManager?.GetManiaProfile(_totalColumnCount) != null)
                columnBg = Color.Black;
            
            // Si la skin define un color específico para esta columna, lo usamos
            var customColColor = _skinManager?.GetColumnColorMap(_totalColumnCount, _index);
            if (customColColor.HasValue)
            {
                columnBg = new Color(customColColor.Value.R, customColColor.Value.G,
                    customColColor.Value.B, customColColor.Value.A);
            }
            
            var columnRect = new Rectangle(_x, ScrollTop, _width, Math.Max(1, ScrollBottom - ScrollTop));
            spriteBatch.Draw(pixel, columnRect, columnBg);
#if DEBUG
            if (LongNoteRenderDiagnostics.DrawCheckerboardLaneBackground)
            {
                const int tileSize = 16;
                for (int y = ScrollTop; y < ScrollBottom; y += tileSize)
                {
                    int row = (y - ScrollTop) / tileSize;
                    for (int x = _x; x < _x + _width; x += tileSize)
                    {
                        int column = (x - _x) / tileSize;
                        if (((row + column) & 1) == 0) continue;
                        spriteBatch.Draw(pixel, new Rectangle(x, y,
                            Math.Min(tileSize, _x + _width - x), Math.Min(tileSize, ScrollBottom - y)),
                            new Color(80, 220, 255));
                    }
                }
            }
#endif
        }

        public void Draw(SpriteBatch spriteBatch, Texture2D pixel, double currentTime, double scrollSpeed,
            bool downScroll, int receptorY, int receptorSpriteY, float layoutScale, int layoutOffsetY, double playbackRate = 1.0)
        {

            // StageLight is part of the column background, below notes and keys.
            float stageLightProgress = _isPressed ? 1f : (float)Math.Clamp((_stageLightEndTime - currentTime) / 250d, 0, 1);
            if (stageLightProgress > 0 && !Core.SettingsService.Instance.UseReducedGameplayEffects)
            {
                ResolvedManiaKeymode? resolvedMode = _skinManager?.GetResolvedKeymode(_totalColumnCount);
                Texture2D? stageLight = resolvedMode != null && resolvedMode.StageAssets.TryGetValue("light", out ResolvedSkinAnimation? stageLightAnimation)
                    ? stageLightAnimation.FrameAt(currentTime) : null;
                if (stageLight != null && !_skinManager!.IsIntentionalBlank(stageLight))
                {
                    Color lightTint = Color.White;
                    var customLightColor = _skinManager?.GetStageLightColour(_totalColumnCount, _index);
                    if (customLightColor.HasValue)
                    {
                        lightTint = new Color(customLightColor.Value.R, customLightColor.Value.G, customLightColor.Value.B, customLightColor.Value.A);
                    }

                    float logicalLightPosition = ManiaLayoutEngine.ResolveStageLightAnchorY(
                        resolvedMode?.Definition.LightPosition, downScroll);
                    int lightPos = (int)MathF.Round(layoutOffsetY + logicalLightPosition * layoutScale);
                    Vector2 lightSize = _skinManager!.GetLogicalSize(stageLight);
                    float aspect = lightSize.Y / lightSize.X;
                    int lightW = _width;
                    int fullLightHeight = Math.Max(1, (int)MathF.Round(_width * aspect));
                    int lightY = downScroll ? lightPos - fullLightHeight : lightPos;
                    var lightRect = new Rectangle(_x, lightY, lightW, fullLightHeight);
                    
                    SpriteEffects effects = downScroll ? SpriteEffects.None : SpriteEffects.FlipVertically;
                    spriteBatch.End();
                    spriteBatch.Begin(SpriteSortMode.Deferred, StageLightBlend);
                    spriteBatch.Draw(stageLight, lightRect, null, lightTint * stageLightProgress, 0f, Vector2.Zero, effects, 0f);
#if DEBUG
                    if (LongNoteRenderDiagnostics.DrawOutlines)
                        LongNoteRenderDiagnostics.DrawOutline(spriteBatch, pixel, lightRect, Color.Orange);
                    double stageLightElapsed = currentTime - (_stageLightEndTime - 250d);
                    LongNoteRenderDiagnostics.TraceLayer("stage-light", stageLight, lightSize, lightRect, null, effects,
                        !_isPressed && LongNoteRenderDiagnostics.ShouldTraceEffect(stageLightElapsed));
#endif
                    spriteBatch.End();
                    spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
                }
            }

            bool keysUnderNotes = _skinManager?.AreKeysUnderNotes(_totalColumnCount) ?? false;

            // Local function to draw Notes
            void DrawNotes()
            {
                double playfieldHeight = ScrollBottom > ScrollTop ? (ScrollBottom - ScrollTop) : Math.Max(1, _screenHeight);
                double travel = Math.Max(1, downScroll ? receptorY - ScrollTop : ScrollBottom - receptorY);
                double scrollTime = DrawableManiaHitObject.CalculateEffectiveScrollTime(scrollSpeed, playbackRate, travel, playfieldHeight);
                int maxIndex = 0;
                for (int i = 0; i < _drawableHitObjects.Count; i++)
                {
                    if (ManiaPlayfield.IsBeyondVisualLookahead(_drawableHitObjects[i].HitObject.StartTime, currentTime, scrollTime,
                        Beatmap, downScroll, receptorY, ScrollTop, ScrollBottom, _screenHeight))
                    {
                        maxIndex = i;
                        break;
                    }
                    maxIndex = i + 1;
                }

                for (int i = maxIndex - 1; i >= 0; i--)
                {
                    var drawable = _drawableHitObjects[i];
                    if (drawable.IsJudged)
                    {
                        continue;
                    }
                    drawable.PlaybackRate = playbackRate;
                    drawable.Draw(spriteBatch, pixel, _skinManager, _totalColumnCount, _index, _x, currentTime, scrollSpeed,
                        receptorY, downScroll, _screenHeight, _width, LayoutScale, NoteHeightScale);
                }
            }

            // Local function to draw Receptor
            void DrawReceptor()
            {
                ResolvedManiaKeymode? resolvedMode = _skinManager?.GetResolvedKeymode(_totalColumnCount);
                ResolvedManiaLane? resolvedLane = resolvedMode != null && _index < resolvedMode.Lanes.Count
                    ? resolvedMode.Lanes[_index] : null;
                ResolvedSkinAnimation? keyAnimation = _isPressed
                    ? resolvedLane?.PressedReceptor ?? resolvedLane?.Receptor : resolvedLane?.Receptor;
                Texture2D? keyTexture = keyAnimation?.FrameAt(currentTime);
                if (keyTexture != null)
                {
                    SkinSpriteMetrics metrics = _skinManager!.GetSpriteMetrics(_totalColumnCount, _index, "receptor");
                    Vector2 keySize = _skinManager!.GetLogicalSize(keyTexture);
                    float keyWidth = Math.Max(1f, _width * metrics.WidthRatio);
                    float keyHeight = metrics.HeightMode switch
                    {
                        SpriteHeightMode.LogicalTextureHeight => keySize.Y * LayoutScale,
                        SpriteHeightMode.ReferenceWidthAspect when metrics.ReferenceWidth > 0f => metrics.ReferenceWidth * LayoutScale * keySize.Y / keySize.X,
                        SpriteHeightMode.LaneWidthFraction => _width * metrics.HeightValue,
                        _ => keyWidth * keySize.Y / keySize.X
                    } * ReceptorHeightScale;

                    int keyY = (int)MathF.Round(downScroll ? receptorSpriteY - keyHeight + metrics.OffsetY * LayoutScale : receptorSpriteY + metrics.OffsetY * LayoutScale);
                    int keyX = (int)MathF.Round(_x + (_width - keyWidth) / 2f + _width * metrics.OffsetXRatio);
                    var keyRect = new Rectangle(keyX, keyY, Math.Max(1, (int)MathF.Round(keyWidth)), Math.Max(1, (int)MathF.Round(keyHeight)));
                    SpriteEffects effects = _skinManager.FlipKey(_totalColumnCount, _index, _isPressed, downScroll)
                        ? SpriteEffects.FlipVertically : SpriteEffects.None;
                    spriteBatch.Draw(keyTexture, keyRect, null, Color.White, 0f, Vector2.Zero, effects, 0f);
#if DEBUG
                    if (LongNoteRenderDiagnostics.DrawOutlines)
                        LongNoteRenderDiagnostics.DrawOutline(spriteBatch, pixel, keyRect, Color.Cyan);
#endif
                }
                else
                {
                    int keyHeight = 20;
                    int keyY = downScroll ? receptorSpriteY - keyHeight : receptorSpriteY;
                    var keyRect = new Rectangle(_x + 3, keyY, _width - 6, keyHeight);
                    Color keyBgColor = _isPressed ? GetLaneColor(_index) * 0.4f : Color.Black * 0.5f;
                    spriteBatch.Draw(pixel, keyRect, keyBgColor);
                    
                    Color keyBorderColor = _isPressed ? GetLaneColor(_index) : Color.White * 0.7f;
                    spriteBatch.Draw(pixel, new Rectangle(keyRect.X, keyRect.Y, keyRect.Width, 2), keyBorderColor);
                    spriteBatch.Draw(pixel, new Rectangle(keyRect.X, keyRect.Y + keyRect.Height - 2, keyRect.Width, 2), keyBorderColor);
                    spriteBatch.Draw(pixel, new Rectangle(keyRect.X, keyRect.Y, 2, keyRect.Height), keyBorderColor);
                    spriteBatch.Draw(pixel, new Rectangle(keyRect.X + keyRect.Width - 2, keyRect.Y, 2, keyRect.Height), keyBorderColor);
#if DEBUG
                    if (LongNoteRenderDiagnostics.DrawOutlines)
                        LongNoteRenderDiagnostics.DrawOutline(spriteBatch, pixel, keyRect, Color.Cyan);
#endif
                }
            }

            if (keysUnderNotes)
            {
                DrawReceptor();
                DrawNotes();
            }
            else
            {
                DrawNotes();
                DrawReceptor();
            }
        }

        public void DrawForeground(SpriteBatch spriteBatch, Texture2D radialGlow, double currentTime, int receptorY, bool downScroll)
        {
            if (!Core.SettingsService.Instance.DrawHitLighting) return;

            DrawHoldLighting(spriteBatch, currentTime, receptorY, downScroll);

            ResolvedManiaKeymode? resolvedMode = _skinManager?.GetResolvedKeymode(_totalColumnCount);
            ResolvedManiaLane? resolvedLane = resolvedMode != null && _index >= 0 && _index < resolvedMode.Lanes.Count
                ? resolvedMode.Lanes[_index] : null;
            ResolvedSkinAnimation? skinnedExplosion = resolvedLane?.NoteLighting;
            // An absent optional effect in a resolved legacy lane must not turn
            // into a procedural glow. The geometric fallback is for other modes.
            if (skinnedExplosion?.FirstFrame is { } lightFrame
                ? _skinManager!.IsIntentionalBlank(lightFrame)
                : resolvedMode?.Provider == SkinProviderKind.OsuLegacy)
                return;
            bool flipLightingHorizontally = resolvedMode != null
                && ManiaSkinRules.ShouldFlipLightingHorizontally(resolvedMode.Definition, downScroll);
            int explosionCount = _explosions.Count;
            bool additiveExplosions = skinnedExplosion != null && explosionCount > 0;
            if (additiveExplosions)
            {
                spriteBatch.End();
                spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
            }
            for (int i = 0; i < explosionCount; i++)
            {
                float[]? normalLightingWidths = _skinManager?.GetLightingNWidths(_totalColumnCount);
                float? normalLightingWidth = normalLightingWidths != null && _index < normalLightingWidths.Length
                    ? normalLightingWidths[_index] : null;
                var lightColour = _skinManager?.GetColourLight(_totalColumnCount, _index);
                Color? lightTint = lightColour is { } c ? new Color(c.R, c.G, c.B, c.A) : null;
                _explosions[i].Draw(spriteBatch, _pixel, radialGlow, _x, _width, receptorY, currentTime,
                    skinnedExplosion, _skinManager, LayoutScale, normalLightingWidth, lightTint, flipLightingHorizontally);
            }
            if (additiveExplosions)
            {
                spriteBatch.End();
                spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            }
        }

        private void DrawHoldLighting(SpriteBatch spriteBatch, double currentTime, int receptorY, bool downScroll)
        {
            if (!_holdLightingTimeline.ShouldDraw(currentTime, _isHolding)) return;

            ResolvedManiaKeymode? resolvedMode = _skinManager?.GetResolvedKeymode(_totalColumnCount);
            ResolvedManiaLane? lane = resolvedMode != null && _index >= 0 && _index < resolvedMode.Lanes.Count
                ? resolvedMode.Lanes[_index] : null;
            ResolvedSkinAnimation? lightingAnimation = lane?.HoldLighting;
            Texture2D? lightingTexture = lightingAnimation?.FrameAt(_holdLightingTimeline.GetAnimationElapsedMs(currentTime));
            bool isLightingEnabled = _skinManager?.IsLightingEnabled(_totalColumnCount) ?? true;
            if (lightingTexture == null || !isLightingEnabled || _skinManager!.IsIntentionalBlank(lightingTexture)) return;

            float alpha = _holdLightingTimeline.GetAlpha(currentTime, _isHolding);
            Vector2 logicalSize = _skinManager!.GetLogicalSize(lightingTexture);
            float targetWidth = logicalSize.X * LayoutScale;
            float[]? configuredWidths = _skinManager.GetLightingLWidths(_totalColumnCount);
            if (configuredWidths != null && _index < configuredWidths.Length && configuredWidths[_index] > 0)
                targetWidth = configuredWidths[_index] * LayoutScale;

            int lightW = Math.Max(1, (int)MathF.Round(targetWidth));
            int lightH = Math.Max(1, (int)MathF.Round(targetWidth * logicalSize.Y / logicalSize.X));
            int lightX = _x + (_width - lightW) / 2;
            int lightY = receptorY - lightH / 2;
            Rectangle lightRect = new Rectangle(lightX, lightY, lightW, lightH);

            spriteBatch.End();
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
            var configuredTint = _skinManager.GetColourLight(_totalColumnCount, _index);
            Color tint = configuredTint is { } c ? new Color(c.R, c.G, c.B, c.A) : Color.White;
            SpriteEffects effects = resolvedMode != null
                && ManiaSkinRules.ShouldFlipLightingHorizontally(resolvedMode.Definition, downScroll)
                    ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
            spriteBatch.Draw(lightingTexture, lightRect, null, tint * alpha, 0f, Vector2.Zero, effects, 0f);
#if DEBUG
            if (LongNoteRenderDiagnostics.DrawOutlines)
                LongNoteRenderDiagnostics.DrawOutline(spriteBatch, _pixel, lightRect, Color.Cyan);
            double releaseElapsed = _isHolding ? 0 : (1f - alpha / 0.4f) * 120d;
            LongNoteRenderDiagnostics.TraceLayer("lighting-L", lightingTexture, logicalSize, lightRect, null, effects,
                !_isHolding && LongNoteRenderDiagnostics.ShouldTraceEffect(releaseElapsed));
#endif
            spriteBatch.End();
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
        }

        public void Dispose()
        {
            _preparedHitSounds.Clear();
            foreach (var drawable in _allDrawables)
            {
                drawable.Dispose();
            }
            _allDrawables.Clear();
            _drawableHitObjects.Clear();
        }
    }
}
