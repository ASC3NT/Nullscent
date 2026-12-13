#nullable enable

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.UI;

namespace Nullscent.Core;

internal enum NoticeKind { Info, Warning, Error }

internal sealed class ClientNotifications
{
    private readonly ConcurrentQueue<(string Message, NoticeKind Kind)> _pending = new();
    private (string Message, NoticeKind Kind) _current;
    private double _remaining;

    public void Post(string message, NoticeKind kind = NoticeKind.Info, Exception? error = null)
    {
        _pending.Enqueue((message, kind));
        if (kind != NoticeKind.Info || error != null)
            _ = Task.Run(() => WriteDiagnostic(kind, message, error));
    }

    private static readonly object LogLock = new();
    internal static void WriteDiagnostic(NoticeKind kind, string message, Exception? error = null)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "nullscent-errors.log");
            lock (LogLock)
            {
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

    public void Update(double elapsed)
    {
        _remaining -= elapsed;
        if (_remaining > 0) return;
        if (_pending.TryDequeue(out _current))
            _remaining = _current.Kind == NoticeKind.Info ? 3 : 5;
    }

    public void Draw(SpriteBatch batch, TrueTypeFontRenderer font, int width)
    {
        if (_remaining <= 0) return;
        int panelWidth = Math.Min(470, width - 28);
        var rect = new Rectangle(width - panelWidth - 14, 16, panelWidth, 42);
        Color marker = _current.Kind switch
        {
            NoticeKind.Error => new Color(255, 114, 134),
            NoticeKind.Warning => new Color(255, 193, 88),
            _ => new Color(100, 224, 197)
        };
        batch.Begin();
        font.DrawBox(rect, new Color(24, 25, 35, 245));
        font.DrawBox(new Rectangle(rect.X, rect.Y, 3, rect.Height), marker);
        font.SetFontSize(15);
        string text = _current.Message;
        if (font.MeasureText(text).X > panelWidth - 22)
        {
            while (text.Length > 0 && font.MeasureText(text + "…").X > panelWidth - 22)
                text = text[..^1];
            text += "…";
        }
        font.DrawText(text, rect.X + 13, rect.Y + 12, Color.White);
        batch.End();
    }
}
