#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace Nullscent.Core.Discord
{
    public readonly record struct DiscordIpcFrame(int Opcode, string JsonPayload);

    /// <summary>
    /// Abstracción de transporte IPC local para Discord (permite pruebas 100% deterministas sin Discord instalado).
    /// </summary>
    public interface IDiscordIpcTransport : IDisposable
    {
        bool IsConnected { get; }
        bool TryConnect(CancellationToken ct);
        bool TrySendFrame(int opcode, string jsonPayload, CancellationToken ct);
        bool TryReadFrame(int timeoutMs, out DiscordIpcFrame frame, CancellationToken ct);
        void Disconnect();
    }

    /// <summary>
    /// Implementación nativa .NET 8 sobre Named Pipes locales de Windows (discord-ipc-0..9).
    /// Cero dependencias NuGet externas, framing estándar Discord IPC ([Int32 LE opcode][Int32 LE len][UTF-8 JSON]).
    /// </summary>
    public sealed class NamedPipeDiscordIpcTransport : IDiscordIpcTransport
    {
        private const int MaxPipeSlots = 10;
        private const int MaxIncomingFrameBytes = 128 * 1024;
        private NamedPipeClientStream? _pipe;

        public bool IsConnected => _pipe is { IsConnected: true };

        public bool TryConnect(CancellationToken ct)
        {
            Disconnect();
            for (int i = 0; i < MaxPipeSlots; i++)
            {
                ct.ThrowIfCancellationRequested();
                NamedPipeClientStream? candidate = null;
                try
                {
                    candidate = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
                    candidate.Connect(120);
                    if (candidate.IsConnected)
                    {
                        _pipe = candidate;
                        return true;
                    }
                    candidate.Dispose();
                }
                catch
                {
                    candidate?.Dispose();
                }
            }
            return false;
        }

        public bool TrySendFrame(int opcode, string jsonPayload, CancellationToken ct)
        {
            var pipe = _pipe;
            if (pipe == null || !pipe.IsConnected)
                return false;

            try
            {
                byte[] payloadBytes = Encoding.UTF8.GetBytes(jsonPayload);
                byte[] packet = new byte[8 + payloadBytes.Length];
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), opcode);
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4, 4), payloadBytes.Length);
                Buffer.BlockCopy(payloadBytes, 0, packet, 8, payloadBytes.Length);

                pipe.Write(packet, 0, packet.Length);
                pipe.Flush();
                return true;
            }
            catch
            {
                Disconnect();
                return false;
            }
        }

        public bool TryReadFrame(int timeoutMs, out DiscordIpcFrame frame, CancellationToken ct)
        {
            frame = default;
            var pipe = _pipe;
            if (pipe == null || !pipe.IsConnected)
                return false;

            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(Math.Max(50, timeoutMs));

                byte[] header = new byte[8];
                if (!ReadExact(pipe, header, 8, readCts.Token))
                    return false;

                int opcode = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
                int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
                if (length < 0 || length > MaxIncomingFrameBytes)
                {
                    Disconnect();
                    return false;
                }

                byte[] body = new byte[length];
                if (length > 0 && !ReadExact(pipe, body, length, readCts.Token))
                    return false;

                frame = new DiscordIpcFrame(opcode, length > 0 ? Encoding.UTF8.GetString(body) : string.Empty);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
            catch
            {
                Disconnect();
                return false;
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count, CancellationToken ct)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.ReadAsync(buffer, offset, count - offset, ct).GetAwaiter().GetResult();
                if (read <= 0)
                    return false;
                offset += read;
            }
            return true;
        }

        public void Disconnect()
        {
            var pipe = Interlocked.Exchange(ref _pipe, null);
            if (pipe != null)
            {
                try { pipe.Dispose(); } catch { }
            }
        }

        public void Dispose() => Disconnect();
    }
}
