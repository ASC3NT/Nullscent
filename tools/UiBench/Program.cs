#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent;
using Nullscent.Rulesets.Mania.Difficulty;
using Nullscent.UI;

// Run only in the separate UiBench output. Excludes Present and readback.
// Default mode measures Main Menu + Settings; --song-select measures isolated 10,000-set Song Select.
sealed class BenchGame : Game1
{
    const int Samples = 1200;
    const int RebuildSamples = 60;
    const int SyntheticSetCount = 10_000;

    readonly bool _songSelectMode;
    readonly double[] _times = new double[Samples];
    readonly long[] _bytes = new long[Samples];
    int _frame, _phase;
    TimeSpan _ready = TimeSpan.FromSeconds(1);

    // Cached delegates / fields for Song Select benchmark preparation (resolved once, never in Draw).
    SongSelectScreen? _songSelect;
    bool _songSelectInjected;
    Action? _rebuildCarousel;
    Action<float, int>? _animateCarousel;
    FieldInfo? _keyboardFocusField;
    FieldInfo? _scrollOffsetField;
    FieldInfo? _smoothScrollOffsetField;
    int _navAnchorIndex;
    int _navStep;

    BenchGame(bool songSelectMode) => _songSelectMode = songSelectMode;

    [STAThread]
    static void Main(string[] args)
    {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        int width = args.Length >= 2 ? int.Parse(args[0]) : 1360;
        int height = args.Length >= 2 ? int.Parse(args[1]) : 768;
        bool songSelect = Array.Exists(args, a => string.Equals(a, "--song-select", StringComparison.OrdinalIgnoreCase));

        if (File.Exists("settings.json") && !File.Exists(".bench"))
            throw new InvalidOperationException("Use a clean benchmark output directory.");
        File.WriteAllText(".bench", "");
        string emptySongs = Path.Combine(AppContext.BaseDirectory, "BenchSongs");
        Directory.CreateDirectory(emptySongs);
        File.WriteAllText("settings.json", JsonSerializer.Serialize(new
        {
            WindowWidth = width,
            WindowHeight = height,
            Fullscreen = false,
            VSync = false,
            FrameLimiter = 6,
            MyPcSucks = true,
            MasterVolume = 0,
            SongsDirectory = emptySongs,
            StableLibraryPath = (string?)null
        }));
        using var game = new BenchGame(songSelect);
        game.Run();
    }

