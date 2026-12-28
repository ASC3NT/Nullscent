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
    /// Elimina la copia BitBlt del DWM en cada Present(), habilita Independent Flip en Windows 10/11
    /// y hace fallback seguro y silencioso al SwapChain estándar de MonoGame si el driver no lo soporta.
    /// </summary>
    internal sealed class DxgiFlipPresentation : IDisposable
    {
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

        private D3D11.DeviceContext? _context;
        private SwapChain? _swapChain;
        private D3D11.RenderTargetView? _renderTargetView;
        private D3D11.DepthStencilView? _depthStencilView;
        private bool _allowTearing;
        private bool _active;
        private bool _disposed;

        public bool IsActive => _active && _swapChain != null && _renderTargetView != null;
        public bool AllowTearing => _allowTearing;

        /// <summary>
        /// Regla pura para decidir si debe aplicarse FlipDiscard en el modo de pantalla actual.
        /// ExclusiveFullscreen conserva el SwapChain hardware nativo de MonoGame.
        /// </summary>
        internal static bool ShouldUseFlipModel(bool isHardwareModeSwitch, bool isWindows) =>
            isWindows && !isHardwareModeSwitch;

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
        /// Desactiva el seguimiento del SwapChain antes de un GraphicsDeviceManager.ApplyChanges() / Reset().
        /// MonoGame liberará el SwapChain activo al recrearlo.
        /// </summary>
        public void NotifyBeforeReset()
        {
            _active = false;
            _swapChain = null;
            _renderTargetView = null;
            _depthStencilView = null;
            _context = null;
        }

        /// <summary>
        /// Intenta actualizar el SwapChain actual de MonoGame a FlipDiscard (BufferCount=3) con AllowTearing.
        /// Si falla por cualquier motivo (OS antiguo, driver incompatible o versión distinta de MonoGame),
        /// deja el SwapChain original intacto y retorna false sin interrumpir el juego.
        /// </summary>
        public bool TryAttach(GraphicsDevice? graphicsDevice, bool isHardwareModeSwitch)
        {
            NotifyBeforeReset();
            if (_disposed || graphicsDevice == null || !ShouldUseFlipModel(isHardwareModeSwitch, OperatingSystem.IsWindows()))
                return false;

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

                // Si ya es FlipDiscard, solo cacheamos las referencias
                if (oldDesc.SwapEffect == SwapEffect.FlipDiscard)
                {
                    _context = d3dContext;
                    _swapChain = oldSwapChain;
                    _renderTargetView = oldRtv;
                    _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                    _allowTearing = (oldDesc.Flags & SwapChainFlags.AllowTearing) != 0;
                    _active = true;
                    return true;
                }

                // FlipDiscard requiere MSAA desactivado (SampleDescription = 1, 0)
                if (oldDesc.SampleDescription.Count > 1)
                    return false;

                using var dxgiDevice = d3dDevice.QueryInterface<SharpDX.DXGI.Device>();
                using var adapter = dxgiDevice.Adapter;
                using var factory = adapter.GetParent<Factory1>();

                bool tearingSupported = CheckTearingSupport(factory);

                var newDesc = new SwapChainDescription
                {
                    BufferCount = 3,
                    ModeDescription = oldDesc.ModeDescription,
                    IsWindowed = true,
                    OutputHandle = oldDesc.OutputHandle,
                    SampleDescription = new SampleDescription(1, 0),
                    SwapEffect = SwapEffect.FlipDiscard,
                    Usage = Usage.RenderTargetOutput,
                    Flags = tearingSupported ? SwapChainFlags.AllowTearing : SwapChainFlags.None
                };

                // Desvincular y liberar el SwapChain BitBlt antiguo antes de crear el FlipDiscard sobre el mismo HWND
                d3dContext.OutputMerger.ResetTargets();
                oldRtv.Dispose();
                oldSwapChain.Dispose();

                SwapChain newSwapChain;
                try
                {
                    newSwapChain = new SwapChain(factory, d3dDevice, newDesc);
                }
                catch
                {
                    // Fallback seguro a Sequential si el driver rechaza FlipDiscard
                    newDesc.BufferCount = 2;
                    newDesc.SwapEffect = SwapEffect.Sequential;
                    newDesc.Flags = SwapChainFlags.AllowModeSwitch;
                    newSwapChain = new SwapChain(factory, d3dDevice, newDesc);
                    using var fallbackBuf = newSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
                    var fallbackRtv = new D3D11.RenderTargetView(d3dDevice, fallbackBuf);
                    InstallIntoGraphicsDevice(graphicsDevice, d3dContext, newSwapChain, fallbackRtv);
                    return false;
                }

                // Desactivar Alt+Enter automático de DXGI (Nullscent gestiona Alt+Enter limpiamente en DisplayModeController)
                try { factory.MakeWindowAssociation(oldDesc.OutputHandle, WindowAssociationFlags.IgnoreAll); } catch { }

                using var backBuffer = newSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
                var newRtv = new D3D11.RenderTargetView(d3dDevice, backBuffer);

                InstallIntoGraphicsDevice(graphicsDevice, d3dContext, newSwapChain, newRtv);

                _context = d3dContext;
                _swapChain = newSwapChain;
                _renderTargetView = newRtv;
                _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                _allowTearing = tearingSupported;
                _active = true;

                Console.WriteLine(
                    $"[Display] DXGI FlipDiscard active: {newDesc.ModeDescription.Width}x{newDesc.ModeDescription.Height}, " +
                    $"BufferCount={newDesc.BufferCount}, AllowTearing={_allowTearing}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] DXGI FlipDiscard unavailable, using MonoGame default presentation: {ex.Message}");
                NotifyBeforeReset();
                return false;
            }
        }

        private static void InstallIntoGraphicsDevice(
            GraphicsDevice graphicsDevice,
            D3D11.DeviceContext d3dContext,
            SwapChain swapChain,
            D3D11.RenderTargetView rtv)
        {
            FieldSwapChain!.SetValue(graphicsDevice, swapChain);
            FieldRenderTargetView!.SetValue(graphicsDevice, rtv);
            if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView[] currentTargets &&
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
            if (!_active || _context == null || _renderTargetView == null)
                return;

            _context.OutputMerger.SetTargets(_depthStencilView, _renderTargetView);
        }

        /// <summary>
        /// Presenta el frame usando FlipDiscard con AllowTearing cuando VSync está desactivado.
        /// Retorna true si presentó correctamente; false indica que debe usarse base.EndDraw().
        /// </summary>
        public bool TryPresent(bool vsync)
        {
            if (!_active || _swapChain == null)
                return false;

            try
            {
                var (syncInterval, flags) = ComputePresentArgs(vsync, _allowTearing);
                _swapChain.Present(syncInterval, flags);
                return true;
            }
            catch (SharpDX.SharpDXException ex)
            {
                Console.WriteLine($"[Display] DXGI FlipDiscard Present error (0x{ex.HResult:X8}); falling back: {ex.Message}");
                NotifyBeforeReset();
                return false;
            }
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
            NotifyBeforeReset();
        }
    }
}
