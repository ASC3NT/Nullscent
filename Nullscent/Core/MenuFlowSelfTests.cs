#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Nullscent.Config;
using Nullscent.Gameplay;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.UI;

namespace Nullscent.Core
{
    internal static class MenuFlowSelfTests
    {
        public static void RunAll()
        {
            UiPaletteSelfTests.RunAll();
            Rulesets.Mania.Replays.ReplaySelfTests.RunAll();
            PlayerData.PlayerDataSelfTests.RunAll();
            Profiles.Phase4SelfTests.RunAll();
            Analytics.Phase5AnalyticsSelfTests.RunAll();
            Library.Phase6LibrarySelfTests.RunAll();
            Rulesets.Mania.Replays.Phase7Replay2SelfTests.RunAll();
            Discord.Phase8DiscordRpcSelfTests.RunAll();
            Practice.Phase9PracticeSelfTests.RunAll();
            Settings.Phase9LSettingsDiscoveryTests.RunAll();
            Scores.Phase9NUnifiedScoreTests.RunAll();
            TestKeyOverlayTracker();
            TestAdaptiveUiLayouts();
            var control = new Rectangle(10, 450, 110, 22);
            var options = UiDropdown.Bounds(control, 600, 6);
            Check(options.Bottom == control.Top && UiDropdown.Hit(options, options.Location, 3) == 3 &&
                UiDropdown.Hit(options, control.Location, 3) == -1, "upward dropdown and exclusive edges");
            Check(UiSlider.Fraction(control, -10) == 0 && UiSlider.Fraction(control, 65) == .5f &&
                UiSlider.Fraction(control, 200) == 1, "slider capture outside track");
            Check(UiScrollbar.Thumb(new Rectangle(0, 0, 3, 300), 10, 100, 90).Bottom == 300,
                "scrollbar reaches final row");
            Check(UiInputRouter.Consumed(true, false) && UiInputRouter.Consumed(false, true) &&
                !UiInputRouter.Consumed(false, false), "modal frame routing");
            var motion = UiTheme.Default.Motion;
            var animation = new UiAnimation();
            for (int i = 0; i < 6; i++) animation.Approach(1, motion.Blend(UiMotion.Menu, 1f / 60));
            Check(Math.Abs(animation.Value - motion.Blend(UiMotion.Menu, .1f)) < .0001f &&
                new UiMotion(true).Blend(UiMotion.Menu, 0) == 1, "frame independent and reduced motion");
            Check(new UiScale(800, 600).Menu == .65f && new UiScale(3440, 1440).Menu == 1 &&
                UiTheme.Default.Typography.Size(UiType.Body) == 16, "scale and type defaults");
            foreach (var density in Enum.GetValues<UiDensity>())
            {
                int row = new UiMetrics(density).SettingsRow;
                Check(UiLayout.VisibleRows(600, row) * row <= 430, "density fits");
            }
            foreach (int height in new[] { 600, 720, 768, 1080 })
            {
                var sidebar = Screens.SettingsOverlay.SidebarBounds(0, height);
                var search = Screens.SettingsOverlay.SearchBounds(0);
                Check(sidebar.Right <= search.Left && search.Bottom < UiMetrics.FirstRow,
                    $"settings sidebar and search bar stay clear of rows at height {height}");
                for (int tabCount = 6; tabCount <= 7; tabCount++)
                {
                    int prevBottom = 0;
                    for (int i = 0; i < tabCount; i++)
                    {
                        var icon = Screens.SettingsOverlay.SectionBounds(0, height, i, tabCount);
                        Check(icon.Left >= sidebar.Left && icon.Right <= sidebar.Right &&
                            icon.Top >= prevBottom && icon.Bottom <= height - 12 &&
                            icon.Right < search.Left,
                            $"settings vertical icon rail stays clear of controls ({tabCount} icons, h={height})");
                        prevBottom = icon.Bottom;
                    }
                }
            }
            var sampleSettings = new List<Screens.OverlaySettingItem>
            {
                Screens.OverlaySettingItem.CreateHeader("AUDIO"),
                Screens.OverlaySettingItem.CreateToggle("Volumen de la música", () => true, () => {}),
                Screens.OverlaySettingItem.CreateToggle("Volumen de los hitsounds", () => true, () => {}),
                Screens.OverlaySettingItem.CreateHeader("PANTALLA"),
                Screens.OverlaySettingItem.CreateToggle("Resolución", () => true, () => {}),
                Screens.OverlaySettingItem.CreateToggle("Mostrar FPS", () => true, () => {})
            };
            Check(Screens.SettingsOverlay.FilterItemIndices(sampleSettings, "").Count == sampleSettings.Count,
                "empty settings search returns all items");
            Check(Screens.SettingsOverlay.FilterItemIndices(sampleSettings, "musica").SequenceEqual(new[] { 0, 1 }),
                "settings search matches accent-insensitively and preserves section header");
            Check(Screens.SettingsOverlay.FilterItemIndices(sampleSettings, "pantalla").SequenceEqual(new[] { 3, 4, 5 }),
                "settings search matches by section title");
            Check(Screens.SettingsOverlay.FilterItemIndices(sampleSettings, "fps pantalla").SequenceEqual(new[] { 3, 5 }),
                "settings search supports multi-token section + item queries");
            Check(Screens.SettingsOverlay.FilterItemIndices(sampleSettings, "inexistente").Count == 0,
                "settings search returns empty list on no match");
            Check(new GameSettings().MasterVolume == .30f, "fresh master volume");
            Check(!new GameSettings().DisableWindowsKeyInGameplay, "Windows key blocker defaults to off");
            Check(WindowsKeyBlocker.ShouldSuppressVirtualKey(WindowsKeyBlocker.VK_LWIN, true, true, true) &&
                  WindowsKeyBlocker.ShouldSuppressVirtualKey(WindowsKeyBlocker.VK_RWIN, true, true, true) &&
                  !WindowsKeyBlocker.ShouldSuppressVirtualKey(WindowsKeyBlocker.VK_LWIN, false, true, true) &&
                  !WindowsKeyBlocker.ShouldSuppressVirtualKey(WindowsKeyBlocker.VK_LWIN, true, false, true) &&
                  !WindowsKeyBlocker.ShouldSuppressVirtualKey(WindowsKeyBlocker.VK_LWIN, true, true, false) &&
                  !WindowsKeyBlocker.ShouldSuppressVirtualKey((int)Microsoft.Xna.Framework.Input.Keys.D, true, true, true),
                "Windows key blocker suppresses only LWIN/RWIN during active focused gameplay");
            var sampleModes = new (int Width, int Height)[] { (800, 600), (1024, 768), (1280, 720), (1360, 768), (1920, 1080) };
            Check(DisplayModeController.ResolveExclusiveResolution(1360, 705, sampleModes, 1360, 768) == (1360, 768) &&
                  DisplayModeController.ResolveExclusiveResolution(1920, 1017, sampleModes, 1920, 1080) == (1920, 1080) &&
                  DisplayModeController.ResolveExclusiveResolution(1280, 720, sampleModes, 1360, 768) == (1280, 720) &&
                  DisplayModeController.ResolveExclusiveResolution(1360, 705, Array.Empty<(int, int)>(), 1360, 768) == null,
                "ExclusiveFullscreen snaps taskbar-clamped windowed resolutions (e.g. 1360x705 -> 1360x768) to supported adapter modes");
            Check(DxgiFlipPresentation.ShouldUseFlipModel(isHardwareModeSwitch: false, isWindows: true, tearingSupported: true) &&
                  !DxgiFlipPresentation.ShouldUseFlipModel(isHardwareModeSwitch: false, isWindows: true, tearingSupported: false) &&
                  !DxgiFlipPresentation.ShouldUseFlipModel(isHardwareModeSwitch: true, isWindows: true, tearingSupported: true, allowExperimentalExclusive: false) &&
                  DxgiFlipPresentation.ShouldUseFlipModel(isHardwareModeSwitch: true, isWindows: true, tearingSupported: false, allowExperimentalExclusive: true) &&
                  !DxgiFlipPresentation.ShouldUseFlipModel(isHardwareModeSwitch: false, isWindows: false, tearingSupported: true) &&
                  DxgiFlipPresentation.ComputePresentArgs(vsync: false, allowTearing: true, isExclusive: false) == (0, SharpDX.DXGI.PresentFlags.AllowTearing) &&
                  DxgiFlipPresentation.ComputePresentArgs(vsync: false, allowTearing: true, isExclusive: true) == (0, SharpDX.DXGI.PresentFlags.None) &&
                  DxgiFlipPresentation.ComputePresentArgs(vsync: false, allowTearing: false, isExclusive: false) == (0, SharpDX.DXGI.PresentFlags.None) &&
                  DxgiFlipPresentation.ComputePresentArgs(vsync: true, allowTearing: true, isExclusive: false) == (1, SharpDX.DXGI.PresentFlags.None) &&
                  DxgiFlipPresentation.ComputePresentArgs(vsync: true, allowTearing: false, isExclusive: true) == (1, SharpDX.DXGI.PresentFlags.None),
                "DXGI FlipDiscard policy enforces AllowTearing for Windowed/Borderless and AllowModeSwitch (never AllowTearing) for experimental ExclusiveFullscreen");
            Check(DxgiFlipPresentation.ComputeMaxFrameLatency(flipActive: true, vsync: false) == 2 &&
                  DxgiFlipPresentation.ComputeMaxFrameLatency(flipActive: true, vsync: true) == 1 &&
                  DxgiFlipPresentation.ComputeMaxFrameLatency(flipActive: false, vsync: false) == 1 &&
                  DxgiFlipPresentation.ComputeMaxFrameLatency(flipActive: false, vsync: true) == 1,
                "DXGI MaximumFrameLatency uses 2 only for uncapped FlipDiscard and restores 1 for VSync/native/fallback");
            using (var disabledFlip = new DxgiFlipPresentation())
            {
                disabledFlip.DisableForSession();
                Check(disabledFlip.IsDisabledForSession && !disabledFlip.TryAttach(null, false) && !disabledFlip.IsActive,
                    "DXGI FlipDiscard session disable cleanly forces MonoGame native fallback");
            }
            Check(DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiStatusOccluded) == DxgiPresentResult.Presented &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorDeviceRemoved) == DxgiPresentResult.DeviceLost &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorDeviceHung) == DxgiPresentResult.DeviceLost &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorDeviceReset) == DxgiPresentResult.DeviceLost &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorDriverInternalError) == DxgiPresentResult.DeviceLost &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorNotCurrentlyAvailable) == DxgiPresentResult.FallbackToMonoGame &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorInvalidCall) == DxgiPresentResult.FallbackToMonoGame,
                "DXGI Present classification distinguishes occluded, device-lost, and recoverable swapchain errors");
            Check(DisplayModeController.IsDeviceLostHResult(DisplayModeController.DxgiErrorDeviceRemoved) &&
                  !DisplayModeController.IsRecoverableDxgiTransitionException(new SharpDX.SharpDXException(new SharpDX.Result(DisplayModeController.DxgiErrorDeviceRemoved))) &&
                  DisplayModeController.IsRecoverableDxgiTransitionException(new SharpDX.SharpDXException(new SharpDX.Result(DisplayModeController.DxgiErrorNotCurrentlyAvailable))),
                "DisplayModeController never treats D3D11 device-lost errors as recoverable fullscreen transitions");
            Check(DisplayModeController.ValidateActualDxgiState(WindowDisplayMode.Borderless, true, actualIsWindowed: true, 1920, 1080, out _) &&
                  DisplayModeController.ValidateActualDxgiState(WindowDisplayMode.Windowed, true, actualIsWindowed: true, 1280, 720, out _) &&
                  DisplayModeController.ValidateActualDxgiState(WindowDisplayMode.ExclusiveFullscreen, true, actualIsWindowed: false, 1920, 1080, out _) &&
                  !DisplayModeController.ValidateActualDxgiState(WindowDisplayMode.ExclusiveFullscreen, true, actualIsWindowed: true, 1920, 1080, out _) &&
                  !DisplayModeController.ValidateActualDxgiState(WindowDisplayMode.Borderless, true, actualIsWindowed: false, 1920, 1080, out _) &&
                  !DisplayModeController.ValidateActualDxgiState(WindowDisplayMode.Windowed, false, actualIsWindowed: true, 0, 0, out _),
                "DisplayModeController validates real DXGI SwapChain state before persisting graphics settings");
            var reapplyCtrl = new DisplayModeController();
            reapplyCtrl.RequestReapply(1366, 768, WindowDisplayMode.ExclusiveFullscreen);
            Check(reapplyCtrl.TryBeginNextTransition(windowActive: true, isMinimized: false, 1366, 768, WindowDisplayMode.ExclusiveFullscreen, 1.0, out var reapplyReq) &&
                  reapplyReq.Mode == WindowDisplayMode.ExclusiveFullscreen && reapplyReq.IsRecovery,
                "RequestReapply re-applies ExclusiveFullscreen without discarding as no-op or downgrading to Borderless");
            reapplyCtrl.EndTransition(1.1, true, true);
            reapplyCtrl.Request(1280, 720, WindowDisplayMode.Windowed);
            reapplyCtrl.RequestReapply(1366, 768, WindowDisplayMode.ExclusiveFullscreen);
            Check(reapplyCtrl.TryBeginNextTransition(true, false, 1366, 768, WindowDisplayMode.ExclusiveFullscreen, 2.0, out var userReq) &&
                  userReq.Mode == WindowDisplayMode.Windowed && !userReq.IsRecovery,
                "RequestReapply never overrides a newer manual user display mode request");
            VerifyPresentationBackendPolicyAndPersistence();
            VerifyNullscentPathsIsolation();
            VerifyUserDataMigration();
            VerifyClientNotificationsProgress();
            VerifyUpdateServiceContracts();
            Check(Audio.AudioVolumeCurve.ToAmplitude(0f) == 0f &&
                  Audio.AudioVolumeCurve.ToAmplitude(-0.5f) == 0f &&
                  Audio.AudioVolumeCurve.ToAmplitude(1f) == 1f &&
                  Audio.AudioVolumeCurve.ToAmplitude(1.5f) == 1f,
                "AudioVolumeCurve clamps endpoints cleanly");
            Check(Audio.AudioVolumeCurve.ToAmplitude(0.30f) is > 0.04f and < 0.06f &&
                  Audio.AudioVolumeCurve.ToAmplitude(0.50f) is > 0.15f and < 0.20f &&
                  Audio.AudioVolumeCurve.ToAmplitude(0.75f) > Audio.AudioVolumeCurve.ToAmplitude(0.50f),
                "AudioVolumeCurve maps 30%-75% into a comfortable perceptual range");
            Check(Audio.AudioVolumeCurve.ToBassGlobalVolume(0f) == 0 &&
                  Audio.AudioVolumeCurve.ToBassGlobalVolume(1f) == 10000 &&
                  Audio.AudioVolumeCurve.ToHitsoundAmplitude(0f) == 0f &&
                  Audio.AudioVolumeCurve.ToHitsoundAmplitude(0.80f) < Audio.AudioVolumeCurve.ToAmplitude(0.80f),
                "AudioVolumeCurve hitsound headroom stays below music amplitude at equal slider level");
            var volHud = new VolumeControlOverlay();
            Check(MathF.Abs(VolumeControlOverlay.StepVolume(0.30f, +1) - 0.35f) < 0.001f &&
                  MathF.Abs(VolumeControlOverlay.StepVolume(0.30f, -1, fine: true) - 0.29f) < 0.001f &&
                  VolumeControlOverlay.StepVolume(0.02f, -1) == 0f &&
                  VolumeControlOverlay.StepVolume(0.98f, +1) == 1f,
                "VolumeControlOverlay steps clamp cleanly in normal and fine modes");
            Check(volHud.ToggleMuteValue(VolumeControlOverlay.ChannelMusic, 0.72f) == 0f &&
                  MathF.Abs(volHud.ToggleMuteValue(VolumeControlOverlay.ChannelMusic, 0f) - 0.72f) < 0.001f,
                "VolumeControlOverlay mute toggles to zero and restores prior level");
            foreach (var (w, h) in new[] { (800, 600), (1280, 720), (1920, 1080) })
            {
                var dock = VolumeControlOverlay.GetDockBounds(w, h, 1f);
                Check(dock.Right <= w && dock.Top >= 48 && dock.Bottom <= h - 96,
                    $"VolumeControlOverlay stays clear of bottom-right FPS/toasts at {w}x{h}");
                int prevRight = dock.X;
                for (int c = 0; c < VolumeControlOverlay.ChannelCount; c++)
                {
                    var ch = VolumeControlOverlay.GetChannelBounds(dock, c);
                    var tr = VolumeControlOverlay.GetTrackBounds(ch);
                    var mt = VolumeControlOverlay.GetMuteButtonBounds(ch);
                    Check(ch.Left >= prevRight && ch.Right <= dock.Right && tr.Bottom < mt.Top,
                        $"VolumeControlOverlay channel {c} geometry is non-overlapping at {w}x{h}");
                    prevRight = ch.Right;
                }
                var sampleTrack = VolumeControlOverlay.GetTrackBounds(VolumeControlOverlay.GetChannelBounds(dock, 0));
                Check(VolumeControlOverlay.FractionFromTrackY(sampleTrack, sampleTrack.Top) == 1f &&
                      VolumeControlOverlay.FractionFromTrackY(sampleTrack, sampleTrack.Bottom) == 0f,
                    $"VolumeControlOverlay vertical track fraction maps top=1 and bottom=0 at {w}x{h}");
            }
            Check(Game1.MapClientToViewport(new Point(960, 540), new Point(1920, 1080), new Point(1280, 720)) ==
                new Point(640, 360), "fullscreen scaled pointer");
            Check(Game1.MapClientToViewport(new Point(-1, 0), new Point(1920, 1080), new Point(1280, 720)).X == -1,
                "pointer outside cannot enter leftmost button");
            Check(Game1.MapClientToViewport(new Point(960, 540), Point.Zero, new Point(1280, 720)) ==
                new Point(-1, -1), "minimized pointer");
            var noticeLines = ClientNotifications.WrapText("Ruta extensa\n12🚀4567", 6, text => text.Length);
            Check(noticeLines.SequenceEqual(new[] { "Ruta", "extens", "a", "12🚀45", "67" }),
                "notification wraps paragraphs and long filenames without dropping text or splitting a glyph");
            var searchFixture = new BeatmapSet
            {
                Title = "Chart", TitleUnicode = "変拍子",
                Difficulties =
                {
                    new BeatmapDifficulty { FilePath = "a.osu", DifficultyName = "容易", KeyCount = 4, OverallDifficulty = 5, BPM = 140 },
                    new BeatmapDifficulty { FilePath = "b.osu", DifficultyName = "難しい", KeyCount = 6, OverallDifficulty = 8.5f, BPM = 180, Tags = "tech SV" }
                }
            };
            var taggedList = new SongList();
            taggedList.LoadBeatmapSets(new() { searchFixture });
            taggedList.SearchQuery = "変拍子 tag:SV keys>4 keys<=6 od>=8,5 bpm<200";
            Check(taggedList.SelectedDifficulty?.FilePath == "b.osu" &&
                taggedList.SelectedBeatmapSet!.Difficulties.Count == 1, "Unicode, tags and numerical filters match one difficulty");
            taggedList.SearchQuery = "keys=4 od>=8";
            Check(taggedList.FilteredBeatmapSets.Count == 0, "numerical filters must not match different difficulties");
            taggedList.SearchQuery = "難しい";
            Check(taggedList.SelectedDifficulty?.FilePath == "b.osu", "search includes the difficulty name");
            var flashlight = Rulesets.Mania.UI.ManiaPlayfield.GetFlashlightOpening(100, 600);
            Check(flashlight == (300, 400), "Flashlight opening is narrow and centered independently of receptor direction");
            foreach (int w in new[] { 800, 1024, 1280, 1920 })
            {
                var (importBtn, modsBtn, sortX, searchX) = SongSelectScreen.GetTopBarLayout(w, 0);
                Check(importBtn.Right < modsBtn.X && modsBtn.Right < sortX && sortX < searchX && searchX < w - 80,
                    $"SongSelect top bar elements do not overlap at width {w}");
            }
            var emptySet = new BeatmapSet();
            Check(emptySet.MaxStarsAt(1.0) == null, "empty beatmap set returns null max stars");
            var mixedRatingsSet = new BeatmapSet
            {
                Difficulties =
                {
                    new BeatmapDifficulty { FilePath = "unrated.osu" },
                    new BeatmapDifficulty { FilePath = "rated1.osu", StarRatings = new Rulesets.Mania.Difficulty.ManiaStarRatings(3.2, 2.5, 4.1) },
                    new BeatmapDifficulty { FilePath = "rated2.osu", StarRatings = new Rulesets.Mania.Difficulty.ManiaStarRatings(4.8, 3.6, 6.2) }
                }
            };
            Check(Math.Abs((mixedRatingsSet.MaxStarsAt(1.0) ?? 0) - 4.8) < 1e-9 &&
                  Math.Abs((mixedRatingsSet.MaxStarsAt(0.75) ?? 0) - 3.6) < 1e-9 &&
                  Math.Abs((mixedRatingsSet.MaxStarsAt(1.5) ?? 0) - 6.2) < 1e-9,
                "allocation-free MaxStarsAt preserves nullable semantics across rates");
            Check(SongSelectScreen.SmoothHighlight(0f, true, 0.016f, new UiMotion(Reduced: true)) == 1f &&
                  SongSelectScreen.SmoothHighlight(1f, false, 0.016f, new UiMotion(Reduced: true)) == 0f,
                "SongSelect SmoothHighlight snaps immediately under ReducedMotion");
            Check(SongSelectScreen.SmoothHighlight(0f, true, 0.016f, new UiMotion(Reduced: false)) is > 0f and < 1f,
                "SongSelect SmoothHighlight blends smoothly under normal motion");
            Check(SongSelectScreen.CenterCarouselIndex(10f, 600, 60, 100) == 15 &&
                  SongSelectScreen.CenterCarouselIndex(98f, 600, 60, 100) == 99 &&
                  SongSelectScreen.CenterCarouselIndex(0f, 600, 60, 0) == -1,
                "carousel center preselection tracks scroll offset and bounds");
            Check(SongSelectScreen.ShouldActivateFocusedOnHorizontalArrow(5, 10, focusedIsSelected: false) &&
                  !SongSelectScreen.ShouldActivateFocusedOnHorizontalArrow(5, 10, focusedIsSelected: true) &&
                  !SongSelectScreen.ShouldActivateFocusedOnHorizontalArrow(-1, 10, focusedIsSelected: false),
                "horizontal arrows activate preselected center/focused item before stepping sets");
            var failStart = Rulesets.Mania.UI.ManiaFailOverlay.EvaluateAnimation(0, reducedMotion: false);
            var failMid = Rulesets.Mania.UI.ManiaFailOverlay.EvaluateAnimation(0.95, reducedMotion: false);
            var failEnd = Rulesets.Mania.UI.ManiaFailOverlay.EvaluateAnimation(Rulesets.Mania.UI.ManiaFailOverlay.AnimationDurationSeconds, reducedMotion: false);
            var failReduced = Rulesets.Mania.UI.ManiaFailOverlay.EvaluateAnimation(0, reducedMotion: true);
            Check(!failStart.Completed && failStart.AudioSpeedFactor == 1f && failStart.AudioVolumeFactor == 1f && failStart.OverlayAlpha == 0f
                && !failMid.Completed && failMid.AudioSpeedFactor < 1f && failMid.AudioSpeedFactor > 0.1f && failMid.AudioVolumeFactor < 1f
                && failEnd.Completed && failEnd.OverlayAlpha == 1f && failEnd.AudioVolumeFactor == 0f
                && failReduced.Completed && failReduced.OverlayAlpha == 1f,
                "fail animation slows audio cleanly, reveals overlay smoothly, and snaps under ReducedMotion");
            var groupSet = new BeatmapSet { Artist = "Zeta", Creator = "MapperB", Difficulties = { new BeatmapDifficulty { KeyCount = 7, BPM = 185, StarRatings = new Rulesets.Mania.Difficulty.ManiaStarRatings(4.4, 3.2, 5.8) } } };
            Check(SongSelectScreen.ResolveGroup(groupSet, SongSelectScreen.GroupMode.Stars, 1.0).Key == "sr:4"
                && SongSelectScreen.ResolveGroup(groupSet, SongSelectScreen.GroupMode.Stars, 1.5).Key == "sr:5"
                && SongSelectScreen.ResolveGroup(groupSet, SongSelectScreen.GroupMode.Keys, 1.0).Key == "keys:7"
                && SongSelectScreen.ResolveGroup(groupSet, SongSelectScreen.GroupMode.BPM, 1.0).Key == "bpm:180"
                && SongSelectScreen.ResolveGroup(groupSet, SongSelectScreen.GroupMode.Artist, 1.0).Key == "artist:Z",
                "SongSelect grouping resolves stars at active rate, keys, BPM, and artist bands");
            var rateSearch = new BeatmapSearch("sr>=5", rate: 1.5);
            Check(rateSearch.Matches(groupSet, groupSet.Difficulties[0]) && !new BeatmapSearch("sr>=5", rate: 1.0).Matches(groupSet, groupSet.Difficulties[0]),
                "BeatmapSearch evaluates stars/sr filters against the active playback rate");
            string colFile = Path.Combine(Path.GetTempPath(), $"ns-col-test-{Guid.NewGuid():N}.json");
            try
            {
                var store = new PracticeCollectionsStore(colFile);
                var colDiff = new BeatmapDifficulty { FilePath = "test.osu", Hash = "abc123" };
                Check(!store.IsFavorite(colDiff) && store.ToggleFavorite(colDiff) && store.IsFavorite(colDiff), "favorite toggle persists");
                Check(store.ToggleInList(PracticeCollectionsStore.DefaultPracticeList, colDiff) && store.IsInList(PracticeCollectionsStore.DefaultPracticeList, colDiff), "practice list toggle persists");
                var reloaded = new PracticeCollectionsStore(colFile);
                Check(reloaded.IsFavorite(colDiff) && reloaded.IsInList(PracticeCollectionsStore.DefaultPracticeList, colDiff), "favorites and practice lists reload from disk");
            }
            finally { if (File.Exists(colFile)) File.Delete(colFile); }
            var customRateMods = new List<Rulesets.Mania.Mods.ManiaMod> { new Rulesets.Mania.Mods.ManiaModRateAdjust(1.25) };
            Check(Math.Abs(Rulesets.Mania.Mods.ManiaModRate.From(customRateMods) - 1.25) < 1e-9
                && Math.Abs(Rulesets.Mania.Mods.ManiaModRate.From(null) - 1.0) < 1e-9,
                "ManiaModRate resolves custom rates and null collections safely");
            var srSample = new Rulesets.Mania.Difficulty.ManiaStarRatings(4.0, 3.0, 6.0);
            Check(Math.Abs(srSample.AtRate(1.25) - 5.0) < 1e-9 && Math.Abs(srSample.AtRate(0.50) - 2.0) < 1e-9 && Math.Abs(srSample.AtRate(2.00) - 8.0) < 1e-9,
                "ManiaStarRatings interpolates custom rates smoothly across 0.50x-2.00x");
            var errSamples = new List<Rulesets.Mania.Scoring.HitErrorSample>
            {
                new(1000, -15, Rulesets.Mania.Judgements.HitResult.Great),
                new(2000, 0, Rulesets.Mania.Judgements.HitResult.Perfect),
                new(3000, 15, Rulesets.Mania.Judgements.HitResult.Great),
                new(4000, 999, Rulesets.Mania.Judgements.HitResult.Miss)
            };
            var stats1x = Rulesets.Mania.Scoring.HitTimingStats.Compute(errSamples, 1.0);
            var statsDt = Rulesets.Mania.Scoring.HitTimingStats.Compute(errSamples, 1.5);
            double expectedStd = Math.Sqrt(150.0);
            Check(stats1x.SampleCount == 3 && Math.Abs(stats1x.MeanMs) < 1e-9 && Math.Abs(stats1x.UnstableRate - expectedStd * 10.0) < 1e-6
                && Math.Abs(statsDt.UnstableRate - (expectedStd / 1.5) * 10.0) < 1e-6
                && Rulesets.Mania.Scoring.HitTimingStats.FormatMaPaRatio(300, 100) == "3.00:1"
                && Rulesets.Mania.Scoring.HitTimingStats.FormatMaPaRatio(50, 0) == "50:0",
                "HitTimingStats computes real-time UR, mean offset, rate scaling, and MA:PA ratio excluding misses");
            var section = PracticeSectionConfig.Normalize(10000, 10200, 60000, loopEnabled: true);
            Check(section.IsActive && section.StartTimeMs == 10000 && section.EndTimeMs == 11000
                && !section.ShouldLoopAt(11200, 10800) && section.ShouldLoopAt(11500, 10800),
                "PracticeSectionConfig enforces minimum span and loop boundary");
            var sampleObjs = new List<ManiaHitObject>
            {
                new Note { StartTime = 5000, Column = 0 }, new Note { StartTime = 10000, Column = 1 }, new HoldNote { StartTime = 10500, EndTime = 12000, Column = 2 }, new Note { StartTime = 15000, Column = 3 }
            };
            var filteredObjs = section.FilterObjects(sampleObjs);
            Check(filteredObjs.Count == 2 && filteredObjs[0].StartTime == 10000 && filteredObjs[1].StartTime == 10500,
                "PracticeSectionConfig filters objects cleanly to the [A, B] window");
            var rawTest = RawKeyboardInput.CreateForTesting();
            rawTest.InjectEvent(Microsoft.Xna.Framework.Input.Keys.D, true, 1005);
            rawTest.InjectEvent(Microsoft.Xna.Framework.Input.Keys.D, false, 1012);
            rawTest.InjectEvent(Microsoft.Xna.Framework.Input.Keys.F, true, 1025);
            rawTest.InjectEvent(Microsoft.Xna.Framework.Input.Keys.J, true, 1060);
            var drained = new List<RawKeyEvent>();
            int n1 = rawTest.DrainUpTo(1040, drained);
            Check(n1 == 3 && drained[0].StopwatchTicks == 1005 && drained[1].StopwatchTicks == 1012 && drained[2].StopwatchTicks == 1025,
                "RawKeyboardInput preserves individual timestamps across a 40ms frame window and respects watermark");
            rawTest.ReleaseAllHeld(1070);
            drained.Clear();
            int n2 = rawTest.DrainUpTo(2000, drained);
            Check(n2 == 3 && drained.Any(e => e.Key == Microsoft.Xna.Framework.Input.Keys.F && !e.Pressed) && drained.Any(e => e.Key == Microsoft.Xna.Framework.Input.Keys.J && !e.Pressed),
                "RawKeyboardInput emits clean key releases on focus loss so Alt+Tab never leaves stuck keys");
            foreach (var (mw, mh) in new[] { (800, 600), (1280, 720), (1920, 1080) })
            {
                var ml = SongSelectScreen.GetModsOverlayLayout(mw, mh);
                var lastMod = ml.ModButton(9);
                Check(ml.Panel.Contains(lastMod) && lastMod.Bottom < ml.RateReset.Top && ml.RateReset.Bottom < ml.CloseButton.Top && ml.Panel.Contains(ml.CloseButton),
                    $"Mods overlay keeps all mod cards, rate bar, and Close inside panel without overlap at {mw}x{mh}");
            }
            var rng = new Random(42);
            for (int trial = 0; trial < 20; trial++)
            {
                int picked = SongSelectScreen.PickRandomSetIndex(10, 3, rng);
                Check(picked >= 0 && picked < 10 && picked != 3, "F2 random pick stays in bounds and avoids repeating current set");
            }
            Check(SongSelectScreen.PickRandomSetIndex(1, 0, rng) == 0 && SongSelectScreen.PickRandomSetIndex(0, 0, rng) == -1,
                "F2 random pick handles single-set and empty libraries safely");

            var list = new SongList();
            list.LoadBeatmapSets(new()
            {
                new BeatmapSet { Difficulties = { new BeatmapDifficulty(), new BeatmapDifficulty() } },
                new BeatmapSet { Difficulties = { new BeatmapDifficulty() } }
            });
            list.SelectNextDifficulty();
            Check(list.SelectedSetIndex == 0 && list.SelectedDifficultyIndex == 1, "next difficulty stays in set");
            list.SelectNext();
            Check(list.SelectedSetIndex == 1 && list.SelectedDifficultyIndex == 0, "next song resets difficulty");
            list.SelectPrevious();
            list.SelectPreviousDifficulty();
            Check(list.SelectedSetIndex == 0 && list.SelectedDifficultyIndex == 1, "previous difficulty wraps within set");

            var searchList = new SongList();
            searchList.LoadBeatmapSets(new()
            {
                new BeatmapSet { Title = "Alpha", Difficulties = { new BeatmapDifficulty { FilePath = "a.osu", Hash = "h1" } } },
                new BeatmapSet { Title = "Beta Song", Difficulties = { new BeatmapDifficulty { FilePath = "b1.osu", Hash = "h2" }, new BeatmapDifficulty { FilePath = "b2.osu", Hash = "h3" } } },
                new BeatmapSet { Title = "Gamma Beta", Difficulties = { new BeatmapDifficulty { FilePath = "g.osu", Hash = "h4" } } }
            });
            searchList.SearchQuery = "beta";
            var reversed = searchList.AllBeatmapSets.Reverse().ToList();
            var view = SongSelectScreen.PrepareList(reversed, SongSelectScreen.SortMode.Title, 1, "beta");
            Check(view.FilteredBeatmapSets.Count == 2 && view.SelectedDifficulty?.FilePath == "b1.osu"
                && reversed[0].Title == "Gamma Beta", "background sort filters without mutating the published list");
            Check(searchList.FilteredBeatmapSets.Count == 2 && searchList.SelectedDifficulty?.FilePath == "b1.osu",
                "search narrows to matching sets");
            searchList.SelectNextDifficulty();
            Check(searchList.SelectedDifficulty?.FilePath == "b2.osu", "select second difficulty under search");
            searchList.SearchQuery = "bet";
            Check(searchList.SelectedDifficulty?.FilePath == "b2.osu", "deleting search char preserves selected difficulty");
            searchList.SearchQuery = "";
            Check(searchList.SelectedSetIndex == 1 && searchList.SelectedDifficulty?.FilePath == "b2.osu",
                "clearing search preserves selected difficulty instead of jumping to top");
            searchList.SearchQuery = "alpha";
            Check(searchList.SelectedSetIndex == 0 && searchList.SelectedDifficulty?.FilePath == "a.osu",
                "narrowing past current selection falls back to first match");
            searchList.SearchQuery = "";
            Check(searchList.TrySelectDifficultyByHash("h3") && searchList.SelectedDifficulty?.FilePath == "b2.osu",
                "restore selection by hash");

            foreach (double rate in new[] { .75, 1, 1.5 })
            foreach (double onset in new[] { -150d, 0d, 100d, 3000d, 8000d })
            foreach (double offset in new[] { -250d, 0d, 250d })
            {
                double lead = ManiaGameplayScreen.CalculateLeadIn(0, onset, rate, offset);
                double firstReachable = onset < 0 ? onset : Math.Max(0, onset - Math.Max(0, offset));
                Check((lead + firstReachable) / rate >= ManiaGameplayScreen.MinimumReadyTimeMs - 0.001,
                    "real-time preparation independent of mod rate or clock offset");
            }

            Check(ManiaGameplayScreen.CalculateLeadIn(4500, 1000, 1) == 4500, "authored lead-in retained");
            Check(ManiaGameplayScreen.CalculateLeadIn(0, 8000, 1) == 0, "late chart does not add silence");

            var auto = new ManiaAutoplay(new ManiaHitObject[]
            {
                new HoldNote { Column = 0, StartTime = 100, EndTime = 200 },
                new Note { Column = 0, StartTime = 200 }
            }, 4);
            var edges = new List<(int Column, double Time, bool Pressed)>();
            void Capture(int col, double time, bool pressed) => edges.Add((col, time, pressed));
            auto.Advance(-50, Capture);
            Check(edges.Count == 0, "Auto emits nothing in prelude");
            auto.Advance(300, Capture);
            Check(edges.SequenceEqual(new[] { (0, 100d, true), (0, 200d, false), (0, 200d, true), (0, 280d, false) }),
                "Auto preserves event time and release-before-press under a late frame");

            Check(SongSelectScreen.MoveCarouselFocus(2, 4, 1) == 3 &&
                SongSelectScreen.MoveCarouselFocus(3, 4, 1) == 0, "carousel focus crosses song rows without changing the song");
            Check(Math.Abs(SongSelectScreen.ComputeAbsoluteScroll(80, 80, 680, 100) - 0f) < 0.001f &&
                Math.Abs(SongSelectScreen.ComputeAbsoluteScroll(380, 80, 680, 100) - 50f) < 0.001f &&
                Math.Abs(SongSelectScreen.ComputeAbsoluteScroll(680, 80, 680, 100) - 100f) < 0.001f,
                "right-click absolute scroll maps carousel Y across full range");
            Check(Math.Abs(SongSelectScreen.ApplyDragScroll(10f, -120, 60, 100) - 12f) < 0.001f &&
                Math.Abs(SongSelectScreen.ApplyDragScroll(10f, 1200, 60, 100) - 0f) < 0.001f,
                "left-click drag scrolls proportionally and clamps");
            float hovered = SongSelectScreen.SmoothHighlight(0, true, .05f);
            Check(hovered > .5f && hovered < 1 && SongSelectScreen.SmoothHighlight(hovered, false, .1f) < hovered,
                "carousel hover eases in and out");

            Check(FramePacing.Limit(FrameLimiterMode.Refresh2x, 144, true) == 288 &&
                FramePacing.Limit(FrameLimiterMode.Refresh4x, 144, true) == 576 &&
                FramePacing.Limit(FrameLimiterMode.Refresh8x, 144, true) == 1000 &&
                FramePacing.Limit(FrameLimiterMode.Uncapped, 144, false) == 30 &&
                FramePacing.Limit(FrameLimiterMode.Uncapped, 144, true) == 0 &&
                FramePacing.Limit(FrameLimiterMode.VSyncVrr, 144, true) < 144, "frame limiter modes");
            var pacer = new FramePacing();
            const int desiredFrames = 30;
            int rendered = 0;
            for (int millisecond = 0; millisecond < 1000; millisecond++)
            {
                if (pacer.ShouldDraw(millisecond * System.Diagnostics.Stopwatch.Frequency / 1000, desiredFrames))
                    rendered++;
            }
            Check(rendered == desiredFrames, "background pacing is 30 frames each second");

            var hit = Rulesets.Mania.UI.JudgementDisplayManager.HitBurstTransform(120, false);
            var fade = Rulesets.Mania.UI.JudgementDisplayManager.HitBurstTransform(200, false);
            Check(Math.Abs(hit.Scale - .7f) < .001f && fade.Scale < hit.Scale && fade.Alpha < hit.Alpha,
                "judgement sprite keeps the native burst transform and fade");

            TestSkinPathResolution();
            TestGameplayRulesets();
            TestScoreV1Fidelity();
            TestScoreV1Playfield();
            TestGameplaySkipRules();
            TestGameplayClockInterpolation();
            TestRawKeyboardInputAndFrameStall();
            TestPerformanceMonitor();
            TestSongSelectMediaScheduling();
            TestDisplayModeController();
            TestScoreStorage();
            Console.WriteLine("[MenuFlowTests] Volume, pointer, song navigation, prelude, Auto and score storage checks passed.");
        }

        private static void TestSkinPathResolution()
        {
            string root = Path.Combine(Path.GetTempPath(), $"nullscent-skinroot-{Guid.NewGuid():N}");
            string skinsDir = Path.Combine(root, "Skins");
            string legacySkinDir = Path.Combine(root, "Skin");
            Directory.CreateDirectory(skinsDir);
            try
            {
                var catalog = new Nullscent.Skin.SkinCatalog(skinsDir, skinsDir);
                string stored = Directory.CreateDirectory(Path.Combine(skinsDir, "Stored")).FullName;
                Directory.CreateDirectory(Path.Combine(skinsDir, "Other"));
                Check(catalog.ResolveStored(root) == null && catalog.ResolveStored("builtin:Stored") == null,
                    "stored skin must belong to a configured root and builtins need a native manifest");
                Check(catalog.ResolveStored(stored)?.Directory == stored && catalog.Entries.Count == 1,
                    "startup resolves only the stored skin");
                int changes = 0;
                catalog.CatalogChanged += () => changes++;
                var snapshot = catalog.ScanAsync(default).GetAwaiter().GetResult();
                Check(changes == 0 && catalog.Entries.Count == 1, "worker leaves the live selector untouched");
                catalog.Publish(snapshot);
                Check(changes == 1 && catalog.Entries.Count == 2, "publish once on owner thread");
                catalog.SetExternalRoot(root);
                catalog.Publish(snapshot);
                Check(changes == 1, "discard stale skin roots");
                var canceled = catalog.ScanAsync(new System.Threading.CancellationToken(true));
                try { canceled.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                Check(canceled.IsCanceled && changes == 1, "cancel discovery before gameplay");

                var fresh = new GameSettings();
                Check(string.Equals(fresh.ResolveSkinPaths(root).Root.TrimEnd(Path.DirectorySeparatorChar), skinsDir, StringComparison.OrdinalIgnoreCase),
                    "fresh settings use Skins instead of creating duplicate Skin folder");

                var legacyMigrated = new GameSettings { SkinDirectory = "./Skin/" };
                Check(string.Equals(legacyMigrated.ResolveSkinPaths(root).Root.TrimEnd(Path.DirectorySeparatorChar), skinsDir, StringComparison.OrdinalIgnoreCase),
                    "legacy SkinDirectory prefers existing Skins when Skin does not exist");

                Directory.CreateDirectory(Path.Combine(legacySkinDir, "UserSkin"));
                Check(string.Equals(legacyMigrated.ResolveSkinPaths(root).Root.TrimEnd(Path.DirectorySeparatorChar), legacySkinDir, StringComparison.OrdinalIgnoreCase),
                    "non-empty legacy Skin folder is preserved");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static void TestGameplayRulesets()
        {
            Check(new GameSettings().GameplayRuleset == ManiaGameplayRuleset.Stable,
                "osu!stable must be the default gameplay ruleset");

            // OD hit windows: Stable uses fixed 16.5ms MAX; Lazer uses OD-scaled MAX (Floor(range) + 0.5)
            var stableOd5 = new Rulesets.Mania.Judgements.ManiaHitWindows(5, true, ManiaGameplayRuleset.Stable);
            var lazerOd5 = new Rulesets.Mania.Judgements.ManiaHitWindows(5, true, ManiaGameplayRuleset.Lazer);
            Check(Math.Abs(stableOd5.WindowFor(Rulesets.Mania.Judgements.HitResult.Perfect) - 16.5) < 0.001,
                "Stable OD5 MAX window is 16.5ms");
            Check(Math.Abs(lazerOd5.WindowFor(Rulesets.Mania.Judgements.HitResult.Perfect) - 19.5) < 0.001,
                "Lazer OD5 MAX window is 19.5ms");
            Check(Math.Abs(stableOd5.WindowFor(Rulesets.Mania.Judgements.HitResult.Great) - 49.5) < 0.001,
                "Stable OD5 Great window is 49.5ms");

            // DT (1.5x) scales song-time windows so real-time windows stay constant; HR (1.4x) tightens even at OD10
            var stableDt = new Rulesets.Mania.Judgements.ManiaHitWindows(8, true, ManiaGameplayRuleset.Stable, speedMultiplier: 1.5);
            Check(Math.Abs(stableDt.WindowFor(Rulesets.Mania.Judgements.HitResult.Perfect) - 24.5) < 0.001,
                "DT multiplies MAX window by 1.5x in chart time");
            var lazerOd10 = new Rulesets.Mania.Judgements.ManiaHitWindows(10, true, ManiaGameplayRuleset.Lazer);
            var lazerOd10Hr = new Rulesets.Mania.Judgements.ManiaHitWindows(10, true, ManiaGameplayRuleset.Lazer, difficultyMultiplier: 1.4);
            Check(lazerOd10Hr.WindowFor(Rulesets.Mania.Judgements.HitResult.Perfect) < lazerOd10.WindowFor(Rulesets.Mania.Judgements.HitResult.Perfect),
                "HR tightens windows even on OD10 charts");

            // LN behavior: both Stable ScoreV1 and Lazer break hold on early body release and cap recovered release to Meh
            var stableLn = new LongNote(1000, 1500, 0, 8);
            var stableWin = new Rulesets.Mania.Judgements.ManiaHitWindows(8, true, ManiaGameplayRuleset.Stable);
            Check(stableLn.TryJudgeHead(1000, stableWin), "Stable LN head hit");
            stableLn.UpdateHold(isKeyHeld: false);
            Check(!stableLn.TailJudged && stableLn.IsBroken,
                "Stable early LN release breaks hold without immediately ending LN");
            Check(stableLn.TryResumeStableHold(1400), "Stable LN can be held again after a break");
            stableLn.TryJudgeTail(1500, stableWin);
            Check(stableLn.TailJudged && stableLn.TailResult == Rulesets.Mania.Judgements.HitResult.Meh,
                "Stable broken LN released in tail window is capped to Meh (50)");

            var stableOverholdLn = new LongNote(1000, 1500, 0, 8);
            Check(stableOverholdLn.TryJudgeHead(1000, stableWin), "Stable LN head hit for overhold test");
            stableOverholdLn.CheckTailAutoMiss(1500 + stableWin.WindowFor(Rulesets.Mania.Judgements.HitResult.Ok) + 1.0, stableWin);
            Check(stableOverholdLn.TailJudged && stableOverholdLn.TailResult == Rulesets.Mania.Judgements.HitResult.Good,
                "Stable unbroken LN held past late OK window caps to Good (200), not Miss");

            var stableBrokenMissLn = new LongNote(1000, 1500, 0, 8);
            Check(stableBrokenMissLn.TryJudgeHead(1000, stableWin), "Stable LN head hit for broken-miss test");
            stableBrokenMissLn.UpdateHold(isKeyHeld: false);
            stableBrokenMissLn.CheckTailAutoMiss(1500 + stableWin.WindowFor(Rulesets.Mania.Judgements.HitResult.Ok) + 1.0, stableWin);
            Check(stableBrokenMissLn.TailJudged && stableBrokenMissLn.TailResult == Rulesets.Mania.Judgements.HitResult.Miss,
                "Stable broken LN not re-held past late OK window auto-misses");

            var lazerLn = new LongNote(1000, 1500, 0, 8);
            var lazerWin = new Rulesets.Mania.Judgements.ManiaHitWindows(8, true, ManiaGameplayRuleset.Lazer);
            Check(lazerLn.TryJudgeHead(1000, lazerWin), "Lazer LN head hit");
            lazerLn.UpdateHold(isKeyHeld: false);
            Check(!lazerLn.TailJudged && lazerLn.IsBroken, "Lazer early LN release breaks hold without immediate tail miss");
            lazerLn.TryJudgeTail(1500, lazerWin);
            Check(lazerLn.TailJudged && lazerLn.TailResult == Rulesets.Mania.Judgements.HitResult.Meh,
                "Lazer broken LN tail is capped to Meh (50)");

            // HP drain scales with HPDrainRate (matching osu!lazer ManiaHealthProcessor)
            var hp0 = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 0, true, new(), true, ManiaGameplayRuleset.Stable);
            var hp8 = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 8, true, new(), true, ManiaGameplayRuleset.Stable);
            hp0.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            hp8.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            Check(hp8.Health < hp0.Health && Math.Abs((1.0 - hp8.Health) - 0.0675) < 0.0001,
                "HP8 note miss drains 6.75%, more than HP0 (0.75%)");

            // Accuracy & Rank: all Great gives 100% in Stable and 98.36% + SS in Lazer; Ok/Meh keep combo
            var stableScore = new Rulesets.Mania.Scoring.ManiaScoreProcessor(2, 0, 5, false, new(), true, ManiaGameplayRuleset.Stable);
            var lazerScore = new Rulesets.Mania.Scoring.ManiaScoreProcessor(2, 0, 5, false, new(), true, ManiaGameplayRuleset.Lazer);
            stableScore.ApplyResult(Rulesets.Mania.Judgements.HitResult.Great);
            lazerScore.ApplyResult(Rulesets.Mania.Judgements.HitResult.Great);
            Check(Math.Abs(stableScore.AccuracyPercent - 100.0) < 0.001 && stableScore.Rank == Rulesets.Mania.Scoring.ScoreRank.X,
                "Stable Great counts as 100% accuracy and SS");
            Check(Math.Abs(lazerScore.AccuracyPercent - (300.0 / 305.0 * 100.0)) < 0.01 && lazerScore.Rank == Rulesets.Mania.Scoring.ScoreRank.X,
                "Lazer Great counts as 300/305 accuracy and still awards SS");
            stableScore.ApplyResult(Rulesets.Mania.Judgements.HitResult.Meh);
            Check(stableScore.Combo == 2, "Meh preserves combo in osu!mania");
            stableScore.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            Check(stableScore.Combo == 0 && !stableScore.HasFailed, "Miss breaks combo and Practice mode does not fail");
        }

        private static void TestScoreV1Fidelity()
        {
            var noMods = new List<Rulesets.Mania.Mods.ManiaMod>();

            // 1. Full MAX -> exact 1,000,000 across object counts (Base=500,000 + Bonus=500,000)
            foreach (int count in new[] { 1, 10, 100, 1337 })
            {
                var p = new Rulesets.Mania.Scoring.ManiaScoreProcessor(count, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
                Check(p.UsesScoreV1 && Math.Abs(p.Bonus - 100.0) < 1e-9, $"ScoreV1 initializes Bonus=100 (N={count})");
                long prev = -1;
                for (int i = 0; i < count; i++)
                {
                    p.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
                    Check(p.Score >= prev, $"ScoreV1 progresses monotonically (N={count})");
                    prev = p.Score;
                }
                Check(p.Score == 1_000_000, $"Full MAX produces exact 1,000,000 (N={count}, got {p.Score})");
                Check(Math.Abs(p.BaseScoreAccumulated - 500_000.0) < 1e-6 &&
                      Math.Abs(p.BonusScoreAccumulated - 500_000.0) < 1e-6,
                    $"Full MAX splits 500k Base + 500k Bonus (N={count})");
            }

            // 2. Full 300 (Great) -> exact 968,750 across object counts (Base=468,750 + Bonus=500,000)
            foreach (int count in new[] { 1, 10, 100, 1337 })
            {
                var p = new Rulesets.Mania.Scoring.ManiaScoreProcessor(count, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
                for (int i = 0; i < count; i++)
                    p.ApplyResult(Rulesets.Mania.Judgements.HitResult.Great);
                Check(p.Score == 968_750, $"Full 300 produces exact 968,750 (N={count}, got {p.Score})");
                Check(Math.Abs(p.BaseScoreAccumulated - 468_750.0) < 1e-6 &&
                      Math.Abs(p.BonusScoreAccumulated - 500_000.0) < 1e-6,
                    $"Full 300 splits 468,750 Base + 500,000 Bonus (N={count})");
            }

            // 3. One Miss resets Bonus to 0; 50 MAX recovers Bonus to 100; 100 Great recovers Bonus to 100
            var recoveryMax = new Rulesets.Mania.Scoring.ManiaScoreProcessor(60, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
            recoveryMax.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            Check(Math.Abs(recoveryMax.Bonus - 0.0) < 1e-9, "Miss resets ScoreV1 Bonus to 0");
            for (int i = 1; i <= 49; i++)
                recoveryMax.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            Check(Math.Abs(recoveryMax.Bonus - 98.0) < 1e-9, "49 MAX after Miss recovers Bonus to 98");
            recoveryMax.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            Check(Math.Abs(recoveryMax.Bonus - 100.0) < 1e-9, "50 MAX after Miss recovers Bonus to 100");
            recoveryMax.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            Check(Math.Abs(recoveryMax.Bonus - 100.0) < 1e-9, "Bonus clamps at 100");

            var recovery300 = new Rulesets.Mania.Scoring.ManiaScoreProcessor(105, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
            recovery300.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            for (int i = 0; i < 100; i++)
                recovery300.ApplyResult(Rulesets.Mania.Judgements.HitResult.Great);
            Check(Math.Abs(recovery300.Bonus - 100.0) < 1e-9, "100 Great after Miss recovers Bonus to 100");

            // 4. Exact punishment values (GOOD=-8, OK=-24, MEH=-44) & lower clamp at 0
            var punish = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
            punish.ApplyResult(Rulesets.Mania.Judgements.HitResult.Good);
            Check(Math.Abs(punish.Bonus - 92.0) < 1e-9, "GOOD reduces Bonus by 8 (100 -> 92)");
            punish.ApplyResult(Rulesets.Mania.Judgements.HitResult.Ok);
            Check(Math.Abs(punish.Bonus - 68.0) < 1e-9, "OK reduces Bonus by 24 (92 -> 68)");
            punish.ApplyResult(Rulesets.Mania.Judgements.HitResult.Meh);
            Check(Math.Abs(punish.Bonus - 24.0) < 1e-9, "MEH reduces Bonus by 44 (68 -> 24)");
            punish.ApplyResult(Rulesets.Mania.Judgements.HitResult.Meh);
            Check(Math.Abs(punish.Bonus - 0.0) < 1e-9, "Bonus clamps at 0 (never negative)");

            // 5. Same judgements in different order produce different ScoreV1
            var earlyMiss = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
            earlyMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            for (int i = 0; i < 9; i++) earlyMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);

            var lateMiss = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
            for (int i = 0; i < 9; i++) lateMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            lateMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);

            Check(lateMiss.Score == 900_000, $"9xMAX then Miss produces exact 900,000 (got {lateMiss.Score})");
            Check(earlyMiss.Score < lateMiss.Score, $"Early Miss ({earlyMiss.Score}) scores lower than Late Miss ({lateMiss.Score})");
            // Verify exact expected value for [Miss, 9xMAX] when Bonus updates BEFORE Sqrt(Bonus):
            // Base = 9 * 50,000 = 450,000; BonusScore = 50,000 * sum(sqrt(2k)/10, k=1..9)
            double expectedBonus = 0;
            for (int k = 1; k <= 9; k++) expectedBonus += 50_000.0 * (Math.Sqrt(2 * k) / 10.0);
            long expectedEarlyMiss = (long)Math.Round(450_000.0 + expectedBonus, MidpointRounding.AwayFromZero);
            Check(earlyMiss.Score == expectedEarlyMiss,
                $"Early Miss exact formula match (expected {expectedEarlyMiss}, got {earlyMiss.Score})");

            // 6. Mod multipliers in ScoreV1: EZ/NF/HT = 0.5x; HR/DT/HD/FL = 1.0x (never > 1,000,000; ModDivider = 1.0)
            var ez = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, new() { new Rulesets.Mania.Mods.ManiaModEasy() }, false, ManiaGameplayRuleset.Stable);
            var nf = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, new() { new Rulesets.Mania.Mods.ManiaModNoFail() }, false, ManiaGameplayRuleset.Stable);
            var ht = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, new() { new Rulesets.Mania.Mods.ManiaModHalfTime() }, false, ManiaGameplayRuleset.Stable);
            var diffUp = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, new()
            {
                new Rulesets.Mania.Mods.ManiaModHardRock(),
                new Rulesets.Mania.Mods.ManiaModDoubleTime(),
                new Rulesets.Mania.Mods.ManiaModHidden(),
                new Rulesets.Mania.Mods.ManiaModFlashlight()
            }, false, ManiaGameplayRuleset.Stable);

            for (int i = 0; i < 10; i++)
            {
                ez.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
                nf.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
                ht.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
                diffUp.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            }
            Check(ez.Score == 500_000 && nf.Score == 500_000 && ht.Score == 500_000,
                $"ScoreV1 EZ/NF/HT each multiply by 0.50x (EZ={ez.Score}, NF={nf.Score}, HT={ht.Score})");
            Check(diffUp.Score == 1_000_000,
                $"ScoreV1 HR+DT+HD+FL never exceeds 1,000,000 (got {diffUp.Score})");

            // ModDivider = 1.0: [Miss, 9xMAX] with HR+DT+HD+FL matches NM exactly
            var diffUpOrder = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, new()
            {
                new Rulesets.Mania.Mods.ManiaModHardRock(),
                new Rulesets.Mania.Mods.ManiaModDoubleTime()
            }, false, ManiaGameplayRuleset.Stable);
            diffUpOrder.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            for (int i = 0; i < 9; i++) diffUpOrder.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            Check(diffUpOrder.Score == earlyMiss.Score, "ScoreV1 ModDivider=1.0: HR+DT gives identical score to NM for identical judgements");

            // 7. LN object count & combined judgement in Stable ScoreV1 vs separate judgements in Lazer
            var stableWithLn = new Rulesets.Mania.Scoring.ManiaScoreProcessor(5, 5, 5, false, noMods, isScoreV2: false, ManiaGameplayRuleset.Stable);
            var lazerWithLn = new Rulesets.Mania.Scoring.ManiaScoreProcessor(5, 5, 5, false, noMods, isScoreV2: true, ManiaGameplayRuleset.Lazer);
            Check(stableWithLn.TotalHitObjects == 10 && stableWithLn.UsesScoreV1,
                "Stable ScoreV1 counts each LN as 1 combined object (5 notes + 5 LNs = 10)");
            Check(lazerWithLn.TotalHitObjects == 15 && !lazerWithLn.UsesScoreV1,
                "Lazer counts each LN as 2 separate objects (5 notes + 5*2 LNs = 15) without contamination");

            // Combined LN timing check: opposite-sign errors (-20ms head, +20ms tail) must SUM to 40ms, not cancel to 0ms
            var od8Stable = new Rulesets.Mania.Judgements.ManiaHitWindows(8, true, ManiaGameplayRuleset.Stable);
            var combinedLn = new LongNote(1000, 1500, 0, 8);
            Check(combinedLn.TryJudgeHead(980, od8Stable), "Stable LN head at -20ms hits");
            combinedLn.TryJudgeTail(1520, od8Stable);
            Check(combinedLn.TailJudged && combinedLn.TailResult == Rulesets.Mania.Judgements.HitResult.Great,
                $"Stable LN combined (-20ms head + +20ms tail = 40ms error) produces Great, not Perfect (got {combinedLn.TailResult})");

            // Perfect combined LN (0ms head, 0ms tail) -> Perfect
            var perfectLn = new LongNote(1000, 1500, 0, 8);
            Check(perfectLn.TryJudgeHead(1000, od8Stable), "Stable LN head at 0ms hits");
            perfectLn.TryJudgeTail(1500, od8Stable);
            Check(perfectLn.TailJudged && perfectLn.TailResult == Rulesets.Mania.Judgements.HitResult.Perfect,
                "Stable LN combined (0ms head + 0ms tail) produces Perfect");

            // Lazer untouched: Full 300 on Lazer uses Lazer's formula (937,500), NOT ScoreV1 (968,750)
            var lazerOnly = new Rulesets.Mania.Scoring.ManiaScoreProcessor(10, 0, 5, false, noMods, isScoreV2: true, ManiaGameplayRuleset.Lazer);
            for (int i = 0; i < 10; i++) lazerOnly.ApplyResult(Rulesets.Mania.Judgements.HitResult.Great);
            Check(lazerOnly.Score == 937_500 && !lazerOnly.UsesScoreV1,
                $"Lazer ruleset remains isolated from Stable ScoreV1 (got {lazerOnly.Score})");

            var boundary = new Rulesets.Mania.Scoring.ManiaScoreProcessor(390, 0, 5, false, noMods);
            for (int i = 0; i < 383; i++) boundary.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            boundary.ApplyResult(Rulesets.Mania.Judgements.HitResult.Good);
            Check(boundary.Bonus == 92, "Scored hit 384 still applies the penalty");
            boundary.ApplyHoldComboTicks(10);
            boundary.ApplyResult(Rulesets.Mania.Judgements.HitResult.Good);
            Check(boundary.Bonus == 100, "Next scored hit restores bonus independently of visible hold combo");

            var boundaryMiss = new Rulesets.Mania.Scoring.ManiaScoreProcessor(390, 0, 5, false, noMods);
            for (int i = 0; i < 384; i++) boundaryMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            boundaryMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Miss);
            Check(boundaryMiss.Bonus == 0, "Miss at the restoration boundary still resets bonus");
            boundaryMiss.ApplyResult(Rulesets.Mania.Judgements.HitResult.Perfect);
            Check(boundaryMiss.Bonus == 2, "Restoration streak restarts after a Miss");

            Check(od8Stable.JudgeStableHoldCombined(19.49, 19.49, false) == Rulesets.Mania.Judgements.HitResult.Perfect &&
                  od8Stable.JudgeStableHoldCombined(19.50, 19.49, false) == Rulesets.Mania.Judgements.HitResult.Great,
                "Stable LN errors round individually before applying the combined window");
            Check(!od8Stable.IsPastAutoMissWindow(103.49) && od8Stable.IsPastAutoMissWindow(103.5),
                "Stable late OK boundary is also the auto-miss boundary");
        }

        private static void TestScoreV1Playfield()
        {
            using var laneA = new Rulesets.Mania.UI.Column(0, 0, 50, 720, null!, 5);
            using var laneB = new Rulesets.Mania.UI.Column(1, 50, 50, 720, null!, 5);
            Rulesets.Mania.UI.Column[] lanes = [laneA, laneB];
            var score = new Rulesets.Mania.Scoring.ManiaScoreProcessor(2, 1, 5, false, new());
            var hold = new LongNote(1000, 1500, 0);
            laneA.AddHitObject(hold);
            laneB.AddHitObject(new Note { StartTime = 1200, Column = 1 });
            laneB.AddHitObject(new Note { StartTime = 1501, Column = 1 });

            void Advance(double time) => Rulesets.Mania.UI.ManiaPlayfield.AdvanceClassicLogicTo(lanes, time, score);
            Advance(1000);
            laneA.OnKeyPress(1000, score);
            Advance(1300);
            Check(score.Combo == 4 && score.TotalJudgements == 0, "Three body ticks add combo but no score");
            Advance(1500); // Other lane expires at 1312.5, before this tail release.
            laneA.OnKeyRelease(1500, score);
            Check(score.TotalJudgements == 2 && score.Bonus == 2 && score.Combo == 2,
                "Cross-lane Miss precedes the tail in the same frame, and the tail is scored immediately once");
            Advance(1501);
            laneB.OnKeyPress(1501, score);
            Advance(2000);
            Check(score.TotalJudgements == 3 && score.Bonus == 4 && score.Score == 390237,
                "Three objects complete once, with the expected ordered ScoreV1 total");

            using var brokenLane = new Rulesets.Mania.UI.Column(0, 0, 50, 720, null!, 5);
            var brokenScore = new Rulesets.Mania.Scoring.ManiaScoreProcessor(0, 1, 5, false, new());
            var brokenHold = new LongNote(1000, 1800, 0);
            brokenLane.AddHitObject(brokenHold);
            void AdvanceBroken(double time) => Rulesets.Mania.UI.ManiaPlayfield.AdvanceClassicLogicTo([brokenLane], time, brokenScore);
            brokenLane.OnKeyPress(1000, brokenScore);
            AdvanceBroken(1250);
            brokenLane.OnKeyRelease(1250, brokenScore);
            Check(brokenScore.Combo == 0 && brokenScore.TotalJudgements == 0, "Body release breaks combo without scoring");
            brokenLane.OnKeyPress(1300, brokenScore);
            AdvanceBroken(1510);
            brokenLane.OnKeyRelease(1510, brokenScore);
            Check(brokenScore.Combo == 0, "Releasing a second time also breaks the recovered combo");
            brokenLane.OnKeyPress(1650, brokenScore);
            AdvanceBroken(1800);
            brokenLane.OnKeyRelease(1800, brokenScore);
            Check(brokenScore.TotalJudgements == 1 && brokenHold.TailResult == Rulesets.Mania.Judgements.HitResult.Meh,
                "Regrabbing gives ticks but can never lift the combined judgement above 50");

            var unheld = new LongNote(1000, 1500, 0);
            var classicWindows = new Rulesets.Mania.Judgements.ManiaHitWindows(5);
            unheld.CheckHeadAutoMiss(1200, classicWindows);
            unheld.TryJudgeTail(1500, classicWindows);
            Check(!unheld.TailJudged, "A release without a corresponding hold cannot rescue a missed head");
            unheld.CheckTailAutoMiss(1500 + classicWindows.AutoMissWindow, classicWindows);
            Check(unheld.TailResult == Rulesets.Mania.Judgements.HitResult.Miss, "An unheld tail expires as a single Miss");

            foreach (double rate in new[] { 0.75, 1.0, 1.5 })
            {
                using var autoLane = new Rulesets.Mania.UI.Column(0, 0, 50, 720, null!, 5, speedMultiplier: rate);
                var autoScore = new Rulesets.Mania.Scoring.ManiaScoreProcessor(0, 2, 5, false, new());
                // osu!stable LN body ticks run every 100 ms in chart time (independent of DT/HT rate).
                double end = 1320.0;
                autoLane.AddHitObject(new LongNote(1000, end, 0));
                autoLane.AddHitObject(new LongNote(end, end + 60.0, 0));
                var auto = new Nullscent.Gameplay.ManiaAutoplay(new[]
                {
                    new HoldNote { StartTime = 1000, EndTime = end, Column = 0 },
                    new HoldNote { StartTime = end, EndTime = end + 60.0, Column = 0 }
                }, 4);
                auto.Advance(2000, (_, time, pressed) =>
                {
                    Rulesets.Mania.UI.ManiaPlayfield.AdvanceClassicLogicTo([autoLane], time, autoScore);
                    if (pressed) autoLane.OnKeyPress(time, autoScore);
                    else autoLane.OnKeyRelease(time, autoScore);
                });
                Check(autoScore.Score == 1_000_000 && autoScore.TotalJudgements == 2 && autoScore.MaxCombo == 5,
                    $"ScoreV1 Auto scores adjacent LNs once and counts head + three 100 ms chart-time ticks + next head at rate {rate}");
            }
        }

        private static void TestGameplaySkipRules()
        {
            string tempMap = Path.Combine(Path.GetTempPath(), $"nullscent-breaks-{Guid.NewGuid():N}.osu");
            try
            {
                File.WriteAllText(tempMap,
                    "osu file format v14\n\n[General]\nMode: 3\n\n[Metadata]\nTitle: BreakTest\n\n[Difficulty]\nCircleSize: 4\nOverallDifficulty: 8\n\n[Events]\n//Break Periods\n2,10000,18000\nBreak,25000,25400\n2,30000,36000\n\n[TimingPoints]\n0,500,4,1,0,100,1,0\n\n[HitObjects]\n64,192,8000,1,0,0:0:0:0:\n192,192,9000,1,0,0:0:0:0:\n320,192,19500,1,0,0:0:0:0:\n448,192,28000,1,0,0:0:0:0:\n");

                var map = Beatmap.BeatmapParser.Parse(tempMap);
                Check(map.Breaks.Count == 3, "parses numeric (2,) and named (Break,) [Events] break periods");
                Check(map.Breaks[0].StartTime == 10000 && map.Breaks[0].EndTime == 18000 && map.Breaks[0].HasEffect,
                    "long break has effect");
                Check(!map.Breaks[1].HasEffect, "break shorter than 650ms has no effect");

                double[] starts = { 8000, 9000, 19500, 28000 };

                // 1. Long intro skip (NM 1.0x)
                var introNm = GameplaySkipRules.FindActiveSkip(0, 8000, map.Breaks, starts, 500, 1.0);
                Check(introNm.HasValue && !introNm.Value.IsBreak && introNm.Value.TargetTime == 6000,
                    "long intro skips to 2s before first note on NM");

                // 2. Long intro skip under DT (1.5x -> 3000ms map time = 2s real time)
                var introDt = GameplaySkipRules.FindActiveSkip(0, 8000, map.Breaks, starts, 500, 1.5);
                Check(introDt.HasValue && !introDt.Value.IsBreak && introDt.Value.TargetTime == 5000,
                    "long intro under DT preserves 2s real-time lead buffer");

                // 3. Short intro (first note at 1500ms) is not skippable
                var shortIntro = GameplaySkipRules.FindActiveSkip(0, 1500, map.Breaks, new[] { 1500d }, 500, 1.0);
                Check(!shortIntro.HasValue, "short intro cannot be skipped");

                // 4. Mid-map break skip
                var midBreak = GameplaySkipRules.FindActiveSkip(10500, 8000, map.Breaks, starts, 500, 1.0);
                Check(midBreak.HasValue && midBreak.Value.IsBreak && midBreak.Value.TargetTime == 17500,
                    "long mid-map break skips safely before next note and break end");

                // 5. Short break (<650ms) is not skippable
                var shortBreak = GameplaySkipRules.FindActiveSkip(25100, 8000, map.Breaks, starts, 500, 1.0);
                Check(!shortBreak.HasValue, "break shorter than 650ms is not skippable");

                // 6. Break after last note is not skippable (never skip past end of map)
                var endBreak = GameplaySkipRules.FindActiveSkip(31000, 8000, map.Breaks, starts, 500, 1.0);
                Check(!endBreak.HasValue, "break after last note cannot be skipped");

                // 7. End-of-map completion triggers by mapped duration, not trailing audio length
                Check(!GameplayCompletionRules.ShouldComplete(3, 4, 60000, 60000, false),
                    "does not complete while unjudged objects remain");
                Check(!GameplayCompletionRules.ShouldComplete(4, 4, 59500, 60000, false),
                    "waits until last object end time even if judged early");
                Check(GameplayCompletionRules.ShouldComplete(4, 4, 60000, 60000, false),
                    "completes immediately at last object end time without waiting for trailing audio");
                Check(GameplayCompletionRules.ComputeOutroFade(500) == 0.0 &&
                      Math.Abs(GameplayCompletionRules.ComputeOutroFade(GameplayCompletionRules.GraceDelayMs + GameplayCompletionRules.FadeOutDurationMs * 0.5) - 0.5) < 0.001 &&
                      GameplayCompletionRules.ComputeOutroFade(GameplayCompletionRules.TotalOutroMs) == 1.0,
                    "outro keeps grace period then smoothsteps to full fade");
            }
            finally
            {
                if (File.Exists(tempMap)) File.Delete(tempMap);
            }
        }

        private sealed class FakeAudioClockSource : IAudioClockSource
        {
            public double CurrentPositionMs { get; set; }
            public double LengthMs { get; set; } = 60000;
            public double RateMultiplier { get; set; } = 1.0;
            public bool IsPlaying { get; set; } = true;
            public void Play() => IsPlaying = true;
            public void Pause() => IsPlaying = false;
            public void Seek(double positionMs) => CurrentPositionMs = positionMs;
            public void Update() { }
        }

        private static void TestGameplayClockInterpolation()
        {
            long ticks = 0;
            long MsToTicks(double ms) => (long)Math.Round(ms * System.Diagnostics.Stopwatch.Frequency / 1000.0);

            var audio = new FakeAudioClockSource { CurrentPositionMs = 1000.0, RateMultiplier = 1.5 };
            var clock = new GameplayClock(audio, 0.0, () => ticks);
            clock.Start();
            clock.Seek(1000.0);
            clock.Update(0); // consume seek anchor at 1000 ms

            // Simulate 10 ms real time under DT (1.5x -> +15 ms map time), while BASS buffer hasn't stepped yet
            ticks += MsToTicks(10.0);
            clock.Update(10.0);
            Check(clock.CurrentTime > 1008.0 && clock.CurrentTime < 1016.0,
                "clock smoothly interpolates forward between BASS buffer updates");
            Check(Math.Abs(clock.RealTimeMs - 10.0) < 0.01,
                "RealTimeMs tracks elapsed real time independently of DT rate");
            Check(Math.Abs(clock.ToRealTimeDelta(150.0) - 100.0) < 0.001 &&
                  Math.Abs(clock.ToMapTimeDelta(100.0) - 150.0) < 0.001,
                "explicit RealTime/MapTime conversion helpers respect DT rate");

            // Mid-frame Stopwatch projection: an event at +5 ms real time maps cleanly inside [PreviousMapTimeMs, CurrentTime]
            double midTime = clock.MapStopwatchTicksToMapTime(MsToTicks(5.0));
            Check(midTime >= clock.PreviousMapTimeMs && midTime <= clock.CurrentTime,
                "mid-frame Stopwatch timestamp projects inside current frame slice");

            // Large audio jump (> 15 ms drift) resyncs directly
            audio.CurrentPositionMs = 1200.0;
            ticks += MsToTicks(10.0);
            clock.Update(10.0);
            Check(Math.Abs(clock.CurrentTime - 1200.0) < 0.001,
                "large drift beyond 15 ms resyncs directly to audio source");

            // 3-minute stability check with quantized 20 ms BASS steps across NM, DT, HT
            foreach (double rate in new[] { 1.0, 1.5, 0.75 })
            {
                long simTicks = 0;
                var simAudio = new FakeAudioClockSource { CurrentPositionMs = 0.0, LengthMs = 300000.0, RateMultiplier = rate };
                var simClock = new GameplayClock(simAudio, 0.0, () => simTicks);
                simClock.Start();
                simClock.Update(0); // starts audio at 0

                double prevMap = 0.0;
                double maxErr = 0.0;
                const double frameRealMs = 1000.0 / 60.0;
                const int totalFrames = 10800; // 3 full minutes at 60 FPS
                for (int f = 1; f <= totalFrames; f++)
                {
                    double trueRealMs = f * frameRealMs;
                    double trueMapMs = trueRealMs * rate;
                    // Quantize BASS position to realistic 20 ms audio buffer steps
                    simAudio.CurrentPositionMs = Math.Floor(trueMapMs / 20.0) * 20.0;
                    simTicks = MsToTicks(trueRealMs);
                    simClock.Update(frameRealMs);

                    Check(simClock.CurrentTime >= prevMap, $"clock remains monotonic over 3 minutes at {rate}x");
                    prevMap = simClock.CurrentTime;
                    double err = Math.Abs(simClock.CurrentTime - trueMapMs);
                    if (err > maxErr) maxErr = err;
                }
                // Quantized BASS lags true audio by up to 20 ms (average 10 ms), so interpolated clock stays bounded without runaway drift
                Check(maxErr < 15.0, $"3-minute quantized BASS error stays bounded ({maxErr:F2} ms at {rate}x)");
            }
        }

        private static void TestRawKeyboardInputAndFrameStall()
        {
            long ticks = 0;
            long MsToTicks(double ms) => (long)Math.Round(ms * System.Diagnostics.Stopwatch.Frequency / 1000.0);

            var audio = new FakeAudioClockSource { CurrentPositionMs = 1000.0, RateMultiplier = 1.0 };
            var clock = new GameplayClock(audio, 0.0, () => ticks);
            clock.Start();
            clock.Seek(1000.0);
            clock.Update(0); // Frame 1 at 1000 ms

            var raw = RawKeyboardInput.CreateForTesting();

            // Simulate a 40 ms frame stall (1000 ms -> 1040 ms) with fast press+release completely inside the stall
            raw.InjectEvent(Microsoft.Xna.Framework.Input.Keys.D, true, MsToTicks(5.0));    // 1005 ms
            raw.InjectEvent(Microsoft.Xna.Framework.Input.Keys.D, false, MsToTicks(12.0));  // 1012 ms (would be lost with polling)
            raw.InjectEvent(Microsoft.Xna.Framework.Input.Keys.F, true, MsToTicks(20.0));   // 1020 ms
            raw.InjectEvent(Microsoft.Xna.Framework.Input.Keys.F, true, MsToTicks(25.0));   // OS repeat -> ignored
            raw.InjectEvent(Microsoft.Xna.Framework.Input.Keys.J, true, MsToTicks(30.0));   // 1030 ms

            // Frame 2 arrives after 40 ms stall; also inject an event occurring AFTER frame 2's clock snapshot (42 ms)
            raw.InjectEvent(Microsoft.Xna.Framework.Input.Keys.K, true, MsToTicks(42.0));   // belongs to Frame 3!

            ticks = MsToTicks(40.0);
            audio.CurrentPositionMs = 1040.0;
            clock.Update(40.0);

            var drained = new List<RawKeyEvent>();
            raw.DrainUpTo(clock.LastUpdateTicks, drained);
            Check(drained.Count == 4, "DrainUpTo watermark drains exactly the 4 events <= frame 2 snapshot and leaves frame 3 event queued");

            double t0 = clock.MapStopwatchTicksToMapTime(drained[0].StopwatchTicks);
            double t1 = clock.MapStopwatchTicksToMapTime(drained[1].StopwatchTicks);
            double t2 = clock.MapStopwatchTicksToMapTime(drained[2].StopwatchTicks);
            double t3 = clock.MapStopwatchTicksToMapTime(drained[3].StopwatchTicks);

            Check(Math.Abs(t0 - 1005.0) < 0.05 && drained[0].Pressed, "press at 1005 ms preserves individual timestamp");
            Check(Math.Abs(t1 - 1012.0) < 0.05 && !drained[1].Pressed, "release at 1012 ms inside stall is not lost");
            Check(Math.Abs(t2 - 1020.0) < 0.05 && Math.Abs(t3 - 1030.0) < 0.05,
                "multiple keys during stall retain distinct chronological timestamps instead of collapsing to 1040 ms");

            // Frame 3 arrives at 1056 ms and drains the 1042 ms event cleanly inside [1040, 1056]
            ticks = MsToTicks(56.0);
            audio.CurrentPositionMs = 1056.0;
            clock.Update(16.0);
            var drainedFrame3 = new List<RawKeyEvent>();
            raw.DrainUpTo(clock.LastUpdateTicks, drainedFrame3);
            Check(drainedFrame3.Count == 1 && Math.Abs(clock.MapStopwatchTicksToMapTime(drainedFrame3[0].StopwatchTicks) - 1042.0) < 0.05,
                "post-watermark event is cleanly delivered in the next frame at its exact timestamp");

            // Skin VRAM budget accounting check
            Check(Skin.SkinAssetResolver.CanAllocateWithinBudget(0, 1024, 1024, Skin.SkinAssetResolver.DefaultMaxVramBytes, out long texBytes)
                  && texBytes == 4L * 1024 * 1024,
                "1024x1024 RGBA texture accounts for 4 MiB within default 256 MiB budget");
            Check(!Skin.SkinAssetResolver.CanAllocateWithinBudget(
                      Skin.SkinAssetResolver.DefaultMaxVramBytes - 1024, 1024, 1024,
                      Skin.SkinAssetResolver.DefaultMaxVramBytes, out _),
                "skin texture upload exceeding global VRAM budget is rejected cleanly");
        }

        private static void TestPerformanceMonitor()
        {
            var menu = new MenuFrameSummary();
            menu.Add(new FrameSample(4, 1, 1, 2, false, false), false, 0);
            menu.Add(new FrameSample(27, 1, 25, 1, true, true), false, 0);
            menu.Add(new FrameSample(34, 1, 1, 32, false, true), true, 0);
            Check(menu.Frames == 3 && menu.Above16 == 2 && menu.Above33 == 1 && menu.WithGc == 1 &&
                menu.WithBackgroundWork == 1 && menu.Worst.PresentMs == 32, "menu frame attribution");
            var mon = new PerformanceMonitor(windowSize: 100);

            // 99 steady 4.0 ms frames (250 FPS): Update=0.8ms, Draw=2.2ms, Present=1.0ms
            for (int i = 0; i < 99; i++)
                mon.CommitFrame(4.0, 0.8, 2.2, 1.0, 0, 0, 0, 240.0);

            var steady = mon.ComputeSnapshot(240.0);
            Check(steady.SampleCount == 99 && Math.Abs(steady.AverageFrameTimeMs - 4.0) < 0.001 &&
                  Math.Abs(steady.OnePercentLowFps - 250.0) < 0.01 &&
                  steady.JitterStdDevMs < 0.0001 && steady.SpikeCount == 0,
                "steady frames report exact 4ms avg, 250 1% low, zero jitter and zero spikes");
            Check(Math.Abs(steady.AvgUpdateMs - 0.8) < 0.001 &&
                  Math.Abs(steady.AvgDrawMs - 2.2) < 0.001 &&
                  Math.Abs(steady.AvgPresentMs - 1.0) < 0.001,
                "Update/Draw/Present stage timings are tracked independently");

            // Inject a 35 ms stutter spike accompanied by a Gen2 GC pause
            mon.CommitFrame(35.0, 1.0, 3.0, 31.0, 1, 0, 1, 240.0);
            var spiked = mon.ComputeSnapshot(240.0);
            Check(Math.Abs(spiked.DisplayedFrameTimeMs - 35.0) < 0.01 &&
                  Math.Abs(spiked.DisplayedFps - (1000.0 / 35.0)) < 0.1,
                "stutter spike bypasses damping immediately (osu!lazer spike behavior)");
            Check(spiked.SpikeCount == 1 && spiked.LastSpikeHadGc && spiked.WindowGcGen2 == 1 && spiked.HighlightActive,
                "spike count, GC correlation, and highlight flag detect the 35ms GC stutter");
            Check(Math.Abs(spiked.MaxFrameTimeMs - 35.0) < 0.001 && spiked.JitterStdDevMs > 2.5,
                "max frametime and jitter StdDev reflect the stutter spike");

            // Suspended/debugger pause (> 10s) must be ignored
            mon.CommitFrame(15000.0, 0, 0, 0, 0, 0, 0, 240.0);
            var afterSuspend = mon.ComputeSnapshot(240.0);
            Check(Math.Abs(afterSuspend.MaxFrameTimeMs - 35.0) < 0.001,
                "suspended pauses > 10s are ignored without corrupting metrics");

            // Ring wrap-around preserves chronological order
            mon.CommitFrame(5.0, 1.0, 2.0, 2.0, 0, 0, 0, 240.0);
            Check(Math.Abs(mon.GetChronologicalSample(mon.SampleCount - 1).FrameMs - 5.0) < 0.001 &&
                  Math.Abs(mon.GetChronologicalSample(mon.SampleCount - 2).FrameMs - 35.0) < 0.001,
                "ring buffer wrap-around preserves chronological sample ordering");
        }

        private static void TestSongSelectMediaScheduling()
        {
            // 1. Rapid arrow-key spamming: 30 song switches every 16 ms (480 ms total) must trigger 0 intermediate loads
            var debounce = new SelectionDebounce<string>();
            int intermediateLoads = 0;
            for (int i = 0; i < 30; i++)
            {
                debounce.Schedule($"song-{i}", 75.0);
                if (debounce.TryTakeDue(16.0, out _, out _))
                    intermediateLoads++;
            }
            Check(intermediateLoads == 0, "rapid song navigation triggers zero intermediate media loads");

            // Settling for 60 ms (total 76 ms after last switch) dispatches exactly the final song
            Check(debounce.TryTakeDue(60.0, out string settledSong, out int settledGen) && settledSong == "song-29",
                "debounced media load dispatches final selected song once user settles");
            Check(!debounce.TryTakeDue(100.0, out _, out _),
                "settled debounce does not fire twice");

            // Cancellation invalidates generation so stale async completions are discarded
            int cancelledGen = debounce.Cancel();
            Check(cancelledGen > settledGen, "cancel bumps generation to discard stale in-flight decode results");

            // 2. Bounded LRU cache enforces capacity, promotes MRU, supports negative-cache null, and invokes onEvict
            var evicted = new List<string>();
            var lru = new BoundedLruCache<string, string?>(capacity: 3, StringComparer.OrdinalIgnoreCase, onEvict: v =>
            {
                if (v != null) evicted.Add(v);
            });
            lru.Put("dirA", "texA");
            lru.Put("dirB", null); // negative cache for imageless map
            lru.Put("dirC", "texC");
            Check(lru.TryGet("DIRA", out string? hitA) && hitA == "texA", "LRU lookup is case-insensitive and promotes dirA");
            Check(lru.TryGet("dirB", out string? hitB) && hitB == null, "LRU caches null entries for imageless folders");
            lru.Put("dirD", "texD"); // dirC is now LRU -> evicted
            Check(lru.Count == 3 && evicted.SequenceEqual(new[] { "texC" }), "LRU evicts least-recently-used texture");
            lru.Clear();
            Check(lru.Count == 0 && evicted.Contains("texA") && evicted.Contains("texD"), "LRU clear disposes all remaining textures");

            // 3. LocalScoreManager in-memory cache invalidates when scores.json changes externally
            string directory = Path.Combine(Path.GetTempPath(), $"nullscent-scorecache-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "scores.json");
                var store = new LocalScoreManager.Store(path);
                File.WriteAllText(path, """{"h1":[{"Score":500}]}""");
                Check(store.GetScores("m.osu", "h1").Single().Score == 500, "score cache initial read");
                Check(store.GetScores("m.osu", "h1").Single().Score == 500, "score cache hit returns same score");
                File.WriteAllText(path, """{"h1":[{"Score":950000}]}""");
                Check(store.GetScores("m.osu", "h1").Single().Score == 950000, "score cache invalidates on external file change");
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        private static void TestDisplayModeController()
        {
            var startup = new DisplayModeController();
            Check(startup.PrepareStartup(1280, 720, WindowDisplayMode.Windowed) == WindowDisplayMode.Windowed &&
                !startup.HasPending, "windowed startup has no deferred reset");
            var safe = startup.PrepareStartup(1920, 1080, WindowDisplayMode.ExclusiveFullscreen);
            Check(safe == WindowDisplayMode.Borderless &&
                !startup.TryBeginNextTransition(false, false, 1920, 1080, safe, 1, out _) &&
                startup.TryBeginNextTransition(true, false, 1920, 1080, safe, 2, out var first) &&
                first.Mode == WindowDisplayMode.ExclusiveFullscreen, "defer exclusive startup until active");
            var ctrl = new DisplayModeController();

            // 1. Rapid requests coalesce into the latest request (no redundant intermediate resets)
            ctrl.Request(1280, 720, WindowDisplayMode.Borderless);
            ctrl.Request(1920, 1080, WindowDisplayMode.ExclusiveFullscreen);

            // 2. ExclusiveFullscreen is held back while window is inactive or minimized (prevents DXGI_ERROR_NOT_CURRENTLY_AVAILABLE)
            Check(!ctrl.TryBeginNextTransition(windowActive: false, isMinimized: false, 1280, 720, WindowDisplayMode.Windowed, 1.0, out _),
                "ExclusiveFullscreen must wait while window is inactive");
            Check(!ctrl.TryBeginNextTransition(windowActive: true, isMinimized: true, 1280, 720, WindowDisplayMode.Windowed, 1.0, out _),
                "display transitions must wait while window is minimized");

            // Once active and non-minimized, the coalesced request begins cleanly
            Check(ctrl.TryBeginNextTransition(windowActive: true, isMinimized: false, 1280, 720, WindowDisplayMode.Windowed, 1.0, out var req) &&
                  req.Width == 1920 && req.Height == 1080 && req.Mode == WindowDisplayMode.ExclusiveFullscreen,
                "coalesced ExclusiveFullscreen transition executes when window is active");

            // 3. Re-entrancy guard blocks overlapping transitions while one is in progress
            ctrl.Request(1280, 720, WindowDisplayMode.Windowed);
            Check(!ctrl.TryBeginNextTransition(true, false, 1920, 1080, WindowDisplayMode.ExclusiveFullscreen, 1.01, out _),
                "re-entrant transition blocked while transition is active");
            ctrl.EndTransition(1.02, succeeded: true, wasRecovery: false);

            // 4. Cooldown prevents back-to-back resets inside MinTransitionIntervalSeconds
            Check(!ctrl.TryBeginNextTransition(true, false, 1920, 1080, WindowDisplayMode.ExclusiveFullscreen, 1.05, out _),
                "cooldown blocks rapid back-to-back user transition");
            Check(ctrl.TryBeginNextTransition(true, false, 1920, 1080, WindowDisplayMode.ExclusiveFullscreen, 1.25, out req) &&
                  req.Mode == WindowDisplayMode.Windowed,
                "transition proceeds cleanly once cooldown elapses");
            ctrl.EndTransition(1.26, succeeded: true, wasRecovery: false);

            // 5. No-op request matching current state is discarded
            ctrl.Request(1280, 720, WindowDisplayMode.Windowed);
            Check(!ctrl.TryBeginNextTransition(true, false, 1280, 720, WindowDisplayMode.Windowed, 2.0, out _) && !ctrl.HasPending,
                "redundant no-op transition is discarded");

            // 6. Bounded DXGI recovery fallback chain: ExclusiveFullscreen -> Borderless -> Windowed -> stop (no infinite retries)
            Check(ctrl.TryRequestRecovery(1920, 1080, WindowDisplayMode.ExclusiveFullscreen, out var fb1) && fb1 == WindowDisplayMode.Borderless,
                "first DXGI recovery degrades ExclusiveFullscreen to Borderless");
            Check(ctrl.TryBeginNextTransition(windowActive: false, isMinimized: false, 1920, 1080, WindowDisplayMode.ExclusiveFullscreen, 2.01, out var rec1) &&
                  rec1.IsRecovery && rec1.Mode == WindowDisplayMode.Borderless,
                "Borderless recovery can run immediately without waiting for cooldown or focus");
            ctrl.EndTransition(2.02, succeeded: false, wasRecovery: true);

            Check(ctrl.TryRequestRecovery(1920, 1080, WindowDisplayMode.Borderless, out var fb2) && fb2 == WindowDisplayMode.Windowed,
                "second DXGI recovery degrades Borderless to Windowed");
            Check(!ctrl.TryRequestRecovery(1920, 1080, WindowDisplayMode.ExclusiveFullscreen, out _),
                "recovery budget caps consecutive retries to prevent infinite loops");

            // 7. Exception classifier identifies DXGI_ERROR_NOT_CURRENTLY_AVAILABLE without catching unrelated exceptions
            var dxgiEx = new System.Runtime.InteropServices.COMException("DXGI_ERROR_NOT_CURRENTLY_AVAILABLE", DisplayModeController.DxgiErrorNotCurrentlyAvailable);
            Check(DisplayModeController.IsRecoverableDxgiTransitionException(dxgiEx),
                "classifies DXGI_ERROR_NOT_CURRENTLY_AVAILABLE (0x887A0022) as recoverable");
            Check(!DisplayModeController.IsRecoverableDxgiTransitionException(new InvalidOperationException("unrelated")),
                "does not classify unrelated exceptions as recoverable DXGI errors");

            // 8. E_ACCESSDENIED (0x80070005) from SharpDX is recoverable, but unrelated file UnauthorizedAccessException is NOT
            var sharpAccessDenied = new SharpDX.SharpDXException(new SharpDX.Result(DisplayModeController.HResultAccessDenied));
            Check(DisplayModeController.IsRecoverableDxgiTransitionException(sharpAccessDenied),
                "classifies SharpDX E_ACCESSDENIED (0x80070005) as recoverable");
            Check(!DisplayModeController.IsRecoverableDxgiTransitionException(new UnauthorizedAccessException("disk file denied")),
                "does not misclassify unrelated file UnauthorizedAccessException as recoverable DXGI transition");

            // 9. ValidateActualDxgiState distinguishes Windowed vs Borderless vs ExclusiveFullscreen and validates dimensions
            Check(!DisplayModeController.ValidateActualDxgiState(
                    WindowDisplayMode.Windowed, hasSwapChain: false, actualIsWindowed: true, 1280, 720, out _),
                "ValidateActualDxgiState rejects missing SwapChain");
            Check(!DisplayModeController.ValidateActualDxgiState(
                    WindowDisplayMode.Borderless, hasSwapChain: true, actualIsWindowed: true, 1920, 1080,
                    expectedWidth: 0, expectedHeight: 0, actualIsFullScreenFlag: false, isBorderlessWindow: false, out _),
                "ValidateActualDxgiState rejects Borderless when window is still framed/not fullscreen");
            Check(DisplayModeController.ValidateActualDxgiState(
                    WindowDisplayMode.Borderless, hasSwapChain: true, actualIsWindowed: true, 1920, 1080,
                    expectedWidth: 0, expectedHeight: 0, actualIsFullScreenFlag: true, isBorderlessWindow: true, out _),
                "ValidateActualDxgiState accepts valid Borderless state");
            Check(!DisplayModeController.ValidateActualDxgiState(
                    WindowDisplayMode.Windowed, hasSwapChain: true, actualIsWindowed: true, 1280, 720,
                    expectedWidth: 0, expectedHeight: 0, actualIsFullScreenFlag: true, isBorderlessWindow: true, out _),
                "ValidateActualDxgiState rejects Windowed when GraphicsDeviceManager is still IsFullScreen=true");
            Check(!DisplayModeController.ValidateActualDxgiState(
                    WindowDisplayMode.ExclusiveFullscreen, hasSwapChain: true, actualIsWindowed: false, 1920, 1080,
                    expectedWidth: 1280, expectedHeight: 720, actualIsFullScreenFlag: true, isBorderlessWindow: true, out _),
                "ValidateActualDxgiState rejects ExclusiveFullscreen dimension mismatch");
            Check(DisplayModeController.ValidateActualDxgiState(
                    WindowDisplayMode.ExclusiveFullscreen, hasSwapChain: true, actualIsWindowed: false, 1280, 720,
                    expectedWidth: 1280, expectedHeight: 720, actualIsFullScreenFlag: true, isBorderlessWindow: true, out _),
                "ValidateActualDxgiState accepts matching ExclusiveFullscreen state");

            // 10. Focus-loss/minimization during FadeOut defers in-flight transition cleanly without clobbering newer user intent
            var deferCtrl = new DisplayModeController();
            deferCtrl.Request(1280, 720, WindowDisplayMode.ExclusiveFullscreen);
            Check(deferCtrl.TryBeginNextTransition(true, false, 1280, 720, WindowDisplayMode.Windowed, 10.0, out var stagedExcl),
                "begins staged ExclusiveFullscreen transition");
            deferCtrl.DeferInFlightTransition(stagedExcl);
            Check(!deferCtrl.IsTransitioning && deferCtrl.HasPending,
                "DeferInFlightTransition releases active lock and re-queues staged request");
            Check(!deferCtrl.TryBeginNextTransition(windowActive: false, isMinimized: false, 1280, 720, WindowDisplayMode.Windowed, 10.2, out _),
                "re-queued ExclusiveFullscreen waits while unfocused");
            Check(deferCtrl.TryBeginNextTransition(windowActive: true, isMinimized: false, 1280, 720, WindowDisplayMode.Windowed, 10.2, out var resumedExcl) &&
                  resumedExcl.Mode == WindowDisplayMode.ExclusiveFullscreen,
                "re-queued ExclusiveFullscreen resumes once focus returns");

            // If a newer user request arrives during FadeOut, DeferInFlightTransition AND TryRequestRecovery preserve the newer user request
            deferCtrl.Request(1360, 768, WindowDisplayMode.Windowed);
            deferCtrl.DeferInFlightTransition(resumedExcl);
            Check(deferCtrl.TryBeginNextTransition(true, false, 1280, 720, WindowDisplayMode.Borderless, 10.5, out var newerReq) &&
                  newerReq.Width == 1360 && newerReq.Mode == WindowDisplayMode.Windowed,
                "DeferInFlightTransition preserves newer user request instead of overwriting it");
            deferCtrl.Request(1600, 900, WindowDisplayMode.Borderless);
            Check(!deferCtrl.TryRequestRecovery(1280, 720, WindowDisplayMode.ExclusiveFullscreen, out _),
                "TryRequestRecovery does not overwrite a newer pending user request");
            deferCtrl.EndTransition(10.6, succeeded: false, wasRecovery: false);
            Check(deferCtrl.TryBeginNextTransition(true, false, 1280, 720, WindowDisplayMode.Windowed, 11.0, out var preservedUser) &&
                  preservedUser.Width == 1600 && preservedUser.Mode == WindowDisplayMode.Borderless,
                "preserved newer user request executes cleanly after failed prior transition");

            // 11. DxgiFlipPresentation classification and session configuration sanity
            Check(DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiStatusOccluded) == DxgiPresentResult.Presented,
                "DXGI_STATUS_OCCLUDED classified as benign Presented");
            Check(DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorDeviceRemoved) == DxgiPresentResult.DeviceLost &&
                  DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorDeviceReset) == DxgiPresentResult.DeviceLost,
                "DeviceRemoved/DeviceReset classified as DeviceLost");
            Check(DxgiFlipPresentation.ClassifyPresentHResult(DisplayModeController.DxgiErrorInvalidCall) == DxgiPresentResult.FallbackToMonoGame,
                "DXGI_ERROR_INVALID_CALL classified as recoverable FallbackToMonoGame");
            using (var flip = new DxgiFlipPresentation())
            {
                flip.ConfigureForSession(PresentationBackend.FlipModel);
                Check(flip.IsExperimentalExclusiveEnabled && !flip.IsDisabledForSession && !flip.IsDeclinedByHardware,
                    "ConfigureForSession(FlipModel) enables exclusive flip and clears decline flags");
                flip.ConfigureForSession(PresentationBackend.LegacyDxgi);
                Check(flip.IsDisabledForSession && !flip.IsExperimentalExclusiveEnabled,
                    "ConfigureForSession(LegacyDxgi) disables flip for session");
            }
        }

        private static void TestKeyOverlayTracker()
        {
            // 1. Visibilidad según origen (Player / Replay / Autoplay)
            Check(!Rulesets.Mania.UI.KeyOverlayTracker.ShouldRender(KeyOverlayVisibility.Off, Rulesets.Mania.UI.KeyOverlayInputSource.Player) &&
                  !Rulesets.Mania.UI.KeyOverlayTracker.ShouldRender(KeyOverlayVisibility.Off, Rulesets.Mania.UI.KeyOverlayInputSource.Replay),
                "KeyOverlay Off disables rendering for all sources");
            Check(!Rulesets.Mania.UI.KeyOverlayTracker.ShouldRender(KeyOverlayVisibility.ReplaysOnly, Rulesets.Mania.UI.KeyOverlayInputSource.Player) &&
                  Rulesets.Mania.UI.KeyOverlayTracker.ShouldRender(KeyOverlayVisibility.ReplaysOnly, Rulesets.Mania.UI.KeyOverlayInputSource.Replay) &&
                  Rulesets.Mania.UI.KeyOverlayTracker.ShouldRender(KeyOverlayVisibility.ReplaysOnly, Rulesets.Mania.UI.KeyOverlayInputSource.Autoplay),
                "KeyOverlay ReplaysOnly renders only for Replay and Autoplay");
            Check(Rulesets.Mania.UI.KeyOverlayTracker.ShouldRender(KeyOverlayVisibility.Always, Rulesets.Mania.UI.KeyOverlayInputSource.Player),
                "KeyOverlay Always renders for Player");

            // 2. Compatibilidad 4K, 7K y 10K + chords + jacks + protección contra duplicados
            Span<Rulesets.Mania.UI.KeyOverlayNormalizedSpan> spans = stackalloc Rulesets.Mania.UI.KeyOverlayNormalizedSpan[16];
            foreach (int keyCount in new[] { 4, 7, 10 })
            {
                var tracker = new Rulesets.Mania.UI.KeyOverlayTracker(keyCount, null, Rulesets.Mania.UI.KeyOverlayInputSource.Player);
                Check(tracker.KeyCount == keyCount, $"KeyOverlay initializes cleanly for {keyCount}K");

                // Chord simultáneo en todas las columnas a t=1000ms
                for (int c = 0; c < keyCount; c++)
                    tracker.OnKeyPress(c, 1000.0);
                // Repetición duplicada (p. ej. repeat del SO) debe ignorarse
                tracker.OnKeyPress(0, 1010.0);
                Check(tracker.GetColumnPressCount(0) == 1 && tracker.CurrentKps == keyCount && tracker.PeakKps == keyCount,
                    $"{keyCount}K chord counts exact presses and ignores duplicate press without release");

                // Mantener columna 0 (LN) y soltar resto a t=1050ms
                for (int c = 1; c < keyCount; c++)
                    tracker.OnKeyRelease(c, 1050.0);
                Check(tracker.IsColumnPressed(0) && !tracker.IsColumnPressed(keyCount - 1),
                    $"{keyCount}K tracks held LN independently of released taps");

                // Jack rápido en columna 1 (5 pulsaciones en 400ms)
                for (int j = 0; j < 5; j++)
                {
                    double t = 1100.0 + j * 80.0;
                    tracker.OnKeyPress(1, t);
                    tracker.OnKeyRelease(1, t + 30.0);
                }
                tracker.Update(1500.0);
                Check(tracker.GetColumnPressCount(1) == 6 && tracker.CurrentKps == keyCount + 5 && tracker.PeakKps == keyCount + 5,
                    $"{keyCount}K rapid jack updates KPS sliding window and peak accurately");

                // Verificar spans visibles proyectados a [0, 1] sin asignaciones
                int n0 = tracker.CopyVisibleSpans(0, 1500.0, 600.0, spans);
                Check(n0 == 1 && spans[0].IsActive && spans[0].Bottom01 == 0f && spans[0].Top01 > 0.8f,
                    $"{keyCount}K held LN produces active span anchored at bottom");

                // Pausa / pérdida de foco cierra la LN retenida limpiamente
                tracker.OnPauseOrFocusLost(1550.0);
                Check(!tracker.IsColumnPressed(0), $"{keyCount}K pause/focus-loss releases held keys");

                // Ventana KPS decae tras >1000ms sin nuevas pulsaciones, conservando PeakKps
                tracker.Update(2600.0);
                Check(tracker.CurrentKps == 0 && tracker.PeakKps == keyCount + 5,
                    $"{keyCount}K sliding KPS decays to 0 while preserving PeakKps");

                // Discontinuidad temporal (seek/bucle) limpia spans y KPS sin borrar contadores totales
                tracker.OnKeyPress(0, 2700.0);
                tracker.OnTimeDiscontinuity(500.0);
                Check(!tracker.IsColumnPressed(0) && tracker.CurrentKps == 0 && tracker.GetColumnPressCount(0) == 2,
                    $"{keyCount}K time discontinuity clears active spans/KPS and preserves totals");
            }

            // 3. Validación de GameSettings para KeyOverlay y HUD modular (Fases 1B–1F)
            var s = new GameSettings
            {
                KeyOverlayScale = float.NaN,
                KeyOverlayVisibility = (KeyOverlayVisibility)99,
                MapProgressScale = float.PositiveInfinity,
                MapProgressOpacity = 0.01f
            };
            s.Validate();
            Check(s.KeyOverlayScale == 1.0f && s.KeyOverlayVisibility == KeyOverlayVisibility.ReplaysOnly &&
                  s.MapProgressScale == 1.0f && s.MapProgressOpacity == 0.2f,
                "GameSettings.Validate clamps invalid KeyOverlay and MapProgress values");

            // 4. Fase 1B: saturación de buffers circulares (64 spans/col, 512 KPS) + 0 asignaciones en hot path
            var stressTracker = new Rulesets.Mania.UI.KeyOverlayTracker(4, null, Rulesets.Mania.UI.KeyOverlayInputSource.Player);
            for (int i = 0; i < 600; i++)
            {
                double t = 1000.0 + i * 1.5; // 600 pulsaciones en 900ms -> satura SpanCapacity (64) y KpsBuffer (512)
                stressTracker.OnKeyPress(0, t);
                stressTracker.OnKeyRelease(0, t + 0.5);
            }
            stressTracker.Update(1900.0);
            Check(stressTracker.GetColumnPressCount(0) == 600 &&
                  stressTracker.CurrentKps == Rulesets.Mania.UI.KeyOverlayTracker.KpsBufferCapacity &&
                  stressTracker.KpsWindowSaturated,
                "KeyOverlay ring buffers saturate safely, signal saturation, and preserve exact total press count");

            // Calentar textos cacheados y verificar 0 bytes asignados al leer spans y textos en estado estable
            _ = stressTracker.GetKpsText();
            _ = stressTracker.GetPeakKpsText();
            _ = stressTracker.GetColumnCountText(0);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            int visCount = stressTracker.CopyVisibleSpans(0, 1900.0, 600.0, spans);
            _ = stressTracker.GetKpsText();
            _ = stressTracker.GetPeakKpsText();
            _ = stressTracker.GetColumnCountText(0);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Check(visCount > 0 && allocAfter == allocBefore,
                $"KeyOverlay steady-state CopyVisibleSpans and cached labels allocate 0 bytes (got {allocAfter - allocBefore}B)");

            // 5. Fase 1C: HudWidgetLayoutConfig anclajes y acotamiento 4:3 (800x600) y 16:9 (1920x1080)
            var layoutCfg = new Rulesets.Mania.UI.HudWidgetLayoutConfig
            {
                WidgetId = "test-widget",
                Anchor = Rulesets.Mania.UI.HudAnchor.BottomRight,
                OffsetX = -20,
                OffsetY = -20,
                VisibilityScope = Rulesets.Mania.UI.HudVisibilityScope.Replay | Rulesets.Mania.UI.HudVisibilityScope.Autoplay
            };
            Check(!layoutCfg.MatchesSource(Rulesets.Mania.UI.KeyOverlayInputSource.Player) &&
                  layoutCfg.MatchesSource(Rulesets.Mania.UI.KeyOverlayInputSource.Replay),
                "HudWidgetLayoutConfig respects independent Gameplay/Replay/Autoplay visibility scopes");
            var pos43 = layoutCfg.ResolvePosition(800, 600, 200, 80);
            var pos169 = layoutCfg.ResolvePosition(1920, 1080, 200, 80);
            Check(pos43.X >= 8 && pos43.X + 200 <= 792 && pos43.Y >= 8 && pos43.Y + 80 <= 592 &&
                  pos169.X > pos43.X && pos169.Y > pos43.Y,
                "HudWidgetLayoutConfig adapts anchored coordinates safely across 800x600 and 1920x1080");

            // 6. Fase 1D: MapProgressCalculator (lead-in, rate 1.5x DT, contenido jugable y outro)
            var leadIn = Rulesets.Mania.UI.MapProgressCalculator.Compute(500, 2000, 62000, 65000, 1.5, useRealTime: true);
            Check(leadIn.IsLeadIn && leadIn.PlayableFraction == 0.0 && Math.Abs(leadIn.TotalMs - (62000.0 / 1.5)) < 1.0,
                "MapProgressCalculator distinguishes lead-in and scales total duration by playback rate");
            var mid = Rulesets.Mania.UI.MapProgressCalculator.Compute(32000, 2000, 62000, 65000, 1.0, useRealTime: false);
            Check(!mid.IsLeadIn && !mid.IsOutro && Math.Abs(mid.PlayableFraction - 0.5) < 0.001 && Math.Abs(mid.RemainingMs - 30000.0) < 0.001,
                "MapProgressCalculator computes exact 50% playable fraction and remaining time");
            var outro = Rulesets.Mania.UI.MapProgressCalculator.Compute(64000, 2000, 62000, 65000, 1.0, useRealTime: true);
            Check(outro.IsOutro && outro.PlayableFraction == 1.0 && outro.RemainingMs == 0.0,
                "MapProgressCalculator clamps outro cleanly at 100% playable");

            // 7. Fase 1E: PracticeSessionCounters (pausas voluntarias vs foco, sin duplicar frames en Paused, combo breaks)
            var counters = new Rulesets.Mania.UI.PracticeSessionCounters();
            counters.BeginAttempt();
            counters.RecordFrameTime(100.0, isActivelyPlaying: true);
            counters.OnPauseEntered(Rulesets.Mania.UI.PracticePauseReason.Voluntary);
            counters.OnPauseEntered(Rulesets.Mania.UI.PracticePauseReason.Voluntary); // múltiples frames en pausa = 1 pausa
            counters.RecordFrameTime(250.0, isActivelyPlaying: false);
            counters.OnPauseExited();
            counters.OnPauseEntered(Rulesets.Mania.UI.PracticePauseReason.FocusLost);
            counters.RecordFrameTime(150.0, isActivelyPlaying: false);
            counters.OnPauseExited();
            counters.ObserveCombo(10);
            counters.ObserveCombo(0); // break #1
            counters.ObserveCombo(0); // segundo miss en combo 0 != nuevo break
            counters.ObserveCombo(3);
            counters.ObserveCombo(0); // break #2
            counters.EndAttempt(Rulesets.Mania.UI.PracticeAttemptOutcome.ManualRestart);
            Check(counters.AttemptNumber == 1 && counters.VoluntaryPauseCount == 1 && counters.FocusLossPauseCount == 1 &&
                  counters.TotalPauseCount == 2 && Math.Abs(counters.AccumulatedPauseMs - 400.0) < 0.01 &&
                  Math.Abs(counters.EffectivePracticeMs - 100.0) < 0.01 &&
                  counters.ComboBreaks == 2 && counters.ManualRestartCount == 1,
                "PracticeSessionCounters distinguishes voluntary vs focus pauses, avoids multi-frame double counting, and tracks combo breaks");

            // 8. Fase 1F: LiveGameplayStatsTracker (Welford O(1) UR/Mean, reciente, Early/Late, MA:PA 0-denom, NPS vs KPS, MaxAcc Classic vs Lazer)
            var noteTimes = new double[] { 1000, 1000, 1250, 1500, 1750, 2000 }; // chord en 1000ms + 4 notas -> 6 notas en [1000, 2000]
            var stats = new Rulesets.Mania.UI.LiveGameplayStatsTracker(noteTimes, recentWindow: 4);
            stats.RecordHitOffset(-10.0);
            stats.RecordHitOffset(10.0);
            stats.RecordHitOffset(-10.0);
            stats.RecordHitOffset(10.0);
            Check(stats.SampleCount == 4 && Math.Abs(stats.AccumulatedMeanMs) < 1e-6 &&
                  Math.Abs(stats.AccumulatedStdDevMs - 10.0) < 1e-6 &&
                  Math.Abs(stats.GetAccumulatedUnstableRate(1.0) - 100.0) < 1e-6 &&
                  Math.Abs(stats.GetAccumulatedUnstableRate(1.5) - (100.0 / 1.5)) < 1e-4 &&
                  stats.EarlyCount == 2 && stats.LateCount == 2,
                "LiveGameplayStatsTracker Welford incremental UR/Mean/StdDev and Early/Late are exact");

            stats.UpdateBeatmapNps(2000.0, 1.0);
            Check(stats.CurrentNps == 6.0 && stats.PeakNps == 6.0,
                "LiveGameplayStatsTracker computes beatmap NPS including chords independently of player KPS");

            Check(Rulesets.Mania.UI.LiveGameplayStatsTracker.FormatMaPaRatio(0, 0) == "—" &&
                  Rulesets.Mania.UI.LiveGameplayStatsTracker.FormatMaPaRatio(15, 0) == "∞:1" &&
                  Rulesets.Mania.UI.LiveGameplayStatsTracker.FormatMaPaRatio(30, 10) == "3.00:1",
                "MA:PA formatter handles zero denominators deterministically");

            double maxClassic = Rulesets.Mania.UI.LiveGameplayStatsTracker.ComputeMaxAchievableAccuracy(
                perfect: 5, great: 5, good: 0, ok: 0, meh: 0, miss: 0, totalObjects: 20, ManiaGameplayRuleset.Stable);
            double maxLazer = Rulesets.Mania.UI.LiveGameplayStatsTracker.ComputeMaxAchievableAccuracy(
                perfect: 5, great: 5, good: 0, ok: 0, meh: 0, miss: 0, totalObjects: 20, ManiaGameplayRuleset.Lazer);
            Check(Math.Abs(maxClassic - 100.0) < 1e-6 && maxLazer < 100.0 && maxLazer > 99.0,
                "MaxAchievableAccuracy respects Classic (300g=300) vs Lazer (300g=305) weighting");
            Check(Rulesets.Mania.UI.LiveGameplayStatsTracker.ComputeGradeFromAccuracy(98.5, 0, 0, 0, 0, 10) == "SS" &&
                  Rulesets.Mania.UI.LiveGameplayStatsTracker.ComputeGradeFromAccuracy(95.0, 1, 0, 0, 0, 10) == "S" &&
                  Rulesets.Mania.UI.LiveGameplayStatsTracker.ComputeGradeFromAccuracy(90.0, 1, 0, 0, 0, 10) == "A",
                "ComputeGradeFromAccuracy matches ManiaScoreProcessor.CalculateRank boundaries exactly");
        }

        private static void TestAdaptiveUiLayouts()
        {
            var resolutions = new (int W, int H)[]
            {
                (800, 600), (1024, 768), (1280, 720), (1280, 960),
                (1366, 768), (1440, 1080), (1920, 1080), (2560, 1080), (3440, 1440)
            };

            foreach (var (w, h) in resolutions)
            {
                // 1. SongSelect adaptive split: sin solapamiento y ancho mínimo usable en 4:3, 16:9 y ultrawide
                var (metaW, carW, hitLeft) = SongSelectScreen.GetAdaptiveSplit(w, h);
                Check(metaW >= 310 && carW >= 330 && 20 + metaW <= hitLeft && hitLeft < w,
                    $"SongSelect adaptive split stays non-overlapping and usable at {w}x{h} (meta={metaW}, car={carW}, hit={hitLeft})");

                // 2. SongSelect top bar sin solapamiento
                var (importBtn, modsBtn, sortX, searchX) = SongSelectScreen.GetTopBarLayout(w, 0);
                Check(importBtn.Right < modsBtn.X && modsBtn.Right < sortX && sortX < searchX && searchX < w - 60,
                    $"SongSelect top bar does not overlap at {w}x{h}");

                // 3. SettingsOverlay sidebar y buscador sin solapamiento
                var sidebar = Screens.SettingsOverlay.SidebarBounds(0, h);
                var search = Screens.SettingsOverlay.SearchBounds(0);
                Check(sidebar.Right <= search.Left && search.Bottom < UiMetrics.FirstRow,
                    $"SettingsOverlay layout stays clear at {w}x{h}");

                // 4. HudWidgetLayoutConfig acotado dentro del viewport en todos los anclajes
                foreach (var anchor in Enum.GetValues<Rulesets.Mania.UI.HudAnchor>())
                {
                    var cfg = new Rulesets.Mania.UI.HudWidgetLayoutConfig { Anchor = anchor };
                    var pos = cfg.ResolvePosition(w, h, 220, 60);
                    Check(pos.X >= 8 && pos.X + 220 <= w - 8 && pos.Y >= 8 && pos.Y + 60 <= h - 8,
                        $"HudWidgetLayoutConfig stays inside viewport at {w}x{h} anchor={anchor}");
                }
            }
        }

        private static void TestScoreStorage()
        {
            string directory = Path.Combine(Path.GetTempPath(), $"nullscent-scores-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "scores.json");
                var store = new LocalScoreManager.Store(path);
                const string map = "fixture.osu";
                const string hash = "abc123";
                const string initial = """{"abc123":[{"Score":1000000,"Mods":"DT, AT"}],"fixture.osu":[{"Score":400}]}""";
                File.WriteAllText(path, initial);
                Check(store.GetScores(map, hash).Single().Score == 400, "legacy manual score shown if hash holds only Auto");
                Check(!store.AddScore(map, new LocalScore { Mods = "AT", Score = 999999 }, hash), "new Auto rejected");
                Check(File.ReadAllText(path) == initial, "Auto never writes");
                Check(store.AddScore(map, new LocalScore { Score = 800 }, hash), "manual score saved");
                Check(new LocalScoreManager.Store(path).GetScores(map, hash).Single().Score == 800, "manual score reloads");
                Check(File.ReadAllText(path).Contains("DT, AT"), "historical Auto kept on disk");
                Check(store.GetScores(map, hash, scoreV1: true).Count == 0,
                    "Historical records are never reclassified as ScoreV1");
                for (int i = 0; i < 55; i++)
                    Check(store.AddScore(map, new LocalScore { IsScoreV1 = true, Score = 900000 + i }, hash),
                        "Manual ScoreV1 record saved");
                var reopened = new LocalScoreManager.Store(path);
                Check(reopened.GetScores(map, hash).Single().Score == 800,
                    "ScoreV1 never evicts or outranks historical normalized records");
                var scoreV1 = reopened.GetScores(map, hash, scoreV1: true);
                Check(scoreV1.Count == 50 && scoreV1[0].Score == 900054 && scoreV1[^1].Score == 900005,
                    "ScoreV1 retains its own ordered top 50 after reopening");

                const string corrupt = "{ partial";
                File.WriteAllText(path, corrupt);
                Check(!store.AddScore(map, new LocalScore { Score = 900 }, hash), "invalid database not overwritten");
                Check(File.ReadAllText(path) == corrupt, "invalid database preserved");
                Check(!Directory.EnumerateFiles(directory, "*.tmp").Any(), "no temporary writes left");
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        private static void VerifyNullscentPathsIsolation()
        {
            string fakeRoot = Path.Combine(Path.GetTempPath(), "NullscentPathsUnit");
            string installDir = Path.Combine(fakeRoot, "LocalAppData", "Nullscent", "current");
            string localAppData = Path.Combine(fakeRoot, "LocalAppData");

            // 1. Producción: %LocalAppData%\Nullscent.Data separado de %LocalAppData%\Nullscent\current
            var prod = NullscentPaths.Resolve(installDir, localAppData, Array.Empty<string>(),
                null, null, hasPortableMarker: false, isDebugBuild: false);
            Check(prod.Mode == NullscentRuntimeMode.Production &&
                  prod.DataDirectory.Equals(Path.Combine(localAppData, "Nullscent.Data"), StringComparison.OrdinalIgnoreCase) &&
                  !prod.DataDirectory.StartsWith(Path.Combine(localAppData, "Nullscent") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                  !prod.SettingsFilePath.StartsWith(prod.InstallDirectory, StringComparison.OrdinalIgnoreCase) &&
                  prod.CacheDirectory.Equals(Path.Combine(prod.DataDirectory, "Cache"), StringComparison.OrdinalIgnoreCase) &&
                  prod.LogsDirectory.Equals(Path.Combine(prod.DataDirectory, "Logs"), StringComparison.OrdinalIgnoreCase) &&
                  prod.BuiltInSkinsDirectory.Equals(Path.Combine(prod.InstallDirectory, "Skins"), StringComparison.OrdinalIgnoreCase),
                "Production paths isolate persistent data in LocalAppData\\Nullscent.Data outside Velopack install root");

            // 2. Desarrollo: %LocalAppData%\Nullscent.Dev, nunca dentro de bin/Debug ni Production
            string devBinDir = Path.Combine(fakeRoot, "repo", "Nullscent", "bin", "Debug", "net8.0-windows");
            var dev = NullscentPaths.Resolve(devBinDir, localAppData, Array.Empty<string>(),
                null, null, hasPortableMarker: false, isDebugBuild: true);
            Check(dev.Mode == NullscentRuntimeMode.Development &&
                  dev.DataDirectory.Equals(Path.Combine(localAppData, "Nullscent.Dev"), StringComparison.OrdinalIgnoreCase) &&
                  !dev.DataDirectory.StartsWith(devBinDir, StringComparison.OrdinalIgnoreCase) &&
                  !dev.DataDirectory.Equals(prod.DataDirectory, StringComparison.OrdinalIgnoreCase),
                "Development paths isolate data in LocalAppData\\Nullscent.Dev outside bin/Debug and Production");

            // 3. Sin heurísticas por nombre de directorio: Release dentro de bin/Release sigue siendo Production
            string releaseBinDir = Path.Combine(fakeRoot, "repo", "Nullscent", "bin", "Release", "net8.0-windows");
            var releaseInBin = NullscentPaths.Resolve(releaseBinDir, localAppData, Array.Empty<string>(),
                null, null, hasPortableMarker: false, isDebugBuild: false);
            Check(releaseInBin.Mode == NullscentRuntimeMode.Production &&
                  releaseInBin.DataDirectory.Equals(prod.DataDirectory, StringComparison.OrdinalIgnoreCase),
                "Environment resolution is explicit and does not rely on directory name heuristics");

            // 4. Modo Portable explícito (por marcador o flag) totalmente autocontenido
            var portableMarker = NullscentPaths.Resolve(installDir, localAppData, Array.Empty<string>(),
                null, null, hasPortableMarker: true, isDebugBuild: true);
            var portableFlag = NullscentPaths.Resolve(installDir, localAppData, new[] { "--portable" },
                null, null, hasPortableMarker: false, isDebugBuild: false);
            Check(portableMarker.Mode == NullscentRuntimeMode.Portable &&
                  portableMarker.DataDirectory.Equals(portableMarker.InstallDirectory, StringComparison.OrdinalIgnoreCase) &&
                  portableMarker.CacheDirectory.Equals(Path.Combine(portableMarker.InstallDirectory, "Cache"), StringComparison.OrdinalIgnoreCase) &&
                  portableFlag.Mode == NullscentRuntimeMode.Portable &&
                  portableFlag.SettingsFilePath.Equals(Path.Combine(portableFlag.InstallDirectory, "settings.json"), StringComparison.OrdinalIgnoreCase),
                "Portable mode is explicit and fully self-contained");

            // 5. Override explícito (--data-dir tiene prioridad sobre --portable y env var)
            string customCli = Path.Combine(fakeRoot, "CustomCli");
            string customEnv = Path.Combine(fakeRoot, "CustomEnv");
            var custom = NullscentPaths.Resolve(installDir, localAppData, new[] { "--portable", $"--data-dir={customCli}" },
                customEnv, "Development", hasPortableMarker: true, isDebugBuild: true);
            Check(custom.Mode == NullscentRuntimeMode.Custom &&
                  custom.DataDirectory.Equals(Path.GetFullPath(customCli), StringComparison.OrdinalIgnoreCase),
                "CLI --data-dir takes deterministic precedence over portable and env vars");

            // 6. Resolución de rutas relativas anclada a DataDirectory (no a CurrentDirectory)
            Check(prod.ResolveUserPath("./Songs/", prod.SongsDirectory)
                    .Equals(Path.Combine(prod.DataDirectory, "Songs"), StringComparison.OrdinalIgnoreCase) &&
                  prod.ResolveUserPath("./Skins/", prod.SkinsDirectory)
                    .Equals(Path.Combine(prod.DataDirectory, "Skins"), StringComparison.OrdinalIgnoreCase),
                "Relative user paths resolve against DataDirectory rather than CurrentDirectory");

            // 7. Logs de diagnóstico quedan en InstallDirectory para no contaminar datos de usuario
            Check(dev.GetLogFilePath(diagnosticRun: true).Equals(Path.Combine(dev.InstallDirectory, "nullscent-tests.log"), StringComparison.OrdinalIgnoreCase) &&
                  dev.GetLogFilePath(diagnosticRun: false).Equals(Path.Combine(dev.LogsDirectory, "nullscent_log.txt"), StringComparison.OrdinalIgnoreCase),
                "Diagnostic logs stay in InstallDirectory while runtime logs go to LogsDirectory");
        }

        private static void VerifyUserDataMigration()
        {
            string root = Path.Combine(Path.GetTempPath(), "NullscentMigrationTest-" + Guid.NewGuid().ToString("N")[..8]);
            string installDir = Path.Combine(root, "LocalAppData", "Nullscent", "current");
            string localAppData = Path.Combine(root, "LocalAppData");
            string legacyRoaming = Path.Combine(root, "LegacyRoaming", "Nullscent");

            try
            {
                Directory.CreateDirectory(installDir);
                Directory.CreateDirectory(legacyRoaming);

                // Crear skins integradas (NO deben migrarse) + skin de usuario (SÍ debe migrarse) en installDir
                Directory.CreateDirectory(Path.Combine(installDir, "Skins", "Bars"));
                File.WriteAllText(Path.Combine(installDir, "Skins", "Bars", "NullscentSkin.json"), "{}");
                Directory.CreateDirectory(Path.Combine(installDir, "Skins", "MyCustomSkin"));
                File.WriteAllText(Path.Combine(installDir, "Skins", "MyCustomSkin", "skin.ini"), "[General]\nName: Custom");

                // Crear datos heredados en legacyRoaming (incluyendo subcarpeta Songs con 2 archivos y un .tmp que debe ignorarse)
                File.WriteAllText(Path.Combine(legacyRoaming, "settings.json"), "{\"MasterVolume\":0.42}");
                File.WriteAllText(Path.Combine(legacyRoaming, "scores.json"), "{\"hash1\":[{\"Score\":950000}]}");
                File.WriteAllText(Path.Combine(legacyRoaming, "beatmap-cache.json"), "{\"Version\":1}");
                Directory.CreateDirectory(Path.Combine(legacyRoaming, "Songs", "SetA"));
                File.WriteAllText(Path.Combine(legacyRoaming, "Songs", "SetA", "chart1.osu"), "osu file format v14");
                File.WriteAllText(Path.Combine(legacyRoaming, "Songs", "SetA", "chart2.osu"), "osu file format v14 #2");
                File.WriteAllText(Path.Combine(legacyRoaming, "Songs", "SetA", "orphan.tmp"), "ignore-me");
                Directory.CreateDirectory(Path.Combine(legacyRoaming, "Replays"));
                File.WriteAllText(Path.Combine(legacyRoaming, "Replays", "run1.nsr"), "NSR1DATA");

                var prodPaths = NullscentPaths.Resolve(installDir, localAppData, Array.Empty<string>(),
                    null, null, hasPortableMarker: false, isDebugBuild: false);
                prodPaths.EnsureBaseDirectories();

                // Pre-crear settings.json y chart1.osu en destino para probar no-sobrescritura y carpeta parcialmente migrada
                File.WriteAllText(prodPaths.SettingsFilePath, "{\"MasterVolume\":0.77}");
                Directory.CreateDirectory(Path.Combine(prodPaths.SongsDirectory, "SetA"));
                File.WriteAllText(Path.Combine(prodPaths.SongsDirectory, "SetA", "chart1.osu"), "EXISTING-CHART-1");

                // 1. Primera pasada con fallo simulado en chart2.osu -> debe ser parcial/reanudable y sin .tmp huérfanos
                string failTarget = Path.Combine(legacyRoaming, "Songs", "SetA", "chart2.osu");
                var first = UserDataMigration.Run(prodPaths, new[] { installDir, legacyRoaming },
                    simulateReadFailure: p => string.Equals(p, failTarget, StringComparison.OrdinalIgnoreCase));
                Check(first.Status == MigrationStatus.CompletedWithWarnings &&
                      first.FailedFiles == 1 &&
                      first.CopiedFiles == 4 && // MyCustomSkin/skin.ini, scores.json, beatmap-cache.json, run1.nsr
                      first.SkippedExistingFiles == 2, // settings.json y chart1.osu
                    "partial migration copies remaining files, skips existing ones, and records failure cleanly");
                Check(File.ReadAllText(prodPaths.SettingsFilePath) == "{\"MasterVolume\":0.77}" &&
                      File.ReadAllText(Path.Combine(prodPaths.SongsDirectory, "SetA", "chart1.osu")) == "EXISTING-CHART-1",
                    "migration never overwrites existing destination files");
                Check(!Directory.Exists(Path.Combine(prodPaths.SkinsDirectory, "Bars")) &&
                      File.Exists(Path.Combine(prodPaths.SkinsDirectory, "MyCustomSkin", "skin.ini")),
                    "migration skips built-in skins from InstallDirectory while preserving user skins");
                Check(!File.Exists(Path.Combine(prodPaths.SongsDirectory, "SetA", "orphan.tmp")) &&
                      !Directory.EnumerateFiles(prodPaths.DataDirectory, "*.tmp", SearchOption.AllDirectories).Any(),
                    "migration ignores temporary files and leaves no orphan .tmp files after failure");
                Check(File.Exists(prodPaths.DefaultBeatmapCachePath) &&
                      File.ReadAllText(prodPaths.DefaultBeatmapCachePath) == "{\"Version\":1}",
                    "legacy beatmap-cache.json migrates into CacheDirectory");

                // 2. Reanudación sin fallo -> solo copia chart2.osu y marca Completed
                var resumed = UserDataMigration.Run(prodPaths, new[] { installDir, legacyRoaming });
                Check(resumed.Status == MigrationStatus.Completed &&
                      resumed.FailedFiles == 0 &&
                      File.Exists(Path.Combine(prodPaths.SongsDirectory, "SetA", "chart2.osu")) &&
                      File.ReadAllText(Path.Combine(prodPaths.SongsDirectory, "SetA", "chart2.osu")) == "osu file format v14 #2",
                    "resumed migration completes missing files inside partially migrated folders");

                // 3. No destructiva: todos los archivos de origen siguen intactos
                Check(File.ReadAllText(Path.Combine(legacyRoaming, "settings.json")) == "{\"MasterVolume\":0.42}" &&
                      File.ReadAllText(failTarget) == "osu file format v14 #2",
                    "migration is strictly non-destructive to source files");

                // 4. Idempotencia: una tercera ejecución no vuelve a copiar nada
                int copiedBefore = resumed.CopiedFiles;
                var third = UserDataMigration.Run(prodPaths, new[] { installDir, legacyRoaming });
                Check(third.Status == MigrationStatus.Completed && third.CopiedFiles == copiedBefore,
                    "completed migration is idempotent on subsequent startups");

                // 5. Modo Portable omite migración automática
                var portablePaths = NullscentPaths.Resolve(installDir, localAppData, Array.Empty<string>(),
                    null, null, hasPortableMarker: true, isDebugBuild: false);
                Check(UserDataMigration.RunStartupMigration(portablePaths).Status == MigrationStatus.Skipped,
                    "portable mode skips automatic startup migration");
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }

        private static void VerifyClientNotificationsProgress()
        {
            var notifications = new ClientNotifications();
            var releasedMouse = new Microsoft.Xna.Framework.Input.MouseState(0, 0, 0,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released);

            // 1. Crear progreso desde hilo secundario y actualizar concurrentemente
            ProgressNoticeHandle? handle = null;
            int actionThreadId = -1;
            int actionCalls = 0;

            System.Threading.Tasks.Task.Run(() =>
            {
                handle = notifications.PostProgress("Descargando recurso…", initialProgress: 0f, detail: "Inicializando");
                System.Threading.Tasks.Parallel.For(1, 51, i => handle.Report(i / 100f));
            }).GetAwaiter().GetResult();

            Check(handle != null && handle.State == ProgressNoticeState.Running,
                "ProgressNoticeHandle can be created and updated from background threads safely");

            // Activar en hilo principal y confirmar que NO auto-expira mientras está Running
            notifications.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            Check(notifications.HasActiveNotice, "progress notification dequeues on main thread Update");

            int textVersionBeforeNumeric = handle!.TextVersion;
            handle.Report(0.65f);
            handle.Report(0.82f);
            Check(handle.TextVersion == textVersionBeforeNumeric,
                "numeric-only progress updates do not invalidate text layout");

            for (int f = 0; f < 40; f++)
                notifications.Update(1.0, releasedMouse, windowActive: true, interactive: true);
            Check(notifications.HasActiveNotice,
                "running progress notification does not auto-expire before completion");

            // 2. Completar desde hilo secundario con acción; al hacer clic izquierdo, la acción corre en el hilo principal
            int mainThreadId = Environment.CurrentManagedThreadId;
            System.Threading.Tasks.Task.Run(() =>
                handle.Complete("Descarga completada", "Clic para aplicar", () =>
                {
                    actionThreadId = Environment.CurrentManagedThreadId;
                    actionCalls++;
                })).GetAwaiter().GetResult();

            notifications.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            var hitRect = new Rectangle(100, 100, 300, 80);
            notifications.SetBoundsForTests(hitRect);
            var pressedInside = new Microsoft.Xna.Framework.Input.MouseState(150, 140, 0,
                Microsoft.Xna.Framework.Input.ButtonState.Pressed,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released);
            var releasedInside = new Microsoft.Xna.Framework.Input.MouseState(150, 140, 0,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released);

            bool consumedPress = notifications.Update(0.016, pressedInside, windowActive: true, interactive: true);
            notifications.Update(0.016, releasedInside, windowActive: true, interactive: true);
            Check(consumedPress && actionCalls == 1 && actionThreadId == mainThreadId,
                "progress notification click action executes on the main Update thread");

            // Cerrar transición de salida
            notifications.Update(0.5, releasedMouse, windowActive: true, interactive: true);
            Check(!notifications.HasActiveNotice, "progress notification closes cleanly after action");

            // 3. Notificación clásica Post() + Fail/Cancel + clic derecho sin invocar acción
            int skippedAction = 0;
            var failHandle = notifications.PostProgress("Verificando…", initialProgress: null);
            notifications.Post("Aviso clásico posterior");
            notifications.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            failHandle.Fail("Falló la verificación", actionLabel: "Reintentar", onAction: () => skippedAction++);
            notifications.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            notifications.SetBoundsForTests(hitRect);
            var rightClickInside = new Microsoft.Xna.Framework.Input.MouseState(150, 140, 0,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Pressed,
                Microsoft.Xna.Framework.Input.ButtonState.Released,
                Microsoft.Xna.Framework.Input.ButtonState.Released);
            notifications.Update(0.016, rightClickInside, windowActive: true, interactive: true);
            notifications.Update(0.5, releasedMouse, windowActive: true, interactive: true);
            Check(skippedAction == 0 && notifications.HasActiveNotice,
                "right-click dismisses without invoking action and advances to queued classic notice");

            // 4. Consistencia atómica y carreras entre Report/Complete/Fail/Cancel/Dismiss
            var raceHandle = new ProgressNoticeHandle("Carrera", 0f);
            System.Threading.Tasks.Parallel.For(0, 64, i =>
            {
                switch (i % 5)
                {
                    case 0: raceHandle.Report(i / 64f, "T" + i); break;
                    case 1: raceHandle.Complete("Done"); break;
                    case 2: raceHandle.Fail("Err"); break;
                    case 3: raceHandle.Cancel("Stop"); break;
                    default: raceHandle.Dismiss(); break;
                }
            });
            var terminalSnap = raceHandle.CaptureSnapshot();
            Check(terminalSnap.State != ProgressNoticeState.Running,
                "concurrent terminal calls transition handle out of Running");
            var stateAfterTerminal = terminalSnap.State;
            raceHandle.Report(0.1f, "ShouldBeIgnored");
            raceHandle.Complete("ShouldBeIgnored");
            raceHandle.Fail("ShouldBeIgnored");
            raceHandle.Cancel("ShouldBeIgnored");
            Check(raceHandle.CaptureSnapshot().State == stateAfterTerminal,
                "terminal ProgressNoticeHandle state never regresses to Running or changes");

            // 5. Una notificación Running NO bloquea avisos importantes (Warning/Error) y se restaura luego
            var prioNotifs = new ClientNotifications();
            var running = prioNotifs.PostProgress("Descargando…", 0.3f);
            prioNotifs.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            prioNotifs.Post("Alerta crítica", NoticeKind.Warning);
            prioNotifs.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            Check(prioNotifs.HasActiveNotice && prioNotifs.HasSuspendedProgress,
                "priority Warning/Error preempts Running progress notice without dropping it");
            // Expirar el warning y comprobar que el progreso se restaura
            for (int f = 0; f < 25; f++)
                prioNotifs.Update(0.5, releasedMouse, windowActive: true, interactive: true);
            Check(prioNotifs.HasActiveNotice && !prioNotifs.HasSuspendedProgress && running.State == ProgressNoticeState.Running,
                "suspended Running progress notice resumes automatically after urgent notice closes");

            // 6. Cero asignaciones administradas en estado estable durante Update repetido sin cambios
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                prioNotifs.Update(0.016, releasedMouse, windowActive: true, interactive: true);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Check(allocAfter - allocBefore == 0,
                "steady-state ClientNotifications.Update performs zero managed allocations");
        }

        private sealed class FakeUpdateBackend : IUpdateBackend
        {
            public bool IsInstalled { get; set; } = true;
            public bool IsPortable { get; set; } = false;
            public string CurrentVersion { get; set; } = "0.1.3-alpha";
            public PendingUpdateDescriptor? NextUpdate { get; set; }
            public int CheckCalls;
            public int DownloadCalls;
            public int ApplyCalls;
            public int DownloadCancelledCount;
            public System.Threading.ManualResetEventSlim? DownloadStartedSignal;
            public System.Threading.ManualResetEventSlim? AllowDownloadFinish;

            public Task<PendingUpdateDescriptor?> CheckForUpdatesAsync(UpdateChannel channel, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                System.Threading.Interlocked.Increment(ref CheckCalls);
                return Task.FromResult(NextUpdate);
            }

            public async Task DownloadUpdatesAsync(UpdateChannel channel, PendingUpdateDescriptor update,
                Action<int> progress, CancellationToken cancellationToken)
            {
                System.Threading.Interlocked.Increment(ref DownloadCalls);
                progress(25);
                DownloadStartedSignal?.Set();
                if (AllowDownloadFinish != null)
                {
                    try
                    {
                        await Task.Run(() => AllowDownloadFinish.Wait(cancellationToken), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        System.Threading.Interlocked.Increment(ref DownloadCancelledCount);
                        throw;
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                progress(100);
            }

            public void WaitExitThenApplyUpdates(UpdateChannel channel, PendingUpdateDescriptor update) =>
                System.Threading.Interlocked.Increment(ref ApplyCalls);
        }

        private static void VerifyUpdateServiceContracts()
        {
            string fakeRoot = Path.Combine(Path.GetTempPath(), "NullscentUpdaterUnit");
            string installDir = Path.Combine(fakeRoot, "Nullscent", "current");
            string localAppData = Path.Combine(fakeRoot, "LocalAppData");

            var prodPaths = NullscentPaths.Resolve(installDir, localAppData, Array.Empty<string>(),
                null, null, hasPortableMarker: false, isDebugBuild: false);
            var portablePaths = NullscentPaths.Resolve(installDir, localAppData, Array.Empty<string>(),
                null, null, hasPortableMarker: true, isDebugBuild: false);

            // 1. Aislamiento de los 3 canales y valores por defecto
            Check(new GameSettings().UpdateChannel == UpdateChannel.Alpha &&
                  AppBuildInfo.ChannelId(UpdateChannel.Stable) == "win-stable" &&
                  !AppBuildInfo.IncludesPrereleases(UpdateChannel.Stable) &&
                  AppBuildInfo.ChannelId(UpdateChannel.Alpha) == "win-alpha" &&
                  AppBuildInfo.IncludesPrereleases(UpdateChannel.Alpha) &&
                  AppBuildInfo.ChannelId(UpdateChannel.Tester) == "win-tester" &&
                  AppBuildInfo.IncludesPrereleases(UpdateChannel.Tester),
                "Stable, Alpha, and Tester channels map to distinct Velopack feeds with Alpha default");

            // 2. Modo Portable desactiva actualizaciones automáticas (cero llamadas de red)
            var portableBackend = new FakeUpdateBackend();
            using (var portableUpdater = new NullscentUpdateService(portablePaths, portableBackend, new ClientNotifications(),
                () => UpdateChannel.Alpha, () => AppBuildInfo.CurrentDataSchemaVersion, () => {}))
            {
                Check(!portableUpdater.IsEnabled && portableUpdater.State == UpdateServiceState.Disabled,
                    "portable mode disables automatic updates");
                portableUpdater.Update(60.0);
                portableUpdater.CheckForUpdatesManualAsync().GetAwaiter().GetResult();
                Check(portableBackend.CheckCalls == 0 && portableBackend.DownloadCalls == 0,
                    "portable mode performs zero network calls");
            }

            // 3. Bloqueo estricto durante gameplay / preparación de mapas
            var busyBackend = new FakeUpdateBackend { NextUpdate = new PendingUpdateDescriptor("0.1.4-alpha", false, true, new object()) };
            using (var busyUpdater = new NullscentUpdateService(prodPaths, busyBackend, new ClientNotifications(),
                () => UpdateChannel.Alpha, () => AppBuildInfo.CurrentDataSchemaVersion, () => {}))
            {
                busyUpdater.SetGameplayBusy(true);
                busyUpdater.Update(60.0);
                busyUpdater.CheckForUpdatesManualAsync().GetAwaiter().GetResult();
                Check(busyBackend.CheckCalls == 0 && busyBackend.DownloadCalls == 0,
                    "no update checks or downloads run during gameplay or map preparation");
            }

            // 4. Cancelación efectiva de descarga activa al entrar en gameplay
            using var startedSig = new System.Threading.ManualResetEventSlim(false);
            using var finishGate = new System.Threading.ManualResetEventSlim(false);
            var cancelBackend = new FakeUpdateBackend
            {
                NextUpdate = new PendingUpdateDescriptor("0.1.4-alpha", false, true, new object()),
                DownloadStartedSignal = startedSig,
                AllowDownloadFinish = finishGate
            };
            using (var cancelUpdater = new NullscentUpdateService(prodPaths, cancelBackend, new ClientNotifications(),
                () => UpdateChannel.Alpha, () => AppBuildInfo.CurrentDataSchemaVersion, () => {}))
            {
                var task = cancelUpdater.CheckForUpdatesManualAsync();
                Check(startedSig.Wait(3000), "download started before entering gameplay");
                cancelUpdater.SetGameplayBusy(true);
                task.Wait(3000);
                Check(cancelBackend.DownloadCancelledCount == 1 && cancelUpdater.State == UpdateServiceState.Idle,
                    "entering gameplay actively cancels in-flight update download");
            }

            // 5. Protección contra downgrade incompatible con esquema de datos
            var downgradeBackend = new FakeUpdateBackend { NextUpdate = new PendingUpdateDescriptor("0.1.0-alpha", true, false, new object()) };
            using (var downgradeUpdater = new NullscentUpdateService(prodPaths, downgradeBackend, new ClientNotifications(),
                () => UpdateChannel.Stable, () => AppBuildInfo.CurrentDataSchemaVersion, () => {}))
            {
                downgradeUpdater.CheckForUpdatesManualAsync().GetAwaiter().GetResult();
                Check(downgradeBackend.CheckCalls == 1 && downgradeBackend.DownloadCalls == 0 &&
                      !NullscentUpdateService.IsDowngradeCompatible("0.1.3-alpha", AppBuildInfo.CurrentDataSchemaVersion + 1) &&
                      NullscentUpdateService.IsDowngradeCompatible("0.1.3-alpha", AppBuildInfo.CurrentDataSchemaVersion),
                    "incompatible downgrades are blocked before downloading");
            }

            // 6. Ausencia de feed en Tester NO cambia el canal a Alpha automáticamente
            UpdateChannel activeChannel = UpdateChannel.Tester;
            var emptyTesterBackend = new FakeUpdateBackend { NextUpdate = null };
            using (var testerUpdater = new NullscentUpdateService(prodPaths, emptyTesterBackend, new ClientNotifications(),
                () => activeChannel, () => AppBuildInfo.CurrentDataSchemaVersion, () => {}))
            {
                testerUpdater.CheckForUpdatesManualAsync().GetAwaiter().GetResult();
                Check(activeChannel == UpdateChannel.Tester && emptyTesterBackend.DownloadCalls == 0,
                    "empty Tester feed does not auto-migrate channel to Alpha");
            }

            // 7. Protección contra descargas duplicadas y múltiples solicitudes de reinicio
            int exitCalls = 0;
            var dupBackend = new FakeUpdateBackend { NextUpdate = new PendingUpdateDescriptor("0.1.4-alpha", false, true, new object()) };
            using (var dupUpdater = new NullscentUpdateService(prodPaths, dupBackend, new ClientNotifications(),
                () => UpdateChannel.Alpha, () => AppBuildInfo.CurrentDataSchemaVersion, () => System.Threading.Interlocked.Increment(ref exitCalls)))
            {
                dupUpdater.CheckForUpdatesManualAsync().GetAwaiter().GetResult();
                dupUpdater.CheckForUpdatesManualAsync().GetAwaiter().GetResult();
                Check(dupBackend.DownloadCalls == 1 && dupUpdater.State == UpdateServiceState.ReadyToRestart,
                    "already downloaded version is not downloaded twice");

                dupUpdater.RequestRestartToApply();
                dupUpdater.RequestRestartToApply();
                dupUpdater.ApplyPendingOnExitIfRequested();
                Check(exitCalls == 1 && dupBackend.ApplyCalls == 1,
                    "multiple restart requests trigger clean exit and Velopack apply only once");

                // 8. Overhead durante gameplay: 0 bytes asignados en 10.000 ticks de Update()
                dupUpdater.SetGameplayBusy(true);
                dupUpdater.Update(0.001); // warmup
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < 10_000; i++) dupUpdater.Update(0.001);
                TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startTicks);
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                Check(allocDelta == 0, $"UpdateService.Update allocates 0 bytes during gameplay (got {allocDelta})");
                Console.WriteLine($"[UpdaterPerf] Gameplay Update overhead: {elapsed.TotalNanoseconds / 10_000.0:F1} ns/frame, {allocDelta} B allocated");
            }
        }

        private static void VerifyPresentationBackendPolicyAndPersistence()
        {
            // 1. Valor predeterminado en instalaciones nuevas y JSON legado sin campo PresentationBackend
            var fresh = new GameSettings();
            Check(fresh.PresentationBackend == PresentationBackend.FlipModel,
                "fresh GameSettings defaults PresentationBackend to FlipModel");
            var legacyLoaded = System.Text.Json.JsonSerializer.Deserialize<GameSettings>("{\"WindowWidth\":1280,\"WindowHeight\":720}")!;
            legacyLoaded.Validate();
            Check(legacyLoaded.PresentationBackend == PresentationBackend.FlipModel,
                "legacy settings.json without PresentationBackend defaults cleanly to FlipModel");

            // 1b. Migración sin romper valores serializados previos (0=HybridDxgi, 1=FlipModel, 2=LegacyDxgi)
            var prevDefaultLoaded = System.Text.Json.JsonSerializer.Deserialize<GameSettings>("{\"PresentationBackend\":0}")!;
            prevDefaultLoaded.Validate();
            Check(prevDefaultLoaded.PresentationBackend == PresentationBackend.HybridDxgi,
                "serialized PresentationBackend=0 preserves HybridDxgi without overwriting");
            var prevExpLoaded = System.Text.Json.JsonSerializer.Deserialize<GameSettings>("{\"PresentationBackend\":1}")!;
            prevExpLoaded.Validate();
            Check(prevExpLoaded.PresentationBackend == PresentationBackend.FlipModel,
                "serialized PresentationBackend=1 maps cleanly to FlipModel");
            var prevLegacyLoaded = System.Text.Json.JsonSerializer.Deserialize<GameSettings>("{\"PresentationBackend\":2}")!;
            prevLegacyLoaded.Validate();
            Check(prevLegacyLoaded.PresentationBackend == PresentationBackend.LegacyDxgi,
                "serialized PresentationBackend=2 preserves LegacyDxgi");

            // 2. Roundtrip JSON y validación de valores fuera de rango
            var hybridSettings = new GameSettings { PresentationBackend = PresentationBackend.HybridDxgi };
            string roundtripJson = System.Text.Json.JsonSerializer.Serialize(hybridSettings);
            var roundtripLoaded = System.Text.Json.JsonSerializer.Deserialize<GameSettings>(roundtripJson)!;
            roundtripLoaded.Validate();
            Check(roundtripLoaded.PresentationBackend == PresentationBackend.HybridDxgi,
                "PresentationBackend survives JSON roundtrip");

            var invalidSettings = new GameSettings { PresentationBackend = (PresentationBackend)99 };
            invalidSettings.Validate();
            Check(invalidSettings.PresentationBackend == PresentationBackend.FlipModel,
                "out-of-range PresentationBackend clamps back to FlipModel in Validate()");

            hybridSettings.ResetToDefaults();
            Check(hybridSettings.PresentationBackend == PresentationBackend.FlipModel,
                "ResetToDefaults restores PresentationBackend to FlipModel");

            // 3. Prioridad CLI: --legacy-dxgi > --experimental-exclusive-flip > persistido (sin mutar persistido)
            var rLegacyOverridesAll = PresentationBackendPolicy.Resolve(
                PresentationBackend.FlipModel, cliLegacyDxgi: true, cliExperimentalExclusive: true, previousStartupCrashed: false);
            Check(rLegacyOverridesAll.PersistedBackend == PresentationBackend.FlipModel &&
                  rLegacyOverridesAll.RequestedBackend == PresentationBackend.LegacyDxgi &&
                  rLegacyOverridesAll.EffectiveBackend == PresentationBackend.LegacyDxgi &&
                  rLegacyOverridesAll.HasCliOverride &&
                  !rLegacyOverridesAll.StartupCrashGuardTriggered,
                "--legacy-dxgi takes absolute priority over --experimental-exclusive-flip and persisted settings");

            var rExpCliOverridesLegacyPersisted = PresentationBackendPolicy.Resolve(
                PresentationBackend.LegacyDxgi, cliLegacyDxgi: false, cliExperimentalExclusive: true, previousStartupCrashed: false);
            Check(rExpCliOverridesLegacyPersisted.PersistedBackend == PresentationBackend.LegacyDxgi &&
                  rExpCliOverridesLegacyPersisted.EffectiveBackend == PresentationBackend.FlipModel &&
                  rExpCliOverridesLegacyPersisted.HasCliOverride,
                "--experimental-exclusive-flip overrides persisted LegacyDxgi for session only");

            var rPersistedNormal = PresentationBackendPolicy.Resolve(
                PresentationBackend.HybridDxgi, cliLegacyDxgi: false, cliExperimentalExclusive: false, previousStartupCrashed: false);
            Check(rPersistedNormal.EffectiveBackend == PresentationBackend.HybridDxgi && !rPersistedNormal.HasCliOverride,
                "persisted PresentationBackend applies when no CLI override is present");

            // 4. Guardia anti crash-loop en arranque con FlipModel -> degradación controlada a HybridDxgi
            string tempCache = Path.Combine(Path.GetTempPath(), $"ns-bootguard-{Guid.NewGuid():N}");
            try
            {
                bool firstCrashed = PresentationBackendPolicy.BeginStartupGuard(tempCache, PresentationBackend.FlipModel);
                Check(!firstCrashed && File.Exists(Path.Combine(tempCache, PresentationBackendPolicy.PendingBootMarkerFileName)),
                    "first startup with FlipModel writes pending boot marker");

                // Simular crash antes del primer frame: el marcador sigue en disco al siguiente arranque
                bool secondCrashed = PresentationBackendPolicy.BeginStartupGuard(tempCache, PresentationBackend.FlipModel);
                Check(secondCrashed && !File.Exists(Path.Combine(tempCache, PresentationBackendPolicy.PendingBootMarkerFileName)),
                    "second startup after crash detects pending boot marker and cleans it up");

                var degraded = PresentationBackendPolicy.Resolve(
                    PresentationBackend.FlipModel, cliLegacyDxgi: false, cliExperimentalExclusive: false, previousStartupCrashed: secondCrashed);
                Check(degraded.RequestedBackend == PresentationBackend.FlipModel &&
                      degraded.EffectiveBackend == PresentationBackend.HybridDxgi &&
                      degraded.StartupCrashGuardTriggered,
                    "startup crash guard degrades FlipModel to HybridDxgi to prevent boot loops");

                // Arranque exitoso: MarkFirstFramePresented limpia el marcador y el siguiente arranque no se degrada
                bool thirdCrashed = PresentationBackendPolicy.BeginStartupGuard(tempCache, PresentationBackend.FlipModel);
                Check(!thirdCrashed, "subsequent startup after cleanup starts normally");
                PresentationBackendPolicy.MarkFirstFramePresented(tempCache);
                Check(!File.Exists(Path.Combine(tempCache, PresentationBackendPolicy.PendingBootMarkerFileName)),
                    "MarkFirstFramePresented clears pending boot marker");
            }
            finally
            {
                try { if (Directory.Exists(tempCache)) Directory.Delete(tempCache, recursive: true); } catch { }
            }

            // 5. ConfigureForSession, getter compilado sin boxing y etiquetas/descripciones en español
            using (var flip = new DxgiFlipPresentation())
            {
                flip.ConfigureForSession(PresentationBackend.LegacyDxgi);
                Check(flip.IsDisabledForSession && !flip.IsExperimentalExclusiveEnabled, "ConfigureForSession(LegacyDxgi)");
                flip.ConfigureForSession(PresentationBackend.HybridDxgi);
                Check(!flip.IsDisabledForSession && !flip.IsExperimentalExclusiveEnabled, "ConfigureForSession(HybridDxgi)");
                flip.ConfigureForSession(PresentationBackend.FlipModel);
                Check(!flip.IsDisabledForSession && flip.IsExperimentalExclusiveEnabled, "ConfigureForSession(FlipModel)");
            }

            Check(DxgiFlipPresentation.HasCompiledRenderTargetCountGetter,
                "DxgiFlipPresentation compiles zero-allocation getter for _currentRenderTargetCount");

            Check(PresentationBackendPolicy.FormatLabel(PresentationBackend.FlipModel) == "Flip Model" &&
                  PresentationBackendPolicy.FormatLabel(PresentationBackend.HybridDxgi) == "Hybrid DXGI" &&
                  PresentationBackendPolicy.FormatLabel(PresentationBackend.LegacyDxgi) == "Legacy DXGI",
                "PresentationBackend Spanish labels match design specification");

            string legacyDesc = PresentationBackendPolicy.FormatDescription(PresentationBackend.LegacyDxgi);
            Check(legacyDesc.Contains("FPS", StringComparison.Ordinal) &&
                  legacyDesc.Contains("latencia", StringComparison.OrdinalIgnoreCase),
                "Legacy DXGI description includes latency/FPS caveat");
        }

        private static void Check(bool condition, string scenario)
        {
            if (!condition) throw new InvalidOperationException($"Menu regression: {scenario}");
        }
    }
}
