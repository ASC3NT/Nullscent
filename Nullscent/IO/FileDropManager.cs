#nullable enable

using Microsoft.Xna.Framework;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Nullscent.Skin;

namespace Nullscent.IO;

public sealed class FileDropManager
{
    private readonly string _songsDirectory;
    private readonly string _skinsDirectory;
    private readonly SkinCatalog _skinCatalog;
    private readonly ConcurrentQueue<string> _pending = new();
    private int _deferredNotified;
    private Task<ImportResult>? _import;

    public event Action<string>? OnBeatmapImported;
    public event Action<string>? OnSkinImported;
    public event Action<string>? OnImportError;
    public event Action<string>? OnImportNotice;
    public event Action<string>? OnImportStarted;
    public event Action? OnImportDeferred;

    public FileDropManager(GameWindow window, string songsDirectory, string skinsDirectory, SkinCatalog skinCatalog)
    {
        _songsDirectory = Path.GetFullPath(songsDirectory);
        _skinsDirectory = Path.GetFullPath(skinsDirectory);
        _skinCatalog = skinCatalog;

        window.FileDrop += (_, e) =>
        {
            foreach (string file in e.Files)
                ImportFile(file);
        };
    }

    internal bool IsBusy => _import != null || !_pending.IsEmpty;
    internal bool HasPending => !_pending.IsEmpty;
    internal Task ActiveImport => _import ?? Task.CompletedTask;

    public void ImportFile(string filePath) => _pending.Enqueue(filePath);

    internal void NotifyDeferred()
    {
        if (!_pending.IsEmpty && System.Threading.Interlocked.Exchange(ref _deferredNotified, 1) == 0)
            OnImportDeferred?.Invoke();
    }

