# Referencia de implementación, NO integrada ni compilada

Borrador preparado en aislamiento por Luna. Se guarda como Markdown para no incluirlo en el ejecutable ni necesitar los temporales. Revisar y adaptar, no copiar a ciegas. No se incluye el UiTheme sugerido: YA existe uno en Ui/DesignSystem. No recrear UiDensity ni invocar UiPalette.Apply desde UiTheme.Apply.

- Conservar UiTheme.Validate como única validación de dominio, eliminar duplicación en serializer. Añadir #nullable enable. El esquema de esta propuesta aún no es un contrato publicado.
- Rechazar números de enum, colores con espacios (HexNumber acepta espacios), campos ausentes y versiones no soportadas. Probar archivo >16 KiB y nombre largo. Revisar UTF-8 y mensajes en español.
- Centralizar escritura atómica sin sobrescritura en export. Guardar activa solo en ruta de Nullscent. Asegurar que un diálogo no permita escribir en osu!stable. Manejar errores sin perder la instancia actual ni sobrescribir un corrupto en el arranque.
- En tests restaurar la instancia original en finally y comprobar que colisiones preservan bytes previos. Llamar ThemeSelfTests.RunAll desde la suite Debug. Integrar en Game1 y Ajustes tras pruebas.

## ThemeSerializer.cs
~~~csharp
using Microsoft.Xna.Framework;
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nullscent;

internal static class ThemeSerializer
{
    internal const int MaxBytes = 16 * 1024;
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed record Document(int SchemaVersion, string Name, ColorsDocument Colors, UiDensity Density, bool ReducedMotion, float TypographyScale);
    private sealed record ColorsDocument(string Accent, string Canvas, string Panel);

    internal static string Serialize(UiTheme theme)
    {
        Validate(theme);
        var doc = new Document(1, theme.Name, new(Format(theme.Colors.BrandAccent), Format(theme.Colors.Canvas), Format(theme.Colors.Panel)), theme.Density, theme.ReducedMotion, theme.TypographyScale);
        return JsonSerializer.Serialize(doc, Options);
    }

