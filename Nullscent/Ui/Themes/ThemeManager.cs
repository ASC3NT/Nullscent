#nullable enable

using Microsoft.Xna.Framework;
using System;
using System.IO;

namespace Nullscent;

/// <summary>
/// Manages active theme persistence, live preview/rollback, presets, and safe import/export.
/// Uses an isolated local path independent of settings.json and external osu!stable libraries.
/// </summary>
internal sealed class ThemeManager
{
    internal static readonly UiTheme LightPreset = new(
        "Claro",
        new UiPalette(
            accent: new Color(24, 134, 88),
            canvas: new Color(238, 241, 246),
            panel: new Color(250, 251, 253)));

    internal static readonly UiTheme SlatePreset = new(
        "Pizarra",
        new UiPalette(
            accent: new Color(76, 178, 224),
            canvas: new Color(14, 17, 24),
            panel: new Color(29, 34, 44)));

    internal static readonly (string Name, Color Color)[] AccentChoices =
    {
        ("Verde Nullscent", new Color(60, 190, 130)),
        ("Cian", new Color(64, 182, 224)),
        ("Ámbar", new Color(224, 168, 64)),
        ("Coral", new Color(228, 108, 124)),
        ("Violeta", new Color(156, 128, 232))
    };

    private readonly string _activePath;
    private UiTheme? _previewOriginal;

    internal string ActivePath => _activePath;
    internal bool HasPendingPreview => _previewOriginal is not null;

    internal ThemeManager(string activePath)
    {
        if (string.IsNullOrWhiteSpace(activePath))
            throw new ArgumentException("Se requiere una ruta local para guardar el tema activo.");
        _activePath = Path.GetFullPath(activePath);
    }

    internal static string ResolveDefaultPath()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "theme.json");
        try
        {
            string? dir = Path.GetDirectoryName(local);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                return local;
        }
        catch { }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Nullscent", "theme.json");
    }

    /// <summary>
    /// Loads the saved active theme on startup. If missing, applies Default.
    /// If corrupted, preserves the original file untouched, applies Default, and reports a warning.
    /// </summary>
    internal UiTheme LoadOrDefault(out string? warning)
    {
        warning = null;
        if (!File.Exists(_activePath))
        {
            UiTheme.Apply(UiTheme.Default);
            return UiTheme.Default;
        }

        try
        {
            UiTheme loaded = ThemeSerializer.Import(_activePath);
            UiTheme.Apply(loaded);
            return loaded;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            warning = $"No se pudo cargar el tema guardado ({ex.Message}). Se conservó el archivo original y se aplicó el tema por defecto.";
            Console.WriteLine($"[ThemeManager] {warning}");
            UiTheme.Apply(UiTheme.Default);
            return UiTheme.Default;
        }
    }

    internal void Preview(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        theme.Validate();
        _previewOriginal ??= UiTheme.Current;
        UiTheme.Apply(theme);
    }

    internal bool CancelPreview()
    {
        if (_previewOriginal is null) return false;
        UiTheme restore = _previewOriginal;
        _previewOriginal = null;
        UiTheme.Apply(restore);
        return true;
    }

    internal void Apply(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        theme.Validate();
        string json = ThemeSerializer.Serialize(theme);
        ThemeSerializer.WriteAtomic(_activePath, json, overwrite: true);
        _previewOriginal = null;
        UiTheme.Apply(theme);
    }

    internal void Reset() => Apply(UiTheme.Default);

    internal UiTheme ImportAndPreview(string path)
    {
        UiTheme imported = ThemeSerializer.Import(path);
        Preview(imported);
        return imported;
    }

    internal void ExportCurrent(string path, string? blockedRoot = null) =>
        ThemeSerializer.Export(path, UiTheme.Current, blockedRoot);
}
