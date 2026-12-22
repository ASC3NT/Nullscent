using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

internal readonly record struct UiMetrics(UiDensity Density)
{
    public const int PanelWidth = 520, Padding = 20, Gap = 8, FirstRow = 110, Footer = 60;
    private int Adjustment => Density switch { UiDensity.Compact => -4, UiDensity.Comfortable => 4, _ => 0 };
    public int SettingsRow => 44 + Adjustment;
    public int CardHeight => 60 + Adjustment;
    public int MenuStep => 88 + Adjustment;
}
