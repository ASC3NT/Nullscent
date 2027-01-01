#nullable enable

using System;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using SharpDX.DXGI;
using D3D11 = SharpDX.Direct3D11;

namespace Nullscent.Core
{
    internal readonly record struct PresentationBackendResolution(
        PresentationBackend PersistedBackend,
        PresentationBackend RequestedBackend,
        PresentationBackend EffectiveBackend,
        bool HasCliOverride,
        bool StartupCrashGuardTriggered,
        string Reason);

    /// <summary>
    /// Resuelve de forma determinista el backend de presentación efectivo para la sesión actual
    /// y protege contra bucles de crashes al arrancar con un backend experimental incompatible.
    /// </summary>
    internal static class PresentationBackendPolicy
    {
        internal const string PendingBootMarkerFileName = "presentation_exclusive_flip_boot.pending";

        public static string FormatLabel(PresentationBackend backend) => backend switch
        {
            PresentationBackend.FlipModel => "Flip Model",
            PresentationBackend.HybridDxgi => "Hybrid DXGI",
            PresentationBackend.LegacyDxgi => "Legacy DXGI",
            _ => "Flip Model"
        };

        public static string FormatDescription(PresentationBackend backend) => backend switch
        {
            PresentationBackend.FlipModel => "FlipDiscard en todos los modos (recomendado).",
            PresentationBackend.HybridDxgi => "FlipDiscard en Ventana/Sin bordes; Sequential en Exclusivo.",
            PresentationBackend.LegacyDxgi => "Aviso: puede reportar más FPS sin menor latencia ni mayor fluidez.",
            _ => "FlipDiscard en todos los modos (recomendado)."
        };

        public static PresentationBackendResolution Resolve(
            PresentationBackend persisted,
            bool cliLegacyDxgi,
            bool cliExperimentalExclusive,
            bool previousStartupCrashed)
        {
            if (!Enum.IsDefined(persisted))
                persisted = PresentationBackend.FlipModel;

            if (cliLegacyDxgi)
            {
                return new PresentationBackendResolution(
                    PersistedBackend: persisted,
                    RequestedBackend: PresentationBackend.LegacyDxgi,
                    EffectiveBackend: PresentationBackend.LegacyDxgi,
                    HasCliOverride: true,
                    StartupCrashGuardTriggered: false,
                    Reason: "CLI --legacy-dxgi");
            }

            if (cliExperimentalExclusive)
            {
                if (previousStartupCrashed)
                {
                    return new PresentationBackendResolution(
                        PersistedBackend: persisted,
                        RequestedBackend: PresentationBackend.FlipModel,
                        EffectiveBackend: PresentationBackend.HybridDxgi,
                        HasCliOverride: true,
                        StartupCrashGuardTriggered: true,
                        Reason: "CLI --experimental-exclusive-flip degradado a Hybrid DXGI por fallo en arranque previo");
                }

                return new PresentationBackendResolution(
                    PersistedBackend: persisted,
                    RequestedBackend: PresentationBackend.FlipModel,
                    EffectiveBackend: PresentationBackend.FlipModel,
                    HasCliOverride: true,
                    StartupCrashGuardTriggered: false,
                    Reason: "CLI --experimental-exclusive-flip");
            }

            if (persisted == PresentationBackend.FlipModel && previousStartupCrashed)
            {
                return new PresentationBackendResolution(
                    PersistedBackend: persisted,
                    RequestedBackend: persisted,
                    EffectiveBackend: PresentationBackend.HybridDxgi,
                    HasCliOverride: false,
                    StartupCrashGuardTriggered: true,
                    Reason: "Arranque previo con Flip Model interrumpido antes del primer frame; degradado a Hybrid DXGI");
            }

            return new PresentationBackendResolution(
                PersistedBackend: persisted,
                RequestedBackend: persisted,
                EffectiveBackend: persisted,
                HasCliOverride: false,
                StartupCrashGuardTriggered: false,
                Reason: "Preferencia persistida en settings.json");
        }

