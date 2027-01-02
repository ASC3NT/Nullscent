#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Nullscent.UI;

namespace Nullscent.Core.Library
{
    public enum LibraryProviderKind : byte
    {
        NullscentLocal = 0,
        OsuStable = 1,
        OsuLazer = 2,
        CustomFolder = 3
    }

    public enum LibraryProviderHealth : byte
    {
        Online = 0,
        Degraded = 1,
        Offline = 2,
        UnsupportedFormat = 3
    }

    public enum LibrarySortMode : byte
    {
        Artist = 0,
        Title = 1,
        DifficultyAsc = 2,
        DifficultyDesc = 3,
        BpmDesc = 4,
        LengthAsc = 5,
        RecentlyPlayed = 6,
        BestAccuracy = 7,
        MostPlayed = 8
    }

    /// <summary>
    /// Ubicación física concreta de un beatmap en un proveedor de biblioteca.
    /// Permite deduplicar visualmente conservando múltiples copias físicas como respaldo.
    /// </summary>
    public sealed record BeatmapLocation(
        string FilePath,
        string Directory,
        LibraryProviderKind Source,
        string ProviderId,
        long FileLength,
        long LastWriteTimeUtcTicks,
        bool IsAccessible = true);

    public sealed record LibraryProviderStatus(
        string ProviderId,
        string DisplayName,
        LibraryProviderKind Kind,
        string RootPath,
        LibraryProviderHealth Health,
        int IndexedEntries,
        int ReusedFromExternalDb,
        int DiskReads,
        string? DiagnosticMessage = null);

    public sealed class LibraryMetricsSnapshot
    {
        public double TimeToUsableMs { get; init; }
        public double FullIndexMs { get; init; }
        public bool ColdStart { get; init; }
        public int OsuFilesOpened { get; init; }
        public long BytesRead { get; init; }
        public int ExternalDbReused { get; init; }
        public int CacheHits { get; init; }
        public int CacheMisses { get; init; }
        public int IncrementalAdded { get; init; }
        public int IncrementalModified { get; init; }
        public int IncrementalRemoved { get; init; }
        public int OfflineProviders { get; init; }
        public List<LibraryProviderStatus> Providers { get; init; } = new();
    }

    /// <summary>
    /// Contrato modular para proveedores de bibliotecas de beatmaps.
    /// Los proveedores externos deben operar estrictamente en modo solo lectura.
    /// </summary>
    internal interface ILibraryProvider
    {
        string ProviderId { get; }
        string DisplayName { get; }
        LibraryProviderKind Kind { get; }
        string RootPath { get; }
        bool IsReadOnly { get; }
        LibraryProviderHealth CheckHealth(out string? diagnostic);
        IReadOnlyDictionary<string, List<string>> ReadCollectionsByHash(CancellationToken cancellation);
    }
}