    // Only called from the menu; the worker never activates a skin or touches graphics.
    internal void Update(StableLibrary? library, bool allowStarting, IReadOnlyList<UI.BeatmapSet>? indexedMaps)
    {
        if (_import?.IsCompleted == true)
        {
            var result = _import.GetAwaiter().GetResult();
            _import = null;
            if (result.Error != null) OnImportError?.Invoke(result.Error);
            else if (result.Skin != null) OnSkinImported?.Invoke(result.Skin);
            else if (result.Beats != null) OnBeatmapImported?.Invoke(result.Beats);
            else if (result.Notice != null) OnImportNotice?.Invoke(result.Notice);
        }
        if (!allowStarting || _import != null || !_pending.TryDequeue(out string? file)) return;
        _deferredNotified = 0;
        OnImportStarted?.Invoke(Path.GetFileName(file));
        var mode = _skinCatalog.CompatibilityMode;
        _import = Task.Run(() =>
        {
            try
            {
                var known = indexedMaps?.SelectMany(set => set.Difficulties).Select(difficulty => difficulty.Hash)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return ImportArchive(file, _songsDirectory, _skinsDirectory, library, mode, known);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Import] {Path.GetFileName(file)}: {ex}");
                return new ImportResult(Error: $"No se pudo importar {Path.GetFileName(file)}: {ex.Message}");
            }
        });
    }

    internal sealed record ImportResult(string? Beats = null, string? Skin = null, string? Notice = null, string? Error = null);

    internal static ImportResult ImportArchive(string source, string songs, string skins, StableLibrary? library,
        LegacySkinCompatibilityMode mode = LegacySkinCompatibilityMode.Stable, IReadOnlySet<string>? knownHashes = null)
    {
        string extension = Path.GetExtension(source).ToLowerInvariant();
        bool skin = extension == ".osk";
        if (!skin && extension is not (".osz" or ".osu"))
            throw new InvalidDataException("Usa un archivo .osz, .osu u .osk.");
        string targetRoot = skin ? skins : songs;
        if (library?.Overlaps(targetRoot) == true)
            throw new IOException("El destino se cruza con la biblioteca de osu!stable de solo lectura.");
        var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(source))!;
        if (library != null && new[] { library.Root, library.Songs, library.Skins }.OfType<string>().Any(folder =>
                StableLibrary.Contains(StableLibrary.ResolveLinks(folder), StableLibrary.ResolveLinks(sourceDirectory))))
            return new ImportResult(Notice: "Los archivos de osu!stable se usan directamente, sin copiarlos.");

        Directory.CreateDirectory(targetRoot);
        using var importLock = new FileStream(Path.Combine(targetRoot, ".nullscent-import.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var duplicates = skin ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) :
            FindDuplicateCharts(source, extension, songs, library, knownHashes);
        if (extension == ".osu" && duplicates.Count > 0)
            return new ImportResult(Notice: "Ese mapa ya está en la biblioteca. No se extrajo nada.");

        string stage = Path.Combine(targetRoot, ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            if (extension == ".osu")
            {
                string filename = Path.GetFileName(source);
                File.Copy(source, Path.Combine(stage, filename));
                var metadata = Beatmap.BeatmapParser.ParseMetadataOnly(Path.Combine(stage, filename));
                string sourceFolder = Path.GetDirectoryName(Path.GetFullPath(source))!;
                string audio = Path.GetFullPath(metadata.Metadata.AudioFilename ?? "", sourceFolder);
                if (!StableLibrary.Contains(sourceFolder, audio) || !File.Exists(audio) ||
                    (File.GetAttributes(audio) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Falta el audio del mapa. Importa el .osz completo.");
                string outputAudio = Path.Combine(stage, Path.GetRelativePath(sourceFolder, audio));
                Directory.CreateDirectory(Path.GetDirectoryName(outputAudio)!);
                File.Copy(audio, outputAudio);
            }
            else if (duplicates.Count == 0)
                ZipFile.ExtractToDirectory(source, stage);
            else
            {
                using var archive = ZipFile.OpenRead(source);
                if (!archive.Entries.Any(entry => entry.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) &&
                    !duplicates.Contains(entry.FullName)))
                    return new ImportResult(Notice: "Los mapas del paquete ya están en la biblioteca. No se extrajo nada.");
                foreach (var entry in archive.Entries)
                {
                    if (duplicates.Contains(entry.FullName)) continue;
                    string destination = Path.GetFullPath(entry.FullName, stage);
                    if (Path.IsPathRooted(entry.FullName) || !StableLibrary.Contains(stage, destination))
                        throw new InvalidDataException("El paquete contiene una ruta no válida.");
                    if (entry.Name.Length == 0)
                        Directory.CreateDirectory(destination);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        entry.ExtractToFile(destination);
                    }
                }
            }

            string root = stage;
            while (!Directory.EnumerateFiles(root).Any() && Directory.GetDirectories(root) is { Length: 1 } children)
                root = children[0];

            if (File.Exists(Path.Combine(root, ".nullscent-content-id")))
                throw new InvalidDataException("El paquete contiene metadatos internos de importación.");
            SkinValidation? skinValidation = skin ? new SkinCatalog(targetRoot, compatibilityMode: mode).Validate(root) : null;
            if (skinValidation is { Status: SkinValidity.Invalid })
                throw new InvalidDataException(skinValidation.Summary);
            if (!skin && !StableLibrary.EnumerateMaps(root)
                    .Any(file => Beatmap.BeatmapParser.ParseMetadataOnly(file).Metadata.Mode == 3))
                throw new InvalidDataException("El paquete no contiene mapas de osu!mania.");

            var skinFiles = skin ? FingerprintFiles(root) : null;
            string fingerprint = skinFiles != null ? Fingerprint(root, skinFiles) : string.Empty;
            if (skinFiles != null && (HasMatchingContents(targetRoot, fingerprint, skinFiles) ||
                HasMatchingContents(library?.Skins, fingerprint, skinFiles)))
                return new ImportResult(Notice: "Ese contenido ya está instalado.");

            string name = Path.GetFileNameWithoutExtension(source).TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith(".import-", StringComparison.OrdinalIgnoreCase))
                name = skin ? "Skin importada" : "Mapa importado";
            string target = Path.Combine(targetRoot, name);
            for (int i = 2; Path.Exists(target); i++)
                target = Path.Combine(targetRoot, $"{name} ({i})");

            if (skin) File.WriteAllText(Path.Combine(root, ".nullscent-content-id"), fingerprint);
            if (library?.Overlaps(targetRoot) == true)
                throw new IOException("El destino no es una carpeta local segura.");
            Directory.Move(root, target); // Same volume; never merge into an existing directory.
            return skin ? new ImportResult(Skin: target) : new ImportResult(Beats: target);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static HashSet<string> FindDuplicateCharts(string source, string extension, string localSongs, StableLibrary? library,
        IReadOnlySet<string>? knownHashes)
    {
        var candidates = new List<(string Name, long Length, string Hash)>();
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (extension == ".osu")
            candidates.Add((Path.GetFileName(source), new FileInfo(source).Length, MapHash(source)));
        else
        {
            using var archive = ZipFile.OpenRead(source);
            foreach (var chart in archive.Entries.Where(entry => entry.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)))
            {
                string entryPath = chart.FullName.Replace('\\', '/');
                if (Path.IsPathRooted(entryPath) || entryPath.Split('/').Contains(".."))
                    throw new InvalidDataException("El archivo contiene una ruta de mapa no válida.");
                using var stream = chart.Open();
                candidates.Add((chart.FullName, chart.Length, Convert.ToHexString(MD5.HashData(stream))));
            }
        }

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (knownHashes != null) existing.UnionWith(knownHashes);
        var sizes = candidates.Select(entry => entry.Length).ToHashSet();
        if (library?.Songs is { } externalSongs && knownHashes == null)
        {
            var hints = StableBeatmapDatabase.Read(library.DatabasePath, externalSongs, default);
            foreach (var chart in StableLibrary.EnumerateMapFiles(externalSongs))
                if (sizes.Contains(chart.Length))
                    existing.Add(hints.TryGetValue(chart.FullName, out var hint) &&
                        hint.Hash.Length > 0 && hint.LastWriteTimeUtcTicks == chart.LastWriteTimeUtc.Ticks
                        ? hint.Hash : MapHash(chart.FullName));
        }
        foreach (var chart in StableLibrary.EnumerateMapFiles(localSongs))
            if (sizes.Contains(chart.Length))
                existing.Add(MapHash(chart.FullName));
        foreach (var candidate in candidates)
            if (!existing.Add(candidate.Hash))
                duplicates.Add(candidate.Name);
        return duplicates;
    }

    private static string MapHash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(MD5.HashData(stream));
    }

    private static bool HasMatchingContents(string? root, string fingerprint, SkinFile[] expected)
    {
        if (!Directory.Exists(root)) return false;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string directory in Directory.EnumerateDirectories(root, "*", options))
        {
            if (Path.GetFileName(directory).StartsWith(".import-", StringComparison.OrdinalIgnoreCase)) continue;
            string marker = Path.Combine(directory, ".nullscent-content-id");
            try
            {
                if (File.Exists(marker) && !File.ReadAllText(marker).Equals(fingerprint, StringComparison.Ordinal))
                    continue;
                // Do not read every image and sound in every installed skin.
                // Only identical names and lengths are candidates for hashing.
                var files = FingerprintFiles(directory);
                if (files.SequenceEqual(expected) && Fingerprint(directory, files) == fingerprint)
                    return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }

    private readonly record struct SkinFile(string RelativePath, long Length)
    {
        public bool Equals(SkinFile other) => Length == other.Length &&
            string.Equals(RelativePath, other.RelativePath, StringComparison.OrdinalIgnoreCase);
        public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(RelativePath), Length);
    }

    private static SkinFile[] FingerprintFiles(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint };
        return new DirectoryInfo(directory).EnumerateFiles("*", options)
            .Select(file => new SkinFile(Path.GetRelativePath(directory, file.FullName), file.Length))
            .Where(file => !file.RelativePath.Equals(".nullscent-content-id", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Fingerprint(string directory, SkinFile[] files)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            string name = file.RelativePath.ToUpperInvariant();
            digest.AppendData(System.Text.Encoding.UTF8.GetBytes(name + "\0"));
            using var stream = File.OpenRead(Path.Combine(directory, file.RelativePath));
            digest.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
}
