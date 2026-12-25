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
    /// High-resolution keyboard transition captured on a dedicated Win32 Raw Input thread
    /// with an exact Stopwatch timestamp independent of the main render/update thread.
    /// </summary>
    internal readonly record struct RawKeyEvent(Keys Key, bool Pressed, long StopwatchTicks, long Sequence);

    /// <summary>
    /// Captures Win32 WM_INPUT keyboard make/break transitions on a dedicated high-priority background
    /// thread owning an HWND_MESSAGE window (RIDEV_INPUTSINK + foreground window check).
    /// Because its GetMessage loop is completely decoupled from MonoGame's main thread, physical key
    /// transitions arriving during a main-thread stall still receive their true arrival Stopwatch
    /// timestamps rather than being delayed until the main thread resumes.
    /// </summary>
    internal sealed class RawKeyboardInput : IDisposable
    {
        private static readonly IntPtr HWND_MESSAGE = new(-3);
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_DESTROY = 0x0002;
        private const uint WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEKEYBOARD = 1;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort RI_KEY_BREAK = 0x0001;
        private const ushort RI_KEY_E0 = 0x0002;
        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW([In] ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage([In] ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW([In] ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(
            [In] RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, out RAWINPUT pData, ref uint pcbSize, uint cbSizeHeader);

        private readonly ConcurrentQueue<RawKeyEvent> _queue = new();
        private readonly object _stateGate = new();
        private readonly bool[] _keyDown = new bool[256];
        private long _sequence;

        private readonly IntPtr _gameHwnd;
        private IntPtr _messageHwnd;
        private Thread? _inputThread;
        private WndProcDelegate? _wndProcDelegate;
        private volatile bool _attached;
        private volatile bool _disposed;

        public bool IsAttached => _attached && !_disposed;

        private RawKeyboardInput(IntPtr gameHwnd)
        {
            _gameHwnd = gameHwnd;
        }

        /// <summary>
        /// Creates a standalone queue instance for deterministic headless tests (no Win32 thread).
        /// </summary>
        internal static RawKeyboardInput CreateForTesting() => new(IntPtr.Zero);

        /// <summary>
        /// Starts a dedicated high-priority Win32 Raw Input thread monitoring keyboard events while
        /// <paramref name="gameHwnd"/> is the foreground window. Returns null if startup fails.
        /// </summary>
        public static RawKeyboardInput? TryAttach(IntPtr gameHwnd)
        {
            if (gameHwnd == IntPtr.Zero || !OperatingSystem.IsWindows())
                return null;

            var instance = new RawKeyboardInput(gameHwnd);
            using var ready = new ManualResetEventSlim(false);
            bool succeeded = false;

            var thread = new Thread(() => instance.RunMessageLoop(ready, ref succeeded))
            {
                Name = "Nullscent-RawInput",
                IsBackground = true,
                Priority = ThreadPriority.Highest
            };
            instance._inputThread = thread;
            thread.Start();

            if (!ready.Wait(1000) || !succeeded)
            {
                instance.Dispose();
                return null;
            }

            instance._attached = true;
            return instance;
        }

        private void RunMessageLoop(ManualResetEventSlim ready, ref bool succeeded)
        {
            IntPtr hInstance = GetModuleHandleW(null);
            string className = $"NullscentRawInput_{Guid.NewGuid():N}";
            _wndProcDelegate = MessageWndProc;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = hInstance,
                lpszClassName = className
            };

            if (RegisterClassExW(ref wc) == 0)
            {
                ready.Set();
                return;
            }

            try
            {
                _messageHwnd = CreateWindowExW(
                    0, className, string.Empty, 0, 0, 0, 0, 0,
                    HWND_MESSAGE, IntPtr.Zero, hInstance, IntPtr.Zero);

                if (_messageHwnd == IntPtr.Zero)
                {
                    ready.Set();
                    return;
                }

                var devices = new[]
                {
                    new RAWINPUTDEVICE
                    {
                        UsagePage = HID_USAGE_PAGE_GENERIC,
                        Usage = HID_USAGE_GENERIC_KEYBOARD,
                        Flags = RIDEV_INPUTSINK,
                        Target = _messageHwnd
                    }
                };

                if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                {
                    DestroyWindow(_messageHwnd);
                    _messageHwnd = IntPtr.Zero;
                    ready.Set();
                    return;
                }

                succeeded = true;
                ready.Set();

                while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }
            finally
            {
                _attached = false;
                _messageHwnd = IntPtr.Zero;
                UnregisterClassW(className, hInstance);
                _wndProcDelegate = null;
            }
        }

        internal void InjectEvent(Keys key, bool pressed, long stopwatchTicks)
        {
            lock (_stateGate)
            {
                int idx = (int)key;
                if ((uint)idx < (uint)_keyDown.Length)
                {
                    if (pressed && _keyDown[idx]) return;
                    if (!pressed && !_keyDown[idx]) return;
                    _keyDown[idx] = pressed;
                }
            }

            long seq = Interlocked.Increment(ref _sequence);
            _queue.Enqueue(new RawKeyEvent(key, pressed, stopwatchTicks, seq));
        }

        /// <summary>
        /// Drains all queued events whose Stopwatch timestamp is &lt;= <paramref name="maxStopwatchTicks"/>.
        /// Any event arriving after the frame's clock snapshot stays queued for the next frame, guaranteeing
        /// strict temporal monotonicity across frame boundaries (no late events relative to expired misses).
        /// </summary>
        public int DrainUpTo(long maxStopwatchTicks, List<RawKeyEvent> destination)
        {
            int count = 0;
            while (_queue.TryPeek(out var head) && head.StopwatchTicks <= maxStopwatchTicks)
            {
                if (_queue.TryDequeue(out var ev))
                {
                    destination.Add(ev);
                    count++;
                }
            }
            return count;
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
            lock (_stateGate)
                Array.Clear(_keyDown, 0, _keyDown.Length);
            ClearPending();
        }

        internal void ReleaseAllHeld(long stopwatchTicks)
        {
            lock (_stateGate)
            {
                for (int i = 0; i < _keyDown.Length; i++)
                {
                    if (!_keyDown[i]) continue;
                    _keyDown[i] = false;
                    long seq = Interlocked.Increment(ref _sequence);
                    _queue.Enqueue(new RawKeyEvent((Keys)i, false, stopwatchTicks, seq));
                }
            }
        }

        private IntPtr MessageWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_INPUT)
            {
                long timestamp = Stopwatch.GetTimestamp();
                if (_gameHwnd != IntPtr.Zero && GetForegroundWindow() == _gameHwnd)
                {
                    ProcessRawInput(lParam, timestamp);
                }
                else
                {
                    // Emit clean releases if focus left the game window so Alt+Tab never leaves stuck keys/LNs.
                    ReleaseAllHeld(timestamp);
                }
                return IntPtr.Zero;
            }

            if (msg == WM_CLOSE)
            {
                DestroyWindow(hWnd);
                return IntPtr.Zero;
            }

            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return IntPtr.Zero;
            }

            return DefWindowProcW(hWnd, msg, wParam, lParam);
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

            lock (_stateGate)
            {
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
            }

            long seq = Interlocked.Increment(ref _sequence);
            _queue.Enqueue(new RawKeyEvent(mapped, !isBreak, timestamp, seq));
        }

        internal static Keys MapVirtualKey(ushort vkey, ushort makeCode, bool isE0)
        {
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
            _attached = false;

            IntPtr hwnd = _messageHwnd;
            if (hwnd != IntPtr.Zero)
            {
                try { PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); }
                catch { }
            }

            if (_inputThread != null && _inputThread.IsAlive && Thread.CurrentThread != _inputThread)
            {
                try { _inputThread.Join(500); }
                catch { }
            }

            _inputThread = null;
            ClearPending();
        }
    }
}
