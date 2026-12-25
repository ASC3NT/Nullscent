#nullable enable

using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Nullscent.Rulesets.Mania.Replays
{
    /// <summary>
    /// Native Nullscent Replay (.nsr) codec: 4-byte magic ("NSR1") + GZip-compressed compact JSON payload.
    /// </summary>
    internal static class NsrReplayCodec
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("NSR1");
        private const int MaxPayloadBytes = 32 * 1024 * 1024;
        private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

        public static string GetReplaysDirectory()
        {
            string localDir = Path.Combine(AppContext.BaseDirectory, "Replays");
            try
            {
                Directory.CreateDirectory(localDir);
                string probe = Path.Combine(localDir, $".probe-{Guid.NewGuid():N}.tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return localDir;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nullscent", "Replays");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        public static void Save(string path, ManiaReplay replay)
        {
            if (replay == null) throw new ArgumentNullException(nameof(replay));
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(Magic, 0, Magic.Length);
                    using (var gz = new GZipStream(fs, CompressionLevel.Optimal, leaveOpen: true))
                    {
                        JsonSerializer.Serialize(gz, replay, CompactJson);
                    }
                    fs.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); } catch { }
            }
        }

        public static ManiaReplay Load(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Decode(fs);
        }

        public static ManiaReplay Decode(Stream stream)
        {
            Span<byte> header = stackalloc byte[4];
            int read = stream.Read(header);
            if (read != 4 || !header.SequenceEqual(Magic))
                throw new InvalidDataException("El archivo no es un replay .nsr válido de Nullscent.");

            using var gz = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[8192];
            int total = 0;
            while (true)
            {
                int n = gz.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                total += n;
                if (total > MaxPayloadBytes)
                    throw new InvalidDataException("El replay .nsr excede el tamaño máximo permitido.");
                ms.Write(buffer, 0, n);
            }

            ms.Position = 0;
            var replay = JsonSerializer.Deserialize<ManiaReplay>(ms)
                ?? throw new InvalidDataException("Contenido vacío en el replay .nsr.");
            replay.SourceFormat = "nsr";
            replay.Frames ??= new();
            return replay;
        }
    }
}
