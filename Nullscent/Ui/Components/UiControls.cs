using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

// Immediate-mode controls: bounds are shared by hit testing and drawing.
// Screens own domain actions; no event subscriptions or allocated controls per frame.
internal static class UiButton
{
    public static void Draw(UiContext ui, Rectangle rect, string label, bool active, bool hovered,
        UiType role = UiType.Label, float scale = 1)
    {
        var p = ui.Theme.Colors;
        ui.Font.DrawBox(rect, active ? p.Accent : hovered ? p.Hover : p.Control);
        ui.Use(role);
        ui.Font.DrawTextCentered(label, rect.Center.X, rect.Center.Y, active ? p.OnAccent : p.Text, scale);
    }
}

internal static class UiToggle
{
    public static void Draw(UiContext ui, Rectangle rect, string label, bool enabled)
    {
        var p = ui.Theme.Colors;
        ui.Font.DrawBox(rect, enabled ? p.Accent : p.Track);
        ui.Font.DrawBoxBorder(rect, p.Outline, 1);
        ui.Use(UiType.Label);
        ui.Font.DrawTextCentered(ui.Font.FitText(label, rect.Width - 6), rect.Center.X, rect.Center.Y,
            enabled ? p.OnAccent : p.Text);
    }
}

internal static class UiSlider
{
    public static float Fraction(Rectangle bounds, int x) =>
        Math.Clamp((x - bounds.X) / (float)Math.Max(1, bounds.Width), 0, 1);

    public static void Draw(UiContext ui, Rectangle bounds, float value, float min, float max, string label, bool active)
    {
        var p = ui.Theme.Colors;
        var track = new Rectangle(bounds.X, bounds.Center.Y - 2, bounds.Width, 4);
        ui.Font.DrawBox(track, p.Track);
        track.Width = max > min ? (int)(bounds.Width * Math.Clamp((value - min) / (max - min), 0, 1)) : 0;
        ui.Font.DrawBox(track, p.Accent);
        var knob = new Rectangle(track.Right - 4, bounds.Center.Y - 6, 8, 12);
        ui.Font.DrawBox(knob, p.Text);
        ui.Font.DrawBoxBorder(knob, active ? p.Accent : p.Outline, 1);
        ui.Use(UiType.Label);
        ui.Font.DrawText(label, new Vector2(bounds.Right + UiMetrics.Gap, bounds.Center.Y - 6), p.Text);
    }
}

internal static class UiDropdown
{
    public const int OptionHeight = 26;
    public static Rectangle Bounds(Rectangle anchor, int height, int count)
    {
        int size = OptionHeight * Math.Min(count, Math.Max(1, (height - 96) / OptionHeight));
        int y = anchor.Bottom + size <= height - 12 ? anchor.Bottom : anchor.Top - size;
        return new Rectangle(anchor.X, Math.Clamp(y, 65, Math.Max(65, height - size - 12)), anchor.Width, size);
    }

    public static int Hit(Rectangle bounds, Point pointer, int first) =>
        bounds.Contains(pointer) ? first + (pointer.Y - bounds.Y) / OptionHeight : -1;
}

internal static class UiScrollbar
{
    public static Rectangle Thumb(Rectangle track, int visible, int total, int offset)
    {
        if (total <= visible) return track;
        int height = Math.Min(track.Height, Math.Max(20, track.Height * visible / total));
        int travel = track.Height - height;
        return new(track.X, track.Y + (int)(travel * Math.Clamp(offset / (float)(total - visible), 0, 1)), track.Width, height);
    }
}

internal static class UiCard
{
    public static Color Draw(UiContext ui, Rectangle bounds, bool selected, float hover, float focus)
    {
        var p = ui.Theme.Colors;
        var row = p.Row(selected, hover, focus);
        ui.Font.DrawBox(bounds, row.Fill);
        ui.Font.DrawBoxBorder(bounds, row.Border, 1);
        if (focus > .02f)
            ui.Font.DrawBox(new Rectangle(bounds.X, bounds.Y, 3, bounds.Height), p.Highlight * Math.Min(1, focus));
        return row.Title;
    }
}
