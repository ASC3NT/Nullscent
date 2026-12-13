#nullable enable

using System;
using System.Globalization;

namespace Nullscent.Rulesets.Mania.UI;

/// <summary>Animates a readout of the authoritative combo, without changing gameplay.</summary>
internal sealed class ComboCounterPresentation
{
    private const double PulseDurationMs = 300;
    private const double BreakDurationMs = 200;
    private const int MaximumRollingSteps = 6;
    private int _target;
    private int _rollFrom;
    private double _rollStart;
    private double _rollDuration;
    private double _pulseStart = double.NegativeInfinity;
    private double _breakTime = double.NegativeInfinity;

    public int Displayed { get; private set; }
    public string Text { get; private set; } = "0";
    public string TextWithSuffix { get; private set; } = "0x";
    public float Stretch { get; private set; } = 1f;
    public double InactiveMs { get; private set; }
    public string BreakText { get; private set; } = "";
    public float BreakProgress { get; private set; } = 1f;

    public void Update(int combo, double nowMs, bool reducedEffects)
    {
        if (combo < _target)
        {
            BreakText = _target.ToString(CultureInfo.InvariantCulture);
            _breakTime = nowMs;
            _pulseStart = double.NegativeInfinity;
            SetDisplayed(combo);
            _rollDuration = 0;
        }
        else if (combo > _target)
        {
            _pulseStart = nowMs;
            // A single tick is visible immediately. For a batch of ticks/chord
            // judgements, show the last few steps without queueing a long backlog.
            if (reducedEffects || combo - Displayed == 1)
            {
                SetDisplayed(combo);
                _rollDuration = 0;
            }
            else
            {
                _rollFrom = Math.Max(Displayed + 1, combo - MaximumRollingSteps);
                _rollStart = nowMs;
                _rollDuration = (combo - _rollFrom) * 18;
                SetDisplayed(_rollFrom);
            }
        }

        _target = combo;
        if (reducedEffects)
        {
            _rollDuration = 0;
            SetDisplayed(combo);
        }
        else if (_rollDuration > 0)
        {
            double progress = Math.Clamp((nowMs - _rollStart) / _rollDuration, 0, 1);
            double remaining = 1 - progress;
            SetDisplayed(_rollFrom + (int)((_target - _rollFrom) * (1 - remaining * remaining)));
            if (progress >= 1)
                _rollDuration = 0;
        }

        InactiveMs = Math.Max(0, nowMs - _pulseStart);
        float pulse = 1f - (float)Math.Clamp(InactiveMs / PulseDurationMs, 0, 1);
        Stretch = reducedEffects ? 1f : 1f + 0.4f * pulse * pulse;
        BreakProgress = reducedEffects ? 1f : (float)Math.Clamp((nowMs - _breakTime) / BreakDurationMs, 0, 1);
    }

    private void SetDisplayed(int value)
    {
        if (Displayed == value)
            return;

        Displayed = value;
        Text = value.ToString(CultureInfo.InvariantCulture);
        TextWithSuffix = Text + "x";
    }
}
