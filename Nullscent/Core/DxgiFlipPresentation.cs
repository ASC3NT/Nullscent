#nullable enable

using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;
using SharpDX.DXGI;
using D3D11 = SharpDX.Direct3D11;

namespace Nullscent.Core
{
    internal readonly record struct DxgiSwapChainState(
        bool HasSwapChain,
        bool IsWindowed,
        int Width,
        int Height,
        SwapEffect SwapEffect,
        int BufferCount,
        bool AllowTearing);

    internal enum DxgiPresentResult
    {
        Presented,
        FallbackToMonoGame,
        DeviceLost
    }

    /// <summary>
    /// Actualiza el SwapChain de MonoGame WindowsDX del modelo legacy BitBlt (SwapEffect.Sequential)
    /// al modelo moderno DXGI Flip (SwapEffect.FlipDiscard + AllowTearing) en modos Ventana y Borderless.
    ///
    /// Invariantes de ciclo de vida con MonoGame 3.8.4.1:
    /// 1. En GraphicsDevice.DeviceResetting (antes de CreateSizeDependentResources), desvincula y
    ///    libera el SwapChain FlipDiscard + Flush() poniendo _swapChain = null en GraphicsDevice.
    ///    Esto impide que MonoGame invoque _swapChain.ResizeBuffers(2, ..., AllowModeSwitch) sin
    ///    SwapChainFlags.AllowTearing (lo cual falla con E_INVALIDARG / DXGI_ERROR_INVALID_CALL).
    /// 2. Si DeviceResetting se ejecutó pero DeviceReset nunca se emitió (excepción en PresentationChanged),
    ///    TryRecoverAfterInterruptedReset() inspecciona el estado real del SwapChain y re-adjunta si procede.
    /// 3. Requiere soporte real de DXGI_FEATURE_PRESENT_ALLOW_TEARING: sin AllowTearing, FlipDiscard
    ///    queda limitado al ritmo de composición del DWM (~120 FPS sin VSync), por lo que en ese caso
    ///    se conserva el SwapChain Sequential estándar de MonoGame.
    /// 4. Conserva BufferCount = 3, AllowTearing y IDXGIDevice1.MaximumFrameLatency = 1.
    /// 5. Usa la propiedad pública graphicsDevice.Metrics = default y lock (_d3dContext) en Present.
    /// 6. Distingue errores de pérdida de dispositivo Direct3D (DEVICE_REMOVED/HUNG/RESET/DRIVER_INTERNAL)
    ///    de errores recuperables del SwapChain y del estado benigno DXGI_STATUS_OCCLUDED.
    /// </summary>
    internal sealed class DxgiFlipPresentation : IDisposable
    {
        internal const int FlipBufferCount = 3;
        internal const int DefaultMaxFrameLatency = 1;
        internal const int UncappedFlipMaxFrameLatency = 2;

