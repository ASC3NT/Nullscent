#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.UI;

namespace Nullscent.Screens
{
    /// <summary>
    /// Editor visual de HUD integrado sobre el sistema UI propio de Nullscent (Fase 4).
    /// Cero coste durante gameplay cuando está cerrado.
    /// Soporta arrastre libre/snap absoluto con mouse, movimiento con teclado
    /// (Flechas=8px, Shift+Flechas=1px, Ctrl+Flechas=32px), rueda para escala/opacidad
    /// y previsualización virtual de resoluciones (4:3, 16:9, 21:9) y keycounts (4K/7K/10K) sin tocar DXGI.
    /// </summary>
    public sealed class HudEditorOverlay
    {
        private static readonly (int W, int H, string Label)[] PreviewResolutions =
        {
            (800, 600, "800×600 (4:3)"),
            (1024, 768, "1024×768 (4:3)"),
            (1280, 720, "1280×720 (16:9)"),
            (1920, 1080, "1920×1080 (16:9)"),
            (2560, 1080, "2560×1080 (21:9)")
        };
        private static readonly int[] PreviewKeyCounts = { 4, 7, 10 };

        private const double KeyRepeatInitialDelaySec = 0.26;
        private const double KeyRepeatIntervalSec = 0.045;

        private readonly Game1 _game;
        private readonly HudPresetManager _presetManager;
        private readonly Action<HudLayoutPreset> _onApplied;
        private HudEditorSession? _session;
        private Texture2D? _pixel;

        private Point _dragStartMouse;
        private string? _hoveredWidgetId;
        private double _arrowHoldTimer;
        private bool _arrowRepeatActive;
        private int _lastArrowDirX;
        private int _lastArrowDirY;

        private int _resIndex = 2;
        private int _kcIndex = 0;
        private int _presetCycleIndex = 1;
        private MouseState _prevMouse;
        private KeyboardState _prevKey;

        private readonly List<(Rectangle Bounds, string Label, Action OnClick, bool Highlight)> _buttons = new();

        public bool IsOpen => _session != null;

        public HudEditorOverlay(Game1 game, HudPresetManager presetManager, Action<HudLayoutPreset> onApplied)
        {
            _game = game;
            _presetManager = presetManager;
            _onApplied = onApplied;
        }

        public void Open()
        {
            if (_session != null) return;
            _session = new HudEditorSession(_presetManager.ActiveLayout);
            _session.PreviewWidth = PreviewResolutions[_resIndex].W;
            _session.PreviewHeight = PreviewResolutions[_resIndex].H;
            _session.PreviewKeyCount = PreviewKeyCounts[_kcIndex];
            _hoveredWidgetId = null;
            _arrowHoldTimer = 0;
            _arrowRepeatActive = false;
            _prevMouse = _game.GetUiMouseState();
            _prevKey = Keyboard.GetState();
        }

        public void CloseWithoutSaving()
        {
            _session?.Cancel();
            _session = null;
            _hoveredWidgetId = null;
        }

        private void ApplyAndClose()
        {
            if (_session == null) return;
            var applied = _session.Apply();
            _presetManager.SaveActiveLayout(applied);
            _onApplied(applied);
            _session = null;
            _hoveredWidgetId = null;
        }