    protected override void LoadContent()
    {
        base.LoadContent();
        if (_songSelectMode)
        {
            typeof(Game1).GetMethod("StartSongSelect", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(this, null);
            _songSelect = (SongSelectScreen)StateManager.CurrentScreen!;
        }
    }

    protected override void Update(GameTime gameTime)
    {
        if (_songSelectMode && _songSelect != null && !_songSelectInjected)
        {
            base.Update(gameTime);
            // Wait until the empty directory scan completes so UpdateLibrarySnapshot never overwrites our fixture.
            var isScanningField = typeof(SongSelectScreen).GetField("_isScanning", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if ((bool)isScanningField.GetValue(_songSelect)!)
                return;

            PrepareSongSelectFixture(_songSelect);
            _songSelectInjected = true;
            _ready = gameTime.TotalGameTime + TimeSpan.FromSeconds(0.5);
            return;
        }

        if (_songSelectMode && _songSelect != null && _phase == 1 && gameTime.TotalGameTime >= _ready)
        {
            // Navigation phase: move keyboard focus & scroll continuously across 120 cards around the 5,000th set.
            int offset = (_navStep++ % 120) - 60;
            int focus = Math.Max(0, _navAnchorIndex + offset);
            _keyboardFocusField!.SetValue(_songSelect, focus);
            float targetScroll = Math.Max(0, focus - 4);
            _scrollOffsetField!.SetValue(_songSelect, targetScroll);
            _animateCarousel!(1f / 120f, focus);
        }

        base.Update(gameTime);
    }

    protected override void Draw(GameTime time)
    {
        if (_songSelectMode && !_songSelectInjected)
        {
            base.Draw(time);
            return;
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        long ticks = Stopwatch.GetTimestamp();
        base.Draw(time);
        if (time.TotalGameTime < _ready) return;

        _times[_frame] = Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
        _bytes[_frame++] = GC.GetAllocatedBytesForCurrentThread() - start;
        if (_frame != Samples) return;

        Array.Sort(_times);
        Array.Sort(_bytes);

        if (!_songSelectMode)
        {
            string name = _phase == 0 ? "main" : "settings";
            PrintBench(name, _times, _bytes);
            SaveBackBuffer($"{name}-{GraphicsDevice.PresentationParameters.BackBufferWidth}x{GraphicsDevice.PresentationParameters.BackBufferHeight}.png");
            if (_phase++ == 0)
            {
                _frame = 0;
                ToggleSettingsOverlay();
                _ready = time.TotalGameTime + TimeSpan.FromSeconds(1);
            }
            else Exit();
            return;
        }

        if (_phase == 0)
        {
            PrintBench("songselect-idle", _times, _bytes);
            SaveBackBuffer($"songselect-idle-{GraphicsDevice.PresentationParameters.BackBufferWidth}x{GraphicsDevice.PresentationParameters.BackBufferHeight}.png");
            _phase = 1;
            _frame = 0;
            _ready = time.TotalGameTime + TimeSpan.FromSeconds(0.4);
        }
        else
        {
            PrintBench("songselect-nav", _times, _bytes);
            SaveBackBuffer($"songselect-nav-{GraphicsDevice.PresentationParameters.BackBufferWidth}x{GraphicsDevice.PresentationParameters.BackBufferHeight}.png");
            MeasureRebuildCarousel();
            Exit();
        }
    }

    void MeasureRebuildCarousel()
    {
        // Warmup outside measured window
        for (int i = 0; i < 5; i++) _rebuildCarousel!();

        var rebuildMs = new double[RebuildSamples];
        var rebuildBytes = new long[RebuildSamples];
        for (int i = 0; i < RebuildSamples; i++)
        {
            long allocStart = GC.GetAllocatedBytesForCurrentThread();
            long ticks = Stopwatch.GetTimestamp();
            _rebuildCarousel!();
            rebuildMs[i] = Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
            rebuildBytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocStart;
        }

        Array.Sort(rebuildMs);
        Array.Sort(rebuildBytes);
        int p50 = rebuildMs.Length / 2;
        int p99 = Math.Min(rebuildMs.Length - 1, (int)Math.Ceiling(rebuildMs.Length * 0.99) - 1);
        Console.WriteLine($"BENCH {WindowWidth}x{WindowHeight} songselect-rebuild Rebuild ms p50={rebuildMs[p50]:F4} p99={rebuildMs[p99]:F4} B p50={rebuildBytes[p50]} p99={rebuildBytes[p99]}");
    }

    void PrintBench(string name, double[] sortedTimes, long[] sortedBytes)
    {
        Console.WriteLine($"BENCH {WindowWidth}x{WindowHeight} {name} Draw ms p50={sortedTimes[599]:F4} p99={sortedTimes[1187]:F4} B p50={sortedBytes[599]} p99={sortedBytes[1187]}");
    }

    void SaveBackBuffer(string filename)
    {
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth;
        int h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w * h];
        GraphicsDevice.GetBackBufferData(pixels);
        using var tex = new Texture2D(GraphicsDevice, w, h);
        tex.SetData(pixels);
        using var f = File.Create(filename);
        tex.SaveAsPng(f, w, h);
    }

    void PrepareSongSelectFixture(SongSelectScreen screen)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(SongSelectScreen);

        var sets = BuildSyntheticSets(SyntheticSetCount);
        var songList = (SongList)type.GetField("_songList", flags)!.GetValue(screen)!;
        songList.LoadBeatmapSets(sets);
        songList.SelectedSetIndex = SyntheticSetCount / 2;
        songList.SelectedDifficultyIndex = 1;

        var rebuildMethod = type.GetMethod("RebuildCarouselItems", flags)!;
        _rebuildCarousel = (Action)rebuildMethod.CreateDelegate(typeof(Action), screen);
        var animateMethod = type.GetMethod("AnimateCarousel", flags)!;
        _animateCarousel = (Action<float, int>)animateMethod.CreateDelegate(typeof(Action<float, int>), screen);

        _keyboardFocusField = type.GetField("_keyboardFocus", flags)!;
        _scrollOffsetField = type.GetField("_scrollOffset", flags)!;
        _smoothScrollOffsetField = type.GetField("_smoothScrollOffset", flags)!;

        // Prevent disk/audio/background work from triggering during benchmark frames.
        var selectedDiff = songList.SelectedDifficulty!;
        type.GetField("_lastSelectedDifficultyPath", flags)!.SetValue(screen, selectedDiff.FilePath);
        type.GetField("_lastSelectedHash", flags)!.SetValue(screen, selectedDiff.Hash);
        type.GetField("_lastBackgroundFilename", flags)!.SetValue(screen, selectedDiff.BackgroundFilename);
        type.GetField("_lastAudioFilename", flags)!.SetValue(screen, selectedDiff.AudioFilename);
        type.GetField("_entranceProgress", flags)!.SetValue(screen, 1f);
        type.GetField("_isScanning", flags)!.SetValue(screen, false);

        _rebuildCarousel();

        // Place keyboard focus on a different card than the selected difficulty (foco distinto de selección).
        _navAnchorIndex = songList.SelectedSetIndex + 1 + songList.SelectedDifficultyIndex;
        int distinctFocus = _navAnchorIndex + 2;
        _keyboardFocusField.SetValue(screen, distinctFocus);
        float scroll = Math.Max(0, _navAnchorIndex - 4);
        _scrollOffsetField.SetValue(screen, scroll);
        _smoothScrollOffsetField.SetValue(screen, scroll);
        _animateCarousel(0.5f, distinctFocus);
    }

    static List<BeatmapSet> BuildSyntheticSets(int count)
    {
        string[] unicodeTitles =
        {
            "変拍子ノスタルジア — Extended Long Title Beyond Card Width (2026 Edit)",
            "별빛의 여정 · Starlight Odyssey [Ultra Long Unicode Title Fixture]",
            "霓虹幻境 ～ Neon Mirage of the Endless Rhythm Practice Pack",
            "Canción de Práctica Extensión Máxima con Acentos y Símbolos ★☆♪",
            "Synthetic Poly-Rhythm Benchmark Suite Vol. IV (No-Audio Isolation)"
        };
        string[] unicodeArtists =
        {
            "黒魔 × 幽閉サテライト feat. 響",
            "윤하 & M2U Collaboration Project",
            "茶太 / Camellia / xi",
            "Orquesta Sintética de Práctica",
            "Nullscent Synthetic Fixture Generator"
        };
        string[] diffNames = { "4K Normal", "4K 難しい Hyper", "7K Insane ★", "7K Another [SV]" };
        int[] keyCounts = { 4, 4, 7, 7 };

        var sets = new List<BeatmapSet>(count);
        for (int i = 0; i < count; i++)
        {
            int diffCount = 2 + (i % 3); // 2 to 4 difficulties per set
            bool hasRatings = (i % 3) != 0; // Mix of unrated (1/3) and multi-rate rated (2/3)
            var diffs = new List<BeatmapDifficulty>(diffCount);
            for (int d = 0; d < diffCount; d++)
            {
                double baseStar = 2.15 + ((i % 40) * 0.14) + d * 0.85;
                diffs.Add(new BeatmapDifficulty
                {
                    BeatmapID = i * 10 + d + 1,
                    Hash = $"SYNTH{i:D5}{d}",
                    FilePath = $"Z:\\synth\\set_{i:D5}\\diff_{d}.osu",
                    DifficultyName = $"{diffNames[d % diffNames.Length]} #{i}",
                    KeyCount = keyCounts[d % keyCounts.Length],
                    OverallDifficulty = 6.0f + (d % 4) * 0.8f,
                    HPDrainRate = 5.5f + (d % 3) * 1.0f,
                    BPM = 130 + (i % 120),
                    Length = 95_000 + (i % 150) * 1000,
                    ObjectCount = 600 + d * 350,
                    AudioFilename = "",
                    BackgroundFilename = "",
                    PreviewTime = 30_000,
                    StarRatings = hasRatings
                        ? new ManiaStarRatings(baseStar, baseStar * 0.78, baseStar * 1.32)
                        : null
                });
            }

            sets.Add(new BeatmapSet
            {
                BeatmapSetID = i + 1,
                Directory = $"Z:\\synth\\set_{i:D5}",
                Title = $"Synthetic Title {i:D5}",
                TitleUnicode = $"{unicodeTitles[i % unicodeTitles.Length]} #{i:D5}",
                Artist = $"Synthetic Artist {i % 200}",
                ArtistUnicode = unicodeArtists[i % unicodeArtists.Length],
                Creator = "Fixture",
                Difficulties = diffs
            });
        }
        return sets;
    }
}
