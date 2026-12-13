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
    private Task<ImportResult>? _import;

    public event Action<string>? OnBeatmapImported;
    public event Action<SkinValidation>? OnSkinImported;
    public event Action<string>? OnImportError;
    public event Action<string>? OnImportNotice;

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

    public void ImportFile(string filePath) => _pending.Enqueue(filePath);

    // Only called from the menu; the worker never activates a skin or touches graphics.
    internal void Update(StableLibrary? library)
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
        if (_import != null || !_pending.TryDequeue(out string? file)) return;
        var mode = _skinCatalog.CompatibilityMode;
        _import = Task.Run(() =>
        {
            try { return ImportArchive(file, _songsDirectory, _skinsDirectory, library, mode); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Import] {Path.GetFileName(file)}: {ex}");
                return new ImportResult(Error: $"No se pudo importar {Path.GetFileName(file)}: {ex.Message}");
            }
        });
    }

    internal sealed record ImportResult(string? Beats = null, SkinValidation? Skin = null, string? Notice = null, string? Error = null);

    internal static ImportResult ImportArchive(string source, string songs, string skins, StableLibrary? library,
        LegacySkinCompatibilityMode mode = LegacySkinCompatibilityMode.Stable)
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
        if (!skin && ContainsKnownMap(source, extension, songs, library?.Songs))
            return new ImportResult(Notice: "El paquete contiene un mapa que ya está en la biblioteca. No se extrajo nada.");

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
            else
                ZipFile.ExtractToDirectory(source, stage);

            string root = stage;
            while (!Directory.EnumerateFiles(root).Any() && Directory.GetDirectories(root) is { Length: 1 } children)
                root = children[0];

            var diagnosticCatalog = new SkinCatalog(targetRoot, compatibilityMode: mode);
            if (File.Exists(Path.Combine(root, ".nullscent-content-id")))
                throw new InvalidDataException("El paquete contiene metadatos internos de importación.");
            if (skin && diagnosticCatalog.Validate(root) is { Status: SkinValidity.Invalid } invalid)
                throw new InvalidDataException(invalid.Summary);
            if (!skin && !StableLibrary.EnumerateMaps(root)
                    .Any(file => Beatmap.BeatmapParser.ParseMetadataOnly(file).Metadata.Mode == 3))
                throw new InvalidDataException("El paquete no contiene mapas de osu!mania.");

            string fingerprint = skin ? Fingerprint(root) : string.Empty;
            string? externalRoot = skin ? library?.Skins : library?.Songs;
            if (skin && (HasMatchingContents(targetRoot, fingerprint) || HasMatchingContents(externalRoot, fingerprint)))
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
            return skin ? new ImportResult(Skin: diagnosticCatalog.Validate(target)) : new ImportResult(Beats: target);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static bool ContainsKnownMap(string source, string extension, string localSongs, string? externalSongs)
    {
        var candidates = new Dictionary<long, HashSet<string>>();
        if (extension == ".osu")
            AddCandidate(new FileInfo(source).Length, MapHash(source));
        else
        {
            using var archive = ZipFile.OpenRead(source);
            foreach (var chart in archive.Entries.Where(entry => entry.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)))
            {
                string entryPath = chart.FullName.Replace('\\', '/');
                if (Path.IsPathRooted(entryPath) || entryPath.Split('/').Contains(".."))
                    throw new InvalidDataException("El archivo contiene una ruta de mapa no válida.");
                using var stream = chart.Open();
                AddCandidate(chart.Length, Convert.ToHexString(SHA256.HashData(stream)));
            }
        }

        foreach (string folder in new[] { localSongs, externalSongs }.OfType<string>())
        {
            foreach (string chart in StableLibrary.EnumerateMaps(folder))
            {
                if (candidates.TryGetValue(new FileInfo(chart).Length, out var hashes) && hashes.Contains(MapHash(chart)))
                    return true;
            }
        }
        return false;

        void AddCandidate(long length, string hash)
        {
            if (!candidates.TryGetValue(length, out var hashes))
                candidates[length] = hashes = new HashSet<string>(StringComparer.Ordinal);
            hashes.Add(hash);
        }
    }

    private static string MapHash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool HasMatchingContents(string? root, string fingerprint)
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
                if (Fingerprint(directory) == fingerprint)
                    return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }

    private static string Fingerprint(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint };
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in Directory.EnumerateFiles(directory, "*", options).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetRelativePath(directory, file).ToUpperInvariant();
            if (name == ".NULLSCENT-CONTENT-ID") continue;
            digest.AppendData(System.Text.Encoding.UTF8.GetBytes(name + "\0"));
            using var stream = File.OpenRead(file);
            digest.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
}