        /// <summary>
        /// Detecta si un arranque previo con FlipModel falló antes de presentar el primer frame;
        /// si no falló y el modo solicitado es FlipModel, escribe el marcador temporal que se
        /// eliminará en cuanto se presente el primer frame con éxito.
        /// </summary>
        public static bool BeginStartupGuard(string cacheDirectory, PresentationBackend requestedBeforeGuard)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory))
                return false;

            string markerPath = Path.Combine(cacheDirectory, PendingBootMarkerFileName);
            bool previousCrashed = false;
            try
            {
                if (File.Exists(markerPath))
                {
                    previousCrashed = true;
                    File.Delete(markerPath);
                }
                else if (requestedBeforeGuard == PresentationBackend.FlipModel)
                {
                    Directory.CreateDirectory(cacheDirectory);
                    File.WriteAllText(markerPath, DateTime.UtcNow.ToString("O"));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] Startup guard warning: {ex.Message}");
            }

            return previousCrashed;
        }

        public static void MarkFirstFramePresented(string cacheDirectory)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory))
                return;

            string markerPath = Path.Combine(cacheDirectory, PendingBootMarkerFileName);
            try
            {
                if (File.Exists(markerPath))
                    File.Delete(markerPath);
            }
            catch
            {
                // Best-effort cleanup; never interrupt rendering.
            }
        }
    }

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

    internal enum DxgiLifecycleState
    {
        Uninitialized,
        MonoGameNative,
        Detaching,
        Attaching,
        FlipWindowed,
        FlipExclusive,
        DeviceLost
    }

    /// <summary>
    /// Gestiona la presentación moderna DXGI Flip (SwapEffect.FlipDiscard, BufferCount = 3)
    /// sobre el GraphicsDevice de MonoGame WindowsDX 3.8.4.1.
    ///
    /// - Windowed / Borderless (activo por defecto): FlipDiscard + BufferCount = 3 + AllowTearing
    ///   (requiere soporte real de DXGI_FEATURE_PRESENT_ALLOW_TEARING).
    /// - ExclusiveFullscreen (opt-in con --experimental-exclusive-flip): FlipDiscard + BufferCount = 3 +
    ///   AllowModeSwitch (sin AllowTearing; Present(0, None) en modo sin VSync).
    /// - MaximumFrameLatency = 2 cuando FlipDiscard está activo sin VSync; 1 con VSync activo,
    ///   en modo nativo Sequential o en --legacy-dxgi.
    /// - Transiciones atómicas: ante cualquier fallo durante creación o SetFullscreenState,
    ///   restaura siempre un SwapChain Sequential válido + Flush() en GraphicsDevice para no dejar
    ///   referencias liberadas ni provocar NullReferenceException en PlatformDispose().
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
        private static readonly Func<GraphicsDevice, int>? GetterCurrentRenderTargetCount =
            BuildCurrentRenderTargetCountGetter();

        private static Func<GraphicsDevice, int>? BuildCurrentRenderTargetCountGetter()
        {
            if (FieldCurrentRenderTargetCount == null || FieldCurrentRenderTargetCount.FieldType != typeof(int))
                return null;
            try
            {
                var deviceParam = Expression.Parameter(typeof(GraphicsDevice), "device");
                var fieldExpr = Expression.Field(deviceParam, FieldCurrentRenderTargetCount);
                return Expression.Lambda<Func<GraphicsDevice, int>>(fieldExpr, deviceParam).Compile();
            }
            catch
            {
                return null;
            }
        }

        internal static bool HasCompiledRenderTargetCountGetter => GetterCurrentRenderTargetCount != null;

        private static bool HasActiveCustomRenderTarget(GraphicsDevice graphicsDevice)
        {
            if (GetterCurrentRenderTargetCount != null)
                return GetterCurrentRenderTargetCount(graphicsDevice) != 0;
            return FieldCurrentRenderTargetCount?.GetValue(graphicsDevice) is int activeRtCount && activeRtCount != 0;
        }

        private D3D11.DeviceContext? _context;
        private D3D11.Device? _d3dDevice;
        private SwapChain? _swapChain;
        private D3D11.RenderTargetView? _renderTargetView;
        private D3D11.DepthStencilView? _depthStencilView;
        private Microsoft.Xna.Framework.GameWindow? _gameWindow;
        private FieldInfo? _fieldSwitchingFullScreen;
        private bool _allowTearing;
        private bool _isExclusiveMode;
        private bool _active;
        private bool _isTransitioningSwapChain;
        private int _reentrancyDepth;
        private long _swapChainGeneration;
        private DxgiLifecycleState _lifecycleState = DxgiLifecycleState.Uninitialized;
        private bool _disabledForSession;
        private bool _exclusiveFlipDisabledForSession;
        private bool _declinedByHardware;
        private bool _experimentalExclusiveEnabled;
        private bool _deviceLostDetected;
        private bool _wasOccluded;
        private bool _needsExclusiveReacquire;
        private bool _disposed;
        private bool _fallbackNoticeSent;
        private int _appliedMaxFrameLatency = DefaultMaxFrameLatency;

        public bool WasOccluded => _wasOccluded;
        public bool NeedsExclusiveReacquire => _needsExclusiveReacquire;
        public void ClearOccludedFlag() => _wasOccluded = false;

        public bool DiagnosticsEnabled { get; set; }
        public long SwapChainGeneration => _swapChainGeneration;
        public DxgiLifecycleState LifecycleState => _lifecycleState;
        public Action<string, NoticeKind>? OnFallbackNotice { get; set; }

        private void LogDiag(string message)
        {
            if (DiagnosticsEnabled)
                Console.WriteLine($"[DisplayDiag][T={Environment.CurrentManagedThreadId}][Gen={_swapChainGeneration}][Depth={_reentrancyDepth}][State={_lifecycleState}] {message}");
        }

        public bool IsActive => _active && !_disabledForSession && !_deviceLostDetected && _swapChain != null && _renderTargetView != null;
        public bool AllowTearing => _allowTearing;
        public bool IsExclusiveMode => _isExclusiveMode;
        public bool IsDisabledForSession => _disabledForSession;
        public bool IsExclusiveFlipDisabledForSession => _exclusiveFlipDisabledForSession;
        public bool IsDeclinedByHardware => _declinedByHardware;
        public bool IsExperimentalExclusiveEnabled => _experimentalExclusiveEnabled;
        public bool DeviceLostDetected => _deviceLostDetected;
        public int AppliedMaxFrameLatency => _appliedMaxFrameLatency;

        public void AttachWindow(Microsoft.Xna.Framework.GameWindow? window)
        {
            _gameWindow = window;
            _fieldSwitchingFullScreen = window?.GetType().GetField(
                "_switchingFullScreen",
                BindingFlags.Instance | BindingFlags.NonPublic);
        }

        private bool BeginSuppressWinFormsResize()
        {
            if (_gameWindow == null || _fieldSwitchingFullScreen == null)
                return false;
            try
            {
                bool prev = _fieldSwitchingFullScreen.GetValue(_gameWindow) is bool b && b;
                if (!prev)
                    _fieldSwitchingFullScreen.SetValue(_gameWindow, true);
                return prev;
            }
            catch
            {
                return false;
            }
        }

        private void EndSuppressWinFormsResize(bool previousValue)
        {
            if (_gameWindow == null || _fieldSwitchingFullScreen == null)
                return;
            try
            {
                _fieldSwitchingFullScreen.SetValue(_gameWindow, previousValue);
            }
            catch
            {
                // Best-effort restore
            }
        }

        public void ConfigureForSession(PresentationBackend effectiveBackend)
        {
            _fallbackNoticeSent = false;
            _exclusiveFlipDisabledForSession = false;
            _declinedByHardware = false;
            if (effectiveBackend == PresentationBackend.LegacyDxgi)
            {
                DisableForSession();
            }
            else if (effectiveBackend == PresentationBackend.FlipModel)
            {
                _disabledForSession = false;
                _experimentalExclusiveEnabled = true;
            }
            else
            {
                _disabledForSession = false;
                _experimentalExclusiveEnabled = false;
            }
        }

        private void NotifyFallbackOnce(string message, NoticeKind kind = NoticeKind.Warning)
        {
            if (_fallbackNoticeSent)
                return;
            _fallbackNoticeSent = true;
            OnFallbackNotice?.Invoke(message, kind);
        }

        public void EnableExperimentalExclusiveFlip()
        {
            if (!_disabledForSession)
                _experimentalExclusiveEnabled = true;
        }

        /// <summary>
        /// Regla pura para decidir si debe aplicarse FlipDiscard en el modo de pantalla actual.
        /// - Windowed / Borderless: requiere Windows + soporte real de AllowTearing.
        /// - ExclusiveFullscreen: requiere Windows + flag explícito --experimental-exclusive-flip.
        /// </summary>
        internal static bool ShouldUseFlipModel(
            bool isHardwareModeSwitch,
            bool isWindows,
            bool tearingSupported,
            bool allowExperimentalExclusive = false)
        {
            if (!isWindows)
                return false;
            return isHardwareModeSwitch ? allowExperimentalExclusive : tearingSupported;
        }

        /// <summary>
        /// Regla pura para IDXGIDevice1.MaximumFrameLatency:
        /// - 2 cuando FlipDiscard está activo con VSync desactivado.
        /// - 1 cuando VSync está activo, en Sequential nativo o en --legacy-dxgi.
        /// Nunca utiliza 3 por defecto.
        /// </summary>
        internal static int ComputeMaxFrameLatency(bool flipActive, bool vsync) =>
            (flipActive && !vsync) ? UncappedFlipMaxFrameLatency : DefaultMaxFrameLatency;

        /// <summary>
        /// Calcula (syncInterval, presentFlags) según VSync, AllowTearing y si el SwapChain está en
        /// ExclusiveFullscreen real (donde DXGI prohíbe DXGI_PRESENT_ALLOW_TEARING).
        /// </summary>
        internal static (int SyncInterval, PresentFlags Flags) ComputePresentArgs(
            bool vsync,
            bool allowTearing,
            bool isExclusive = false)
        {
            if (vsync)
                return (1, PresentFlags.None);
            if (isExclusive)
                return (0, PresentFlags.None);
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
            _experimentalExclusiveEnabled = false;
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
        /// Si tenemos un SwapChain FlipDiscard activo (Windowed, Borderless o Exclusive), sale
        /// limpiamente de fullscreen si aplica, lo desvincula, lo libera junto con su RTV,
        /// asigna _swapChain = null en GraphicsDevice y ejecuta Flush().
        /// </summary>
        public void DetachBeforeReset(GraphicsDevice? graphicsDevice, long transitionId = 0, string origin = "DeviceResetting")
        {
            int depth = System.Threading.Interlocked.Increment(ref _reentrancyDepth);
            try
            {
                if (_isTransitioningSwapChain)
                {
                    LogDiag($"DetachBeforeReset skipped (re-entrant, tx={transitionId}, origin={origin})");
                    return;
                }

                bool wasActive = _active;
                bool wasExclusive = _isExclusiveMode;
                var prevState = _lifecycleState;
                var ownedSwapChain = _swapChain;
                var ownedRtv = _renderTargetView;
                ClearCachedHandles();

                if (!wasActive || graphicsDevice == null || FieldD3dContext == null || FieldSwapChain == null || FieldRenderTargetView == null)
                {
                    _lifecycleState = _deviceLostDetected ? DxgiLifecycleState.DeviceLost : DxgiLifecycleState.MonoGameNative;
                    LogDiag($"DetachBeforeReset no-op (wasActive={wasActive}, tx={transitionId}, origin={origin}, {prevState}->{_lifecycleState})");
                    return;
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                _isTransitioningSwapChain = true;
                _lifecycleState = DxgiLifecycleState.Detaching;
                bool prevSwitching = BeginSuppressWinFormsResize();
                try
                {
                    if (FieldD3dContext.GetValue(graphicsDevice) is not D3D11.DeviceContext d3dContext)
                    {
                        _lifecycleState = _deviceLostDetected ? DxgiLifecycleState.DeviceLost : DxgiLifecycleState.MonoGameNative;
                        return;
                    }

                    lock (d3dContext)
                    {
                        d3dContext.OutputMerger.SetTargets((D3D11.DepthStencilView?)null, (D3D11.RenderTargetView?)null);

                        if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets)
                            Array.Clear(currentTargets, 0, currentTargets.Length);

                        // Desvincular referencias en GraphicsDevice ANTES de SetFullscreenState(false, null),
                        // porque SetFullscreenState envía WM_SIZE síncronamente y puede re-entrar en OnResize/Reset.
                        if (FieldRenderTargetView.GetValue(graphicsDevice) is D3D11.RenderTargetView currentRtv &&
                            ReferenceEquals(currentRtv, ownedRtv))
                        {
                            FieldRenderTargetView.SetValue(graphicsDevice, null);
                        }
                        if (ownedRtv != null && !ownedRtv.IsDisposed)
                        {
                            try { ownedRtv.Dispose(); }
                            catch (Exception rtvEx)
                            {
                                Console.WriteLine($"[Display] RTV dispose error in DetachBeforeReset (Gen={_swapChainGeneration}, HRESULT=0x{rtvEx.HResult:X8}): {rtvEx.GetType().Name}: {rtvEx.Message}");
                            }
                        }

                        if (FieldSwapChain.GetValue(graphicsDevice) is SwapChain currentSc &&
                            ReferenceEquals(currentSc, ownedSwapChain))
                        {
                            FieldSwapChain.SetValue(graphicsDevice, null);
                        }

                        if (ownedSwapChain != null && !ownedSwapChain.IsDisposed)
                        {
                            try
                            {
                                // Solo salir de fullscreen si el SwapChain está realmente en modo exclusivo
                                // (evita llamadas SetFullscreenState(false) innecesarias en drivers antiguos).
                                bool isCurrentlyFs = false;
                                try
                                {
                                    ownedSwapChain.GetFullscreenState(out var fsRaw, out var fsOut);
                                    fsOut?.Dispose();
                                    isCurrentlyFs = fsRaw;
                                }
                                catch
                                {
                                    isCurrentlyFs = wasExclusive;
                                }
                                if (isCurrentlyFs)
                                    ownedSwapChain.SetFullscreenState(false, null);
                            }
                            catch (Exception fsEx)
                            {
                                Console.WriteLine($"[Display] SetFullscreenState(false) error in DetachBeforeReset (Gen={_swapChainGeneration}, HRESULT=0x{fsEx.HResult:X8}): {fsEx.GetType().Name}: {fsEx.Message}");
                            }
                            finally
                            {
                                try { if (!ownedSwapChain.IsDisposed) ownedSwapChain.Dispose(); }
                                catch (Exception scEx)
                                {
                                    Console.WriteLine($"[Display] SwapChain.Dispose error in DetachBeforeReset (Gen={_swapChainGeneration}, HRESULT=0x{scEx.HResult:X8}): {scEx.GetType().Name}: {scEx.Message}\n{scEx.StackTrace}");
                                    _disabledForSession = true;
                                }
                            }
                        }

                        // Obligatorio en D3D11 al destruir un SwapChain Flip antes de crear otro sobre el mismo HWND.
                        // IMPORTANTE: NO llamar ClearState() porque borra el Viewport y estados cacheados por MonoGame
                        // (provocando pantalla negra al quedar RSSetViewports en 0x0).
                        d3dContext.Flush();
                    }

                    // Restaurar latencia nativa (1) antes de que MonoGame recree o cambie de modo.
                    ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
                    _lifecycleState = _deviceLostDetected ? DxgiLifecycleState.DeviceLost : DxgiLifecycleState.MonoGameNative;
                    LogDiag($"DetachBeforeReset completed in {sw.Elapsed.TotalMilliseconds:F2}ms (tx={transitionId}, origin={origin}, {prevState}->{_lifecycleState})");
                }
                catch (Exception ex)
                {
                    // No ocultar excepciones nativas (p. ej. SEHException): registrar diagnóstico completo y degradar sesión a Sequential.
                    Console.WriteLine(
                        $"[Display] CRITICAL DetachBeforeReset native/COM error (tx={transitionId}, origin={origin}, Gen={_swapChainGeneration}, " +
                        $"HRESULT=0x{ex.HResult:X8}): {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
                    ClientNotifications.WriteDiagnostic(NoticeKind.Warning, $"Error DXGI en DetachBeforeReset (0x{ex.HResult:X8}); degradando a presentación nativa.", ex);
                    _disabledForSession = true;
                    _lifecycleState = DxgiLifecycleState.MonoGameNative;
                }
                finally
                {
                    EndSuppressWinFormsResize(prevSwitching);
                    _isTransitioningSwapChain = false;
                }
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _reentrancyDepth);
            }
        }

        /// <summary>
        /// Recupera la vinculación tras un GraphicsDevice.Reset() interrumpido en el que DeviceResetting
        /// se disparó pero DeviceReset nunca llegó a emitirse (p. ej. excepción en PresentationChanged /
        /// SetHardwareFullscreen).
        /// </summary>
        public bool TryRecoverAfterInterruptedReset(GraphicsDevice? graphicsDevice, bool vsync = false)
        {
            if (_disposed || _disabledForSession || _deviceLostDetected || graphicsDevice == null)
                return false;

            if (!TryReadActualSwapChainState(graphicsDevice, out var actual))
                return false;

            if (!actual.IsWindowed)
            {
                if (_experimentalExclusiveEnabled)
                    return TryAttach(graphicsDevice, isHardwareModeSwitch: true, vsync: vsync);

                ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
                return false;
            }

            Console.WriteLine(
                $"[Display] Recovering DXGI presentation after interrupted Reset (DeviceResetting without DeviceReset; " +
                $"actual={actual.Width}x{actual.Height}, effect={actual.SwapEffect}).");
            return TryAttach(graphicsDevice, isHardwareModeSwitch: false, vsync: vsync);
        }

        /// <summary>
        /// Intenta actualizar el SwapChain actual de MonoGame a FlipDiscard (BufferCount = 3).
        /// En Windowed/Borderless usa AllowTearing; en ExclusiveFullscreen (solo bajo --experimental-exclusive-flip)
        /// usa AllowModeSwitch sin AllowTearing siguiendo la secuencia oficial ResizeTarget -> SetFullscreenState -> ResizeBuffers.
        /// Si no aplica o falla, restaura siempre un SwapChain Sequential válido + MaximumFrameLatency = 1.
        /// </summary>
        public bool TryAttach(GraphicsDevice? graphicsDevice, bool isHardwareModeSwitch, bool vsync = false, long transitionId = 0, string origin = "Apply")
        {
            int depth = System.Threading.Interlocked.Increment(ref _reentrancyDepth);
            try
            {
                if (_isTransitioningSwapChain)
                {
                    LogDiag($"TryAttach skipped (re-entrant, tx={transitionId}, origin={origin}, exclusive={isHardwareModeSwitch})");
                    return false;
                }
                ClearCachedHandles();
                if (_disposed || _deviceLostDetected || graphicsDevice == null || !OperatingSystem.IsWindows())
                    return false;

                if (_disabledForSession || (isHardwareModeSwitch && (!_experimentalExclusiveEnabled || _exclusiveFlipDisabledForSession)))
                {
                    ApplyMaxFrameLatency(graphicsDevice, DefaultMaxFrameLatency);
                    _lifecycleState = DxgiLifecycleState.MonoGameNative;
                    LogDiag($"TryAttach skipped by policy (tx={transitionId}, origin={origin}, disabled={_disabledForSession}, exclDisabled={_exclusiveFlipDisabledForSession})");
                    return false;
                }

                if (FieldD3dDevice == null || FieldD3dContext == null || FieldSwapChain == null || FieldRenderTargetView == null)
                    return false;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var prevState = _lifecycleState;
                Output? exclusiveTargetOutput = null;
                _isTransitioningSwapChain = true;
                _lifecycleState = DxgiLifecycleState.Attaching;
                bool prevSwitching = BeginSuppressWinFormsResize();
                try
            {
                if (FieldD3dDevice.GetValue(graphicsDevice) is not D3D11.Device d3dDevice ||
                    FieldD3dContext.GetValue(graphicsDevice) is not D3D11.DeviceContext d3dContext ||
                    FieldSwapChain.GetValue(graphicsDevice) is not SwapChain oldSwapChain ||
                    FieldRenderTargetView.GetValue(graphicsDevice) is not D3D11.RenderTargetView oldRtv)
                {
                    _lifecycleState = _deviceLostDetected ? DxgiLifecycleState.DeviceLost : DxgiLifecycleState.MonoGameNative;
                    return false;
                }

                if (DisplayModeController.IsDeviceLostHResult(d3dDevice.DeviceRemovedReason.Code))
                {
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    _lifecycleState = DxgiLifecycleState.DeviceLost;
                    Console.WriteLine($"[Display] CRITICAL: D3D11 device already lost (reason=0x{d3dDevice.DeviceRemovedReason.Code:X8}); skipping FlipDiscard.");
                    return false;
                }

                var oldDesc = oldSwapChain.Description;
                if (oldDesc.OutputHandle == IntPtr.Zero || oldDesc.SampleDescription.Count > 1)
                {
                    _lifecycleState = DxgiLifecycleState.MonoGameNative;
                    return false;
                }

                bool currentlyExclusive = false;
                try
                {
                    oldSwapChain.GetFullscreenState(out var fsRaw, out exclusiveTargetOutput);
                    currentlyExclusive = fsRaw;
                }
                catch
                {
                    currentlyExclusive = !oldDesc.IsWindowed;
                }

                // Nota: en cambios de resolución/VSync en caliente (Exclusive -> Exclusive),
                // DetachBeforeReset limpió _swapChain = null, por lo que MonoGame creó el nuevo
                // SwapChain en ventana y WinFormsGameWindow.OnPresentationChanged solo llamó ResizeTargets().
                // Aquí completamos limpiamente ResizeTarget -> SetFullscreenState(true) -> ResizeBuffers.
                // Si DXGI rechaza SetFullscreenState(true) (p. ej. falta de foco), el rollback atómico
                // restaura un SwapChain Sequential válido y ValidateActualDxgiState degrada a Borderless.

                // Si ya tenemos el SwapChain FlipDiscard esperado (incluyendo coincidencia real de modo exclusivo),
                // solo recacheamos referencias, latencia y estado de ciclo de vida.
                bool expectedTearFlag = !isHardwareModeSwitch;
                if (oldDesc.SwapEffect == SwapEffect.FlipDiscard &&
                    oldDesc.BufferCount == FlipBufferCount &&
                    ((oldDesc.Flags & SwapChainFlags.AllowTearing) != 0) == expectedTearFlag &&
                    currentlyExclusive == isHardwareModeSwitch)
                {
                    int targetLat = ComputeMaxFrameLatency(flipActive: true, vsync);
                    _d3dDevice = d3dDevice;
                    _context = d3dContext;
                    _swapChain = oldSwapChain;
                    _renderTargetView = oldRtv;
                    _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                    _allowTearing = expectedTearFlag;
                    _isExclusiveMode = isHardwareModeSwitch;
                    _active = true;
                    _lifecycleState = _isExclusiveMode ? DxgiLifecycleState.FlipExclusive : DxgiLifecycleState.FlipWindowed;
                    ApplyMaxFrameLatency(graphicsDevice, targetLat);
                    LogDiag($"TryAttach reused existing FlipDiscard SwapChain (tx={transitionId}, origin={origin}, state={_lifecycleState})");
                    return true;
                }

                using var dxgiDevice = d3dDevice.QueryInterface<SharpDX.DXGI.Device1>();
                using var adapter = dxgiDevice.Adapter;
                using var factory = adapter.GetParent<Factory1>();

                // En hardware/SO antiguo (WDDM < 2.0 / sin DXGI 1.4), FlipDiscard no está soportado.
                bool flipModelSupported = CheckFlipDiscardSupport(factory);
                bool tearingSupported = flipModelSupported && !isHardwareModeSwitch && CheckTearingSupport(factory);
                if (!flipModelSupported || !ShouldUseFlipModel(isHardwareModeSwitch, OperatingSystem.IsWindows(), tearingSupported, _experimentalExclusiveEnabled))
                {
                    dxgiDevice.MaximumFrameLatency = DefaultMaxFrameLatency;
                    _appliedMaxFrameLatency = DefaultMaxFrameLatency;
                    _declinedByHardware = !flipModelSupported || (!isHardwareModeSwitch && !tearingSupported);
                    _lifecycleState = DxgiLifecycleState.MonoGameNative;
                    Console.WriteLine($"[Display] DXGI FlipDiscard not supported/declined (dxgi14={flipModelSupported}, tearing={tearingSupported}); keeping MonoGame Sequential SwapChain.");
                    return false;
                }

                int desiredLatency = ComputeMaxFrameLatency(flipActive: true, vsync);
                var modeDesc = oldDesc.ModeDescription;
                SwapChainFlags swapFlags = isHardwareModeSwitch
                    ? SwapChainFlags.AllowModeSwitch
                    : SwapChainFlags.AllowTearing;

                var newDesc = new SwapChainDescription
                {
                    BufferCount = FlipBufferCount,
                    ModeDescription = modeDesc,
                    IsWindowed = true,
                    OutputHandle = oldDesc.OutputHandle,
                    SampleDescription = new SampleDescription(1, 0),
                    SwapEffect = SwapEffect.FlipDiscard,
                    Usage = Usage.RenderTargetOutput,
                    Flags = swapFlags
                };

                SwapChain? newSwapChain = null;
                D3D11.RenderTargetView? newRtv = null;
                lock (d3dContext)
                {
                    try
                    {
                        // Desvincular, salir de fullscreen si aplica, liberar y hacer Flush antes de crear el nuevo SwapChain
                        // (sin ClearState(), que borraría el Viewport/RasterizerState cacheados por MonoGame).
                        d3dContext.OutputMerger.SetTargets((D3D11.DepthStencilView?)null, (D3D11.RenderTargetView?)null);
                        if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets)
                            Array.Clear(currentTargets, 0, currentTargets.Length);
                        FieldRenderTargetView.SetValue(graphicsDevice, null);
                        if (!oldRtv.IsDisposed)
                            oldRtv.Dispose();
                        FieldSwapChain.SetValue(graphicsDevice, null);
                        if (currentlyExclusive)
                        {
                            try { oldSwapChain.SetFullscreenState(false, null); } catch { }
                        }
                        if (!oldSwapChain.IsDisposed)
                            oldSwapChain.Dispose();
                        d3dContext.Flush();

                        newSwapChain = new SwapChain(factory, dxgiDevice, newDesc);
                        try { factory.MakeWindowAssociation(oldDesc.OutputHandle, WindowAssociationFlags.IgnoreAll); } catch { }

                        if (isHardwareModeSwitch)
                        {
                            // Secuencia oficial DXGI para Flip Model en ExclusiveFullscreen (sin AllowTearing)
                            newSwapChain.ResizeTarget(ref modeDesc);
                            newSwapChain.SetFullscreenState(true, exclusiveTargetOutput);
                            newSwapChain.ResizeBuffers(
                                FlipBufferCount,
                                modeDesc.Width,
                                modeDesc.Height,
                                modeDesc.Format,
                                SwapChainFlags.AllowModeSwitch);
                        }

                        dxgiDevice.MaximumFrameLatency = desiredLatency;
                        _appliedMaxFrameLatency = desiredLatency;

                        using var backBuffer = newSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
                        newRtv = new D3D11.RenderTargetView(d3dDevice, backBuffer);
                        InstallIntoGraphicsDevice(graphicsDevice, d3dContext, newSwapChain, newRtv);
                    }
                    catch (Exception createEx)
                    {
                        // Rollback atómico: liberar cualquier recurso parcial y restaurar Sequential funcional
                        if (newRtv != null)
                        {
                            try { if (!newRtv.IsDisposed) newRtv.Dispose(); } catch { }
                            newRtv = null;
                        }
                        if (newSwapChain != null)
                        {
                            try { newSwapChain.SetFullscreenState(false, null); } catch { }
                            try { if (!newSwapChain.IsDisposed) newSwapChain.Dispose(); } catch { }
                            newSwapChain = null;
                        }

                        if (DisplayModeController.IsDeviceLostException(createEx))
                        {
                            _deviceLostDetected = true;
                            _disabledForSession = true;
                            _lifecycleState = DxgiLifecycleState.DeviceLost;
                            Console.WriteLine($"[Display] CRITICAL: D3D11 device lost during SwapChain creation (0x{createEx.HResult:X8}): {createEx.Message}");
                            return false;
                        }

                        Console.WriteLine(
                            $"[Display] DXGI FlipDiscard creation/transition failed (exclusive={isHardwareModeSwitch}, " +
                            $"size={modeDesc.Width}x{modeDesc.Height}, vsync={vsync}, flags={swapFlags}, HRESULT=0x{createEx.HResult:X8}); " +
                            $"restoring MonoGame Sequential SwapChain (windowed): {createEx.Message}");
                        // Si DXGI rechazó la transición exclusiva (0x887A0022 / 0x80070005 / etc.),
                        // restaurar siempre Sequential en modo ventana seguro sin volver a forzar SetFullscreenState(true).
                        if (isHardwareModeSwitch)
                            _exclusiveFlipDisabledForSession = true;

                        bool restored = RestoreSequentialSwapChain(
                            graphicsDevice, d3dDevice, d3dContext, dxgiDevice, factory, oldDesc,
                            restoreExclusive: false,
                            exclusiveTargetOutput);
                        if (restored)
                        {
                            _swapChainGeneration++;
                            _appliedMaxFrameLatency = DefaultMaxFrameLatency;
                            _lifecycleState = DxgiLifecycleState.MonoGameNative;
                        }
                        else
                        {
                            _deviceLostDetected = true;
                            _disabledForSession = true;
                            _lifecycleState = DxgiLifecycleState.DeviceLost;
                        }
                        NotifyFallbackOnce(
                            isHardwareModeSwitch
                                ? "Flip Model no estuvo disponible en pantalla completa exclusiva; recuperando en modo seguro."
                                : "DXGI FlipDiscard no estuvo disponible; se usó la presentación nativa de MonoGame.");
                        return false;
                    }
                }

                _d3dDevice = d3dDevice;
                _context = d3dContext;
                _swapChain = newSwapChain;
                _renderTargetView = newRtv;
                _depthStencilView = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
                _allowTearing = !isHardwareModeSwitch && tearingSupported;
                _isExclusiveMode = isHardwareModeSwitch;
                _active = true;
                _swapChainGeneration++;
                _lifecycleState = _isExclusiveMode ? DxgiLifecycleState.FlipExclusive : DxgiLifecycleState.FlipWindowed;

                Console.WriteLine(
                    $"[Display] DXGI FlipDiscard active (Gen={_swapChainGeneration}): {modeDesc.Width}x{modeDesc.Height}, " +
                    $"Exclusive={_isExclusiveMode}, SwapEffect={newDesc.SwapEffect}, BufferCount={newDesc.BufferCount}, " +
                    $"Flags={swapFlags}, AllowTearing={_allowTearing}, VSync={vsync}, MaxFrameLatency={_appliedMaxFrameLatency}");
                LogDiag($"TryAttach succeeded in {sw.Elapsed.TotalMilliseconds:F2}ms (tx={transitionId}, origin={origin}, {prevState}->{_lifecycleState})");
                return true;
            }
            catch (Exception ex)
            {
                if (DisplayModeController.IsDeviceLostException(ex))
                {
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    _lifecycleState = DxgiLifecycleState.DeviceLost;
                    Console.WriteLine($"[Display] CRITICAL: D3D11 device lost during TryAttach (0x{ex.HResult:X8}): {ex.Message}\n{ex.StackTrace}");
                }
                else
                {
                    _lifecycleState = DxgiLifecycleState.MonoGameNative;
                    Console.WriteLine($"[Display] DXGI FlipDiscard unavailable (tx={transitionId}, origin={origin}, HRESULT=0x{ex.HResult:X8}), using MonoGame default presentation: {ex.GetType().Name}: {ex.Message}");
                }
                ClearCachedHandles();
                return false;
            }
            finally
            {
                exclusiveTargetOutput?.Dispose();
                EndSuppressWinFormsResize(prevSwitching);
                _isTransitioningSwapChain = false;
            }
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _reentrancyDepth);
            }
        }

        private static bool RestoreSequentialSwapChain(
            GraphicsDevice graphicsDevice,
            D3D11.Device d3dDevice,
            D3D11.DeviceContext d3dContext,
            SharpDX.DXGI.Device1 dxgiDevice,
            Factory1 factory,
            SwapChainDescription originalDesc,
            bool restoreExclusive = false,
            Output? targetOutput = null)
        {
            SwapChain? fallbackSwapChain = null;
            D3D11.RenderTargetView? fallbackRtv = null;
            try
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

                fallbackSwapChain = new SwapChain(factory, dxgiDevice, fallbackDesc);
                dxgiDevice.MaximumFrameLatency = DefaultMaxFrameLatency;
                try { factory.MakeWindowAssociation(originalDesc.OutputHandle, WindowAssociationFlags.IgnoreAll); } catch { }

                if (restoreExclusive)
                {
                    try
                    {
                        fallbackSwapChain.SetFullscreenState(true, targetOutput);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Display] Sequential fallback stayed windowed (0x{ex.HResult:X8}): {ex.Message}");
                    }
                }

                using var fallbackBuf = fallbackSwapChain.GetBackBuffer<D3D11.Texture2D>(0);
                fallbackRtv = new D3D11.RenderTargetView(d3dDevice, fallbackBuf);
                InstallIntoGraphicsDevice(graphicsDevice, d3dContext, fallbackSwapChain, fallbackRtv);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] CRITICAL: RestoreSequentialSwapChain failed (HRESULT=0x{ex.HResult:X8}): {ex.GetType().Name}: {ex.Message}");
                if (fallbackRtv != null)
                {
                    try { if (!fallbackRtv.IsDisposed) fallbackRtv.Dispose(); } catch { }
                }
                if (fallbackSwapChain != null)
                {
                    try { fallbackSwapChain.SetFullscreenState(false, null); } catch { }
                    try { if (!fallbackSwapChain.IsDisposed) fallbackSwapChain.Dispose(); } catch { }
                }
                return false;
            }
        }

        private static void InstallIntoGraphicsDevice(
            GraphicsDevice graphicsDevice,
            D3D11.DeviceContext d3dContext,
            SwapChain swapChain,
            D3D11.RenderTargetView rtv)
        {
            var dsv = FieldDepthStencilView?.GetValue(graphicsDevice) as D3D11.DepthStencilView;
            d3dContext.OutputMerger.SetTargets(dsv, rtv);
            FieldSwapChain!.SetValue(graphicsDevice, swapChain);
            FieldRenderTargetView!.SetValue(graphicsDevice, rtv);
            if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets &&
                currentTargets.Length > 0)
            {
                currentTargets[0] = rtv;
            }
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
        /// Presenta el frame usando FlipDiscard (con AllowTearing solo en Windowed/Borderless sin VSync,
        /// nunca en ExclusiveFullscreen), usando graphicsDevice.Metrics = default y lock (_d3dContext).
        /// </summary>
        public DxgiPresentResult TryPresent(GraphicsDevice? graphicsDevice, bool vsync, out int errorHResult)
        {
            errorHResult = 0;
            if (!_active || _disabledForSession || _deviceLostDetected || _swapChain == null || _context == null || graphicsDevice == null)
                return DxgiPresentResult.FallbackToMonoGame;

            if (HasActiveCustomRenderTarget(graphicsDevice))
                return DxgiPresentResult.FallbackToMonoGame;

            try
            {
                int desiredLatency = ComputeMaxFrameLatency(flipActive: true, vsync);
                if (desiredLatency != _appliedMaxFrameLatency)
                    ApplyMaxFrameLatency(graphicsDevice, desiredLatency);

                graphicsDevice.Metrics = default;
                var (syncInterval, flags) = ComputePresentArgs(vsync, _allowTearing, _isExclusiveMode);
                lock (_context)
                    _swapChain.Present(syncInterval, flags);
                return DxgiPresentResult.Presented;
            }
            catch (SharpDX.SharpDXException ex)
            {
                errorHResult = ex.HResult;
                var classification = ClassifyPresentHResult(ex.HResult);
                if (classification == DxgiPresentResult.Presented)
                {
                    if (ex.HResult == DisplayModeController.DxgiStatusOccluded)
                    {
                        _wasOccluded = true;
                        if (_isExclusiveMode) _needsExclusiveReacquire = true;
                    }
                    return DxgiPresentResult.Presented;
                }

                // En ExclusiveFullscreen, Win+Shift+S / UAC / Alt+Tab abrupto hace que DWM expulse
                // temporalmente el SwapChain provocando DXGI_ERROR_INVALID_CALL (0x887A0001) o
                // DXGI_ERROR_NOT_CURRENTLY_AVAILABLE (0x887A0022). NO destruir el SwapChain ni degradar
                // a Borderless: marcar para re-adquisición directa en cuanto la ventana recupere foco.
                if (_isExclusiveMode && (ex.HResult == DisplayModeController.DxgiErrorInvalidCall ||
                                         ex.HResult == DisplayModeController.DxgiErrorNotCurrentlyAvailable ||
                                         ex.HResult == DisplayModeController.DxgiErrorModeChangeInProgress))
                {
                    _wasOccluded = true;
                    _needsExclusiveReacquire = true;
                    return DxgiPresentResult.Presented;
                }

                if (classification == DxgiPresentResult.DeviceLost)
                {
                    int removedReason = 0;
                    try { if (_d3dDevice != null) removedReason = _d3dDevice.DeviceRemovedReason.Code; } catch { }
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    _lifecycleState = DxgiLifecycleState.DeviceLost;
                    Console.WriteLine(
                        $"[Display] CRITICAL: D3D11 device lost during Present " +
                        $"(HRESULT=0x{ex.HResult:X8}, DeviceRemovedReason=0x{removedReason:X8}): {ex.Message}");
                    ClientNotifications.WriteDiagnostic(NoticeKind.Error, "Pérdida de dispositivo Direct3D (Device Lost)", ex);
                    ClearCachedHandles();
                    return DxgiPresentResult.DeviceLost;
                }

                Console.WriteLine($"[Display] DXGI FlipDiscard recoverable Present error (0x{ex.HResult:X8}); replacing SwapChain with Sequential before MonoGame fallback: {ex.Message}");
                bool preserveFlipForSession = _isExclusiveMode && ex.HResult == DisplayModeController.DxgiErrorInvalidCall;
                if (!FallbackToSequentialAfterPresentError(graphicsDevice, disableFlipForSession: !preserveFlipForSession))
                {
                    _deviceLostDetected = true;
                    _disabledForSession = true;
                    _lifecycleState = DxgiLifecycleState.DeviceLost;
                    return DxgiPresentResult.DeviceLost;
                }
                return DxgiPresentResult.FallbackToMonoGame;
            }
        }

        /// <summary>
        /// Reemplaza atómicamente un SwapChain FlipDiscard que falló en Present() por uno Sequential limpio
        /// antes de devolver el control a MonoGame, evitando que FlipDiscard quede huérfano sin RebindBackBuffer/DetachBeforeReset.
        /// </summary>
        private bool FallbackToSequentialAfterPresentError(GraphicsDevice graphicsDevice, bool disableFlipForSession = true)
        {
            var ownedSwapChain = _swapChain;
            var ownedRtv = _renderTargetView;
            var d3dDevice = _d3dDevice;
            var d3dContext = _context;
            bool wasExclusive = _isExclusiveMode;
            ClearCachedHandles();
            if (disableFlipForSession)
                _disabledForSession = true;

            if (d3dDevice == null || d3dContext == null || ownedSwapChain == null || ownedSwapChain.IsDisposed ||
                FieldSwapChain == null || FieldRenderTargetView == null)
            {
                _lifecycleState = DxgiLifecycleState.MonoGameNative;
                return TryReadActualSwapChainState(graphicsDevice, out var existing) && existing.HasSwapChain;
            }

            bool prevSwitching = BeginSuppressWinFormsResize();
            _isTransitioningSwapChain = true;
            try
            {
                var oldDesc = ownedSwapChain.Description;
                using var dxgiDevice = d3dDevice.QueryInterface<SharpDX.DXGI.Device1>();
                using var adapter = dxgiDevice.Adapter;
                using var factory = adapter.GetParent<Factory1>();

                lock (d3dContext)
                {
                    d3dContext.OutputMerger.SetTargets((D3D11.DepthStencilView?)null, (D3D11.RenderTargetView?)null);
                    if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets)
                        Array.Clear(currentTargets, 0, currentTargets.Length);
                    FieldRenderTargetView.SetValue(graphicsDevice, null);
                    if (ownedRtv != null && !ownedRtv.IsDisposed)
                    {
                        try { ownedRtv.Dispose(); } catch { }
                    }
                    FieldSwapChain.SetValue(graphicsDevice, null);
                    if (wasExclusive)
                    {
                        try { ownedSwapChain.SetFullscreenState(false, null); } catch { }
                    }
                    if (!ownedSwapChain.IsDisposed)
                    {
                        try { ownedSwapChain.Dispose(); } catch { }
                    }

                    bool restored = RestoreSequentialSwapChain(
                        graphicsDevice, d3dDevice, d3dContext, dxgiDevice, factory, oldDesc,
                        restoreExclusive: false);
                    if (!restored)
                        return false;
                }

                _swapChainGeneration++;
                _appliedMaxFrameLatency = DefaultMaxFrameLatency;
                _lifecycleState = DxgiLifecycleState.MonoGameNative;
                NotifyFallbackOnce("Error de presentación DXGI; se degradó a presentación nativa de MonoGame.");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] CRITICAL: FallbackToSequentialAfterPresentError failed (0x{ex.HResult:X8}): {ex.Message}");
                return false;
            }
            finally
            {
                EndSuppressWinFormsResize(prevSwitching);
                _isTransitioningSwapChain = false;
            }
        }

        /// <summary>
        /// Comprueba de forma no bloqueante (DXGI_PRESENT_TEST) si el SwapChain sigue ocluido por un overlay
        /// del sistema (p. ej. Win+Shift+S, UAC, Win+L).
        /// </summary>
        public bool IsStillOccluded()
        {
            if (!_active || _swapChain == null || _swapChain.IsDisposed || _context == null)
                return false;
            try
            {
                lock (_context)
                    _swapChain.Present(0, PresentFlags.Test);
                return false;
            }
            catch (SharpDX.SharpDXException ex) when (ex.HResult == DisplayModeController.DxgiStatusOccluded)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Detecta si un SwapChain en ExclusiveFullscreen fue ocluido o expulsado a modo ventana por Windows
        /// (p. ej. tras Win+Shift+S o Alt+Tab abrupto) y necesita re-adquirirse directamente en ExclusiveFullscreen.
        /// </summary>
        public bool NeedsExclusiveRecovery(GraphicsDevice? graphicsDevice)
        {
            if (!_active || !_isExclusiveMode || _disabledForSession || _deviceLostDetected || _isTransitioningSwapChain)
                return false;
            if (_wasOccluded || _needsExclusiveReacquire)
                return true;
            if (graphicsDevice != null && TryReadActualSwapChainState(graphicsDevice, out var actual) && actual.HasSwapChain && actual.IsWindowed)
                return true;
            return false;
        }

        /// <summary>
        /// Re-adquiere Exclusive Fullscreen directamente sobre el SwapChain FlipDiscard existente
        /// (SetFullscreenState(true) + ResizeBuffers + nuevo RTV), sin destruir el SwapChain,
        /// sin GraphicsDevice.Reset() de MonoGame y sin cambiar jamás a Borderless.
        /// Devuelve true si se re-adquirió con éxito; false si DWM todavía no lo permite (reintentar luego).
        /// </summary>
        public bool TryReacquireExclusiveInPlace(GraphicsDevice? graphicsDevice)
        {
            if (!_active || !_isExclusiveMode || _disabledForSession || _deviceLostDetected ||
                _isTransitioningSwapChain || _swapChain == null || _swapChain.IsDisposed ||
                _d3dDevice == null || _context == null || graphicsDevice == null ||
                FieldRenderTargetView == null)
            {
                return false;
            }

            bool prevSwitching = BeginSuppressWinFormsResize();
            _isTransitioningSwapChain = true;
            try
            {
                lock (_context)
                {
                    var desc = _swapChain.Description;
                    int width = Math.Max(1, desc.ModeDescription.Width);
                    int height = Math.Max(1, desc.ModeDescription.Height);

                    // 1. Re-adquirir estado exclusivo en DXGI
                    _swapChain.GetFullscreenState(out var isFullscreen, out var currentOutput);
                    currentOutput?.Dispose();
                    if (!isFullscreen)
                    {
                        _swapChain.SetFullscreenState(true, null);
                    }

                    // 2. Desvincular y liberar RTV viejo antes de ResizeBuffers (requisito obligatorio de DXGI)
                    _context.OutputMerger.SetTargets((D3D11.DepthStencilView?)null, (D3D11.RenderTargetView?)null);
                    if (FieldCurrentRenderTargets?.GetValue(graphicsDevice) is D3D11.RenderTargetView?[] currentTargets)
                        Array.Clear(currentTargets, 0, currentTargets.Length);
                    FieldRenderTargetView.SetValue(graphicsDevice, null);
                    if (_renderTargetView != null && !_renderTargetView.IsDisposed)
                    {
                        try { _renderTargetView.Dispose(); } catch { }
                    }
                    _renderTargetView = null;
                    _context.Flush();

                    // 3. ResizeBuffers para sincronizar los backbuffers tras el cambio de modo DWM
                    _swapChain.ResizeBuffers(FlipBufferCount, width, height, Format.Unknown, SwapChainFlags.AllowModeSwitch);

                    // 4. Recrear RTV y re-instalar en GraphicsDevice
                    using var backBuffer = _swapChain.GetBackBuffer<D3D11.Texture2D>(0);
                    _renderTargetView = new D3D11.RenderTargetView(_d3dDevice, backBuffer);
                    InstallIntoGraphicsDevice(graphicsDevice, _context, _swapChain, _renderTargetView);
                }

                _wasOccluded = false;
                _needsExclusiveReacquire = false;
                _lifecycleState = DxgiLifecycleState.FlipExclusive;
                Console.WriteLine($"[Display] Exclusive Fullscreen re-acquired in-place cleanly (Gen={_swapChainGeneration}).");
                return true;
            }
            catch (SharpDX.SharpDXException ex) when (
                ex.HResult == DisplayModeController.DxgiErrorNotCurrentlyAvailable ||
                ex.HResult == DisplayModeController.DxgiErrorModeChangeInProgress ||
                ex.HResult == DisplayModeController.DxgiStatusOccluded)
            {
                // El overlay del sistema (Win+Shift+S) todavía no soltó la pantalla; reintentar más tarde sin cambiar de modo.
                _needsExclusiveReacquire = true;
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Display] Exclusive Fullscreen in-place re-acquire failed (0x{ex.HResult:X8}): {ex.Message}");
                _needsExclusiveReacquire = true;
                return false;
            }
            finally
            {
                EndSuppressWinFormsResize(prevSwitching);
                _isTransitioningSwapChain = false;
            }
        }

        private void ClearCachedHandles()
        {
            _active = false;
            _allowTearing = false;
            _isExclusiveMode = false;
            _wasOccluded = false;
            _needsExclusiveReacquire = false;
            _swapChain = null;
            _renderTargetView = null;
            _depthStencilView = null;
            _context = null;
            _d3dDevice = null;
        }

        private static bool CheckFlipDiscardSupport(Factory1 factory)
        {
            // DXGI_SWAP_EFFECT_FLIP_DISCARD requiere DXGI 1.4 (IDXGIFactory4, Windows 10+ / WDDM 2.0+).
            // En hardware/controladores antiguos sin DXGI 1.4, devolvemos false para usar Sequential nativo sin errores.
            try
            {
                using var factory4 = factory.QueryInterfaceOrNull<Factory4>();
                return factory4 != null;
            }
            catch
            {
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
            ClearCachedHandles();
        }
    }
}
