#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Nullscent.Core.Library
{
    /// <summary>
    /// Lector estrictamente solo lectura de collection.db de osu!stable.
    /// Formato verificado en osu!lazer LegacyCollectionImporter.cs (Int32 Version, Int32 Count,
    /// luego por colección: ULEB128 string Name, Int32 MapCount, MapCount * ULEB128 string MD5Hash).
    /// Nunca modifica, bloquea exclusivamente ni migra el archivo de osu!stable.
    /// </summary>
    public static class StableCollectionDatabase
    {
        public sealed record CollectionReadResult(
            Dictionary<string, List<string>> CollectionsByHash,
            int CollectionCount,
            int TotalMappings,
            long BytesRead);

        public static CollectionReadResult Read(string collectionDbPath, CancellationToken cancellation = default)
        {
            var byHash = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(collectionDbPath) || !File.Exists(collectionDbPath))
                return new CollectionReadResult(byHash, 0, 0, 0);

            try
            {
                using var stream = new FileStream(
                    collectionDbPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 64 * 1024,
                    FileOptions.SequentialScan);
                long fileBytes = stream.Length;
                using var reader = new BinaryReader(stream, Encoding.UTF8);

                if (fileBytes < 8)
                    return new CollectionReadResult(byHash, 0, 0, fileBytes);

                _ = reader.ReadInt32(); // Version (descartada al leer, igual que LegacyCollectionImporter)
                int collectionCount = reader.ReadInt32();
                if (collectionCount < 0 || collectionCount > 100_000)
                    return new CollectionReadResult(byHash, 0, 0, fileBytes);

                int totalMappings = 0;
                for (int i = 0; i < collectionCount; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = ReadOsuString(reader).Trim();
                    int mapCount = reader.ReadInt32();
                    if (mapCount < 0 || mapCount > 2_000_000)
                        break;

                    for (int j = 0; j < mapCount; j++)
                    {
                        string hash = ReadOsuString(reader);
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(hash))
                            continue;

                        if (!byHash.TryGetValue(hash, out var list))
                        {
                            list = new List<string>(2);
                            byHash[hash] = list;
                        }
                        if (!list.Exists(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        {
                            list.Add(name);
                            totalMappings++;
                        }
                    }
                }

                return new CollectionReadResult(byHash, collectionCount, totalMappings, fileBytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException or UnauthorizedAccessException or FormatException)
            {
                Console.WriteLine($"[StableCollectionDatabase] collection.db unavailable ({ex.GetType().Name}); skipping collections.");
                byHash.Clear();
                return new CollectionReadResult(byHash, 0, 0, 0);
            }
        }

        private static string ReadOsuString(BinaryReader reader)
        {
            byte marker = reader.ReadByte();
            if (marker == 0x00)
                return string.Empty;
            if (marker != 0x0B)
                throw new InvalidDataException($"Invalid osu! string marker 0x{marker:X2}.");
            int length = reader.Read7BitEncodedInt();
            if (length < 0 || length > 65_536)
                throw new InvalidDataException($"Invalid osu! string length {length}.");
            if (length == 0)
                return string.Empty;
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
                throw new EndOfStreamException();
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
