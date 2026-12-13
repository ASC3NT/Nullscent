#nullable enable

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Nullscent.IO;
using Nullscent.Skin;
using Nullscent.UI;

namespace Nullscent.Core;

internal static class LibrarySelfTests
{
    public static void RunAll()
    {
        string root = Path.Combine(Path.GetTempPath(), "nullscent-library-" + Guid.NewGuid().ToString("N"));
        string songs = Path.Combine(root, "localSongs");
        string skins = Path.Combine(root, "localSkins");
        string stable = Path.Combine(root, "osu!");
        string stableSongs = Path.Combine(root, "customSongs");
        string stableSkins = Path.Combine(stable, "Skins");
        Directory.CreateDirectory(songs);
        Directory.CreateDirectory(skins);
        Directory.CreateDirectory(stableSongs);
        Directory.CreateDirectory(stableSkins);
        try
        {
            File.WriteAllText(Path.Combine(stable, $"osu!.{Environment.UserName}.cfg"), "OtherSetting = ignored\nBeatmapDirectory = ../customSongs\n");
            var library = StableLibrary.Open(stable);
            Check(library.Songs == stableSongs && library.Skins == stableSkins, "custom Songs location");
            Check(library.Overlaps(Path.Combine(stableSongs, "nested")) && !library.Overlaps(songs), "external write roots");
            string link = Path.Combine(root, "localAlias");
            try
            {
                Directory.CreateSymbolicLink(link, stableSongs);
                Check(library.Overlaps(link), "symbolic link is not a write bypass");
                Directory.Delete(link);
            }
            catch (IOException) { }

            string localSet = Directory.CreateDirectory(Path.Combine(songs, "Set")).FullName;
            string externalSet = Directory.CreateDirectory(Path.Combine(stableSongs, "Set")).FullName;
            string mania = Map(mode: 3, start: 300);
            File.WriteAllText(Path.Combine(localSet, "a.osu"), mania);
            File.WriteAllText(Path.Combine(externalSet, "duplicate.osu"), mania);
            File.WriteAllText(Path.Combine(externalSet, "b.osu"), Map(mode: 3, start: 600));
            File.WriteAllText(Path.Combine(externalSet, "std.osu"), Map(mode: 0, start: 600));
            File.WriteAllBytes(Path.Combine(localSet, "audio.wav"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(externalSet, "audio.wav"), [4, 5]);
            string externalSkin = Directory.CreateDirectory(Path.Combine(stableSkins, "External")).FullName;
            File.WriteAllText(Path.Combine(externalSkin, "skin.ini"), "[Mania]\nKeys: 4\n");
            File.WriteAllBytes(Path.Combine(externalSkin, "mania-note1.png"), [1, 2, 3]);

            string snapshot = Snapshot(stable) + Snapshot(stableSongs);
            var first = BeatmapScanner.ScanLibrariesAsync(songs, library.Songs).GetAwaiter().GetResult();
            Check(first.SelectMany(set => set.Difficulties).Count() == 2, "only mania, deduped by hash");
            string cachePath = Path.Combine(root, "beatmap-cache.json");
            var index = new BeatmapLibraryIndex(cachePath);
            Check(ReferenceEquals(index.Load(songs, library.Songs), index.Load(songs, library.Songs)), "shared in-flight index");
            var initialCached = index.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(File.Exists(cachePath) && initialCached.SelectMany(set => set.Difficulties).Count() == 2,
                "first scan persists beatmap cache on disk");

            // Simulate full app restart with a fresh BeatmapLibraryIndex instance pointing at the same cache file.
            var restartedIndex = new BeatmapLibraryIndex(cachePath);
            var warmLoaded = restartedIndex.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(warmLoaded.SelectMany(set => set.Difficulties).Count() == 2,
                "restart loads beatmaps directly from persistent disk cache");

            // Adding a local map and pressing F5 (Invalidate) must incrementally pick up the new map.
            File.WriteAllText(Path.Combine(localSet, "added.osu"), Map(mode: 3, start: 750));
            restartedIndex.Invalidate();
            var refreshed = restartedIndex.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(refreshed.SelectMany(set => set.Difficulties).Count() == 3,
                "F5 incremental rescan detects newly added beatmap and updates cache");
            File.Delete(Path.Combine(localSet, "added.osu"));
            restartedIndex.Invalidate();
            var restored = restartedIndex.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(restored.SelectMany(set => set.Difficulties).Count() == 2,
                "F5 incremental rescan removes deleted beatmap from cache");
            index.Invalidate();

            var catalog = new SkinCatalog(skins);
            catalog.SetExternalRoot(library.Skins);
            catalog.Refresh();
            Check(catalog.Entries.Any(entry => entry.Directory == externalSkin), "external skin discovered");
            Check(catalog.Root == skins, "external skins never change the write destination");

            var externalDirect = FileDropManager.ImportArchive(Path.Combine(externalSet, "b.osu"), songs, skins, library);
            Check(externalDirect.Notice != null, "direct external map is never copied");
            string externalCopy = Path.Combine(root, "DifferentName.osz");
            WriteArchive(externalCopy, "renamed.osu", mania);
            Check(FileDropManager.ImportArchive(externalCopy, songs, skins, library).Notice != null &&
                Directory.GetDirectories(songs).Length == 1, "repacked external map is not installed");

            string archive = Path.Combine(root, "Package.osz");
            WriteArchive(archive, "map.osu", Map(3, 900));
            var imported = FileDropManager.ImportArchive(archive, songs, skins, library);
            Check(imported.Beats != null && FileDropManager.ImportArchive(archive, songs, skins, library).Notice != null,
                "same package is not duplicated");
            string originalBytes = File.ReadAllText(Path.Combine(imported.Beats!, "map.osu"));

            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            string sameName = Path.Combine(other, "Package.osz");
            WriteArchive(sameName, "map.osu", Map(3, 1300));
            var otherImport = FileDropManager.ImportArchive(sameName, songs, skins, library);
            Check(otherImport.Beats != imported.Beats &&
                File.ReadAllText(Path.Combine(imported.Beats!, "map.osu")) == originalBytes, "same name never overwrites");

            string invalid = Path.Combine(root, "Broken.osz");
            WriteArchive(invalid, "../escape.osu", Map(3, 1888));
            ExpectFailure(() => FileDropManager.ImportArchive(invalid, songs, skins, library));
            ExpectFailure(() => FileDropManager.ImportArchive(archive, stableSongs, skins, library));
            Check(!Directory.EnumerateDirectories(songs, ".import-*").Any(), "no partial publication");
            Check(Snapshot(stable) + Snapshot(stableSongs) == snapshot, "no external file added, removed or changed");
            Console.WriteLine("[LibraryTests] Read-only, custom path, indexing, duplicate and transaction checks passed.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static string Map(int mode, int start) => $"""
        osu file format v14

        [General]
        AudioFilename:audio.wav
        Mode:{mode}
        [Metadata]
        Title:Synthetic fixture
        Artist:Nullscent test
        Creator:Test
        Version:fixture
        BeatmapSetID:1
        [Difficulty]
        CircleSize:4
        OverallDifficulty:5
        [TimingPoints]
        0,500,4,1,0,100,1,0
        [HitObjects]
        64,192,{start},1,0
        192,192,{start + 250},1,0
        """;

    private static void WriteArchive(string path, string chartPath, string chart)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(chartPath).Open())) writer.Write(chart);
        using var audio = archive.CreateEntry("audio.wav").Open();
        audio.WriteByte(7);
    }

    private static string Snapshot(string root) => string.Join(Environment.NewLine,
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order().Select(file =>
            Path.GetRelativePath(root, file) + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));

    private static void ExpectFailure(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
        throw new InvalidOperationException("An unsafe import did not fail.");
    }

    private static void Check(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException("Library regression: " + scenario);
    }
}
