#nullable enable

using System;
using System.Runtime.InteropServices;

namespace Nullscent.Core
{
    /// <summary>
    /// Bloquea temporalmente las teclas Windows izquierda y derecha (VK_LWIN / VK_RWIN)
    /// exclusivamente durante gameplay activo con la ventana enfocada.
    /// Instala el hook WH_KEYBOARD_LL solo mientras el bloqueo está activo y lo desinstala
    /// inmediatamente al pausar, fallar, abrir Ajustes, cambiar a Results/menús o perder foco.
    /// </summary>
    internal sealed class WindowsKeyBlocker : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        internal const int VK_LWIN = 0x5B;
        internal const int VK_RWIN = 0x5C;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        // Referencia fuerte al delegado mientras el hook esté instalado para evitar recolección del GC.
        private readonly LowLevelKeyboardProc _proc;
        private readonly uint _currentProcessId = (uint)Environment.ProcessId;
        private IntPtr _hookHandle = IntPtr.Zero;
        private IntPtr _targetWindowHandle = IntPtr.Zero;
        private bool _disposed;

        public bool IsHookInstalled => _hookHandle != IntPtr.Zero;

        public WindowsKeyBlocker()
        {
            _proc = HookCallback;
        }

        /// <summary>
        /// Regla pura de supresión: únicamente VK_LWIN / VK_RWIN cuando la opción está activada,
        /// el jugador está en gameplay activo y la ventana de Nullscent tiene el foco.
        /// </summary>
        internal static bool ShouldSuppressVirtualKey(int vkCode, bool settingEnabled, bool inActiveGameplay, bool windowFocused)
        {
            if (!settingEnabled || !inActiveGameplay || !windowFocused)
                return false;

            return vkCode == VK_LWIN || vkCode == VK_RWIN;
        }

        public void SetActive(bool active, IntPtr windowHandle)
        {
            if (_disposed || !OperatingSystem.IsWindows())
                return;

            _targetWindowHandle = windowHandle;

            if (active && windowHandle != IntPtr.Zero)
            {
                if (_hookHandle == IntPtr.Zero)
                {
                    IntPtr moduleHandle = GetModuleHandle(null);
                    _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, moduleHandle, 0);
                }
            }
            else
            {
                UninstallHook();
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg is WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP)
                {
                    int vkCode = Marshal.ReadInt32(lParam);
                    if ((vkCode == VK_LWIN || vkCode == VK_RWIN) && IsTargetProcessForeground())
                    {
                        return (IntPtr)1;
                    }
                }
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private bool IsTargetProcessForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (_targetWindowHandle != IntPtr.Zero && fg == _targetWindowHandle) return true;
            GetWindowThreadProcessId(fg, out uint fgPid);
            return fgPid == _currentProcessId;
        }

        private void UninstallHook()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            UninstallHook();
        }
    }
}
