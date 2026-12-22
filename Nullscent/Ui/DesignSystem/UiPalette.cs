using Microsoft.Xna.Framework;
using System;

namespace Nullscent;

/// <summary>Opaque native UI colours. Gameplay and skin assets keep their own colours.</summary>
internal sealed class UiPalette
{
    internal const double MinimumTextContrast = 4.5;
    private const double MinimumEdgeContrast = 3;
    // Relative tint strengths: navigation should be subtler than a confirmed selection.
    private const float SelectionTint = .28f, FocusTint = .21f, HoverFraction = .65f;

    public static UiPalette Current => UiTheme.Current.Colors;
    internal static UiPalette Default { get; } = new(
        accent: new Color(60, 190, 130),
        canvas: new Color(11, 13, 18),
        panel: new Color(28, 32, 39));

    // Call on the game thread between frames. Never mutate a palette during a draw.
    internal static void Apply(UiPalette palette) =>
        UiTheme.Apply(UiTheme.Current with { Colors = palette ?? throw new ArgumentNullException(nameof(palette)) });

    public Color Canvas { get; }
    public Color CanvasText { get; }
    public Color CanvasAccent { get; }
    public Color Panel { get; }
    public Color Bar { get; }
    public Color Dialog { get; }
    public Color Control { get; }
    public Color Track { get; }
    public Color Outline { get; }
    public Color Text { get; }
    public Color Secondary { get; }
    public Color Muted { get; }
    public Color BrandAccent { get; }
    public Color Accent { get; }
    public Color AccentText { get; }
    public Color OnAccent { get; }
    public Color Highlight { get; }
    public Color SoftText { get; }
    public Color Hover { get; }
    public Color Selected { get; }
    public Color Focus { get; }
    public Color Lane { get; }
    public Color AlternateLane { get; }
    public Color Receptor { get; }
    public Color Warning { get; }
    public Color Error { get; }
    public Color Rating { get; }

    public UiPalette(Color accent, Color canvas, Color panel)
    {
        RequireOpaque(accent, nameof(accent));
        RequireOpaque(canvas, nameof(canvas));
        RequireOpaque(panel, nameof(panel));
        BrandAccent = accent;
        Canvas = canvas;
        Panel = panel;
        Text = BestInk(panel);
        CanvasText = BestInk(canvas);
        CanvasAccent = Readable(accent, canvas, CanvasText);
        Accent = Readable(accent, panel, Text);
        OnAccent = Contrast(canvas, Accent) >= MinimumTextContrast ? canvas : BestInk(Accent);

        // Bound all panel surfaces by a single RGB corner. Each channel of any blend
        // lies between its endpoints; relative luminance is monotone in each channel.
        Color edge = panel;
        Color Surface(Color target)
        {
            Color safe = panel;
            for (int step = 16; step > 0; step--)
            {
                Color candidate = Color.Lerp(panel, target, step / 16f);
                Color worst = Corner(edge, candidate, Text == Color.White);
                if (Contrast(Text, worst) < MinimumTextContrast) continue;
                edge = worst;
                safe = candidate;
                break;
            }
            return safe;
        }

        Selected = Surface(Color.Lerp(panel, Accent, SelectionTint));
        Focus = Surface(Color.Lerp(panel, Accent, FocusTint));
        Hover = Color.Lerp(panel, Focus, HoverFraction);
        Control = Surface(Color.Lerp(panel, Text, .06f));
        Track = Surface(Color.Lerp(panel, Text, .12f));
        // Keep menu chrome on the panel side when canvas and panel have opposite polarity.
        Color backdrop = CanvasText == Text ? canvas : panel;
        Bar = Surface(Color.Lerp(backdrop, panel, .25f));
        Dialog = Surface(Color.Lerp(backdrop, panel, .56f));

        Color Ink(Color seed) => Readable(seed, edge, Text);
        AccentText = Ink(Accent);
        Secondary = Ink(Color.Lerp(panel, Text, .78f));
        Muted = Ink(Color.Lerp(panel, Text, .68f));
        Outline = Readable(Color.Lerp(panel, Text, .28f), edge, Text, MinimumEdgeContrast);
        Highlight = Ink(Color.Lerp(Accent, Text, .48f));
        SoftText = Ink(Color.Lerp(Secondary, Highlight, .42f));
        Warning = Ink(new Color(255, 204, 127));
        Error = Ink(new Color(255, 138, 151));
        Rating = Ink(new Color(255, 218, 96));
        Lane = Color.Lerp(canvas, BrandAccent, .09f);
        AlternateLane = Color.Lerp(canvas, BrandAccent, .14f);
        Receptor = Color.Lerp(canvas, BrandAccent, .24f);
    }

    private static Color Corner(Color a, Color b, bool maximum) => maximum
        ? new Color(Math.Max(a.R, b.R), Math.Max(a.G, b.G), Math.Max(a.B, b.B))
        : new Color(Math.Min(a.R, b.R), Math.Min(a.G, b.G), Math.Min(a.B, b.B));

    private static Color BestInk(Color background) =>
        Contrast(Color.Black, background) >= Contrast(Color.White, background) ? Color.Black : Color.White;

    // Black and white contrast ratios multiply to 21, so the better one reaches
    // at least sqrt(21). Keep a verified endpoint even after 8-bit quantisation.
    private static Color Readable(Color seed, Color background, Color endpoint, double minimum = MinimumTextContrast)
    {
        bool Passes(Color c) => Contrast(c, background) >= minimum &&
            (Light(c) > Light(background)) == (endpoint == Color.White);
        if (Passes(seed)) return seed;
        Color safe = endpoint;
        int low = 0, high = 256;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            Color candidate = Color.Lerp(seed, endpoint, mid / 256f);
            if (Passes(candidate)) { safe = candidate; high = mid; }
            else low = mid;
        }
        return safe;
    }

    private static void RequireOpaque(Color color, string name)
    {
        if (color.A != 255) throw new ArgumentException("Expected an opaque colour.", name);
    }

    private static double Light(Color c)
    {
        static double Linear(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        return .2126 * Linear(c.R / 255d) + .7152 * Linear(c.G / 255d) + .0722 * Linear(c.B / 255d);
    }

    internal static double Contrast(Color a, Color b)
    {
        RequireOpaque(a, nameof(a));
        RequireOpaque(b, nameof(b));
        double x = Light(a) + .05, y = Light(b) + .05;
        return Math.Max(x, y) / Math.Min(x, y);
    }

    public (Color Fill, Color Border, Color Title) Row(bool selected, float hover, float focus)
    {
        static float Progress(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
        hover = Progress(hover);
        focus = Progress(focus);
        float emphasis = Math.Max(hover, focus);
        Color fill = selected ? Selected : Color.Lerp(Color.Lerp(Panel, Hover, hover), Focus, focus);
        return (fill, Color.Lerp(selected ? Accent : Control, Highlight, emphasis),
            selected ? Text : Color.Lerp(Secondary, Text, emphasis));
    }
}
