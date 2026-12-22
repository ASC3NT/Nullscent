using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

internal enum UiType
{
    Micro = 10, Label = 12, Caption = 13, Section = 14, Hint = 15, Body = 16,
    Lead = 18, Subtitle = 19, Heading = 20, SongTitle = 22, Title = 24,
    MenuAction = 25, Mod = 28, Page = 32, Banner = 36, Display = 64
}

internal readonly record struct UiTypography(float Scale)
{
    public int Size(UiType role, float layoutScale = 1, int minimum = 10) =>
        Math.Max(minimum, (int)MathF.Round((int)role * layoutScale * Scale));
}
