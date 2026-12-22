using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

internal enum UiDensity { Compact, Normal, Comfortable }

internal sealed record UiTheme(string Name, UiPalette Colors, UiDensity Density = UiDensity.Normal,
    bool ReducedMotion = false, float TypographyScale = 1f)
{
    public static UiTheme Default { get; } = new("Nullscent", UiPalette.Default);
    public static UiTheme Current { get; private set; } = Default;
    public UiTypography Typography => new(TypographyScale);
    public UiMetrics Metrics => new(Density);
    public UiMotion Motion => new(ReducedMotion);

    public void Validate()
    {
        if (Colors == null || string.IsNullOrWhiteSpace(Name) || Name.Length > 64 ||
            !Enum.IsDefined(Density) || !float.IsFinite(TypographyScale) || TypographyScale is < .9f or > 1.1f)
            throw new ArgumentException("Tema no válido.");
    }

    // Replace one immutable snapshot between frames, never a collection of mutable globals.
    public static void Apply(UiTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        theme.Validate();
        Current = theme;
    }
}
