#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;

namespace Nullscent.Rulesets.Mania.UI
{
    /// <summary>
    /// Preset de layout HUD versionado y exportable sin rutas locales ni datos personales (Fase 4).
    /// </summary>
    public sealed class HudLayoutPreset
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public string Name { get; set; } = "Personalizado";
        public bool IsBuiltIn { get; set; }
        public List<HudWidgetLayoutConfig> Widgets { get; set; } = new();

        public HudLayoutPreset Clone(string? newName = null, bool? builtIn = null) => new()
        {
            SchemaVersion = SchemaVersion,
            Name = newName ?? Name,
            IsBuiltIn = builtIn ?? IsBuiltIn,
            Widgets = Widgets.Select(w => w.Clone()).ToList()
        };

        public void Validate()
        {
            if (SchemaVersion < CurrentSchemaVersion)
                SchemaVersion = CurrentSchemaVersion;
            Name = string.IsNullOrWhiteSpace(Name) ? "Personalizado" : Name.Trim();
            Widgets ??= new List<HudWidgetLayoutConfig>();
            Widgets.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.WidgetId));
            for (int i = 0; i < Widgets.Count; i++)
                Widgets[i].Validate();
        }

        public HudWidgetLayoutConfig? FindWidget(string widgetId) =>
            Widgets.FirstOrDefault(w => w.WidgetId.Equals(widgetId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Fábrica de los 6 presets iniciales integrados y gestor persistente de presets HUD.
    /// </summary>
    public sealed class HudPresetManager
    {
        public const string PresetMinimalista = "Minimalista";
        public const string PresetCompetitivo = "Competitivo";
        public const string PresetAnalisis = "Análisis";
        public const string PresetPractica = "Práctica";
        public const string PresetReplay = "Replay";
        public const string PresetPersonalizado = "Personalizado";

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private readonly string _activeLayoutPath;
        private readonly string _presetsDir;

        public HudLayoutPreset ActiveLayout { get; private set; }

        public HudPresetManager(string activeLayoutPath, string presetsDirectory)
        {
            _activeLayoutPath = activeLayoutPath;
            _presetsDir = presetsDirectory;
            ActiveLayout = CreateBuiltInPreset(PresetCompetitivo).Clone(PresetPersonalizado, builtIn: false);
        }

        public static IReadOnlyList<string> BuiltInNames { get; } = new[]
        {
            PresetMinimalista, PresetCompetitivo, PresetAnalisis, PresetPractica, PresetReplay, PresetPersonalizado
        };

        public static HudLayoutPreset CreateBuiltInPreset(string name)
        {
            var baseWidgets = new List<HudWidgetLayoutConfig>
            {
                new() { WidgetId = "score", Enabled = true, Anchor = HudAnchor.TopRight, OffsetX = -20, OffsetY = 20, RenderOrder = 1 },
                new() { WidgetId = "accuracy", Enabled = true, Anchor = HudAnchor.TopRight, OffsetX = -20, OffsetY = 52, RenderOrder = 2 },
                new() { WidgetId = "combo", Enabled = true, Anchor = HudAnchor.TopRight, OffsetX = -20, OffsetY = 82, RenderOrder = 3 },
                new() { WidgetId = "health", Enabled = true, Anchor = HudAnchor.BottomRight, OffsetX = -20, OffsetY = -20, RenderOrder = 4 },
                new() { WidgetId = "hit-error-bar", Enabled = true, Anchor = HudAnchor.BottomCenter, OffsetX = 0, OffsetY = -24, RenderOrder = 5 },
                new() { WidgetId = "map-progress", Enabled = true, Anchor = HudAnchor.TopCenter, OffsetX = 0, OffsetY = 10, VisualStyle = "HorizontalBar", RenderOrder = 10 },
                new() { WidgetId = "key-overlay", Enabled = true, AnchorReference = HudAnchorReference.Playfield, Anchor = HudAnchor.MiddleRight, OffsetX = 18, OffsetY = 0, VisualStyle = "Flow", VisibilityScope = HudVisibilityScope.Replay | HudVisibilityScope.Autoplay, RenderOrder = 15 },
                new() { WidgetId = "practice-counters", Enabled = false, Anchor = HudAnchor.BottomLeft, OffsetX = 14, OffsetY = -16, VisibilityScope = HudVisibilityScope.Gameplay, RenderOrder = 20 },
                new() { WidgetId = "live-stats", Enabled = false, Anchor = HudAnchor.TopLeft, OffsetX = 14, OffsetY = 16, RenderOrder = 30 }
            };

            var preset = new HudLayoutPreset { Name = name, IsBuiltIn = name != PresetPersonalizado, Widgets = baseWidgets };
            switch (name)
            {
                case PresetMinimalista:
                    preset.FindWidget("hit-error-bar")!.Enabled = false;
                    preset.FindWidget("key-overlay")!.VisibilityScope = HudVisibilityScope.Replay;
                    preset.FindWidget("map-progress")!.Opacity = 0.65f;
                    break;
                case PresetCompetitivo:
                    preset.FindWidget("key-overlay")!.VisualStyle = "Compact";
                    preset.FindWidget("key-overlay")!.VisibilityScope = HudVisibilityScope.All;
                    break;
                case PresetAnalisis:
                    preset.FindWidget("key-overlay")!.VisibilityScope = HudVisibilityScope.All;
                    preset.FindWidget("map-progress")!.VisualStyle = "BarWithText";
                    preset.FindWidget("practice-counters")!.Enabled = true;
                    preset.FindWidget("live-stats")!.Enabled = true;
                    break;
                case PresetPractica:
                    preset.FindWidget("key-overlay")!.VisibilityScope = HudVisibilityScope.All;
                    preset.FindWidget("map-progress")!.VisualStyle = "BarWithText";
                    preset.FindWidget("practice-counters")!.Enabled = true;
                    break;
                case PresetReplay:
                    preset.FindWidget("key-overlay")!.VisibilityScope = HudVisibilityScope.Replay | HudVisibilityScope.Autoplay;
                    preset.FindWidget("live-stats")!.Enabled = true;
                    preset.FindWidget("map-progress")!.VisualStyle = "BarWithText";
                    break;
            }
            return preset;
        }

        public void LoadOrDefault()
        {
            if (!File.Exists(_activeLayoutPath))
                return;
            try
            {
                var loaded = JsonSerializer.Deserialize<HudLayoutPreset>(File.ReadAllText(_activeLayoutPath));
                if (loaded != null && loaded.Widgets.Count > 0)
                {
                    loaded.Validate();
                    ActiveLayout = loaded;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[HudPresetManager] Invalid hud-layout.json; using default: {ex.Message}");
            }
        }

        public void SaveActiveLayout(HudLayoutPreset layout)
        {
            layout.Validate();
            ActiveLayout = layout.Clone();
            WriteAtomic(_activeLayoutPath, ActiveLayout);
        }

        /// <summary>
        /// Exporta un preset HUD limpio (únicamente SchemaVersion, Name y Widgets — sin rutas ni datos privados).
        /// </summary>
        public void ExportPreset(HudLayoutPreset preset, string targetPath)
        {
            var clean = preset.Clone(builtIn: false);
            clean.Validate();
            WriteAtomic(targetPath, clean);
        }

        public HudLayoutPreset ImportPreset(string sourcePath)
        {
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("El archivo de preset HUD no existe.", sourcePath);
            var imported = JsonSerializer.Deserialize<HudLayoutPreset>(File.ReadAllText(sourcePath))
                ?? throw new InvalidDataException("El preset HUD JSON es inválido.");
            imported.IsBuiltIn = false;
            imported.Validate();
            if (imported.Widgets.Count == 0)
                throw new InvalidDataException("El preset HUD no contiene widgets válidos.");
            return imported;
        }

        private static void WriteAtomic(string path, HudLayoutPreset preset)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(preset, JsonOptions));
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    internal enum HudNudgeStep
    {
        Fine = 1,
        Normal = 8,
        Large = 32
    }

    /// <summary>
    /// Motor puro y testeable del Editor Visual de HUD (Fase 4).
    /// Soporta selección, arrastre absoluto libre o con cuadrícula/snapping, movimiento con teclado
    /// (Shift=1px, Normal=8px, Ctrl=32px), guías de alineación, previsualización virtual de resoluciones
    /// y keycounts (sin tocar DXGI), Undo/Redo y Apply/Cancel.
    /// </summary>
    internal sealed class HudEditorSession
    {
        public const int DefaultGridSize = 8;
        public const int SnapThresholdPx = 6;

        private readonly HudLayoutPreset _original;
        private readonly Stack<HudLayoutPreset> _undoStack = new();
        private readonly Stack<HudLayoutPreset> _redoStack = new();

        private float _dragStartOffsetX;
        private float _dragStartOffsetY;
        private bool _isDragging;

        public HudLayoutPreset Working { get; private set; }
        public string? SelectedWidgetId { get; set; }
        public bool ShowGrid { get; set; } = true;
        public bool SnapToGrid { get; set; } = false;
        public int GridSize { get; set; } = DefaultGridSize;
        public int PreviewWidth { get; set; } = 1280;
        public int PreviewHeight { get; set; } = 720;
        public int PreviewKeyCount { get; set; } = 4;
        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;
        public bool IsDragging => _isDragging;
        public int? ActiveVerticalGuideX { get; private set; }
        public int? ActiveHorizontalGuideY { get; private set; }

        public HudEditorSession(HudLayoutPreset initial)
        {
            _original = initial.Clone();
            Working = initial.Clone();
            SelectedWidgetId = Working.Widgets.FirstOrDefault()?.WidgetId;
        }

        public HudWidgetLayoutConfig? SelectedWidget =>
            SelectedWidgetId != null ? Working.FindWidget(SelectedWidgetId) : null;

        public void PushUndoCheckpoint()
        {
            _undoStack.Push(Working.Clone());
            _redoStack.Clear();
        }

        public bool Undo()
        {
            if (_undoStack.Count == 0) return false;
            _redoStack.Push(Working.Clone());
            Working = _undoStack.Pop();
            ClearGuides();
            return true;
        }

        public bool Redo()
        {
            if (_redoStack.Count == 0) return false;
            _undoStack.Push(Working.Clone());
            Working = _redoStack.Pop();
            ClearGuides();
            return true;
        }

        public HudLayoutPreset Cancel()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            Working = _original.Clone();
            ClearGuides();
            return Working;
        }

        public HudLayoutPreset Apply()
        {
            Working.Validate();
            ClearGuides();
            return Working.Clone();
        }

        public void ClearGuides()
        {
            ActiveVerticalGuideX = null;
            ActiveHorizontalGuideY = null;
        }

        public void LoadPreset(string presetName)
        {
            PushUndoCheckpoint();
            Working = HudPresetManager.CreateBuiltInPreset(presetName).Clone(HudPresetManager.PresetPersonalizado, builtIn: false);
            SelectedWidgetId = Working.Widgets.FirstOrDefault()?.WidgetId;
            ClearGuides();
        }

        public void ResetAll()
        {
            PushUndoCheckpoint();
            Working = HudPresetManager.CreateBuiltInPreset(HudPresetManager.PresetCompetitivo).Clone(HudPresetManager.PresetPersonalizado, builtIn: false);
            SelectedWidgetId = Working.Widgets.FirstOrDefault()?.WidgetId;
            ClearGuides();
        }

        public void ResetWidget(string widgetId)
        {
            var def = HudPresetManager.CreateBuiltInPreset(HudPresetManager.PresetCompetitivo).FindWidget(widgetId);
            var target = Working.FindWidget(widgetId);
            if (def == null || target == null) return;
            PushUndoCheckpoint();
            int idx = Working.Widgets.IndexOf(target);
            Working.Widgets[idx] = def.Clone();
            ClearGuides();
        }

        public void SelectNextWidget(int step)
        {
            if (Working.Widgets.Count == 0) return;
            int idx = SelectedWidgetId != null
                ? Working.Widgets.FindIndex(w => w.WidgetId.Equals(SelectedWidgetId, StringComparison.OrdinalIgnoreCase))
                : -1;
            int next = ((idx + step) % Working.Widgets.Count + Working.Widgets.Count) % Working.Widgets.Count;
            SelectedWidgetId = Working.Widgets[next].WidgetId;
            ClearGuides();
        }

        public void BeginDrag(Rectangle playfieldBounds)
        {
            var w = SelectedWidget;
            if (w == null) return;
            PushUndoCheckpoint();
            // Sincronizar offset inicial con la posición visible real para evitar zonas muertas en bordes
            ClampOffsetToCanvas(w, PreviewWidth, PreviewHeight, playfieldBounds);
            _dragStartOffsetX = w.OffsetX;
            _dragStartOffsetY = w.OffsetY;
            _isDragging = true;
        }

        public void UpdateDrag(float totalDeltaVirtualX, float totalDeltaVirtualY, Rectangle playfieldBounds, bool bypassSnap = false)
        {
            var w = SelectedWidget;
            if (!_isDragging || w == null) return;

            float unit = Math.Clamp(PreviewHeight / 768f, 0.65f, 1.5f);
            float newOffX = _dragStartOffsetX + totalDeltaVirtualX / unit;
            float newOffY = _dragStartOffsetY + totalDeltaVirtualY / unit;

            bool useSnap = SnapToGrid && !bypassSnap && GridSize > 1;
            if (useSnap)
            {
                newOffX = MathF.Round(newOffX / GridSize) * GridSize;
                newOffY = MathF.Round(newOffY / GridSize) * GridSize;
            }

            w.OffsetX = newOffX;
            w.OffsetY = newOffY;
            ClampOffsetToCanvas(w, PreviewWidth, PreviewHeight, playfieldBounds);
            UpdateAlignmentGuides(w, PreviewWidth, PreviewHeight, playfieldBounds, snapToCenter: useSnap);
        }

        public void EndDrag()
        {
            _isDragging = false;
            ClearGuides();
        }

        /// <summary>
        /// Mueve el widget seleccionado con el teclado (Shift=1px fino, Normal=8px, Ctrl=32px grande).
        /// </summary>
        public void NudgeSelected(int dirX, int dirY, HudNudgeStep step, Rectangle playfieldBounds, bool pushUndo = true)
        {
            var w = SelectedWidget;
            if (w == null || (dirX == 0 && dirY == 0)) return;
            if (pushUndo)
                PushUndoCheckpoint();

            ClampOffsetToCanvas(w, PreviewWidth, PreviewHeight, playfieldBounds);
            float amount = (int)step;
            w.OffsetX = MathF.Round((w.OffsetX + dirX * amount) * 10f) / 10f;
            w.OffsetY = MathF.Round((w.OffsetY + dirY * amount) * 10f) / 10f;
            ClampOffsetToCanvas(w, PreviewWidth, PreviewHeight, playfieldBounds);
            UpdateAlignmentGuides(w, PreviewWidth, PreviewHeight, playfieldBounds, snapToCenter: false);
        }

        /// <summary>
        /// Cambia el anclaje o la referencia manteniendo visualmente el widget en el mismo lugar en pantalla.
        /// </summary>
        public void SetSelectedAnchorPreservePosition(HudAnchor newAnchor, HudAnchorReference newRef, Rectangle playfieldBounds)
        {
            var w = SelectedWidget;
            if (w == null) return;
            PushUndoCheckpoint();

            var (bw, bh) = EstimateWidgetSize(w.WidgetId, w.Scale, PreviewHeight);
            Point visualBefore = w.ResolvePosition(PreviewWidth, PreviewHeight, bw, bh, 8, playfieldBounds);

            w.Anchor = newAnchor;
            w.AnchorReference = newRef;
            var (baseX, baseY) = ComputeAnchorBase(w, PreviewWidth, PreviewHeight, bw, bh, 8, playfieldBounds);
            float unit = Math.Clamp(PreviewHeight / 768f, 0.65f, 1.5f);
            w.OffsetX = MathF.Round((visualBefore.X - baseX) / unit);
            w.OffsetY = MathF.Round((visualBefore.Y - baseY) / unit);
            ClampOffsetToCanvas(w, PreviewWidth, PreviewHeight, playfieldBounds);
        }

        public void CenterSelectedOnAnchor()
        {
            var w = SelectedWidget;
            if (w == null) return;
            PushUndoCheckpoint();
            w.OffsetX = 0f;
            w.OffsetY = 0f;
            ClearGuides();
        }

        public void MoveSelectedByPixels(float deltaScreenX, float deltaScreenY, int canvasWidth, int canvasHeight)
        {
            var w = SelectedWidget;
            if (w == null) return;

            float unit = Math.Clamp(canvasHeight / 768f, 0.65f, 1.5f);
            float newOffX = w.OffsetX + deltaScreenX / unit;
            float newOffY = w.OffsetY + deltaScreenY / unit;

            if (SnapToGrid && GridSize > 1)
            {
                newOffX = MathF.Round(newOffX / GridSize) * GridSize;
                newOffY = MathF.Round(newOffY / GridSize) * GridSize;
            }

            w.OffsetX = newOffX;
            w.OffsetY = newOffY;
            UpdateAlignmentGuides(w, canvasWidth, canvasHeight, null, snapToCenter: false);
        }

        private void ClampOffsetToCanvas(HudWidgetLayoutConfig w, int canvasWidth, int canvasHeight, Rectangle playfieldBounds)
        {
            const int margin = 8;
            var (bw, bh) = EstimateWidgetSize(w.WidgetId, w.Scale, canvasHeight);
            var (baseX, baseY) = ComputeAnchorBase(w, canvasWidth, canvasHeight, bw, bh, margin, playfieldBounds);
            float unit = Math.Clamp(canvasHeight / 768f, 0.65f, 1.5f);

            int minX = margin;
            int maxX = Math.Max(margin, canvasWidth - bw - margin);
            int minY = margin;
            int maxY = Math.Max(margin, canvasHeight - bh - margin);

            float minOffX = (minX - baseX) / unit;
            float maxOffX = (maxX - baseX) / unit;
            float minOffY = (minY - baseY) / unit;
            float maxOffY = (maxY - baseY) / unit;

            w.OffsetX = Math.Clamp(w.OffsetX, minOffX, maxOffX);
            w.OffsetY = Math.Clamp(w.OffsetY, minOffY, maxOffY);
        }

        private void UpdateAlignmentGuides(HudWidgetLayoutConfig w, int canvasWidth, int canvasHeight, Rectangle? playfieldBounds, bool snapToCenter)
        {
            var (bw, bh) = EstimateWidgetSize(w.WidgetId, w.Scale, canvasHeight);
            var pos = w.ResolvePosition(canvasWidth, canvasHeight, bw, bh, 8, playfieldBounds);
            int cx = pos.X + bw / 2;
            int cy = pos.Y + bh / 2;
            int targetCx = canvasWidth / 2;
            int targetCy = canvasHeight / 2;

            bool nearX = Math.Abs(cx - targetCx) <= SnapThresholdPx;
            bool nearY = Math.Abs(cy - targetCy) <= SnapThresholdPx;
            ActiveVerticalGuideX = nearX ? targetCx : null;
            ActiveHorizontalGuideY = nearY ? targetCy : null;

            if (snapToCenter && (nearX || nearY))
            {
                var (baseX, baseY) = ComputeAnchorBase(w, canvasWidth, canvasHeight, bw, bh, 8, playfieldBounds);
                float unit = Math.Clamp(canvasHeight / 768f, 0.65f, 1.5f);
                if (nearX) w.OffsetX = (targetCx - bw / 2 - baseX) / unit;
                if (nearY) w.OffsetY = (targetCy - bh / 2 - baseY) / unit;
            }
        }

        private static (int BaseX, int BaseY) ComputeAnchorBase(
            HudWidgetLayoutConfig w, int screenWidth, int screenHeight, int widgetWidth, int widgetHeight, int margin, Rectangle? playfieldBounds)
        {
            Rectangle refRect = (w.AnchorReference == HudAnchorReference.Playfield && playfieldBounds.HasValue)
                ? playfieldBounds.Value
                : new Rectangle(margin, margin, Math.Max(1, screenWidth - margin * 2), Math.Max(1, screenHeight - margin * 2));

            int baseX = w.Anchor switch
            {
                HudAnchor.TopCenter or HudAnchor.Center or HudAnchor.BottomCenter => refRect.Left + (refRect.Width - widgetWidth) / 2,
                HudAnchor.TopRight or HudAnchor.MiddleRight or HudAnchor.BottomRight => refRect.Right - widgetWidth,
                _ => refRect.Left
            };
            int baseY = w.Anchor switch
            {
                HudAnchor.MiddleLeft or HudAnchor.Center or HudAnchor.MiddleRight => refRect.Top + (refRect.Height - widgetHeight) / 2,
                HudAnchor.BottomLeft or HudAnchor.BottomCenter or HudAnchor.BottomRight => refRect.Bottom - widgetHeight,
                _ => refRect.Top
            };
            return (baseX, baseY);
        }

        public string? HitTestWidget(Point pointer, int canvasWidth, int canvasHeight, Rectangle playfieldBounds)
        {
            // Evaluar de mayor a menor RenderOrder (widget superior primero)
            foreach (var w in Working.Widgets.OrderByDescending(x => x.RenderOrder))
            {
                var (bw, bh) = EstimateWidgetSize(w.WidgetId, w.Scale, canvasHeight);
                var pos = w.ResolvePosition(canvasWidth, canvasHeight, bw, bh, 8, playfieldBounds);
                if (new Rectangle(pos.X, pos.Y, bw, bh).Contains(pointer))
                    return w.WidgetId;
            }
            return null;
        }

        public static (int Width, int Height) EstimateWidgetSize(string widgetId, float scale, int screenHeight)
        {
            float s = Math.Clamp(screenHeight / 768f, 0.65f, 1.35f) * Math.Clamp(scale, 0.5f, 2.0f);
            return widgetId switch
            {
                "score" => ((int)(180 * s), (int)(28 * s)),
                "accuracy" => ((int)(130 * s), (int)(24 * s)),
                "combo" => ((int)(110 * s), (int)(26 * s)),
                "health" => ((int)(180 * s), (int)(22 * s)),
                "hit-error-bar" => ((int)(240 * s), (int)(24 * s)),
                "map-progress" => ((int)(260 * s), (int)(26 * s)),
                "key-overlay" => ((int)(160 * s), (int)(130 * s)),
                "practice-counters" => ((int)(220 * s), (int)(44 * s)),
                "live-stats" => ((int)(260 * s), (int)(76 * s)),
                _ => ((int)(140 * s), (int)(36 * s))
            };
        }
    }
}
