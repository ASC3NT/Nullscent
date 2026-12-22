using System;
using Microsoft.Xna.Framework;

namespace Nullscent;

internal readonly record struct UiMotion(bool Reduced)
{
    public const float Menu = 12, Panel = 22, HighlightIn = 28, HighlightOut = 11;
    public float Blend(float rate, float dt) => Reduced ? 1 :
        float.IsFinite(dt) && dt > 0 ? 1 - MathF.Exp(-rate * dt) : 0;
}

internal struct UiAnimation
{
    public float Value { get; private set; }
    public void Approach(float target, float blend) =>
        Value = MathHelper.Lerp(Value, target, Math.Clamp(blend, 0, 1));
}
