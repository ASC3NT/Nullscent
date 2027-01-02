#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Nullscent.Core.Library
{
    internal sealed class NullscentFolderLibraryProvider : ILibraryProvider
    {
        private static readonly IReadOnlyDictionary<string, List<string>> EmptyCollections =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public string ProviderId { get; }
        public string DisplayName { get; }
        public LibraryProviderKind Kind { get; }
        public string RootPath { get; }
        public bool IsReadOnly { get; }

        public NullscentFolderLibraryProvider(string rootPath, bool isCustomFolder = false)
        {
            RootPath = rootPath;
            Kind = isCustomFolder ? LibraryProviderKind.CustomFolder : LibraryProviderKind.NullscentLocal;
            ProviderId = isCustomFolder ? $"folder:{rootPath.ToLowerInvariant()}" : "nullscent:local";
            DisplayName = isCustomFolder ? Path.GetFileName(rootPath) : "Biblioteca Nullscent";
            IsReadOnly = isCustomFolder;
        }

        public LibraryProviderHealth CheckHealth(out string? diagnostic)
        {
            if (string.IsNullOrWhiteSpace(RootPath) || !Directory.Exists(RootPath))
            {
                diagnostic = $"Carpeta inaccesible o desconectada: {RootPath}";
                return LibraryProviderHealth.Offline;
            }
            diagnostic = null;
            return LibraryProviderHealth.Online;
        }

        public IReadOnlyDictionary<string, List<string>> ReadCollectionsByHash(CancellationToken cancellation) => EmptyCollections;
    }

    /// <summary>
    /// Proveedor estrictamente solo lectura para osu!stable (Songs + osu!.db + collection.db).
    /// </summary>
    internal sealed class OsuStableLibraryProvider : ILibraryProvider
    {
        public string ProviderId => "osu:stable";
        public string DisplayName => "osu!stable (solo lectura)";
        public LibraryProviderKind Kind => LibraryProviderKind.OsuStable;
        public string RootPath { get; }
        public string? StableInstallRoot { get; }
        public string? OsuDbPath { get; }
        public string? CollectionDbPath { get; }
        public bool IsReadOnly => true;

        public OsuStableLibraryProvider(string songsRoot, string? osuDbPath = null)
        {
            RootPath = songsRoot;
            OsuDbPath = osuDbPath;
            StableInstallRoot = !string.IsNullOrWhiteSpace(osuDbPath) ? Path.GetDirectoryName(osuDbPath) : null;
            CollectionDbPath = !string.IsNullOrWhiteSpace(StableInstallRoot)
                ? Path.Combine(StableInstallRoot, "collection.db")
                : null;
        }

        public LibraryProviderHealth CheckHealth(out string? diagnostic)
        {
            if (string.IsNullOrWhiteSpace(RootPath) || !Directory.Exists(RootPath))
            {
                diagnostic = $"Biblioteca osu!stable desconectada o inaccesible: {RootPath}";
                return LibraryProviderHealth.Offline;
            }
            if (!string.IsNullOrWhiteSpace(OsuDbPath) && !File.Exists(OsuDbPath))
            {
                diagnostic = "osu!.db no encontrado; usando lectura incremental de archivos .osu.";
                return LibraryProviderHealth.Degraded;
            }
            diagnostic = null;
            return LibraryProviderHealth.Online;
        }

        public IReadOnlyDictionary<string, List<string>> ReadCollectionsByHash(CancellationToken cancellation)
        {
            if (string.IsNullOrWhiteSpace(CollectionDbPath))
                return new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            return StableCollectionDatabase.Read(CollectionDbPath, cancellation).CollectionsByHash;
        }
    }

    /// <summary>
    /// Proveedor estrictamente solo lectura para detección y diagnóstico de osu!lazer (client.realm + files/).
    /// No abre client.realm en modo escritura ni añade dependencia nativa de Realm Core; expone el estado real
    /// y la compatibilidad verificada en osu!lazer (schema_version 53, almacenamiento por SHA-256 en files/).
    /// </summary>
    internal sealed class OsuLazerLibraryProvider : ILibraryProvider
    {
        private static readonly IReadOnlyDictionary<string, List<string>> EmptyCollections =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public string ProviderId => "osu:lazer";
        public string DisplayName => "osu!lazer (solo lectura)";
        public LibraryProviderKind Kind => LibraryProviderKind.OsuLazer;
        public string RootPath { get; }
        public string RealmPath => Path.Combine(RootPath, "client.realm");
        public string FilesDirectory => Path.Combine(RootPath, "files");
        public bool IsReadOnly => true;

        public OsuLazerLibraryProvider(string lazerRoot)
        {
            RootPath = lazerRoot;
        }

        /// <summary>
        /// Resuelve la ruta física de un blob content-addressed de osu!lazer: files/&lt;h[0]&gt;/&lt;h[0..2]&gt;/&lt;sha256&gt;.
        /// </summary>
        public string? ResolveHashedFilePath(string sha256)
        {
            if (string.IsNullOrWhiteSpace(sha256) || sha256.Length < 4)
                return null;
            string clean = sha256.Trim().ToLowerInvariant();
            foreach (char c in clean)
                if (!char.IsAsciiHexDigit(c)) return null;
            return Path.Combine(FilesDirectory, clean[..1], clean[..2], clean);
        }

        public LibraryProviderHealth CheckHealth(out string? diagnostic)
        {
            if (string.IsNullOrWhiteSpace(RootPath) || !Directory.Exists(RootPath))
            {
                diagnostic = $"Carpeta de osu!lazer no encontrada: {RootPath}";
                return LibraryProviderHealth.Offline;
            }
            bool hasRealm = File.Exists(RealmPath);
            bool hasFiles = Directory.Exists(FilesDirectory);
            if (!hasRealm || !hasFiles)
            {
                diagnostic = "La carpeta no contiene client.realm y files/ de osu!lazer.";
                return LibraryProviderHealth.Offline;
            }

            // Verificar sin bloquear ni escribir si osu!lazer mantiene lock activo
            string lockPath = RealmPath + ".lock";
            bool lockExists = File.Exists(lockPath);
            diagnostic = lockExists
                ? "osu!lazer detectado (client.realm + files/ por SHA-256). Lectura directa de client.realm (Realm v20 / schema 53) diferida para evitar bloqueos concurrentes y dependencia nativa pesada."
                : "osu!lazer detectado (client.realm + files/ por SHA-256). Lector nativo de Realm diferido (requiere adaptador Realm Core solo lectura sin modificar client.realm).";
            return LibraryProviderHealth.UnsupportedFormat;
        }

        public IReadOnlyDictionary<string, List<string>> ReadCollectionsByHash(CancellationToken cancellation) => EmptyCollections;
    }
}
