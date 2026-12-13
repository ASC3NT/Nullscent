#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Nullscent.Config;

namespace Nullscent.Core;

internal sealed class FramePacing
{
    private double _deadline;
    private double _previousRate;

    public static bool UsesVSync(FrameLimiterMode mode) => mode is FrameLimiterMode.VSync or FrameLimiterMode.VSyncVrr;

    public static double Limit(FrameLimiterMode mode, int refreshRate, bool active)
    {
        if (!active) return 30;
        refreshRate = refreshRate > 1 ? refreshRate : 60;
        return mode switch
        {
            FrameLimiterMode.VSyncVrr => Math.Min(refreshRate * .985, refreshRate - 2),
            FrameLimiterMode.Refresh2x => Math.Min(1000, 2 * refreshRate),
            FrameLimiterMode.Refresh4x => Math.Min(1000, 4 * refreshRate),
            FrameLimiterMode.Refresh8x => Math.Min(1000, 8 * refreshRate),
            FrameLimiterMode.BasicallyUnlimited => 1000,
            _ => 0
        };
    }

    public bool ShouldDraw(long timestamp, double rate)
    {
        if (rate <= 0) { _previousRate = 0; return true; }

        double period = Stopwatch.Frequency / rate;
        if (_previousRate != rate)
        {
            _previousRate = rate;
            _deadline = timestamp + period;
            return true;
        }
        if (timestamp < _deadline) return false;

        // Keep fractional periods without bursting to make up frames after a stall.
        _deadline = timestamp - _deadline < period ? _deadline + period : timestamp + period;
        return true;
    }

    public double MillisecondsUntilNextFrame(long timestamp) =>
        (_deadline - timestamp) * 1000 / Stopwatch.Frequency;

    public static int ReadRefreshRate(IntPtr window)
    {
        var screen = System.Windows.Forms.Screen.FromHandle(window);
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        return EnumDisplaySettings(screen.DeviceName, -1, ref mode) && mode.Frequency > 1 ? mode.Frequency : 60;
    }

    // DEVMODEW has two unions; only dmSize and dmDisplayFrequency are needed for this query.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public int Frequency;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNumber, ref DisplayMode mode);
}