        public void Update(GameTime gameTime)
        {
            if (_session == null) return;

            double dt = Math.Clamp(gameTime.ElapsedGameTime.TotalSeconds, 0.0, 0.1);
            var kb = Keyboard.GetState();
            var mouse = _game.GetUiMouseState();
            bool ctrl = kb.IsKeyDown(Keys.LeftControl) || kb.IsKeyDown(Keys.RightControl);
            bool shift = kb.IsKeyDown(Keys.LeftShift) || kb.IsKeyDown(Keys.RightShift);
            bool alt = kb.IsKeyDown(Keys.LeftAlt) || kb.IsKeyDown(Keys.RightAlt);

            bool JustPressed(Keys k) => kb.IsKeyDown(k) && _prevKey.IsKeyUp(k);

            if (JustPressed(Keys.Escape))
            {
                CloseWithoutSaving();
                return;
            }
            if (ctrl && JustPressed(Keys.Z)) _session.Undo();
            if (ctrl && JustPressed(Keys.Y)) _session.Redo();
            if (ctrl && (JustPressed(Keys.D0) || JustPressed(Keys.NumPad0))) _session.CenterSelectedOnAnchor();

            if (!ctrl && JustPressed(Keys.Tab))
                _session.SelectNextWidget(shift ? -1 : 1);
            if (!ctrl && (JustPressed(Keys.Space) || JustPressed(Keys.V)) && _session.SelectedWidget is { } toggleW)
            {
                _session.PushUndoCheckpoint();
                toggleW.Enabled = !toggleW.Enabled;
            }
            if (!ctrl && JustPressed(Keys.R) && _session.SelectedWidgetId is { } resetId)
                _session.ResetWidget(resetId);
            if (!ctrl && JustPressed(Keys.G))
                _session.ShowGrid = !_session.ShowGrid;
            if (!ctrl && JustPressed(Keys.S))
                _session.SnapToGrid = !_session.SnapToGrid;

            var (canvasRect, playfieldVirtual, scale) = ComputeCanvasGeometry(_game.WindowWidth, _game.WindowHeight);
            BuildButtons(_game.WindowWidth, _game.WindowHeight, playfieldVirtual);

            // Movimiento por teclado con flechas:
            // Shift + Flechas = 1 px (fino) | Flechas = 8 px (normal) | Ctrl + Flechas = 32 px (grande)
            int dirX = (kb.IsKeyDown(Keys.Right) ? 1 : 0) - (kb.IsKeyDown(Keys.Left) ? 1 : 0);
            int dirY = (kb.IsKeyDown(Keys.Down) ? 1 : 0) - (kb.IsKeyDown(Keys.Up) ? 1 : 0);
            if (dirX != 0 || dirY != 0)
            {
                var step = ctrl ? HudNudgeStep.Large : (shift ? HudNudgeStep.Fine : HudNudgeStep.Normal);
                bool directionChanged = dirX != _lastArrowDirX || dirY != _lastArrowDirY;
                if (directionChanged)
                {
                    _session.NudgeSelected(dirX, dirY, step, playfieldVirtual, pushUndo: true);
                    _arrowHoldTimer = 0;
                    _arrowRepeatActive = false;
                    _lastArrowDirX = dirX;
                    _lastArrowDirY = dirY;
                }
                else
                {
                    _arrowHoldTimer += dt;
                    double threshold = _arrowRepeatActive ? KeyRepeatIntervalSec : KeyRepeatInitialDelaySec;
                    if (_arrowHoldTimer >= threshold)
                    {
                        _arrowHoldTimer -= threshold;
                        _arrowRepeatActive = true;
                        _session.NudgeSelected(dirX, dirY, step, playfieldVirtual, pushUndo: false);
                    }
                }
            }
            else
            {
                _lastArrowDirX = 0;
                _lastArrowDirY = 0;
                _arrowHoldTimer = 0;
                _arrowRepeatActive = false;
            }

            // Rueda del mouse sobre el lienzo: escala (±0.05x) o Shift+Rueda: opacidad (±5%)
            int scrollDelta = mouse.ScrollWheelValue - _prevMouse.ScrollWheelValue;
            if (scrollDelta != 0 && canvasRect.Contains(mouse.Position) && _session.SelectedWidget is { } wheelW)
            {
                int ticks = Math.Sign(scrollDelta);
                _session.PushUndoCheckpoint();
                if (shift)
                    wheelW.Opacity = Math.Clamp(MathF.Round((wheelW.Opacity + ticks * 0.05f) * 20f) / 20f, 0.1f, 1.0f);
                else
                    wheelW.Scale = Math.Clamp(MathF.Round((wheelW.Scale + ticks * 0.05f) * 20f) / 20f, 0.5f, 2.0f);
            }

            // Hover sobre widgets en el lienzo
            if (canvasRect.Contains(mouse.Position) && !_session.IsDragging)
            {
                var virtualPt = ScreenToVirtual(mouse.Position, canvasRect, scale);
                _hoveredWidgetId = _session.HitTestWidget(virtualPt, _session.PreviewWidth, _session.PreviewHeight, playfieldVirtual);
            }
            else if (!_session.IsDragging)
            {
                _hoveredWidgetId = null;
            }

            bool leftPressed = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
            bool leftDown = mouse.LeftButton == ButtonState.Pressed;

            if (leftPressed)
            {
                bool handledButton = false;
                for (int i = 0; i < _buttons.Count; i++)
                {
                    if (_buttons[i].Bounds.Contains(mouse.Position))
                    {
                        _buttons[i].OnClick();
                        handledButton = true;
                        break;
                    }
                }

                if (!handledButton && _session != null && canvasRect.Contains(mouse.Position))
                {
                    var virtualPt = ScreenToVirtual(mouse.Position, canvasRect, scale);
                    string? hit = _session.HitTestWidget(virtualPt, _session.PreviewWidth, _session.PreviewHeight, playfieldVirtual);
                    _session.SelectedWidgetId = hit;
                    if (hit != null)
                    {
                        _dragStartMouse = mouse.Position;
                        _session.BeginDrag(playfieldVirtual);
                    }
                }
            }
            else if (_session != null && _session.IsDragging && leftDown)
            {
                float totalVirtualDx = (mouse.X - _dragStartMouse.X) / scale;
                float totalVirtualDy = (mouse.Y - _dragStartMouse.Y) / scale;
                _session.UpdateDrag(totalVirtualDx, totalVirtualDy, playfieldVirtual, bypassSnap: alt);
            }
            else if (_session != null && _session.IsDragging && !leftDown)
            {
                _session.EndDrag();
            }

            _prevMouse = mouse;
            _prevKey = kb;
        }

