#nullable enable

using Microsoft.Xna.Framework;
using Nullscent.IO;
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nullscent;

internal static class ThemeSerializer
{
    internal const int CurrentSchemaVersion = 1;
    internal const int MaxBytes = 16 * 1024;
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }

    private sealed record Document(
        int? SchemaVersion,
        string? Name,
        ColorsDocument? Colors,
        UiDensity? Density,
        bool? ReducedMotion,
        float? TypographyScale);

    private sealed record ColorsDocument(string? Accent, string? Canvas, string? Panel);

    internal static string Serialize(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        theme.Validate();
        var doc = new Document(
            CurrentSchemaVersion,
            theme.Name.Trim(),
            new ColorsDocument(
                FormatColor(theme.Colors.BrandAccent),
                FormatColor(theme.Colors.Canvas),
                FormatColor(theme.Colors.Panel)),
            theme.Density,
            theme.ReducedMotion,
            theme.TypographyScale);
        return JsonSerializer.Serialize(doc, Options);
    }

    internal static UiTheme Deserialize(string json)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw new ArgumentException("El archivo de tema supera el tamaño máximo permitido (16 KiB).");

        Document doc;
        try
        {
            doc = JsonSerializer.Deserialize<Document>(json, Options)
                ?? throw new ArgumentException("El archivo de tema está vacío.");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("El archivo de tema no tiene un formato JSON válido.", ex);
        }

        if (doc.SchemaVersion != CurrentSchemaVersion)
            throw new ArgumentException("Versión de esquema de tema no soportada.");
        if (string.IsNullOrWhiteSpace(doc.Name))
            throw new ArgumentException("Falta el nombre del tema.");
        if (doc.Colors is null)
            throw new ArgumentException("Faltan los colores del tema.");
        if (!doc.Density.HasValue)
            throw new ArgumentException("Falta la densidad del tema.");
        if (!doc.ReducedMotion.HasValue)
            throw new ArgumentException("Falta la preferencia de movimiento reducido.");
        if (!doc.TypographyScale.HasValue)
            throw new ArgumentException("Falta la escala tipográfica del tema.");

        var palette = new UiPalette(
            ParseColor(doc.Colors.Accent),
            ParseColor(doc.Colors.Canvas),
            ParseColor(doc.Colors.Panel));
        var theme = new UiTheme(
            doc.Name.Trim(),
            palette,
            doc.Density.Value,
            doc.ReducedMotion.Value,
            doc.TypographyScale.Value);
        theme.Validate();
        return theme;
    }

    internal static UiTheme Import(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Ruta de tema no válida.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes)
            throw new ArgumentException("El archivo de tema supera el tamaño máximo permitido (16 KiB).");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Deserialize(reader.ReadToEnd());
    }

    /// <summary>
    /// Exports a theme atomically without overwriting existing files and refuses to write inside osu!stable.
    /// </summary>
    internal static void Export(string path, UiTheme theme, string? blockedRoot = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Ruta de exportación no válida.");

        string target = Path.GetFullPath(path);
        if (!string.IsNullOrWhiteSpace(blockedRoot))
        {
            string blocked = Path.GetFullPath(blockedRoot);
            if (StableLibrary.Contains(blocked, target))
                throw new UnauthorizedAccessException("No se permite exportar temas dentro de la carpeta de osu!stable.");
        }

        if (File.Exists(target))
            throw new IOException("Ya existe un archivo con ese nombre; elige otro destino para no sobrescribirlo.");

        string json = Serialize(theme);
        WriteAtomic(target, json, overwrite: false);
    }

    internal static void WriteAtomic(string targetPath, string content, bool overwrite)
    {
        string target = Path.GetFullPath(targetPath);
        string? directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, target, overwrite);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static string FormatColor(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color ParseColor(string? s)
    {
        if (s is null || s.Length != 7 || s[0] != '#')
            throw new ArgumentException("Los colores deben usar el formato exacto #RRGGBB.");

        for (int i = 1; i < 7; i++)
        {
            if (!Uri.IsHexDigit(s[i]))
                throw new ArgumentException("Los colores deben usar dígitos hexadecimales #RRGGBB sin espacios.");
        }

        byte r = byte.Parse(s.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        byte g = byte.Parse(s.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        byte b = byte.Parse(s.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return new Color(r, g, b);
    }
}
