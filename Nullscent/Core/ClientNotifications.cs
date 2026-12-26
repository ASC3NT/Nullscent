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

internal sealed class ClientNotifications
{
    private sealed record Notice(string Message, NoticeKind Kind, string? ActionLabel, Action? Action);
    private const float EnterSeconds = .32f;
    private const float ExitSeconds = .22f;
    private const int Margin = 16;
    private const int Padding = 14;
    private readonly ConcurrentQueue<Notice> _pending = new();
    private Notice? _current;
    private double _age, _idle, _closing = -1;
    private Rectangle _bounds;
    private List<string> _lines = new();
    private int _layoutWidth;
    private int _page, _linesPerPage = 1;
    private bool _hovered, _leftCaptured, _rightCaptured;
    private MouseState _previousMouse;

    public void Post(string message, NoticeKind kind = NoticeKind.Info, Exception? error = null,
        string? actionLabel = null, Action? action = null)
    {
        _pending.Enqueue(new Notice(message, kind, actionLabel, action));
        if (kind != NoticeKind.Info || error != null)
            _ = Task.Run(() => WriteDiagnostic(kind, message, error));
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
                File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] [{kind}] {message}{Environment.NewLine}" +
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
                _closing = 0;
                try { current?.Action?.Invoke(); }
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
                    _current = null;
            }
            else if (!_hovered && !_leftCaptured && windowActive)
            {
                _idle += elapsed;
                if (_idle >= Lifetime)
                    _closing = 0;
            }
        }

        if (_current == null && _pending.TryDequeue(out _current))
        {
            _bounds = Rectangle.Empty;
            _age = _idle = 0;
            _closing = -1;
            _page = 0;
            _layoutWidth = 0;
            _lines.Clear();
        }
        return consumesMouse;
    }

    private double Lifetime => Math.Clamp(3.8 + (_current?.Message.Length ?? 0) / 38.0, 5, 14);
    private int PageCount => (_lines.Count + _linesPerPage - 1) / _linesPerPage;

    public void Draw(SpriteBatch batch, TrueTypeFontRenderer font, int width, int height)
    {
        if (_current is not { } current || width < 80 || height < 108)
            return;
        const int lineHeight = 21;
        int panelWidth = Math.Min(440, width - 2 * Margin);
        font.SetFontSize(16);
        if (_layoutWidth != panelWidth)
        {
            _layoutWidth = panelWidth;
            _lines = WrapText(current.Message, panelWidth - 2 * Padding, value => font.MeasureText(value).X);
        }
        int footerHeight = current.ActionLabel != null ? 24 : 10;
        _linesPerPage = Math.Max(1, (height - 2 * Margin - 2 * Padding - footerHeight - 22) / lineHeight);
        bool paged = PageCount > 1;
        _page = Math.Clamp(_page, 0, Math.Max(0, PageCount - 1));
        int slots = Math.Min(_lines.Count, _linesPerPage);
        int panelHeight = 2 * Padding + slots * lineHeight + footerHeight + (paged ? 22 : 0);
        float enter = Math.Clamp((float)(_age / EnterSeconds), 0, 1);
        float leave = Math.Clamp((float)(_closing / ExitSeconds), 0, 1);
        float xOffset = panelWidth * (MathF.Pow(1 - enter, 3) + leave * leave);
        float alpha = Math.Min(1, enter * 3) * (1 - leave);
        var rect = new Rectangle(width - panelWidth - Margin + (int)xOffset,
            height - panelHeight - Margin, panelWidth, panelHeight);
        _bounds = Rectangle.Intersect(rect, new Rectangle(0, 0, width, height));
        Color marker = current.Kind switch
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

        int footerY = rect.Y + Padding + slots * lineHeight;
        font.SetFontSize(14);
        if (current.ActionLabel != null)
        {
            float scale = Math.Min(1f, (panelWidth - 2f * Padding) / Math.Max(1f, font.MeasureText(current.ActionLabel).X));
            font.DrawText(current.ActionLabel, x, footerY + 2, marker * alpha, scale);
        }
        if (paged)
        {
            string pageText = $"{_page + 1}/{PageCount} · Rueda para leer";
            float scale = Math.Min(1f, (panelWidth - 2f * Padding) / Math.Max(1f, font.MeasureText(pageText).X));
            font.DrawText(pageText, x, footerY + footerHeight, UiPalette.Current.Text * (.75f * alpha), scale);
        }
        else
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
