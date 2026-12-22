#nullable enable

using Microsoft.Xna.Framework;
using System;
using System.IO;
using System.Text;

namespace Nullscent;

internal static class ThemeSelfTests
{
    internal static void RunAll()
    {
        UiTheme original = UiTheme.Current;
        string dir = Path.Combine(Path.GetTempPath(), "null-theme-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = new UiTheme(
                "Tema Práctica テスト",
                new UiPalette(new Color(45, 180, 125), new Color(12, 15, 20), new Color(26, 30, 38)),
                UiDensity.Compact,
                ReducedMotion: true,
                TypographyScale: 1.1f);

            string serialized = ThemeSerializer.Serialize(source);
            UiTheme roundTrip = ThemeSerializer.Deserialize(serialized);
            Check(Same(roundTrip, source), "round trip UTF-8 and fields");

            // Reject invalid payloads: empty, missing fields, numeric enum, hex with spaces, bad version, unknown fields, >16 KiB, long name, NaN
            Reject(() => ThemeSerializer.Deserialize("{}"));
            Reject(() => ThemeSerializer.Deserialize(serialized.Replace("\"Compact\"", "0")));
            Reject(() => ThemeSerializer.Deserialize(serialized.Replace("#2DB47D", "# 2DB47")));
            Reject(() => ThemeSerializer.Deserialize(serialized.Replace("#2DB47D", "#2DB47Z")));
            Reject(() => ThemeSerializer.Deserialize(serialized.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2")));
            Reject(() => ThemeSerializer.Deserialize(serialized.Replace("}", ", \"extra\": 1 }")));
            Reject(() => ThemeSerializer.Deserialize(new string(' ', ThemeSerializer.MaxBytes + 1)));
            Reject(() => ThemeSerializer.Serialize(source with { Name = new string('A', 65) }));
            Reject(() => ThemeSerializer.Serialize(source with { TypographyScale = float.NaN }));
            Reject(() => ThemeSerializer.Serialize(source with { TypographyScale = 1.25f }));

            string active = Path.Combine(dir, "theme.json");
            string export = Path.Combine(dir, "export.json");
            string stableRoot = Path.Combine(dir, "osu-stable");
            Directory.CreateDirectory(stableRoot);

            var manager = new ThemeManager(active);

            // Missing active file -> Default with no warning
            UiTheme initial = manager.LoadOrDefault(out string? initWarning);
            Check(Same(initial, UiTheme.Default) && initWarning == null, "missing file loads Default cleanly");

            // Preview + cancel restores previous theme without writing disk
            manager.Preview(source);
            Check(manager.HasPendingPreview && Same(UiTheme.Current, source) && !File.Exists(active), "preview updates memory without saving");
            Check(manager.CancelPreview() && !manager.HasPendingPreview && Same(UiTheme.Current, UiTheme.Default), "cancel preview restores original");

            // Apply persists atomically and reloads cleanly
            manager.Apply(source);
            Check(!manager.HasPendingPreview && File.Exists(active), "apply writes active theme");
            UiTheme reloaded = manager.LoadOrDefault(out string? reloadWarning);
            Check(Same(reloaded, source) && reloadWarning == null, "reloaded theme matches applied");

            // Export creates file, refuses collision preserving prior bytes, and refuses writing inside osu!stable
            manager.ExportCurrent(export, stableRoot);
            byte[] exportedBytes = File.ReadAllBytes(export);
            Reject(() => ThemeSerializer.Export(export, UiTheme.Default, stableRoot));
            Check(exportedBytes.AsSpan().SequenceEqual(File.ReadAllBytes(export)), "export collision preserves original bytes");
            string blockedExport = Path.Combine(stableRoot, "theme-export.json");
            Reject(() => manager.ExportCurrent(blockedExport, stableRoot));
            Check(!File.Exists(blockedExport), "export never writes inside osu!stable");

            // Corrupt active file -> falls back to Default with warning and preserves corrupt bytes untouched
            const string corrupt = "{ \"schemaVersion\": 1, broken";
            File.WriteAllText(active, corrupt, new UTF8Encoding(false));
            UiTheme fallback = manager.LoadOrDefault(out string? corruptWarning);
            Check(Same(fallback, UiTheme.Default) && !string.IsNullOrEmpty(corruptWarning), "corrupt file falls back to Default with warning");
            Check(File.ReadAllText(active) == corrupt, "corrupt file is preserved untouched on disk");

            // Reset overwrites with Default cleanly
            manager.Reset();
            Check(Same(manager.LoadOrDefault(out _), UiTheme.Default), "reset restores Default");
            Console.WriteLine("[ThemeTests] Serialization, validation, preview/rollback, corruption guard, and export checks passed.");
        }
        finally
        {
            UiTheme.Apply(original);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("Expected invalid or conflicting theme operation to fail.");
    }

    private static bool Same(UiTheme a, UiTheme b) =>
        a.Name == b.Name &&
        a.Density == b.Density &&
        a.ReducedMotion == b.ReducedMotion &&
        Math.Abs(a.TypographyScale - b.TypographyScale) < 1e-6f &&
        a.Colors.BrandAccent == b.Colors.BrandAccent &&
        a.Colors.Canvas == b.Colors.Canvas &&
        a.Colors.Panel == b.Colors.Panel;

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Theme self-test failed: " + name);
    }
}