        public void Draw(SpriteBatch spriteBatch)
        {
            if (_session == null) return;

            _pixel ??= CreateWhitePixel(_game.GraphicsDevice);
            var ui = _game.Ui;
            var colors = ui.Theme.Colors;
            var font = ui.Font;
            int sw = _game.WindowWidth;
            int sh = _game.WindowHeight;

            var (canvasRect, playfieldVirtual, scale) = ComputeCanvasGeometry(sw, sh);
            BuildButtons(sw, sh, playfieldVirtual);

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);

            // Fondo modal completo
            spriteBatch.Draw(_pixel, new Rectangle(0, 0, sw, sh), colors.Canvas * 0.96f);

            // Barra superior
            spriteBatch.Draw(_pixel, new Rectangle(0, 0, sw, 48), colors.Panel);
            spriteBatch.Draw(_pixel, new Rectangle(0, 48, sw, 1), colors.Outline);
            font.SetFontSize(16);
            font.DrawText("Editor HUD", new Vector2(14, 14), colors.Text);

            // Panel inspector derecho
            int inspectorW = Math.Clamp((int)(sw * 0.24f), 220, 290);
            var inspectorRect = new Rectangle(sw - inspectorW, 49, inspectorW, sh - 49);
            spriteBatch.Draw(_pixel, inspectorRect, colors.Panel * 0.96f);
            spriteBatch.Draw(_pixel, new Rectangle(inspectorRect.X, inspectorRect.Y, 1, inspectorRect.Height), colors.Outline);

            // Lienzo virtual de previsualización
            spriteBatch.Draw(_pixel, canvasRect, new Color(10, 14, 13));
            DrawRectOutline(spriteBatch, canvasRect, colors.Outline, 2);

