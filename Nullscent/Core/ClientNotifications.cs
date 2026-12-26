#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.UI;

namespace Nullscent.Core;

internal enum NoticeKind { Info, Warning, Error }

internal enum ProgressNoticeState { Running, Completed, Failed, Cancelled }

internal readonly record struct ProgressNoticeSnapshot(
    int Version,
    int TextVersion,
    string Title,
    string? Detail,
    float? Progress,
    int PercentIndex,
    ProgressNoticeState State,
    NoticeKind Kind,
    string? ActionLabel,
    Action? Action,
    bool DismissRequested);

/// <summary>
/// Controlador genérico y thread-safe para notificaciones con progreso reutilizable por cualquier
/// operación en segundo plano (actualizaciones, importaciones, escaneos, descargas, etc.).
/// </summary>
internal sealed class ProgressNoticeHandle
{
    private readonly object _gate = new();
    private string _title;
    private string? _detail;
    private float? _progress;
    private int _percentIndex = -1;
    private ProgressNoticeState _state = ProgressNoticeState.Running;
    private NoticeKind _kind = NoticeKind.Info;
    private string? _actionLabel;
    private Action? _action;
    private bool _dismissRequested;
    private int _version = 1;
    private int _textVersion = 1;

    internal ProgressNoticeHandle(string title, float? initialProgress = null, string? detail = null,
        string? cancelLabel = null, Action? onCancel = null)
    {
        _title = string.IsNullOrWhiteSpace(title) ? "Procesando…" : title;
        _detail = detail;
        SetProgressLocked(initialProgress);
        _actionLabel = onCancel != null ? (cancelLabel ?? "Clic para cancelar") : cancelLabel;
        _action = onCancel;
    }

    public int Version => System.Threading.Volatile.Read(ref _version);
    public int TextVersion => System.Threading.Volatile.Read(ref _textVersion);

    public ProgressNoticeState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>
    /// Actualiza progreso y/o textos de forma thread-safe. Ignora llamadas si la operación ya terminó.
    /// </summary>
    public void Report(float? progress, string? title = null, string? detail = null)
    {
        lock (_gate)
        {
            if (_state != ProgressNoticeState.Running)
                return;

            bool textChanged = false;
            if (title != null && !string.Equals(_title, title, StringComparison.Ordinal))
            {
                _title = title;
                textChanged = true;
            }
            if (detail != null && !string.Equals(_detail, detail, StringComparison.Ordinal))
            {
                _detail = detail;
                textChanged = true;
            }

            bool progressChanged = SetProgressLocked(progress);
            if (textChanged)
                System.Threading.Interlocked.Increment(ref _textVersion);
            if (textChanged || progressChanged)
                System.Threading.Interlocked.Increment(ref _version);
        }
    }

    public void Complete(string message, string? actionLabel = null, Action? onAction = null, string? detail = null)
    {
        lock (_gate)
        {
            if (_state != ProgressNoticeState.Running)
                return;

            _title = string.IsNullOrWhiteSpace(message) ? _title : message;
            _detail = detail;
            _progress = 1f;
            _percentIndex = 100;
            _state = ProgressNoticeState.Completed;
            _kind = NoticeKind.Info;
            _actionLabel = actionLabel;
            _action = onAction;
            System.Threading.Interlocked.Increment(ref _textVersion);
            System.Threading.Interlocked.Increment(ref _version);
        }
    }

    public void Fail(string message, Exception? error = null, string? actionLabel = null, Action? onAction = null, string? detail = null)
    {
        lock (_gate)
        {
            if (_state != ProgressNoticeState.Running)
                return;

            _title = string.IsNullOrWhiteSpace(message) ? "Operación fallida." : message;
            _detail = detail;
            _state = ProgressNoticeState.Failed;
            _kind = NoticeKind.Error;
            _actionLabel = actionLabel;
            _action = onAction;
            System.Threading.Interlocked.Increment(ref _textVersion);
            System.Threading.Interlocked.Increment(ref _version);
        }

        if (error != null)
            _ = Task.Run(() => ClientNotifications.WriteDiagnostic(NoticeKind.Error, message, error));
    }

