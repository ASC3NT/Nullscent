#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Xna.Framework.Input;

namespace Nullscent.Core
{
    /// <summary>
    /// High-resolution keyboard transition captured directly from Win32 WM_INPUT (Raw Input)
    /// with an exact Stopwatch timestamp independent of the render/update frame rate.
    /// </summary>
    internal readonly record struct RawKeyEvent(Keys Key, bool Pressed, long StopwatchTicks, long Sequence);

    /// <summary>
    /// Captures Win32 WM_INPUT keyboard make/break transitions directly in WndProc,
    /// stamping each physical edge with Stopwatch.GetTimestamp() so fast press+release
    /// transitions occurring between two frames (or during a frame drop) are never lost.
    /// </summary>
    internal sealed class RawKeyboardInput : IDisposable
    {
        private const int GWLP_WNDPROC = -4;
        private const uint WM_INPUT = 0x00FF;
        private const uint WM_KILLFOCUS = 0x0008;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEKEYBOARD = 1;
        private const ushort RI_KEY_BREAK = 0x0001;
        private const ushort RI_KEY_E0 = 0x0002;
        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint Type;
            public uint Size;
            public IntPtr Device;
            public IntPtr WParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUT
        {
            public RAWINPUTHEADER Header;
            public RAWKEYBOARD Keyboard;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(
            [In] RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, out RAWINPUT pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern IntPtr CallWindowProcW(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr newProc) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, newProc) : SetWindowLong32(hWnd, nIndex, newProc);

        private readonly ConcurrentQueue<RawKeyEvent> _queue = new();
        private readonly bool[] _keyDown = new bool[256];
        private long _sequence;

        private IntPtr _hwnd;
        private IntPtr _previousWndProc;
        private WndProcDelegate? _wndProcDelegate;
        private bool _disposed;

        public bool IsAttached => _hwnd != IntPtr.Zero && _previousWndProc != IntPtr.Zero && !_disposed;

        private RawKeyboardInput() { }

        /// <summary>
        /// Creates a standalone queue instance for deterministic headless tests (no Win32 hook).
        /// </summary>
        internal static RawKeyboardInput CreateForTesting() => new();

        /// <summary>
        /// Attaches a Win32 WM_INPUT keyboard hook to the specified window handle.
        /// Returns null if the handle is invalid or registration fails (caller falls back to polling).
        /// </summary>
        public static RawKeyboardInput? TryAttach(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindows())
                return null;

            var instance = new RawKeyboardInput();
            try
            {
                var devices = new[]
                {
                    new RAWINPUTDEVICE
                    {
                        UsagePage = HID_USAGE_PAGE_GENERIC,
                        Usage = HID_USAGE_GENERIC_KEYBOARD,
                        Flags = 0, // Focused window only
                        Target = hwnd
                    }
                };

                if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                    return null;

                instance._wndProcDelegate = instance.WndProc;
                IntPtr newProc = Marshal.GetFunctionPointerForDelegate(instance._wndProcDelegate);
                IntPtr prev = SetWindowLongPtr(hwnd, GWLP_WNDPROC, newProc);
                if (prev == IntPtr.Zero)
                    return null;

                instance._hwnd = hwnd;
                instance._previousWndProc = prev;
                return instance;
            }
            catch
            {
                instance.Dispose();
                return null;
            }
        }

        internal void InjectEvent(Keys key, bool pressed, long stopwatchTicks)
        {
            int idx = (int)key;
            if ((uint)idx < (uint)_keyDown.Length)
            {
                if (pressed && _keyDown[idx]) return;
                if (!pressed && !_keyDown[idx]) return;
                _keyDown[idx] = pressed;
            }

            long seq = Interlocked.Increment(ref _sequence);
            _queue.Enqueue(new RawKeyEvent(key, pressed, stopwatchTicks, seq));
        }

        public int DrainTo(List<RawKeyEvent> destination)
        {
            int count = 0;
            while (_queue.TryDequeue(out var ev))
            {
                destination.Add(ev);
                count++;
            }
            return count;
        }

        public void ClearPending()
        {
            while (_queue.TryDequeue(out _)) { }
        }

        public void ResetKeyStates()
        {
            Array.Clear(_keyDown, 0, _keyDown.Length);
            ClearPending();
        }

        private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_INPUT)
            {
                long timestamp = Stopwatch.GetTimestamp();
                ProcessRawInput(lParam, timestamp);
            }
            else if (msg == WM_KILLFOCUS)
            {
                Array.Clear(_keyDown, 0, _keyDown.Length);
            }

            return CallWindowProcW(_previousWndProc, hWnd, msg, wParam, lParam);
        }

        private void ProcessRawInput(IntPtr rawInputHandle, long timestamp)
        {
            uint size = (uint)Marshal.SizeOf<RAWINPUT>();
            uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            if (GetRawInputData(rawInputHandle, RID_INPUT, out RAWINPUT raw, ref size, headerSize) == unchecked((uint)-1))
                return;

            if (raw.Header.Type != RIM_TYPEKEYBOARD)
                return;

            ushort vkey = raw.Keyboard.VKey;
            if (vkey == 0 || vkey == 0xFF)
                return;

            bool isBreak = (raw.Keyboard.Flags & RI_KEY_BREAK) != 0;
            bool isE0 = (raw.Keyboard.Flags & RI_KEY_E0) != 0;
            Keys mapped = MapVirtualKey(vkey, raw.Keyboard.MakeCode, isE0);
            if (mapped == Keys.None)
                return;

            int stateIdx = (int)mapped;
            if ((uint)stateIdx < (uint)_keyDown.Length)
            {
                if (!isBreak)
                {
                    if (_keyDown[stateIdx]) return; // Ignore OS auto-repeat
                    _keyDown[stateIdx] = true;
                }
                else
                {
                    if (!_keyDown[stateIdx]) return;
                    _keyDown[stateIdx] = false;
                }
            }

            long seq = Interlocked.Increment(ref _sequence);
            _queue.Enqueue(new RawKeyEvent(mapped, !isBreak, timestamp, seq));
        }

        internal static Keys MapVirtualKey(ushort vkey, ushort makeCode, bool isE0)
        {
            // Distinguish left/right modifier keys the same way MonoGame/Windows does.
            return vkey switch
            {
                0x10 => makeCode == 0x36 ? Keys.RightShift : Keys.LeftShift,
                0x11 => isE0 ? Keys.RightControl : Keys.LeftControl,
                0x12 => isE0 ? Keys.RightAlt : Keys.LeftAlt,
                _ => (Keys)vkey
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_hwnd != IntPtr.Zero && _previousWndProc != IntPtr.Zero)
            {
                try
                {
                    SetWindowLongPtr(_hwnd, GWLP_WNDPROC, _previousWndProc);
                }
                catch { }
            }

            _hwnd = IntPtr.Zero;
            _previousWndProc = IntPtr.Zero;
            _wndProcDelegate = null;
            ClearPending();
        }
    }
}