            // Cuadrícula virtual opcional
            if (_session.ShowGrid)
            {
                int step = Math.Max(8, (int)MathF.Round(_session.GridSize * 4 * scale));
                Color gridColor = colors.Outline * 0.20f;
                for (int x = canvasRect.X + step; x < canvasRect.Right; x += step)
                    spriteBatch.Draw(_pixel, new Rectangle(x, canvasRect.Y, 1, canvasRect.Height), gridColor);
                for (int y = canvasRect.Y + step; y < canvasRect.Bottom; y += step)
                    spriteBatch.Draw(_pixel, new Rectangle(canvasRect.X, y, canvasRect.Width, 1), gridColor);
            }

            // Playfield virtual simulado (sin tocar DXGI ni resolución real)
            var pfScreen = VirtualToScreenRect(playfieldVirtual, canvasRect, scale);
            spriteBatch.Draw(_pixel, pfScreen, new Color(18, 28, 25, 190));
            DrawRectOutline(spriteBatch, pfScreen, colors.BrandAccent * 0.45f, 1);
            int cols = _session.PreviewKeyCount;
            float colW = pfScreen.Width / (float)cols;
            for (int c = 1; c < cols; c++)
            {
                int lx = pfScreen.X + (int)MathF.Round(c * colW);
                spriteBatch.Draw(_pixel, new Rectangle(lx, pfScreen.Y, 1, pfScreen.Height), colors.Outline * 0.35f);
            }
            int receptorY = pfScreen.Y + (int)(pfScreen.Height * 0.86f);
            spriteBatch.Draw(_pixel, new Rectangle(pfScreen.X, receptorY, pfScreen.Width, Math.Max(4, (int)(12 * scale))), colors.BrandAccent * 0.30f);

            // Guías de alineación activas
            if (_session.ActiveVerticalGuideX.HasValue)
            {
                int gx = canvasRect.X + (int)MathF.Round(_session.ActiveVerticalGuideX.Value * scale);
                spriteBatch.Draw(_pixel, new Rectangle(gx, canvasRect.Y, 1, canvasRect.Height), colors.BrandAccent * 0.90f);
            }
            if (_session.ActiveHorizontalGuideY.HasValue)
            {
                int gy = canvasRect.Y + (int)MathF.Round(_session.ActiveHorizontalGuideY.Value * scale);
                spriteBatch.Draw(_pixel, new Rectangle(canvasRect.X, gy, canvasRect.Width, 1), colors.BrandAccent * 0.90f);
            }