    internal static UiTheme Deserialize(string json)
    {
        if (json is null || System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new ArgumentException("Theme document exceeds size limit.");
        Document doc;
        try { doc = JsonSerializer.Deserialize<Document>(json, Options) ?? throw new ArgumentException("Empty theme document."); }
        catch (JsonException e) { throw new ArgumentException("Invalid theme document.", e); }
        if (doc.SchemaVersion != 1) throw new ArgumentException("Unsupported theme schema version.");
        if (doc.Colors is null) throw new ArgumentException("Theme colors are required.");
        var theme = new UiTheme(doc.Name, new UiPalette(Parse(doc.Colors.Accent), Parse(doc.Colors.Canvas), Parse(doc.Colors.Panel)), doc.Density, doc.ReducedMotion, doc.TypographyScale);
        Validate(theme);
        return theme;
    }

    internal static UiTheme Import(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes) throw new ArgumentException("Theme file exceeds size limit.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, true);
        return Deserialize(reader.ReadToEnd());
    }

    // Creates a new export and refuses to overwrite an existing file.
    internal static void Export(string path, UiTheme theme)
    {
        string json = Serialize(theme);
        string target = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json, new System.Text.UTF8Encoding(false));
            File.Move(temp, target); // no overwrite: export collisions are preserved
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void Validate(UiTheme theme)
    {
        if (theme is null || theme.Colors is null) throw new ArgumentException("Theme and colors are required.");
        if (string.IsNullOrWhiteSpace(theme.Name) || theme.Name.Length > 64) throw new ArgumentException("Theme name must be 1-64 characters.");
        if (!Enum.IsDefined(theme.Density)) throw new ArgumentException("Invalid density.");
        if (!float.IsFinite(theme.TypographyScale) || theme.TypographyScale is < .9f or > 1.1f) throw new ArgumentException("Typography scale must be between 0.9 and 1.1.");
    }

    private static string Format(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    private static Color Parse(string s)
    {
        if (s is null || s.Length != 7 || s[0] != '#' || !byte.TryParse(s.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r) || !byte.TryParse(s.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g) || !byte.TryParse(s.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
            throw new ArgumentException("Colors must use #RRGGBB.");
        return new Color(r, g, b);
    }
}
~~~
## ThemeManager.cs
~~~csharp
using System;
using System.IO;
using System.Text;

namespace Nullscent;

// The active path is injected by the host; import/export paths are always explicit and separate.
internal sealed class ThemeManager
{
    private readonly string _activePath;
    private UiTheme? _previewOriginal;

    internal ThemeManager(string activePath) => _activePath = string.IsNullOrWhiteSpace(activePath) ? throw new ArgumentException("Active path required.") : Path.GetFullPath(activePath);

    internal UiTheme Load()
    {
        UiTheme theme = File.Exists(_activePath) ? ThemeSerializer.Import(_activePath) : UiTheme.Default;
        UiTheme.Apply(theme);
        return theme;
    }

    internal void Preview(UiTheme theme)
    {
        ThemeSerializer.Validate(theme);
        _previewOriginal ??= UiTheme.Current;
        UiTheme.Apply(theme);
    }

    internal void CancelPreview()
    {
        if (_previewOriginal is null) return;
        UiTheme restore = _previewOriginal;
        _previewOriginal = null;
        UiTheme.Apply(restore);
    }

    internal void Apply(UiTheme theme)
    {
        ThemeSerializer.Validate(theme);
        SaveActive(theme);
        _previewOriginal = null;
        UiTheme.Apply(theme);
    }

    internal void Reset() => Apply(UiTheme.Default);

    private void SaveActive(UiTheme theme)
    {
        string? directory = Path.GetDirectoryName(_activePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temp = _activePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, ThemeSerializer.Serialize(theme), new UTF8Encoding(false));
            File.Move(temp, _activePath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
~~~
## ThemeSelfTests.cs
~~~csharp
using Microsoft.Xna.Framework;
using System;
using System.IO;

namespace Nullscent;

internal static class ThemeSelfTests
{
    internal static void RunAll()
    {
        var source = new UiTheme("Test", new UiPalette(new Color(1, 2, 3), new Color(4, 5, 6), new Color(7, 8, 9)), UiDensity.Compact, true, 1.1f);
        var roundTrip = ThemeSerializer.Deserialize(ThemeSerializer.Serialize(source));
        Check(Same(roundTrip, source), "round trip");
        Reject(() => ThemeSerializer.Deserialize("{}"));
        Reject(() => ThemeSerializer.Deserialize(ThemeSerializer.Serialize(source).Replace("#010203", "#01020Z")));
        Reject(() => ThemeSerializer.Serialize(source with { TypographyScale = float.NaN }));

        string dir = Path.Combine(Path.GetTempPath(), "null-theme-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string active = Path.Combine(dir, "active.json"), export = Path.Combine(dir, "export.json");
            var manager = new ThemeManager(active);
            manager.Preview(source);
            manager.CancelPreview();
            Check(UiTheme.Current == UiTheme.Default, "preview cancel");
            manager.Apply(source);
            Check(Same(manager.Load(), source), "active persistence");
            ThemeSerializer.Export(export, source);
            Reject(() => ThemeSerializer.Export(export, UiTheme.Default));
            manager.Reset();
            Check(Same(manager.Load(), UiTheme.Default), "reset");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        catch (IOException) { return; }
        throw new InvalidOperationException("Expected invalid or conflicting theme operation to fail.");
    }
    private static bool Same(UiTheme a, UiTheme b) => a.Name == b.Name && a.Density == b.Density && a.ReducedMotion == b.ReducedMotion && a.TypographyScale == b.TypographyScale && a.Colors.BrandAccent == b.Colors.BrandAccent && a.Colors.Canvas == b.Colors.Canvas && a.Colors.Panel == b.Colors.Panel;
    private static void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException("Theme self-test failed: " + name); }
}
~~~
