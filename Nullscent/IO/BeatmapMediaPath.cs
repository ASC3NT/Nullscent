using System;
using System.IO;

namespace Nullscent.IO;

internal static class BeatmapMediaPath
{
    internal static string Resolve(string directory, string filename)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(filename) || Path.IsPathRooted(filename))
            return string.Empty;
        try
        {
            string path = Path.GetFullPath(filename, Path.GetFullPath(directory));
            return StableLibrary.Contains(directory, path) ? path : string.Empty;
        }
        catch (ArgumentException) { return string.Empty; }
    }
}