    public void Cancel(string? message = null)
    {
        lock (_gate)
        {
            if (_state != ProgressNoticeState.Running)
                return;

            _state = ProgressNoticeState.Cancelled;
            _kind = NoticeKind.Warning;
            _actionLabel = null;
            _action = null;
            if (!string.IsNullOrWhiteSpace(message))
            {
                _title = message;
                _detail = null;
                System.Threading.Interlocked.Increment(ref _textVersion);
            }
            else
            {
                _dismissRequested = true;
            }
            System.Threading.Interlocked.Increment(ref _version);
        }
    }

    public void Dismiss()
    {
        lock (_gate)
        {
            if (_dismissRequested) return;
            _dismissRequested = true;
            System.Threading.Interlocked.Increment(ref _version);
        }
    }

    internal ProgressNoticeSnapshot CaptureSnapshot()
    {
        lock (_gate)
        {
            return new ProgressNoticeSnapshot(
                _version, _textVersion, _title, _detail, _progress, _percentIndex, _state, _kind, _actionLabel, _action, _dismissRequested);
        }
    }

    private bool SetProgressLocked(float? progress)
    {
        if (!progress.HasValue)
        {
            bool changed = _progress.HasValue;
            _progress = null;
            _percentIndex = -1;
            return changed;
        }

        float clamped = Math.Clamp(progress.Value, 0f, 1f);
        int pct = Math.Clamp((int)MathF.Round(clamped * 100f), 0, 100);
        bool diff = !_progress.HasValue || pct != _percentIndex || MathF.Abs(clamped - _progress.Value) >= 0.005f;
        _progress = clamped;
        _percentIndex = pct;
        return diff;
    }
}

internal sealed class ClientNotifications
{
    private sealed record Notice(string Message, NoticeKind Kind, string? ActionLabel, Action? Action,
        ProgressNoticeHandle? Progress = null);
    private const float EnterSeconds = .32f;
    private const float ExitSeconds = .22f;
    private const int Margin = 16;
    private const int Padding = 14;
    private static readonly string[] PercentLabels = BuildPercentLabels();

    private static string[] BuildPercentLabels()
    {
        var labels = new string[101];
        for (int i = 0; i <= 100; i++) labels[i] = $"{i}%";
        return labels;
    }

    private readonly ConcurrentQueue<Notice> _pending = new();
    private readonly ConcurrentQueue<Notice> _priorityPending = new();
    private Notice? _current;
    private Notice? _suspendedProgress;
    private ProgressNoticeSnapshot _currentProgress;
    private int _syncedProgressVersion = -1;
    private int _syncedTextVersion = -1;
    private double _age, _idle, _closing = -1;
    private Rectangle _bounds;
    private List<string> _lines = new();
    private int _layoutWidth;
    private int _page, _linesPerPage = 1;
    private bool _hovered, _leftCaptured, _rightCaptured;
    private MouseState _previousMouse;

    internal static Core.UpdateChannel ActiveDiagnosticChannel { get; set; } = Core.UpdateChannel.Alpha;

    internal bool HasActiveNotice => _current != null;
    internal bool HasSuspendedProgress => _suspendedProgress != null;
    internal Rectangle CurrentBounds => _bounds;
    internal void SetBoundsForTests(Rectangle bounds) => _bounds = bounds;

    public void Post(string message, NoticeKind kind = NoticeKind.Info, Exception? error = null,
        string? actionLabel = null, Action? action = null)
    {
        var notice = new Notice(message, kind, actionLabel, action);
        if (kind != NoticeKind.Info)
            _priorityPending.Enqueue(notice);
        else
            _pending.Enqueue(notice);

        if (kind != NoticeKind.Info || error != null)
            _ = Task.Run(() => WriteDiagnostic(kind, message, error));
    }

    /// <summary>
    /// Encola una notificación genérica con barra de progreso actualizable desde cualquier hilo.
    /// Las acciones clicables se invocan siempre en el hilo principal dentro de Update().
    /// </summary>
    public ProgressNoticeHandle PostProgress(string title, float? initialProgress = null, string? detail = null,
        string? cancelLabel = null, Action? onCancel = null)
    {
        var handle = new ProgressNoticeHandle(title, initialProgress, detail, cancelLabel, onCancel);
        _pending.Enqueue(new Notice(title, NoticeKind.Info, cancelLabel, onCancel, handle));
        return handle;
    }

