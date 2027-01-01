#nullable enable

using System;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.UI;

namespace Nullscent.Core.Profiles
{
    /// <summary>
    /// Pruebas deterministas de Fase 4: Practice Profiles, separación de configuración,
    /// seguridad anti path-traversal, recuperación ante corrupción, Presets HUD y HudEditorSession.
    /// </summary>
    internal static class Phase4SelfTests
    {
        public static void RunAll()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"nullscent-phase4-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);
            try
            {
                TestProfileCrudSecurityAndCorruption(Path.Combine(tempRoot, "profiles"));
                TestProfileSeparationPrecedenceAndTransactionalRollback(Path.Combine(tempRoot, "tx"));
                TestHudPresetsExportImportAndAnchors(Path.Combine(tempRoot, "hud"));
                TestHudEditorSessionUndoRedoSnapAndCancel();
                Console.WriteLine("[Phase4SelfTests] All Phase 4 tests passed.");
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        private static void TestProfileCrudSecurityAndCorruption(string dir)
        {
            // Path traversal y nombres reservados de Windows
            string evil = PracticeProfileManager.SanitizeFileName("../../Windows/System32/evil");
            Check(!evil.Contains("..") && !evil.Contains('/') && !evil.Contains('\\'), "SanitizeFileName blocks path traversal");
            Check(PracticeProfileManager.SanitizeFileName("CON") == "perfil", "SanitizeFileName blocks Windows reserved CON");
            Check(PracticeProfileManager.SanitizeFileName("nul") == "perfil", "SanitizeFileName blocks Windows reserved NUL");

            var mgr = new PracticeProfileManager(dir);
            var p1 = new PracticeProfile { SchemaVersion = 0, Name = "4K Jacks", ScrollSpeed = 999, CursorSize = 5.0f, BoundKeyCount = 4 };
            mgr.SaveProfile(p1, allowOverwrite: false);
            Check(p1.SchemaVersion == PracticeProfile.CurrentSchemaVersion, "SchemaVersion 0 migrated to 1");
            Check(p1.ScrollSpeed == 40 && MathF.Abs(p1.CursorSize - 2.0f) < 0.001f, "Profile values clamped on validate");

            // Nombres duplicados
            var dup = mgr.Duplicate("4K Jacks");
            Check(dup != null && dup.Name == "4K Jacks (2)" && dup.BoundKeyCount == null, "Duplicate assigns unique name and clears BoundKeyCount");

            // Renombrar
            Check(mgr.Rename("4K Jacks (2)", "4K LN"), "Rename succeeds");
            Check(mgr.FindByName("4K LN") != null && mgr.FindByName("4K Jacks (2)") == null, "Renamed profile visible");

            // Archivo corrupto + Reload
            File.WriteAllText(Path.Combine(dir, "corrupto.json"), "{ invalid json !!!");
            mgr.Reload();
            Check(mgr.CorruptedFilesSkipped == 1 && mgr.Profiles.Count == 2, "Corrupted profile skipped without losing valid profiles");

            // Export limpio (elimina ruta local privada de skin) e Import
            var toExport = mgr.FindByName("4K Jacks")!;
            toExport.SelectedSkinDirectory = @"C:\Users\PrivateUser\Skins\MySecretSkin";
            string exportPath = Path.Combine(dir, "..", "exported_profile.json");
            mgr.ExportProfile(toExport, exportPath);
            string exportedJson = File.ReadAllText(exportPath);
            Check(!exportedJson.Contains("PrivateUser", StringComparison.OrdinalIgnoreCase), "Exported profile strips local private skin path");
            var imported = mgr.ImportProfile(exportPath);
            Check(imported.Name == "4K Jacks (2)" && imported.SelectedSkinDirectory == null, "Imported profile gets unique name and clean skin path");

            // Eliminar
            Check(mgr.Delete("4K LN") && mgr.FindByName("4K LN") == null, "Delete removes profile");
        }

        private static void TestProfileSeparationPrecedenceAndTransactionalRollback(string dir)
        {
            var mgr = new PracticeProfileManager(dir);
            var settings = new GameSettings
            {
                WindowWidth = 1920,
                WindowHeight = 1080,
                DisplayMode = WindowDisplayMode.Borderless,
                PresentationBackend = PresentationBackend.FlipModel,
                StableLibraryPath = @"D:\Games\osu!",
                UpdateChannel = UpdateChannel.Tester,
                MasterVolume = 0.42f,
                ScrollSpeed = 20,
                GlobalAudioOffset = 10.0,
                DownScroll = true
            };

            var profile7k = new PracticeProfile
            {
                Name = "7K Speed",
                BoundKeyCount = 7,
                ScrollSpeed = 28,
                PersonalOffsetMs = -5.0,
                DownScroll = false,
                BackgroundDim = 0.90f
            };
            mgr.SaveProfile(profile7k);

            // Rollback transaccional si falla la persistencia
            bool failedApply = mgr.TryApplyToSettings(profile7k, settings, () => false, hardwareCalibrationOffsetMs: 12.0);
            Check(!failedApply && settings.ScrollSpeed == 20 && settings.DownScroll && Math.Abs(settings.GlobalAudioOffset - 10.0) < 0.001,
                "Failed save rolls back all GameSettings fields");
            Check(mgr.ActiveProfileName == null, "ActiveProfileName unchanged on rollback");

            // Aplicación exitosa: nunca modifica hardware/global/DXGI
            bool okApply = mgr.TryApplyToSettings(profile7k, settings, () => true, hardwareCalibrationOffsetMs: 12.0);
            Check(okApply && settings.ScrollSpeed == 28 && !settings.DownScroll && Math.Abs(settings.GlobalAudioOffset - 7.0) < 0.001,
                "Successful apply updates practice fields and combines hardware + personal offset");
            Check(settings.WindowWidth == 1920 && settings.WindowHeight == 1080 &&
                  settings.DisplayMode == WindowDisplayMode.Borderless &&
                  settings.PresentationBackend == PresentationBackend.FlipModel &&
                  settings.StableLibraryPath == @"D:\Games\osu!" &&
                  settings.UpdateChannel == UpdateChannel.Tester &&
                  MathF.Abs(settings.MasterVolume - 0.42f) < 0.001f,
                "Profile apply NEVER mutates global/hardware/DXGI/audio/library/update settings");

            // Precedencia por keycount
            var active4k = new PracticeProfile { Name = "General", ScrollSpeed = 22 };
            var resolved7k = ProfilePrecedenceResolver.ResolveEffectiveProfile(7, active4k, mgr.Profiles);
            var resolved4k = ProfilePrecedenceResolver.ResolveEffectiveProfile(4, active4k, mgr.Profiles);
            Check(resolved7k?.Name == "7K Speed" && resolved4k?.Name == "General", "Keycount-bound profile overrides active profile");
            Check(Math.Abs(ProfilePrecedenceResolver.ComputeEffectiveOffsetMs(12.0, profile7k) - 7.0) < 0.001,
                "Effective offset combines hardware calibration + personal offset");
        }

        private static void TestHudPresetsExportImportAndAnchors(string dir)
        {
            Check(HudPresetManager.BuiltInNames.Count == 6, "6 built-in HUD presets defined");
            var min = HudPresetManager.CreateBuiltInPreset(HudPresetManager.PresetMinimalista);
            var ana = HudPresetManager.CreateBuiltInPreset(HudPresetManager.PresetAnalisis);
            Check(!min.FindWidget("live-stats")!.Enabled && ana.FindWidget("live-stats")!.Enabled,
                "Minimalista and Análisis presets have distinct widget visibility");

            string activePath = Path.Combine(dir, "hud-layout.json");
            var hudMgr = new HudPresetManager(activePath, Path.Combine(dir, "presets"));
            hudMgr.SaveActiveLayout(ana);
            var reloadedMgr = new HudPresetManager(activePath, Path.Combine(dir, "presets"));
            reloadedMgr.LoadOrDefault();
            Check(reloadedMgr.ActiveLayout.FindWidget("live-stats")!.Enabled, "Active HUD layout persists atomically");

            // Export/Import limpio
            string exportPath = Path.Combine(dir, "export-hud.json");
            hudMgr.ExportPreset(ana, exportPath);
            var imported = hudMgr.ImportPreset(exportPath);
            Check(!imported.IsBuiltIn && imported.Widgets.Count == ana.Widgets.Count, "Exported/Imported HUD preset preserves widgets");

            // Resolución de anclajes sin mutar offsets almacenados en 4:3, 16:9 y 21:9
            var cfg = new HudWidgetLayoutConfig
            {
                WidgetId = "key-overlay",
                AnchorReference = HudAnchorReference.Playfield,
                Anchor = HudAnchor.MiddleRight,
                OffsetX = 18f,
                OffsetY = -12f
            };
            foreach (var (w, h) in new[] { (800, 600), (1280, 720), (1920, 1080), (2560, 1080) })
            {
                var pf = new Rectangle(w / 2 - 180, 0, 360, h);
                var pos = cfg.ResolvePosition(w, h, 140, 120, 8, pf);
                Check(pos.X >= 8 && pos.X + 140 <= w - 8 && pos.Y >= 8 && pos.Y + 120 <= h - 8,
                    $"Anchor stays within bounds at {w}x{h}");
            }
            Check(MathF.Abs(cfg.OffsetX - 18f) < 0.001f && MathF.Abs(cfg.OffsetY - (-12f)) < 0.001f,
                "ResolvePosition NEVER mutates stored offsets across resolutions");
        }

        private static void TestHudEditorSessionUndoRedoSnapAndCancel()
        {
            var initial = HudPresetManager.CreateBuiltInPreset(HudPresetManager.PresetCompetitivo);
            var session = new HudEditorSession(initial);
            session.SelectedWidgetId = "score";
            float origX = session.SelectedWidget!.OffsetX;
            float origY = session.SelectedWidget!.OffsetY;

            // Mover con snap a cuadrícula + Undo/Redo
            session.PushUndoCheckpoint();
            session.SnapToGrid = true;
            session.GridSize = 8;
            session.MoveSelectedByPixels(27f, 19f, 1280, 720);
            float movedX = session.SelectedWidget!.OffsetX;
            float movedY = session.SelectedWidget!.OffsetY;
            Check(MathF.Abs(movedX % 8f) < 0.001f && MathF.Abs(movedY % 8f) < 0.001f, "MoveSelectedByPixels snaps to 8px grid");
            Check(session.CanUndo && session.Undo(), "Undo restores previous state");
            Check(MathF.Abs(session.SelectedWidget!.OffsetX - origX) < 0.001f, "Undo restored OffsetX");
            Check(session.CanRedo && session.Redo(), "Redo reapplies state");
            Check(MathF.Abs(session.SelectedWidget!.OffsetX - movedX) < 0.001f, "Redo restored moved OffsetX");

            // HitTestWidget
            var pf = new Rectangle(460, 0, 360, 720);
            var (bw, bh) = HudEditorSession.EstimateWidgetSize("score", session.SelectedWidget.Scale, 720);
            var pos = session.SelectedWidget.ResolvePosition(1280, 720, bw, bh, 8, pf);
            string? hit = session.HitTestWidget(new Point(pos.X + 10, pos.Y + 10), 1280, 720, pf);
            Check(hit == "score", "HitTestWidget hits score widget");

            // Arrastre absoluto suave en 4 direcciones incluso con SnapToGrid=true (no descarta micro-movimientos)
            session.SelectedWidgetId = "combo";
            session.SnapToGrid = true;
            session.GridSize = 8;
            float startX = session.SelectedWidget!.OffsetX;
            float startY = session.SelectedWidget!.OffsetY;
            session.BeginDrag(pf);
            for (int px = 1; px <= 24; px++)
                session.UpdateDrag(-px, px, pf);
            session.EndDrag();
            Check(session.SelectedWidget.OffsetX < startX - 10f && session.SelectedWidget.OffsetY > startY + 10f,
                "Absolute drag moves smoothly across small per-frame deltas even with SnapToGrid enabled");

            // Movimiento por teclado: Fine (1px), Normal (8px), Large (32px)
            session.SelectedWidgetId = "live-stats";
            session.SelectedWidget!.Enabled = true;
            session.SelectedWidget.Anchor = HudAnchor.Center;
            session.SelectedWidget.OffsetX = 0f;
            session.SelectedWidget.OffsetY = 0f;
            session.NudgeSelected(1, 0, HudNudgeStep.Fine, pf);
            Check(MathF.Abs(session.SelectedWidget.OffsetX - 1f) < 0.01f, "Shift+Arrow nudges 1px");
            session.NudgeSelected(0, 1, HudNudgeStep.Normal, pf);
            Check(MathF.Abs(session.SelectedWidget.OffsetY - 8f) < 0.01f, "Arrow nudges 8px");
            session.NudgeSelected(-1, -1, HudNudgeStep.Large, pf);
            Check(MathF.Abs(session.SelectedWidget.OffsetX - (-31f)) < 0.01f &&
                  MathF.Abs(session.SelectedWidget.OffsetY - (-24f)) < 0.01f, "Ctrl+Arrow nudges 32px diagonally");

            // Cambiar anclaje preserva posición visual en pantalla
            var (lw, lh) = HudEditorSession.EstimateWidgetSize("live-stats", session.SelectedWidget.Scale, 720);
            Point visBefore = session.SelectedWidget.ResolvePosition(1280, 720, lw, lh, 8, pf);
            session.SetSelectedAnchorPreservePosition(HudAnchor.BottomRight, HudAnchorReference.Viewport, pf);
            Point visAfter = session.SelectedWidget.ResolvePosition(1280, 720, lw, lh, 8, pf);
            Check(Math.Abs(visAfter.X - visBefore.X) <= 2 && Math.Abs(visAfter.Y - visBefore.Y) <= 2,
                "Changing anchor preserves visual position on screen");

            // Ciclar selección Tab / Shift+Tab
            string beforeCycle = session.SelectedWidgetId!;
            session.SelectNextWidget(1);
            Check(session.SelectedWidgetId != beforeCycle, "SelectNextWidget advances selection");
            session.SelectNextWidget(-1);
            Check(session.SelectedWidgetId == beforeCycle, "SelectNextWidget reverses selection");

            // Cancel restaura el estado original íntegro
            var canceled = session.Cancel();
            Check(MathF.Abs(canceled.FindWidget("score")!.OffsetX - origX) < 0.001f &&
                  MathF.Abs(canceled.FindWidget("score")!.OffsetY - origY) < 0.001f,
                "Cancel restores original preset without mutating built-in source");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException($"Phase4SelfTests failed: {message}");
        }
    }
}