            // Widgets en el lienzo
            Rectangle? selectedScreenRect = null;
            foreach (var w in _session.Working.Widgets.OrderBy(x => x.RenderOrder))
            {
                var (bw, bh) = HudEditorSession.EstimateWidgetSize(w.WidgetId, w.Scale, _session.PreviewHeight);
                var pos = w.ResolvePosition(_session.PreviewWidth, _session.PreviewHeight, bw, bh, 8, playfieldVirtual);
                var rect = VirtualToScreenRect(new Rectangle(pos.X, pos.Y, bw, bh), canvasRect, scale);
                bool selected = string.Equals(w.WidgetId, _session.SelectedWidgetId, StringComparison.OrdinalIgnoreCase);
                bool hovered = !selected && string.Equals(w.WidgetId, _hoveredWidgetId, StringComparison.OrdinalIgnoreCase);
                if (selected) selectedScreenRect = rect;

                Color fill = w.Enabled
                    ? colors.Control * (selected ? 0.85f : hovered ? 0.72f : 0.55f + 0.30f * w.Opacity)
                    : colors.Panel * (hovered ? 0.55f : 0.35f);
                Color border = selected ? colors.BrandAccent : hovered ? colors.Text * 0.8f : (w.Enabled ? colors.Outline : colors.Muted * 0.4f);
                spriteBatch.Draw(_pixel, rect, fill);
                DrawRectOutline(spriteBatch, rect, border, selected ? 2 : 1);

                // Esquinas de selección para dar feedback táctil claro
                if (selected)
                {
                    const int hs = 5;
                    spriteBatch.Draw(_pixel, new Rectangle(rect.Left - 2, rect.Top - 2, hs, hs), colors.BrandAccent);
                    spriteBatch.Draw(_pixel, new Rectangle(rect.Right - 3, rect.Top - 2, hs, hs), colors.BrandAccent);
                    spriteBatch.Draw(_pixel, new Rectangle(rect.Left - 2, rect.Bottom - 3, hs, hs), colors.BrandAccent);
                    spriteBatch.Draw(_pixel, new Rectangle(rect.Right - 3, rect.Bottom - 3, hs, hs), colors.BrandAccent);
                }

                string sample = FormatWidgetPreviewText(w);
                int fontPx = Math.Clamp((int)MathF.Round(12f * MathF.Sqrt(scale)), 10, 15);
                font.SetFontSize(fontPx);
                Color textCol = w.Enabled ? colors.Text * Math.Clamp(w.Opacity, 0.35f, 1f) : colors.Muted;
                font.DrawText(sample, new Vector2(rect.X + 5, rect.Y + 4), textCol);
            }

            // Etiqueta flotante con coordenadas y nombre sobre el widget seleccionado
            if (_session.SelectedWidget is { } selWidget && selectedScreenRect is { } selRect)
            {
                font.SetFontSize(11);
                string tag = $"{FormatWidgetName(selWidget.WidgetId)}  ({selWidget.OffsetX:0}, {selWidget.OffsetY:0})";
                var tagSz = font.MeasureText(tag);
                int tagW = (int)tagSz.X + 10;
                int tagH = (int)tagSz.Y + 4;
                int tagX = Math.Clamp(selRect.X, canvasRect.X + 2, Math.Max(canvasRect.X + 2, canvasRect.Right - tagW - 2));
                int tagY = selRect.Y - tagH - 3 >= canvasRect.Y + 2 ? selRect.Y - tagH - 3 : selRect.Bottom + 3;
                spriteBatch.Draw(_pixel, new Rectangle(tagX, tagY, tagW, tagH), colors.Panel * 0.94f);
                DrawRectOutline(spriteBatch, new Rectangle(tagX, tagY, tagW, tagH), colors.BrandAccent * 0.8f, 1);
                font.DrawText(tag, new Vector2(tagX + 5, tagY + 2), colors.Text);
            }

            // Encabezado del inspector
            var sel = _session.SelectedWidget;
            font.SetFontSize(14);
            font.DrawText(sel != null ? FormatWidgetName(sel.WidgetId) : "Selecciona un widget",
                new Vector2(inspectorRect.X + 12, inspectorRect.Y + 10), colors.Text);
            if (sel != null)
            {
                font.SetFontSize(11);
                font.DrawText($"Pos: ({sel.OffsetX:0}, {sel.OffsetY:0})  Escala: {sel.Scale:0.00}x",
                    new Vector2(inspectorRect.X + 12, inspectorRect.Y + 30), colors.Muted);
                font.DrawText($"Opac: {(int)(sel.Opacity * 100)}%  Orden: {sel.RenderOrder}",
                    new Vector2(inspectorRect.X + 12, inspectorRect.Y + 45), colors.Muted);
            }