    private static readonly object LogLock = new();
    internal static void WriteDiagnostic(NoticeKind kind, string message, Exception? error = null)
    {
        try
        {
            string path = NullscentPaths.Current.ErrorLogFilePath;
            lock (LogLock)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                if (new FileInfo(path) is { Exists: true, Length: > 1024 * 1024 })
                    File.Move(path, path + ".previous", overwrite: true);
                File.AppendAllText(path,
                    $"[{DateTimeOffset.Now:O}] [{kind}] [{AppBuildInfo.FormatBuildTag(ActiveDiagnosticChannel)}] {message}{Environment.NewLine}" +
                    (error == null ? "" : error + Environment.NewLine));
            }
        }
        catch (Exception logError)
        {
            Console.Error.WriteLine($"[Diagnostics] {message}: {error ?? logError}");
        }
    }

    public bool Update(double elapsed, MouseState mouse, bool windowActive, bool interactive)
    {
        SyncActiveProgressState();
        var current = _current;
        bool canPoint = windowActive && interactive && current != null && _closing < 0;
        _hovered = canPoint && _bounds.Contains(mouse.Position);
        bool consumesMouse = _leftCaptured || _rightCaptured;
        if (_hovered)
        {
            if (mouse.RightButton == ButtonState.Pressed && _previousMouse.RightButton == ButtonState.Released)
            {
                _rightCaptured = true;
                _closing = 0;
                consumesMouse = true;
            }
            else if (mouse.LeftButton == ButtonState.Pressed && _previousMouse.LeftButton == ButtonState.Released)
            {
                _leftCaptured = true;
                consumesMouse = true;
            }

            if (PageCount > 1 && mouse.ScrollWheelValue != _previousMouse.ScrollWheelValue)
            {
                int step = mouse.ScrollWheelValue > _previousMouse.ScrollWheelValue ? -1 : 1;
                _page = Math.Clamp(_page + step, 0, PageCount - 1);
                consumesMouse = true;
            }
        }

        if (_leftCaptured && mouse.LeftButton == ButtonState.Released)
        {
            _leftCaptured = false;
            if (_hovered && _closing < 0)
            {
                Action? actionToRun = current?.Progress != null ? _currentProgress.Action : current?.Action;
                bool keepOpenIfNoAction = current?.Progress != null && _currentProgress.State == ProgressNoticeState.Running && actionToRun == null;
                if (!keepOpenIfNoAction)
                    _closing = 0;
                try { actionToRun?.Invoke(); }
                catch (Exception error) { Post("No se pudo completar la acción del aviso.", NoticeKind.Error, error); }
            }
        }
        if (mouse.RightButton == ButtonState.Released)
            _rightCaptured = false;
        _previousMouse = mouse;

        if (_current != null)
        {
            _age += elapsed;
            if (_closing >= 0)
            {
                _closing += elapsed;
                if (_closing >= ExitSeconds)
                {
                    _current = null;
                    _syncedProgressVersion = -1;
                    _syncedTextVersion = -1;
                }
            }
            else
            {
                bool isRunningProgress = _current.Progress != null && _currentProgress.State == ProgressNoticeState.Running;
                if (!isRunningProgress && !_hovered && !_leftCaptured && windowActive)
                {
                    _idle += elapsed;
                    if (_idle >= Lifetime)
                        _closing = 0;
                }
            }
        }

        // Una notificación Running nunca debe bloquear indefinidamente avisos importantes (Warning/Error).
        if (_current?.Progress != null && _currentProgress.State == ProgressNoticeState.Running &&
            _closing < 0 && _priorityPending.TryDequeue(out var urgent))
        {
            _suspendedProgress = _current;
            ActivateNotice(urgent);
            current = _current;
        }

        if (_current == null)
        {
            if (_priorityPending.TryDequeue(out var nextPriority))
                ActivateNotice(nextPriority);
            else if (_suspendedProgress != null)
            {
                var resumed = _suspendedProgress;
                _suspendedProgress = null;
                ActivateNotice(resumed);
            }
            else if (_pending.TryDequeue(out var nextNormal))
                ActivateNotice(nextNormal);
        }
        return consumesMouse;
    }

    private void ActivateNotice(Notice notice)
    {
        _current = notice;
        _bounds = Rectangle.Empty;
        _age = _idle = 0;
        _closing = -1;
        _page = 0;
        _layoutWidth = 0;
        _lines.Clear();
        _syncedProgressVersion = -1;
        _syncedTextVersion = -1;
        SyncActiveProgressState();
    }

    private void SyncActiveProgressState()
    {
        if (_current?.Progress is not { } handle)
            return;

        if (handle.Version == _syncedProgressVersion)
            return;

        var prevState = _syncedProgressVersion >= 0 ? _currentProgress.State : ProgressNoticeState.Running;
        var snapshot = handle.CaptureSnapshot();
        _currentProgress = snapshot;
        _syncedProgressVersion = snapshot.Version;

        if (snapshot.TextVersion != _syncedTextVersion)
        {
            _syncedTextVersion = snapshot.TextVersion;
            _layoutWidth = 0;
        }

        if (prevState == ProgressNoticeState.Running && snapshot.State != ProgressNoticeState.Running)
        {
            _idle = 0;
        }

        if (snapshot.DismissRequested && _closing < 0)
        {
            _closing = 0;
        }
    }

    private double Lifetime
    {
        get
        {
            if (_current?.Progress != null)
            {
                double baseLife = _currentProgress.Action != null ? 14.0 : 6.0;
                return Math.Clamp(baseLife + _currentProgress.Title.Length / 38.0, baseLife, 18.0);
            }
            return Math.Clamp(3.8 + (_current?.Message.Length ?? 0) / 38.0, 5, 14);
        }
    }

    private int PageCount => (_lines.Count + _linesPerPage - 1) / _linesPerPage;

    public void Draw(SpriteBatch batch, TrueTypeFontRenderer font, int width, int height)
    {
        if (_current is not { } current || width < 80 || height < 108)
            return;
        const int lineHeight = 21;
        int panelWidth = Math.Min(440, width - 2 * Margin);
        bool isProgress = current.Progress != null;
        string displayMessage = isProgress ? _currentProgress.Title : current.Message;
        string? displayDetail = isProgress ? _currentProgress.Detail : null;
        string? actionLabel = isProgress ? _currentProgress.ActionLabel : current.ActionLabel;
        NoticeKind kind = isProgress ? _currentProgress.Kind : current.Kind;

        font.SetFontSize(16);
        if (_layoutWidth != panelWidth)
        {
            _layoutWidth = panelWidth;
            _lines = WrapText(displayMessage, panelWidth - 2 * Padding, value => font.MeasureText(value).X);
        }

        int detailHeight = displayDetail != null ? 18 : 0;
        int progressBarHeight = isProgress && _currentProgress.State == ProgressNoticeState.Running ? 14 : 0;
        int footerHeight = actionLabel != null ? 24 : 10;
        _linesPerPage = Math.Max(1, (height - 2 * Margin - 2 * Padding - detailHeight - progressBarHeight - footerHeight - 22) / lineHeight);
        bool paged = PageCount > 1;
        _page = Math.Clamp(_page, 0, Math.Max(0, PageCount - 1));
        int slots = Math.Min(_lines.Count, _linesPerPage);
        int panelHeight = 2 * Padding + slots * lineHeight + detailHeight + progressBarHeight + footerHeight + (paged ? 22 : 0);
        float enter = Math.Clamp((float)(_age / EnterSeconds), 0, 1);
        float leave = Math.Clamp((float)(_closing / ExitSeconds), 0, 1);
        float xOffset = panelWidth * (MathF.Pow(1 - enter, 3) + leave * leave);
        float alpha = Math.Min(1, enter * 3) * (1 - leave);
        var rect = new Rectangle(width - panelWidth - Margin + (int)xOffset,
            height - panelHeight - Margin, panelWidth, panelHeight);
        _bounds = Rectangle.Intersect(rect, new Rectangle(0, 0, width, height));
        Color marker = kind switch
        {
            NoticeKind.Error => UiPalette.Current.Error,
            NoticeKind.Warning => UiPalette.Current.Warning,
            _ => UiPalette.Current.Highlight
        };

        batch.Begin();
        font.DrawBox(new Rectangle(rect.X + 3, rect.Y + 4, rect.Width, rect.Height), Color.Black * (.38f * alpha));
        font.DrawBox(rect, (_hovered ? UiPalette.Current.Hover : UiPalette.Current.Panel) * alpha);
        font.DrawBoxBorder(rect, UiPalette.Current.Text * (.13f * alpha), 1);
        font.DrawBox(new Rectangle(rect.X, rect.Y, 3, rect.Height), marker * alpha);

        int x = rect.X + Padding;
        int y = rect.Y + Padding;
        int first = _page * _linesPerPage;
        for (int i = first; i < Math.Min(_lines.Count, first + slots); i++, y += lineHeight)
            font.DrawText(_lines[i], x, y, UiPalette.Current.Text * alpha);

        if (displayDetail != null)
        {
            font.SetFontSize(13);
            font.DrawText(font.FitText(displayDetail, panelWidth - 2 * Padding), x, y, UiPalette.Current.Secondary * alpha);
            y += detailHeight;
        }

        if (progressBarHeight > 0)
        {
            int pctIdx = _currentProgress.PercentIndex;
            int labelReserve = pctIdx >= 0 ? 42 : 0;
            int barW = Math.Max(40, panelWidth - 2 * Padding - labelReserve);
            var trackRect = new Rectangle(x, y + 4, barW, 6);
            font.DrawBox(trackRect, UiPalette.Current.Track * alpha);

            if (_currentProgress.Progress is float pct)
            {
                int fillW = (int)MathF.Round(barW * pct);
                if (fillW > 0)
                    font.DrawBox(new Rectangle(trackRect.X, trackRect.Y, fillW, trackRect.Height), marker * alpha);

                if (pctIdx >= 0 && pctIdx < PercentLabels.Length)
                {
                    font.SetFontSize(13);
                    font.DrawText(PercentLabels[pctIdx], trackRect.Right + 8, y - 1, UiPalette.Current.Secondary * alpha);
                }
            }
            else
            {
                // Barra indeterminada suave (estática centrada si ReducedMotion está activo)
                int segW = Math.Max(24, barW / 3);
                float phase = UiTheme.Current.ReducedMotion ? 0.5f : (float)((_age * 0.75) % 1.0);
                int segX = trackRect.X + (int)MathF.Round((barW - segW) * phase);
                font.DrawBox(new Rectangle(segX, trackRect.Y, segW, trackRect.Height), marker * alpha);
            }
            y += progressBarHeight;
        }

        int footerY = y;
        font.SetFontSize(14);
        if (actionLabel != null)
        {
            float scale = Math.Min(1f, (panelWidth - 2f * Padding) / Math.Max(1f, font.MeasureText(actionLabel).X));
            font.DrawText(actionLabel, x, footerY + 2, marker * alpha, scale);
        }
        if (paged)
        {
            string pageText = $"{_page + 1}/{PageCount} · Rueda para leer";
            float scale = Math.Min(1f, (panelWidth - 2f * Padding) / Math.Max(1f, font.MeasureText(pageText).X));
            font.DrawText(pageText, x, footerY + footerHeight, UiPalette.Current.Text * (.75f * alpha), scale);
        }
        else if (!isProgress || _currentProgress.State != ProgressNoticeState.Running)
        {
            float timer = (float)Math.Clamp(1 - _idle / Lifetime, 0, 1);
            font.DrawBox(new Rectangle(rect.X + 3, rect.Bottom - 2, (int)((rect.Width - 3) * timer), 2), marker * (.5f * alpha));
        }
        batch.End();
    }

    internal static List<string> WrapText(string message, float maxWidth, Func<string, float> measure)
    {
        var lines = new List<string>();
        foreach (string paragraph in message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = string.Empty;
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string next = line.Length == 0 ? word : $"{line} {word}";
                if (measure(next) <= maxWidth)
                {
                    line = next;
                    continue;
                }

                if (line.Length > 0)
                    lines.Add(line);
                line = string.Empty;
                var parts = StringInfo.GetTextElementEnumerator(word);
                while (parts.MoveNext())
                {
                    string element = parts.GetTextElement();
                    if (line.Length > 0 && measure(line + element) > maxWidth)
                    {
                        lines.Add(line);
                        line = string.Empty;
                    }
                    line += element;
                }
            }
            lines.Add(line);
        }
        return lines;
    }
}