        private static readonly FieldInfo? FieldD3dDevice =
            typeof(GraphicsDevice).GetField("_d3dDevice", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? FieldD3dContext =
            typeof(GraphicsDevice).GetField("_d3dContext", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? FieldSwapChain =
            typeof(GraphicsDevice).GetField("_swapChain", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? FieldRenderTargetView =
            typeof(GraphicsDevice).GetField("_renderTargetView", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? FieldDepthStencilView =
            typeof(GraphicsDevice).GetField("_depthStencilView", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? FieldCurrentRenderTargets =
            typeof(GraphicsDevice).GetField("_currentRenderTargets", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo? FieldCurrentRenderTargetCount =
            typeof(GraphicsDevice).GetField("_currentRenderTargetCount", BindingFlags.Instance | BindingFlags.NonPublic);

        private D3D11.DeviceContext? _context;
        private D3D11.Device? _d3dDevice;
        private SwapChain? _swapChain;
        private D3D11.RenderTargetView? _renderTargetView;
        private D3D11.DepthStencilView? _depthStencilView;
        private bool _allowTearing;
        private bool _active;
        private bool _disabledForSession;
        private bool _deviceLostDetected;
        private bool _disposed;
        private int _appliedMaxFrameLatency = DefaultMaxFrameLatency;

        public bool IsActive => _active && !_disabledForSession && !_deviceLostDetected && _swapChain != null && _renderTargetView != null;
        public bool AllowTearing => _allowTearing;
        public bool IsDisabledForSession => _disabledForSession;
        public bool DeviceLostDetected => _deviceLostDetected;
        public int AppliedMaxFrameLatency => _appliedMaxFrameLatency;

        /// <summary>
        /// Regla pura para IDXGIDevice1.MaximumFrameLatency:
        /// - 2 cuando FlipDiscard está activo con VSync desactivado (evita el stall lock-step CPU-GPU en Present).
        /// - 1 cuando VSync está activo, en ExclusiveFullscreen, o en modo legacy/fallback Sequential.
        /// Nunca utiliza 3 por defecto.
        /// </summary>
        internal static int ComputeMaxFrameLatency(bool flipActive, bool vsync) =>
            (flipActive && !vsync) ? UncappedFlipMaxFrameLatency : DefaultMaxFrameLatency;

        /// <summary>
        /// Regla pura para decidir si debe aplicarse FlipDiscard en el modo de pantalla actual.
        /// Requiere Windows, modo no exclusivo (Windowed/Borderless) y soporte real de AllowTearing.
        /// </summary>
        internal static bool ShouldUseFlipModel(bool isHardwareModeSwitch, bool isWindows, bool tearingSupported) =>
            isWindows && !isHardwareModeSwitch && tearingSupported;

        /// <summary>
        /// Calcula (syncInterval, presentFlags) según VSync y soporte de AllowTearing.
        /// </summary>
        internal static (int SyncInterval, PresentFlags Flags) ComputePresentArgs(bool vsync, bool allowTearing)
        {
            if (vsync)
                return (1, PresentFlags.None);
            return (0, allowTearing ? PresentFlags.AllowTearing : PresentFlags.None);
        }

        /// <summary>
        /// Clasifica un HRESULT de Present() entre benigno (occluded), pérdida de dispositivo D3D11
        /// o error recuperable de SwapChain.
        /// </summary>
        internal static DxgiPresentResult ClassifyPresentHResult(int hresult)
        {
            if (hresult == DisplayModeController.DxgiStatusOccluded)
                return DxgiPresentResult.Presented;
            if (DisplayModeController.IsDeviceLostHResult(hresult))
                return DxgiPresentResult.DeviceLost;
            return DxgiPresentResult.FallbackToMonoGame;
        }

        /// <summary>
        /// Lee el estado real del SwapChain DXGI actualmente instalado en el GraphicsDevice.
        /// </summary>
        public static bool TryReadActualSwapChainState(GraphicsDevice? graphicsDevice, out DxgiSwapChainState state)
        {
            state = default;
            if (graphicsDevice == null || FieldSwapChain == null)
                return false;

            try
            {
                if (FieldSwapChain.GetValue(graphicsDevice) is not SwapChain sc || sc.IsDisposed)
                    return false;

                var desc = sc.Description;
                bool isWindowed = desc.IsWindowed;
                try
                {
                    // Consultar estado real fullscreen en tiempo de ejecución (puede diferir de Description.IsWindowed)
                    sc.GetFullscreenState(out var fsState, out var output);
                    output?.Dispose();
                    isWindowed = !fsState;
                }
                catch
                {
                    // Si GetFullscreenState no está disponible, usar desc.IsWindowed
                }

                state = new DxgiSwapChainState(
                    HasSwapChain: true,
                    IsWindowed: isWindowed,
                    Width: desc.ModeDescription.Width,
                    Height: desc.ModeDescription.Height,
                    SwapEffect: desc.SwapEffect,
                    BufferCount: desc.BufferCount,
                    AllowTearing: (desc.Flags & SwapChainFlags.AllowTearing) != 0);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Fuerza la desactivación del backend FlipDiscard para el resto de la sesión (--legacy-dxgi o fallback).
        /// </summary>
        public void DisableForSession(GraphicsDevice? graphicsDevice = null)
        {
            _disabledForSession = true;
            if (graphicsDevice != null)
            {
                if (_active)
                    DetachBeforeReset(graphicsDevice);
                else
                    ClearCachedHandles();
                ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
            }
            else
            {
                ClearCachedHandles();
                _appliedMaxFrameLatency = DefaultMaxFrameLatency;
            }
        }

        /// <summary>
        /// Actualiza IDXGIDevice1.MaximumFrameLatency al cambiar el estado de VSync
        /// (2 si FlipDiscard está activo y VSync está desactivado; 1 en caso contrario).
        /// </summary>
        public void UpdateVSync(GraphicsDevice? graphicsDevice, bool vsync)
        {
            if (_disposed || _deviceLostDetected || graphicsDevice == null)
                return;

            int desired = ComputeMaxFrameLatency(IsActive, vsync);
            if (desired != _appliedMaxFrameLatency)
                ApplyMaxFrameLatency(graphicsDevice, desired);
        }

        private void ApplyMaxFrameLatency(GraphicsDevice? graphicsDevice, int latency)
        {
            if (graphicsDevice == null || FieldD3dDevice == null)
                return;

            try
            {
                if (FieldD3dDevice.GetValue(graphicsDevice) is not D3D11.Device d3dDevice)
                    return;

                using var dxgiDevice = d3dDevice.QueryInterface<SharpDX.DXGI.Device1>();
                dxgiDevice.MaximumFrameLatency = latency;
                _appliedMaxFrameLatency = latency;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] Warning updating DXGI MaximumFrameLatency={latency}: {ex.Message}");
            }
        }

        /// <summary>
        /// Debe llamarse en GraphicsDevice.DeviceResetting (antes de CreateSizeDependentResources).
        /// Si tenemos un SwapChain FlipDiscard activo, lo desvincula, lo libera junto con su RTV,
        /// asigna _swapChain = null en GraphicsDevice y ejecuta Flush() para cumplir con la destrucción
        /// diferida de D3D11 antes de que MonoGame cree el nuevo SwapChain.
        /// </summary>
        public void DetachBeforeReset(GraphicsDevice? graphicsDevice)
        {
            bool wasActive = _active;
            var ownedSwapChain = _swapChain;
            var ownedRtv = _renderTargetView;
            ClearCachedHandles();

            if (!wasActive || graphicsDevice == null || FieldD3dContext == null || FieldSwapChain == null || FieldRenderTargetView == null)
                return;

            try
            {
                if (FieldD3dContext.GetValue(graphicsDevice) is not D3D11.DeviceContext d3dContext)
                    return;

                lock (d3dContext)
                {
                    d3dContext.OutputMerger.SetTargets((D3D11.DepthStencilView?)null, (D3D11.RenderTargetView?)null);

                    if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets)
                        Array.Clear(currentTargets, 0, currentTargets.Length);

                    if (FieldRenderTargetView.GetValue(graphicsDevice) is D3D11.RenderTargetView currentRtv)
                    {
                        if (ReferenceEquals(currentRtv, ownedRtv))
                        {
                            currentRtv.Dispose();
                            FieldRenderTargetView.SetValue(graphicsDevice, null);
                        }
                    }

                    if (FieldSwapChain.GetValue(graphicsDevice) is SwapChain currentSc)
                    {
                        if (ReferenceEquals(currentSc, ownedSwapChain))
                        {
                            currentSc.Dispose();
                            FieldSwapChain.SetValue(graphicsDevice, null);
                        }
                    }

                    // Obligatorio en D3D11 al destruir un SwapChain Flip antes de crear otro sobre el mismo HWND.
                    d3dContext.Flush();
                }

                // Restaurar latencia nativa (1) antes de que MonoGame recree o cambie de modo.
                ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] DXGI FlipDiscard DetachBeforeReset warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Recupera la vinculación tras un GraphicsDevice.Reset() interrumpido en el que DeviceResetting
        /// se disparó pero DeviceReset nunca llegó a emitirse (p. ej. excepción en PresentationChanged /
        /// SetHardwareFullscreen). Si el SwapChain resultante está en modo ventana, vuelve a adjuntar FlipDiscard.
        /// </summary>
        public bool TryRecoverAfterInterruptedReset(GraphicsDevice? graphicsDevice, bool vsync = false)
        {
            if (_disposed || _disabledForSession || _deviceLostDetected || graphicsDevice == null)
                return false;

            if (!TryReadActualSwapChainState(graphicsDevice, out var actual))
                return false;

            if (!actual.IsWindowed)
            {
                ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
                return false;
            }

            Console.WriteLine(
                $"[Display] Recovering DXGI presentation after interrupted Reset (DeviceResetting without DeviceReset; " +
                $"actual={actual.Width}x{actual.Height}, effect={actual.SwapEffect}).");
            return TryAttach(graphicsDevice, isHardwareModeSwitch: false, vsync: vsync);
        }

        /// <summary>
        /// Intenta actualizar el SwapChain actual de MonoGame a FlipDiscard + AllowTearing.
        /// Si no aplica (p. ej. ExclusiveFullscreen o --legacy-dxgi) o falla por cualquier motivo,
        /// restaura MaximumFrameLatency = 1 y deja un SwapChain Sequential funcional.
        /// </summary>
        public bool TryAttach(GraphicsDevice? graphicsDevice, bool isHardwareModeSwitch, bool vsync = false)
        {
            ClearCachedHandles();
            if (_disposed || _deviceLostDetected || graphicsDevice == null || !OperatingSystem.IsWindows())
                return false;

            if (_disabledForSession || isHardwareModeSwitch)
            {
                ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
                return false;
            }

            if (FieldD3dDevice == null || FieldD3dContext == null || FieldSwapChain == null || FieldRenderTargetView == null)
                return false;

            try
            {
                if (FieldD3dDevice.GetValue(graphicsDevice) is not D3D11.Device d3dDevice ||
                    FieldD3dContext.GetValue(graphicsDevice) is not D3D11.DeviceContext d3dContext ||
                    FieldSwapChain.GetValue(graphicsDevice) is not SwapChain oldSwapChain ||
                    FieldRenderTargetView.GetValue(graphicsDevice) is not D3D11.RenderTargetView oldRtv)
                {
                    return false;
                }

                // Verificar si el dispositivo D3D11 ya está perdido antes de manipular SwapChains
                if (DisplayModeController.IsDeviceLostHResult(d3dDevice.DeviceRemovedReason.Code))
                {
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    Console.WriteLine($"[Display] CRITICAL: D3D11 device already lost (reason=0x{d3dDevice.DeviceRemovedReason.Code:X8}); skipping FlipDiscard.");
                    return false;
                }

                var oldDesc = oldSwapChain.Description;
                if (!oldDesc.IsWindowed || oldDesc.OutputHandle == IntPtr.Zero)
                    return false;

                // Si ya es FlipDiscard con AllowTearing, solo recacheamos las referencias y sincronizamos latencia
                if (oldDesc.SwapEffect == SwapEffect.FlipDiscard &&
                    (oldDesc.Flags & SwapChainFlags.AllowTearing) != 0)
                {
                    int targetLat = ComputeMaxFrameLatency(flipActive: true, vsync);
                    _d3dDevice = d3dDevice;
                    _context = d3dContext;
                    _swapChain = oldSwapChain;
                    _renderTargetView = oldRtv;
                    _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                    _allowTearing = true;
                    _active = true;
                    ApplyMaxFrameLatency(graphicsDevice, targetLat);
                    return true;
                }

                // FlipDiscard requiere MSAA desactivado (SampleDescription = 1, 0)
                if (oldDesc.SampleDescription.Count > 1)
                    return false;

                using var dxgiDevice = d3dDevice.QueryInterface<SharpDX.DXGI.Device1>();
                using var adapter = dxgiDevice.Adapter;
                using var factory = adapter.GetParent<Factory1>();

                bool tearingSupported = CheckTearingSupport(factory);
                if (!ShouldUseFlipModel(isHardwareModeSwitch, OperatingSystem.IsWindows(), tearingSupported))
                {
                    dxgiDevice.MaximumFrameLatency = DefaultMaxFrameLatency;
                    _appliedMaxFrameLatency = DefaultMaxFrameLatency;
                    Console.WriteLine("[Display] DXGI AllowTearing not supported; keeping MonoGame Sequential SwapChain.");
                    return false;
                }

                int desiredLatency = ComputeMaxFrameLatency(flipActive: true, vsync);

                var newDesc = new SwapChainDescription
                {
                    BufferCount = FlipBufferCount,
                    ModeDescription = oldDesc.ModeDescription,
                    IsWindowed = true,
                    OutputHandle = oldDesc.OutputHandle,
                    SampleDescription = new SampleDescription(1, 0),
                    SwapEffect = SwapEffect.FlipDiscard,
                    Usage = Usage.RenderTargetOutput,
                    Flags = SwapChainFlags.AllowTearing
                };

                SwapChain newSwapChain;
                D3D11.RenderTargetView newRtv;
                lock (d3dContext)
                {
                    // Desvincular, liberar y hacer Flush() del SwapChain antiguo antes de crear FlipDiscard sobre el mismo HWND
                    d3dContext.OutputMerger.SetTargets((D3D11.DepthStencilView?)null, (D3D11.RenderTargetView?)null);
                    if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets)
                        Array.Clear(currentTargets, 0, currentTargets.Length);
                    oldRtv.Dispose();
                    FieldRenderTargetView.SetValue(graphicsDevice, null);
                    oldSwapChain.Dispose();
                    FieldSwapChain.SetValue(graphicsDevice, null);
                    d3dContext.Flush();

                    try
                    {
                        newSwapChain = new SwapChain(factory, dxgiDevice, newDesc);
                        dxgiDevice.MaximumFrameLatency = desiredLatency;
                        _appliedMaxFrameLatency = desiredLatency;
                        try { factory.MakeWindowAssociation(oldDesc.OutputHandle, WindowAssociationFlags.IgnoreAll); } catch { }
                        using var backBuffer = newSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
                        newRtv = new D3D11.RenderTargetView(d3dDevice, backBuffer);
                        InstallIntoGraphicsDevice(graphicsDevice, d3dContext, newSwapChain, newRtv);
                    }
                    catch (Exception createEx)
                    {
                        if (DisplayModeController.IsDeviceLostException(createEx))
                        {
                            _deviceLostDetected = true;
                            _disabledForSession = true;
                            Console.WriteLine($"[Display] CRITICAL: D3D11 device lost during SwapChain creation (0x{createEx.HResult:X8}): {createEx.Message}");
                            return false;
                        }
                        Console.WriteLine($"[Display] DXGI FlipDiscard creation failed; restoring MonoGame Sequential SwapChain: {createEx.Message}");
                        RestoreSequentialSwapChain(graphicsDevice, d3dDevice, d3dContext, dxgiDevice, factory, oldDesc);
                        _appliedMaxFrameLatency = DefaultMaxFrameLatency;
                        return false;
                    }
                }

                _d3dDevice = d3dDevice;
                _context = d3dContext;
                _swapChain = newSwapChain;
                _renderTargetView = newRtv;
                _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                _allowTearing = true;
                _active = true;

                Console.WriteLine(
                    $"[Display] DXGI FlipDiscard active: {newDesc.ModeDescription.Width}x{newDesc.ModeDescription.Height}, " +
                    $"BufferCount={newDesc.BufferCount}, AllowTearing={_allowTearing}, VSync={vsync}, MaxFrameLatency={_appliedMaxFrameLatency}");
                return true;
            }
            catch (Exception ex)
            {
                if (DisplayModeController.IsDeviceLostException(ex))
                {
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    Console.WriteLine($"[Display] CRITICAL: D3D11 device lost during TryAttach (0x{ex.HResult:X8}): {ex.Message}");
                }
                else
                {
                    Console.WriteLine($"[Display] DXGI FlipDiscard unavailable, using MonoGame default presentation: {ex.Message}");
                }
                ClearCachedHandles();
                return false;
            }
        }

        private static void RestoreSequentialSwapChain(
            GraphicsDevice graphicsDevice,
            D3D11.Device d3dDevice,
            D3D11.DeviceContext d3dContext,
            SharpDX.DXGI.Device1 dxgiDevice,
            Factory1 factory,
            SwapChainDescription originalDesc)
        {
            d3dContext.Flush();
            var fallbackDesc = new SwapChainDescription
            {
                BufferCount = 2,
                ModeDescription = originalDesc.ModeDescription,
                IsWindowed = true,
                OutputHandle = originalDesc.OutputHandle,
                SampleDescription = originalDesc.SampleDescription,
                SwapEffect = SwapEffect.Sequential,
                Usage = Usage.RenderTargetOutput,
                Flags = SwapChainFlags.AllowModeSwitch
            };

            var fallbackSwapChain = new SwapChain(factory, dxgiDevice, fallbackDesc);
            dxgiDevice.MaximumFrameLatency = DefaultMaxFrameLatency;
            try { factory.MakeWindowAssociation(originalDesc.OutputHandle, WindowAssociationFlags.IgnoreAll); } catch { }
            using var fallbackBuf = fallbackSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
            var fallbackRtv = new D3D11.RenderTargetView(d3dDevice, fallbackBuf);
            InstallIntoGraphicsDevice(graphicsDevice, d3dContext, fallbackSwapChain, fallbackRtv);
        }

        private static void InstallIntoGraphicsDevice(
            GraphicsDevice graphicsDevice,
            D3D11.DeviceContext d3dContext,
            SwapChain swapChain,
            D3D11.RenderTargetView rtv)
        {
            FieldSwapChain!.SetValue(graphicsDevice, swapChain);
            FieldRenderTargetView!.SetValue(graphicsDevice, rtv);
            if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets &&
                currentTargets.Length > 0)
            {
                currentTargets[0] = rtv;
            }
            var dsv = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
            d3dContext.OutputMerger.SetTargets(dsv, rtv);
        }

        /// <summary>
        /// En DXGI FlipDiscard, Present() desvincula los render targets del OutputMerger.
        /// Debe llamarse antes de dibujar al backbuffer en cada frame (costo O(1), 0 asignaciones).
        /// </summary>
        public void RebindBackBuffer()
        {
            if (!_active || _disabledForSession || _deviceLostDetected || _context == null || _renderTargetView == null)
                return;

            lock (_context)
                _context.OutputMerger.SetTargets(_depthStencilView, _renderTargetView);
        }

        /// <summary>
        /// Presenta el frame usando FlipDiscard con AllowTearing cuando VSync está desactivado,
        /// usando la propiedad pública graphicsDevice.Metrics = default y lock (_d3dContext).
        /// Distingue estado benigno (DXGI_STATUS_OCCLUDED), pérdida de dispositivo D3D11 y
        /// errores recuperables de SwapChain.
        /// </summary>
        public DxgiPresentResult TryPresent(GraphicsDevice? graphicsDevice, bool vsync, out int errorHResult)
        {
            errorHResult = 0;
            if (!_active || _disabledForSession || _deviceLostDetected || _swapChain == null || _context == null || graphicsDevice == null)
                return DxgiPresentResult.FallbackToMonoGame;

            if (FieldCurrentRenderTargetCount?.GetValue(graphicsDevice) is int activeRtCount && activeRtCount != 0)
                return DxgiPresentResult.FallbackToMonoGame;

            try
            {
                int desiredLatency = ComputeMaxFrameLatency(flipActive: true, vsync);
                if (desiredLatency != _appliedMaxFrameLatency)
                    ApplyMaxFrameLatency(graphicsDevice, desiredLatency);

                graphicsDevice.Metrics = default;
                var (syncInterval, flags) = ComputePresentArgs(vsync, _allowTearing);
                lock (_context)
                    _swapChain.Present(syncInterval, flags);
                return DxgiPresentResult.Presented;
            }
            catch (SharpDX.SharpDXException ex)
            {
                errorHResult = ex.HResult;
                var classification = ClassifyPresentHResult(ex.HResult);
                if (classification == DxgiPresentResult.Presented)
                    return DxgiPresentResult.Presented; // DXGI_STATUS_OCCLUDED: benigno

                if (classification == DxgiPresentResult.DeviceLost)
                {
                    int removedReason = 0;
                    try { if (_d3dDevice != null) removedReason = _d3dDevice.DeviceRemovedReason.Code; } catch { }
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    Console.WriteLine(
                        $"[Display] CRITICAL: D3D11 device lost during Present " +
                        $"(HRESULT=0x{ex.HResult:X8}, DeviceRemovedReason=0x{removedReason:X8}): {ex.Message}");
                    ClientNotifications.WriteDiagnostic(NoticeKind.Error, "Pérdida de dispositivo Direct3D (Device Lost)", ex);
                    ClearCachedHandles();
                    return DxgiPresentResult.DeviceLost;
                }

                Console.WriteLine($"[Display] DXGI FlipDiscard recoverable Present error (0x{ex.HResult:X8}); falling back to MonoGame: {ex.Message}");
                ClearCachedHandles();
                return DxgiPresentResult.FallbackToMonoGame;
            }
        }

        private void ClearCachedHandles()
        {
            _active = false;
            _allowTearing = false;
            _swapChain = null;
            _renderTargetView = null;
            _depthStencilView = null;
            _context = null;
            _d3dDevice = null;
        }

        private static bool CheckTearingSupport(Factory1 factory)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                using var factory5 = factory.QueryInterface<Factory5>();
                buffer = Marshal.AllocHGlobal(sizeof(int));
                Marshal.WriteInt32(buffer, 0);
                factory5.CheckFeatureSupport(Feature.PresentAllowTearing, buffer, sizeof(int));
                return Marshal.ReadInt32(buffer) != 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                    Marshal.FreeHGlobal(buffer);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ClearCachedHandles();
        }
    }
}
