#nullable enable

using System;
using Nullscent.Config;

namespace Nullscent.Core;

internal readonly record struct DisplayTransitionRequest(
    int Width,
    int Height,
    WindowDisplayMode Mode,
    bool IsRecovery = false);

/// <summary>
/// Coordinates display-mode and resolution transitions outside WinForms resize callbacks.
/// Coalesces rapid requests, prevents re-entrant GraphicsDevice resets, gates hardware fullscreen
/// on active/non-minimized windows, and enforces bounded recovery when DXGI rejects a transition.
/// </summary>
internal sealed class DisplayModeController
{
    public const int DxgiErrorNotCurrentlyAvailable = unchecked((int)0x887A0022);
    public const int DxgiErrorModeChangeInProgress = unchecked((int)0x887A0025);
    public const int DxgiErrorInvalidCall = unchecked((int)0x887A0001);
    public const int HResultInvalidArg = unchecked((int)0x80070057);
    public const int HResultAccessDenied = unchecked((int)0x80070005);
    public const int DxgiStatusOccluded = 0x087A0001;

    // Direct3D / DXGI device-lost HRESULTs (NOT recoverable by SwapChain fallback or mode switching)
    public const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    public const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    public const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    public const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);

    public const double MinTransitionIntervalSeconds = 0.15;
    public const int MaxConsecutiveRecoveries = 2;

    private DisplayTransitionRequest? _pending;
    private bool _isTransitioning;
    private double _lastTransitionEndSeconds = double.NegativeInfinity;
    private int _consecutiveRecoveries;

    public bool IsTransitioning => _isTransitioning;
    public bool HasPending => _pending.HasValue;
    public int ConsecutiveRecoveries => _consecutiveRecoveries;

    // MonoGame creates the first swap chain before Game.Initialize. Exclusive mode
    // must go through the same foreground gate and recovery budget as later changes.
    public WindowDisplayMode PrepareStartup(int width, int height, WindowDisplayMode requested)
    {
        if (requested != WindowDisplayMode.ExclusiveFullscreen) return requested;
        Request(width, height, requested);
        return WindowDisplayMode.Borderless;
    }

    public void Request(int width, int height, WindowDisplayMode mode)
    {
        if (width <= 0 || height <= 0)
            return;

        // A user-initiated request resets recovery budget and supersedes any older pending request.
        _consecutiveRecoveries = 0;
        _pending = new DisplayTransitionRequest(width, height, mode, IsRecovery: false);
    }

    /// <summary>
    /// Encola una re-aplicación del mismo modo/resolución sin degradarlo (p. ej. tras expulsión transitoria
    /// de ExclusiveFullscreen por Win+Shift+S), evitando el descarte no-op y respetando solicitudes manuales.
    /// </summary>
    public void RequestReapply(int width, int height, WindowDisplayMode mode)
    {
        if (width <= 0 || height <= 0)
            return;
        if (_pending.HasValue && !_pending.Value.IsRecovery)
            return;
        _pending = new DisplayTransitionRequest(width, height, mode, IsRecovery: true);
    }

    public bool TryRequestRecovery(int width, int height, WindowDisplayMode failedMode, out WindowDisplayMode fallbackMode)
    {
        // Do not clobber a newer user-initiated request that arrived while the failed transition was in flight.
        if (_pending.HasValue && !_pending.Value.IsRecovery)
        {
            fallbackMode = _pending.Value.Mode;
            return false;
        }

        if (_consecutiveRecoveries >= MaxConsecutiveRecoveries)
        {
            fallbackMode = WindowDisplayMode.Windowed;
            return false;
        }

        WindowDisplayMode? next = ComputeFallbackMode(failedMode);
        if (!next.HasValue)
        {
            fallbackMode = WindowDisplayMode.Windowed;
            return false;
        }

        _consecutiveRecoveries++;
        fallbackMode = next.Value;
        int safeWidth = fallbackMode == WindowDisplayMode.Windowed && width <= 0 ? 1280 : Math.Max(640, width);
        int safeHeight = fallbackMode == WindowDisplayMode.Windowed && height <= 0 ? 720 : Math.Max(480, height);
        _pending = new DisplayTransitionRequest(safeWidth, safeHeight, fallbackMode, IsRecovery: true);
        return true;
    }

    /// <summary>
    /// Cancels an in-flight staged transition (e.g. window lost focus or was minimized during FadeOut)
    /// and re-queues it unless a newer user request has already superseded it.
    /// </summary>
    public void DeferInFlightTransition(DisplayTransitionRequest request)
    {
        _isTransitioning = false;
        if (!_pending.HasValue || _pending.Value.IsRecovery)
            _pending = request;
    }

    public bool TryBeginNextTransition(
        bool windowActive,
        bool isMinimized,
        int currentWidth,
        int currentHeight,
        WindowDisplayMode currentMode,
        double nowSeconds,
        out DisplayTransitionRequest request)
    {
        request = default;
        if (_isTransitioning || !_pending.HasValue)
            return false;

        var candidate = _pending.Value;

        // Discard redundant no-op transitions unless this is an explicit DXGI recovery reset.
        if (!candidate.IsRecovery &&
            candidate.Width == currentWidth &&
            candidate.Height == currentHeight &&
            candidate.Mode == currentMode)
        {
            _pending = null;
            return false;
        }

        // Never reset the swap chain while the window is minimized (0x0 client bounds).
        if (isMinimized)
            return false;

        // DXGI rejects IDXGISwapChain::SetFullscreenState(true) with DXGI_ERROR_NOT_CURRENTLY_AVAILABLE
        // if the window is occluded or not foreground. Hold the request until the window is active.
        if (candidate.Mode == WindowDisplayMode.ExclusiveFullscreen && !windowActive)
            return false;

        // Enforce a short cooldown between user transitions to prevent rapid back-to-back resets.
        if (!candidate.IsRecovery && (nowSeconds - _lastTransitionEndSeconds) < MinTransitionIntervalSeconds)
            return false;

        _pending = null;
        _isTransitioning = true;
        request = candidate;
        return true;
    }

    public void EndTransition(double nowSeconds, bool succeeded, bool wasRecovery)
    {
        _isTransitioning = false;
        _lastTransitionEndSeconds = nowSeconds;
        if (succeeded && !wasRecovery)
            _consecutiveRecoveries = 0;
    }

    public static WindowDisplayMode? ComputeFallbackMode(WindowDisplayMode failedMode) => failedMode switch
    {
        WindowDisplayMode.ExclusiveFullscreen => WindowDisplayMode.Borderless,
        WindowDisplayMode.Borderless => WindowDisplayMode.Windowed,
        _ => null
    };

    /// <summary>
    /// Resuelve una resolución compatible con ExclusiveFullscreen cuando la resolución pedida
    /// proviene de una ventana recortada al área de trabajo (p. ej. 1360x705 -> 1360x768).
    /// Devuelve null únicamente si el adaptador no expone ningún modo válido.
    /// </summary>
    public static (int Width, int Height)? ResolveExclusiveResolution(
        int requestedWidth,
        int requestedHeight,
        System.Collections.Generic.IReadOnlyList<(int Width, int Height)> supportedModes,
        int nativeWidth,
        int nativeHeight)
    {
        if (supportedModes == null || supportedModes.Count == 0)
            return null;

        // 1. Coincidencia exacta
        for (int i = 0; i < supportedModes.Count; i++)
        {
            if (supportedModes[i].Width == requestedWidth && supportedModes[i].Height == requestedHeight)
                return supportedModes[i];
        }

        // 2. Mismo ancho con altura igual o ligeramente superior (caso típico: ventana recortada por barra de tareas/título)
        (int Width, int Height)? sameWidthBest = null;
        int bestHeightDiff = int.MaxValue;
        for (int i = 0; i < supportedModes.Count; i++)
        {
            var m = supportedModes[i];
            if (m.Width == requestedWidth && m.Height >= requestedHeight)
            {
                int diff = m.Height - requestedHeight;
                if (diff < bestHeightDiff)
                {
                    bestHeightDiff = diff;
                    sameWidthBest = m;
                }
            }
        }
        if (sameWidthBest.HasValue)
            return sameWidthBest;

        // 3. Resolución soportada más cercana que cubra al menos el tamaño pedido (evita encoger respecto a la ventana)
        (int Width, int Height)? nearestCovering = null;
        long bestCoveringDist = long.MaxValue;
        for (int i = 0; i < supportedModes.Count; i++)
        {
            var m = supportedModes[i];
            if (m.Width >= requestedWidth && m.Height >= requestedHeight)
            {
                long dw = m.Width - requestedWidth;
                long dh = m.Height - requestedHeight;
                long dist = dw * dw + dh * dh;
                if (dist < bestCoveringDist)
                {
                    bestCoveringDist = dist;
                    nearestCovering = m;
                }
            }
        }
        if (nearestCovering.HasValue)
            return nearestCovering;

        // 4. Modo nativo actual del adaptador si está en la lista
        for (int i = 0; i < supportedModes.Count; i++)
        {
            if (supportedModes[i].Width == nativeWidth && supportedModes[i].Height == nativeHeight)
                return supportedModes[i];
        }

        // 5. Modo soportado más cercano en general
        (int Width, int Height) closest = supportedModes[0];
        long closestDist = long.MaxValue;
        for (int i = 0; i < supportedModes.Count; i++)
        {
            var m = supportedModes[i];
            long dw = m.Width - requestedWidth;
            long dh = m.Height - requestedHeight;
            long dist = dw * dw + dh * dh;
            if (dist < closestDist)
            {
                closestDist = dist;
                closest = m;
            }
        }
        return closest;
    }

    /// <summary>
    /// Identifica errores de pérdida del dispositivo Direct3D (GPU reset/TDR/driver crash),
    /// que NO son recuperables cambiando el modo de pantalla ni degradando el SwapChain.
    /// </summary>
    public static bool IsDeviceLostHResult(int hresult) =>
        hresult == DxgiErrorDeviceRemoved ||
        hresult == DxgiErrorDeviceHung ||
        hresult == DxgiErrorDeviceReset ||
        hresult == DxgiErrorDriverInternalError;

    public static bool IsDeviceLostException(Exception? ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (IsDeviceLostHResult(current.HResult))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Valida que el estado real reportado por el SwapChain DXGI coincida con el modo solicitado
    /// antes de persistir la configuración gráfica en disco.
    /// </summary>
    public static bool ValidateActualDxgiState(
        WindowDisplayMode requestedMode,
        bool hasSwapChain,
        bool actualIsWindowed,
        int actualWidth,
        int actualHeight,
        out string? mismatchReason) =>
        ValidateActualDxgiState(
            requestedMode,
            hasSwapChain,
            actualIsWindowed,
            actualWidth,
            actualHeight,
            expectedWidth: 0,
            expectedHeight: 0,
            actualIsFullScreenFlag: requestedMode != WindowDisplayMode.Windowed,
            isBorderlessWindow: requestedMode == WindowDisplayMode.Borderless,
            out mismatchReason);

    public static bool ValidateActualDxgiState(
        WindowDisplayMode requestedMode,
        bool hasSwapChain,
        bool actualIsWindowed,
        int actualWidth,
        int actualHeight,
        int expectedWidth,
        int expectedHeight,
        bool actualIsFullScreenFlag,
        bool isBorderlessWindow,
        out string? mismatchReason)
    {
        if (!hasSwapChain || actualWidth <= 0 || actualHeight <= 0)
        {
            mismatchReason = $"SwapChain inválido o sin dimensiones ({actualWidth}x{actualHeight}, hasSwapChain={hasSwapChain})";
            return false;
        }

        if (requestedMode == WindowDisplayMode.ExclusiveFullscreen)
        {
            if (actualIsWindowed)
            {
                mismatchReason = "Se solicitó ExclusiveFullscreen pero el SwapChain DXGI permanece en modo ventana (IsWindowed=true)";
                return false;
            }
            if (expectedWidth > 0 && expectedHeight > 0 && (actualWidth != expectedWidth || actualHeight != expectedHeight))
            {
                mismatchReason = $"Resolución ExclusiveFullscreen no coincide (esperada {expectedWidth}x{expectedHeight}, real {actualWidth}x{actualHeight})";
                return false;
            }
        }
        else
        {
            if (!actualIsWindowed)
            {
                mismatchReason = $"Se solicitó {requestedMode} pero el SwapChain DXGI permanece en fullscreen exclusivo (IsWindowed=false)";
                return false;
            }

            if (requestedMode == WindowDisplayMode.Borderless && (!actualIsFullScreenFlag || !isBorderlessWindow))
            {
                mismatchReason = $"Se solicitó Borderless pero la ventana no está en modo sin bordes (IsFullScreen={actualIsFullScreenFlag}, Borderless={isBorderlessWindow})";
                return false;
            }

            if (requestedMode == WindowDisplayMode.Windowed && actualIsFullScreenFlag)
            {
                mismatchReason = "Se solicitó Windowed pero GraphicsDeviceManager permanece en IsFullScreen=true";
                return false;
            }
        }

        mismatchReason = null;
        return true;
    }

    /// <summary>
    /// Identifies DXGI fullscreen/presentation transition failures that are recoverable by falling back
    /// to Borderless or Windowed mode, without swallowing device-lost or unrelated application exceptions.
    /// </summary>
    public static bool IsRecoverableDxgiTransitionException(Exception? ex)
    {
        if (IsDeviceLostException(ex))
            return false;

        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            int hr = current.HResult;
            if (hr == DxgiErrorNotCurrentlyAvailable || hr == DxgiErrorModeChangeInProgress)
                return true;

            if ((hr == DxgiErrorInvalidCall || hr == HResultInvalidArg || hr == HResultAccessDenied) &&
                (IsGraphicsFullscreenStack(current) || current.GetType().Name.Contains("SharpDX", StringComparison.Ordinal)))
                return true;
        }
        return false;
    }

    private static bool IsGraphicsFullscreenStack(Exception ex)
    {
        string stack = ex.StackTrace ?? string.Empty;
        return stack.Contains("SetHardwareFullscreen", StringComparison.Ordinal) ||
               stack.Contains("EnterFullScreen", StringComparison.Ordinal) ||
               stack.Contains("OnPresentationChanged", StringComparison.Ordinal) ||
               stack.Contains("UpdateBackBufferSize", StringComparison.Ordinal);
    }
}