            // Botones (barra superior + inspector)
            font.SetFontSize(12);
            var mousePos = _game.GetUiMouseState().Position;
            for (int i = 0; i < _buttons.Count; i++)
            {
                var btn = _buttons[i];
                bool hover = btn.Bounds.Contains(mousePos);
                Color bg = btn.Highlight ? colors.BrandAccent * (hover ? 0.95f : 0.78f)
                    : (hover ? colors.Control : colors.Panel);
                Color fg = btn.Highlight ? colors.Canvas : colors.Text;
                spriteBatch.Draw(_pixel, btn.Bounds, bg);
                DrawRectOutline(spriteBatch, btn.Bounds, btn.Highlight ? colors.BrandAccent : colors.Outline, 1);
                var sz = font.MeasureText(btn.Label);
                font.DrawText(btn.Label,
                    new Vector2(btn.Bounds.X + (btn.Bounds.Width - sz.X) * 0.5f, btn.Bounds.Y + (btn.Bounds.Height - sz.Y) * 0.5f),
                    fg);
            }

            // Pie de estado con atajos prácticos
            font.SetFontSize(11);
            string footer = $"Flechas: 8px · Shift+Flechas: 1px · Ctrl+Flechas: 32px · Rueda: Escala · Tab: Siguiente · Alt+Arrastre: Libre · Ctrl+Z/Y · Esc: Cancelar";
            font.DrawText(footer, new Vector2(14, sh - 22), colors.Muted);

            spriteBatch.End();
        }

