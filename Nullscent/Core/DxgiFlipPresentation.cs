#nullable enable

using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;
using SharpDX.DXGI;
using D3D11 = SharpDX.Direct3D11;

namespace Nullscent.Core
{
    /// <summary>
    /// Actualiza el SwapChain de MonoGame WindowsDX del modelo legacy BitBlt (SwapEffect.Sequential)
    /// al modelo moderno DXGI Flip (SwapEffect.FlipDiscard + AllowTearing) en modos Ventana y Borderless.
    ///
    /// Invariantes de ciclo de vida con MonoGame 3.8.4.1:
    /// 1. En GraphicsDevice.DeviceResetting (antes de CreateSizeDependentResources), desvincula y
    ///    libera el SwapChain FlipDiscard + Flush() poniendo _swapChain = null en GraphicsDevice.
    ///    Esto impide que MonoGame invoque _swapChain.ResizeBuffers(2, ..., AllowModeSwitch) sin
    ///    SwapChainFlags.AllowTearing (lo cual falla con E_INVALIDARG / DXGI_ERROR_INVALID_CALL).
    /// 2. Requiere soporte real de DXGI_FEATURE_PRESENT_ALLOW_TEARING: sin AllowTearing, FlipDiscard
    ///    queda limitado al ritmo de composición del DWM (~120 FPS en modo sin VSync), por lo que en
    ///    ese caso se conserva el SwapChain Sequential estándar de MonoGame.
    /// 3. Conserva IDXGIDevice1.MaximumFrameLatency = 1 para mantener baja latencia de entrada.
    /// 4. Sincroniza _d3dContext (lock), _graphicsMetrics y _currentRenderTargetCount con MonoGame.
    /// </summary>
    internal sealed class DxgiFlipPresentation : IDisposable
    {
        internal const int FlipBufferCount = 3;
        internal const int MaxFrameLatency = 1;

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
        private static readonly FieldInfo? FieldGraphicsMetrics =
            typeof(GraphicsDevice).GetField("_graphicsMetrics", BindingFlags.Instance | BindingFlags.NonPublic);

        // Boxed una sola vez para resetear _graphicsMetrics sin asignaciones por frame.
        private static readonly object EmptyGraphicsMetrics = default(GraphicsMetrics);

        private D3D11.DeviceContext? _context;
        private SwapChain? _swapChain;
        private D3D11.RenderTargetView? _renderTargetView;
        private D3D11.DepthStencilView? _depthStencilView;
        private bool _allowTearing;
        private bool _active;
        private bool _disabledForSession;
        private bool _disposed;

        public bool IsActive => _active && !_disabledForSession && _swapChain != null && _renderTargetView != null;
        public bool AllowTearing => _allowTearing;
        public bool IsDisabledForSession => _disabledForSession;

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
        /// Fuerza la desactivación del backend FlipDiscard para el resto de la sesión (fallback al backend nativo).
        /// </summary>
        public void DisableForSession(GraphicsDevice? graphicsDevice = null)
        {
            _disabledForSession = true;
            if (graphicsDevice != null && _active)
                DetachBeforeReset(graphicsDevice);
            else
                ClearCachedHandles();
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
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] DXGI FlipDiscard DetachBeforeReset warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Intenta actualizar el SwapChain actual de MonoGame a FlipDiscard + AllowTearing.
        /// Si no aplica o falla por cualquier motivo, deja el GraphicsDevice con un SwapChain Sequential
        /// completamente funcional y retorna false.
        /// </summary>
        public bool TryAttach(GraphicsDevice? graphicsDevice, bool isHardwareModeSwitch)
        {
            ClearCachedHandles();
            if (_disposed || _disabledForSession || graphicsDevice == null ||
                !OperatingSystem.IsWindows() || isHardwareModeSwitch)
            {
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

                var oldDesc = oldSwapChain.Description;
                if (!oldDesc.IsWindowed || oldDesc.OutputHandle == IntPtr.Zero)
                    return false;

                // Si ya es FlipDiscard con AllowTearing, solo recacheamos las referencias
                if (oldDesc.SwapEffect == SwapEffect.FlipDiscard &&
                    (oldDesc.Flags & SwapChainFlags.AllowTearing) != 0)
                {
                    _context = d3dContext;
                    _swapChain = oldSwapChain;
                    _renderTargetView = oldRtv;
                    _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                    _allowTearing = true;
                    _active = true;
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
                    Console.WriteLine("[Display] DXGI AllowTearing not supported; keeping MonoGame Sequential SwapChain.");
                    return false;
                }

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
                        dxgiDevice.MaximumFrameLatency = MaxFrameLatency;
                        try { factory.MakeWindowAssociation(oldDesc.OutputHandle, WindowAssociationFlags.IgnoreAll); } catch { }
                        using var backBuffer = newSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
                        newRtv = new D3D11.RenderTargetView(d3dDevice, backBuffer);
                        InstallIntoGraphicsDevice(graphicsDevice, d3dContext, newSwapChain, newRtv);
                    }
                    catch (Exception createEx)
                    {
                        Console.WriteLine($"[Display] DXGI FlipDiscard creation failed; restoring MonoGame Sequential SwapChain: {createEx.Message}");
                        RestoreSequentialSwapChain(graphicsDevice, d3dDevice, d3dContext, dxgiDevice, factory, oldDesc);
                        return false;
                    }
                }

                _context = d3dContext;
                _swapChain = newSwapChain;
                _renderTargetView = newRtv;
                _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                _allowTearing = true;
                _active = true;

                Console.WriteLine(
                    $"[Display] DXGI FlipDiscard active: {newDesc.ModeDescription.Width}x{newDesc.ModeDescription.Height}, " +
                    $"BufferCount={newDesc.BufferCount}, AllowTearing={_allowTearing}, MaxFrameLatency={MaxFrameLatency}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] DXGI FlipDiscard unavailable, using MonoGame default presentation: {ex.Message}");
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
            dxgiDevice.MaximumFrameLatency = MaxFrameLatency;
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
            if (!_active || _disabledForSession || _context == null || _renderTargetView == null)
                return;

            lock (_context)
                _context.OutputMerger.SetTargets(_depthStencilView, _renderTargetView);
        }

        /// <summary>
        /// Presenta el frame usando FlipDiscard con AllowTearing cuando VSync está desactivado,
        /// conservando el lock sobre _d3dContext y el reinicio de GraphicsMetrics de MonoGame.
        /// Retorna true si presentó correctamente; false indica que debe usarse base.EndDraw().
        /// </summary>
        public bool TryPresent(GraphicsDevice? graphicsDevice, bool vsync)
        {
            if (!_active || _disabledForSession || _swapChain == null || _context == null || graphicsDevice == null)
                return false;

            if (FieldCurrentRenderTargetCount?.GetValue(graphicsDevice) is int activeRtCount && activeRtCount != 0)
                return false;

            try
            {
                FieldGraphicsMetrics?.SetValue(graphicsDevice, EmptyGraphicsMetrics);
                var (syncInterval, flags) = ComputePresentArgs(vsync, _allowTearing);
                lock (_context)
                    _swapChain.Present(syncInterval, flags);
                return true;
            }
            catch (SharpDX.SharpDXException ex)
            {
                Console.WriteLine($"[Display] DXGI FlipDiscard Present error (0x{ex.HResult:X8}); falling back: {ex.Message}");
                ClearCachedHandles();
                return false;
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
