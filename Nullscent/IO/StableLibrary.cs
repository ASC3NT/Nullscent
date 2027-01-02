#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Nullscent.IO;

internal sealed record StableLibrary(string Root, string? Songs, string? Skins)
{
    internal string DatabasePath => Path.Combine(Root, "osu!.db");

    internal static string? DetectDefaultPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string[] candidates =
        {
            string.IsNullOrWhiteSpace(localAppData) ? "" : Path.Combine(localAppData, "osu!"),
            @"C:\osu!",
            string.IsNullOrWhiteSpace(progFilesX86) ? "" : Path.Combine(progFilesX86, "osu!")
        };

        foreach (string dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            if (File.Exists(Path.Combine(dir, "osu!.exe")) || File.Exists(Path.Combine(dir, "scores.db")) || Directory.Exists(Path.Combine(dir, "Songs")))
                return dir;
        }
        return null;
    }

    internal static StableLibrary Open(string value)
    {
        string path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')));
        if (File.Exists(path) && Path.GetFileName(path).Equals("osu!.exe", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException("No se encontró la carpeta de osu!stable.");

        string songs = Path.Combine(path, "Songs");
        string settings = Path.Combine(path, $"osu!.{Environment.UserName}.cfg");
        if (File.Exists(settings))
        {
            // Only consume the configured Songs path from the settings file.
            using var stream = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                int separator = line.IndexOf('=');
                if (separator < 0 || !line[..separator].Trim().Equals("BeatmapDirectory", StringComparison.OrdinalIgnoreCase))
                    continue;
                string configured = line[(separator + 1)..].Trim().Trim('"');
                if (configured.Length > 0)
                    songs = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured), path);
                break;
            }
        }

        string skins = Path.Combine(path, "Skins");
        if (!Directory.Exists(songs) && !Directory.Exists(skins))
            throw new InvalidDataException("La ruta no contiene Songs ni Skins de osu!stable.");
        return new StableLibrary(path, Directory.Exists(songs) ? songs : null, Directory.Exists(skins) ? skins : null);
    }

    internal static bool Contains(string parent, string child)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal bool Overlaps(string localRoot) =>
        new[] { Root, Songs, Skins }.OfType<string>()
            .Any(folder => Contains(folder, localRoot) || Contains(localRoot, folder) ||
                Contains(ResolveLinks(folder), ResolveLinks(localRoot)) || Contains(ResolveLinks(localRoot), ResolveLinks(folder)));

    internal static string ResolveLinks(string path)
    {
        path = Path.GetFullPath(path);
        string root = Path.GetPathRoot(path)!;
        foreach (string segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(root, segment);
            var directory = new DirectoryInfo(next);
            root = directory.Exists ? directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next : next;
        }
        return root;
    }

    internal static IEnumerable<string> EnumerateMaps(string root) =>
        EnumerateMapFiles(root).Select(file => file.FullName);

    internal static IEnumerable<FileInfo> EnumerateMapFiles(string root)
    {
        if (!Directory.Exists(root)) yield break;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
            {
                if (entry is FileInfo file && file.Extension.Equals(".osu", StringComparison.OrdinalIgnoreCase))
                    yield return file;
                else if (entry is DirectoryInfo && !entry.Name.StartsWith(".import-", StringComparison.OrdinalIgnoreCase))
                    pending.Push(entry.FullName);
            }
        }
    }
}