        private void BuildButtons(int sw, int sh, Rectangle playfieldVirtual)
        {
            _buttons.Clear();
            if (_session == null) return;

            int x = 114;
            int y = 9;
            int h = 30;
            void AddTop(string label, int w, Action onClick, bool hi = false)
            {
                if (x + w < sw - 178)
                    _buttons.Add((new Rectangle(x, y, w, h), label, onClick, hi));
                x += w + 5;
            }

            AddTop($"Preset: {HudPresetManager.BuiltInNames[_presetCycleIndex]}", 142, () =>
            {
                _presetCycleIndex = (_presetCycleIndex + 1) % HudPresetManager.BuiltInNames.Count;
                _session.LoadPreset(HudPresetManager.BuiltInNames[_presetCycleIndex]);
            });
            AddTop(PreviewResolutions[_resIndex].Label, 120, () =>
            {
                _resIndex = (_resIndex + 1) % PreviewResolutions.Length;
                _session.PreviewWidth = PreviewResolutions[_resIndex].W;
                _session.PreviewHeight = PreviewResolutions[_resIndex].H;
            });
            AddTop($"{PreviewKeyCounts[_kcIndex]}K", 38, () =>
            {
                _kcIndex = (_kcIndex + 1) % PreviewKeyCounts.Length;
                _session.PreviewKeyCount = PreviewKeyCounts[_kcIndex];
            });
            AddTop(_session.ShowGrid ? "Grid: Sí" : "Grid: No", 64, () => _session.ShowGrid = !_session.ShowGrid, _session.ShowGrid);
            AddTop(_session.SnapToGrid ? "Snap: Sí" : "Snap: Libre", 76, () => _session.SnapToGrid = !_session.SnapToGrid, _session.SnapToGrid);
            AddTop("Deshacer", 68, () => _session.Undo());
            AddTop("Rehacer", 64, () => _session.Redo());
            AddTop("Reset", 52, () => _session.ResetAll());

            // Cancelar y Aplicar fijos a la derecha
            _buttons.Add((new Rectangle(sw - 172, y, 78, h), "Cancelar", CloseWithoutSaving, false));
            _buttons.Add((new Rectangle(sw - 88, y, 76, h), "Aplicar", ApplyAndClose, true));

            // Botones del inspector derecho
            int inspectorW = Math.Clamp((int)(sw * 0.24f), 220, 290);
            int ix = sw - inspectorW + 12;
            int iw = inspectorW - 24;
            int iy = 114;

            var sel = _session.SelectedWidget;
            if (sel != null)
            {
                int half = (iw - 6) / 2;

                _buttons.Add((new Rectangle(ix, iy, half, 26), sel.Enabled ? "Visible (V)" : "Oculto (V)", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.Enabled = !sel.Enabled;
                }, sel.Enabled));
                _buttons.Add((new Rectangle(ix + half + 6, iy, half, 26), "Centrar", () => _session.CenterSelectedOnAnchor(), false));
                iy += 31;

                _buttons.Add((new Rectangle(ix, iy, iw, 26),
                    sel.AnchorReference == HudAnchorReference.Playfield ? "Ref: Playfield" : "Ref: Pantalla", () =>
                {
                    var nextRef = sel.AnchorReference == HudAnchorReference.Playfield
                        ? HudAnchorReference.Viewport : HudAnchorReference.Playfield;
                    _session.SetSelectedAnchorPreservePosition(sel.Anchor, nextRef, playfieldVirtual);
                }, false));
                iy += 31;

                _buttons.Add((new Rectangle(ix, iy, iw, 26), $"Anclaje: {sel.Anchor}", () =>
                {
                    var nextAnchor = (HudAnchor)(((int)sel.Anchor + 1) % 9);
                    _session.SetSelectedAnchorPreservePosition(nextAnchor, sel.AnchorReference, playfieldVirtual);
                }, false));
                iy += 31;

                _buttons.Add((new Rectangle(ix, iy, half, 26), "Escala -", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.Scale = Math.Clamp(MathF.Round((sel.Scale - 0.05f) * 20f) / 20f, 0.5f, 2.0f);
                }, false));
                _buttons.Add((new Rectangle(ix + half + 6, iy, half, 26), "Escala +", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.Scale = Math.Clamp(MathF.Round((sel.Scale + 0.05f) * 20f) / 20f, 0.5f, 2.0f);
                }, false));
                iy += 31;

                _buttons.Add((new Rectangle(ix, iy, half, 26), "Opac. -", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.Opacity = Math.Clamp(MathF.Round((sel.Opacity - 0.05f) * 20f) / 20f, 0.1f, 1.0f);
                }, false));
                _buttons.Add((new Rectangle(ix + half + 6, iy, half, 26), "Opac. +", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.Opacity = Math.Clamp(MathF.Round((sel.Opacity + 0.05f) * 20f) / 20f, 0.1f, 1.0f);
                }, false));
                iy += 31;

                _buttons.Add((new Rectangle(ix, iy, half, 26), "Orden -", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.RenderOrder = Math.Max(0, sel.RenderOrder - 1);
                }, false));
                _buttons.Add((new Rectangle(ix + half + 6, iy, half, 26), "Orden +", () =>
                {
                    _session.PushUndoCheckpoint();
                    sel.RenderOrder = Math.Min(100, sel.RenderOrder + 1);
                }, false));
                iy += 31;

                int third = (iw - 8) / 3;
                void AddScopeBtn(int idx, string lbl, HudVisibilityScope flag)
                {
                    bool on = (sel.VisibilityScope & flag) != 0;
                    _buttons.Add((new Rectangle(ix + idx * (third + 4), iy, third, 24), lbl, () =>
                    {
                        _session.PushUndoCheckpoint();
                        sel.VisibilityScope ^= flag;
                    }, on));
                }
                AddScopeBtn(0, "Play", HudVisibilityScope.Gameplay);
                AddScopeBtn(1, "Replay", HudVisibilityScope.Replay);
                AddScopeBtn(2, "Auto", HudVisibilityScope.Autoplay);
                iy += 30;

                _buttons.Add((new Rectangle(ix, iy, iw, 26), "Restablecer widget (R)", () => _session.ResetWidget(sel.WidgetId), false));
                iy += 32;
            }

            // Lista rápida de selección de widgets
            for (int i = 0; i < _session.Working.Widgets.Count && iy + 22 < sh - 34; i++)
            {
                var w = _session.Working.Widgets[i];
                bool isSel = string.Equals(w.WidgetId, _session.SelectedWidgetId, StringComparison.OrdinalIgnoreCase);
                string mark = w.Enabled ? "●" : "○";
                _buttons.Add((new Rectangle(ix, iy, iw, 21), $"{mark} {FormatWidgetName(w.WidgetId)}", () => _session.SelectedWidgetId = w.WidgetId, isSel));
                iy += 23;
            }
        }

        private (Rectangle Canvas, Rectangle PlayfieldVirtual, float Scale) ComputeCanvasGeometry(int sw, int sh)
        {
            int inspectorW = Math.Clamp((int)(sw * 0.24f), 220, 290);
            int availW = Math.Max(200, sw - inspectorW - 32);
            int availH = Math.Max(160, sh - 88);

            int vw = _session?.PreviewWidth ?? 1280;
            int vh = _session?.PreviewHeight ?? 720;
            float scale = Math.Min(availW / (float)vw, availH / (float)vh);
            int cw = Math.Max(120, (int)MathF.Round(vw * scale));
            int ch = Math.Max(90, (int)MathF.Round(vh * scale));
            int cx = 16 + (availW - cw) / 2;
            int cy = 56 + (availH - ch) / 2;

            int kc = _session?.PreviewKeyCount ?? 4;
            int pfW = Math.Clamp((int)(kc * (vh * 0.088f)), 140, (int)(vw * 0.72f));
            var pfVirtual = new Rectangle((vw - pfW) / 2, 0, pfW, vh);
            return (new Rectangle(cx, cy, cw, ch), pfVirtual, scale);
        }

        private static Point ScreenToVirtual(Point pt, Rectangle canvas, float scale) =>
            new((int)MathF.Round((pt.X - canvas.X) / scale), (int)MathF.Round((pt.Y - canvas.Y) / scale));

        private static Rectangle VirtualToScreenRect(Rectangle vr, Rectangle canvas, float scale) =>
            new(canvas.X + (int)MathF.Round(vr.X * scale),
                canvas.Y + (int)MathF.Round(vr.Y * scale),
                Math.Max(12, (int)MathF.Round(vr.Width * scale)),
                Math.Max(12, (int)MathF.Round(vr.Height * scale)));

        private static string FormatWidgetName(string id) => id switch
        {
            "score" => "Puntuación",
            "accuracy" => "Precisión",
            "combo" => "Combo",
            "health" => "Vida",
            "hit-error-bar" => "Barra de error",
            "map-progress" => "Progreso del mapa",
            "key-overlay" => "Overlay de teclas",
            "practice-counters" => "Contadores práctica",
            "live-stats" => "Estadísticas en vivo",
            _ => id
        };

        private static string FormatWidgetPreviewText(HudWidgetLayoutConfig w) => w.WidgetId switch
        {
            "score" => "00948250",
            "accuracy" => "99.42%",
            "combo" => "412x",
            "health" => "HP ████████░",
            "hit-error-bar" => "◀── | ──▶  -1.2ms",
            "map-progress" => "01:12 / 02:45",
            "key-overlay" => "K1 K2 K3 K4  12 KPS",
            "practice-counters" => "Intento #3  Miss: 1",
            "live-stats" => "UR 84.2  MA:PA 4.2:1",
            _ => w.WidgetId
        };

        private static Texture2D CreateWhitePixel(GraphicsDevice gd)
        {
            var tex = new Texture2D(gd, 1, 1);
            tex.SetData(new[] { Color.White });
            return tex;
        }

        private void DrawRectOutline(SpriteBatch sb, Rectangle r, Color c, int t)
        {
            sb.Draw(_pixel!, new Rectangle(r.X, r.Y, r.Width, t), c);
            sb.Draw(_pixel!, new Rectangle(r.X, r.Bottom - t, r.Width, t), c);
            sb.Draw(_pixel!, new Rectangle(r.X, r.Y, t, r.Height), c);
            sb.Draw(_pixel!, new Rectangle(r.Right - t, r.Y, t, r.Height), c);
        }
    }
}
