using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

internal readonly record struct UiContext(UiTheme Theme, UiScale Scale, UI.TrueTypeFontRenderer Font)
{
    public void Use(UiType type, float scale = 1, int minimum = 10) =>
        Font.SetFontSize(Theme.Typography.Size(type, scale, minimum));
}

internal static class UiInputRouter
{
    // The frame which opens or dismisses a modal belongs to the modal.
    public static bool Consumed(bool previouslyModal, bool currentlyModal) => previouslyModal || currentlyModal;

    public static bool Pressed(Microsoft.Xna.Framework.Input.MouseState previous,
        Microsoft.Xna.Framework.Input.MouseState current) =>
        previous.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Released &&
        current.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed;
}
