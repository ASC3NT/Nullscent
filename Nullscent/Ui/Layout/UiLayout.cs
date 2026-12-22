using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

internal readonly record struct UiScale(int Width, int Height)
{
    public float Menu => Math.Clamp(Math.Min(Width / 1280f, Height / 720f), .65f, 1f);
    public bool Compact => Width < 1024;
}

internal static class UiLayout
{
    // Partition by endpoints so division remainders never accumulate.
    public static Rectangle Cell(Rectangle bounds, int index, int count, int gap)
    {
        int start = bounds.Width * index / count;
        int end = bounds.Width * (index + 1) / count;
        return new(bounds.X + start, bounds.Y, Math.Max(0, end - start - gap), bounds.Height);
    }

    public static int VisibleRows(int height, int row) =>
        Math.Max(1, (height - UiMetrics.FirstRow - UiMetrics.Footer) / row);
}
