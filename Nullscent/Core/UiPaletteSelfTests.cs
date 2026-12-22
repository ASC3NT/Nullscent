using Microsoft.Xna.Framework;
using System;

namespace Nullscent.Core;

internal static class UiPaletteSelfTests
{
    public static void RunAll()
    {
        var original = UiPalette.Current;
        try
        {
            var light = new UiPalette(Color.White, Color.White, Color.White);
            UiPalette.Apply(light);
            Check(UiPalette.Current == light && light.Text == Color.Black, "light theme");
            Check(UiPalette.Contrast(Color.Black, Color.White) == 21, "reference ratio");
            var transparent = new Color(12, 24, 36, 254);
            Reject(() => new UiPalette(transparent, Color.Black, Color.White));
            Reject(() => new UiPalette(Color.Red, transparent, Color.White));
            Reject(() => new UiPalette(Color.Red, Color.Black, Color.Transparent));
            Reject(() => UiPalette.Contrast(transparent, Color.White));
            Reject(() => UiPalette.Apply(null!));
            Check(UiPalette.Current == light, "invalid replacement");
        }
        finally { UiPalette.Apply(original); }

        Check(original.Row(false, 1, 0).Fill != original.Row(false, 0, 1).Fill, "distinct navigation");
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Check(original.Row(false, invalid, .5f) == original.Row(false, 0, .5f), "invalid hover");
            Check(original.Row(false, .5f, invalid) == original.Row(false, .5f, 0), "invalid focus");
        }

        var rng = new Random(61222);
        Color Next() => new(rng.Next(256), rng.Next(256), rng.Next(256));
        for (int i = 0; i < 256; i++)
        {
            var gray = new Color(i, i, i);
            Verify(gray, gray, gray);
            Verify(Color.White, Color.Black, gray);
            Verify(Color.Black, Color.White, gray);
        }
        for (int i = 0; i < 5000; i++) Verify(Next(), Next(), Next());
        Console.WriteLine("[PaletteTests] 5768 palettes passed.");

        void Verify(Color brand, Color canvas, Color panel)
        {
            var p = new UiPalette(brand, canvas, panel);
            Check(p.BrandAccent == brand, "brand");
            Read(p.CanvasText, canvas);
            Read(p.CanvasAccent, canvas);
            Read(p.Accent, panel);
            Read(p.OnAccent, p.Accent);
            foreach (var bg in new[] { panel, p.Control, p.Track, p.Bar, p.Dialog, p.Hover, p.Focus, p.Selected })
            {
                Read(p.Text, bg);
                Read(p.AccentText, bg);
                Read(p.Muted, bg);
                Read(p.Secondary, bg);
                Read(p.Highlight, bg);
                Read(p.Rating, bg);
                Check(UiPalette.Contrast(p.Outline, bg) >= 3, "outline");
            }
            foreach (bool selected in new[] { false, true })
            for (int n = 0; n < 10; n++)
            {
                var row = p.Row(selected, rng.NextSingle(), rng.NextSingle());
                Check(!selected || row.Fill == p.Selected, "selection");
                Read(row.Title, row.Fill);
                Read(selected ? p.Secondary : p.Muted, row.Fill);
            }
        }
    }

    private static void Read(Color ink, Color surface)
    {
        if (UiPalette.Contrast(ink, surface) < 4.5)
            throw new InvalidOperationException($"Palette contrast: {ink} on {surface}");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Invalid palette input accepted");
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Palette regression: " + name);
    }
}
