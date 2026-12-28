using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using WslcAgent.ApiClient.Contracts;

namespace WslcAgent.ApiClient;

/// <summary>
/// A command run at a distance over a WebSocket (<c>/containers/{id}/exec/attach</c>),
/// for both ends: what is typed and what is printed go as binary messages, their
/// first byte saying which stream they are of and the rest untouched, and
/// everything else as an <see cref="AttachedMessage"/>. Several may send at once;
/// one receives.
/// </summary>
public sealed class AttachedSocket(WebSocket socket)
{
    /// <summary>What the command reads, from the client.</summary>
    public const byte Input = 0;

    /// <summary>What the command prints; with a terminal, all of it.</summary>
    public const byte Output = 1;

    /// <summary>What it prints as errors.</summary>
    public const byte Error = 2;

    /// <summary>The most a message may hold: far above what either end sends at once.</summary>
    private const int MaxMessage = 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _sending = new(1, 1);

    public async Task SendAsync(byte stream, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var frame = ArrayPool<byte>.Shared.Rent(data.Length + 1);
        try
        {
            frame[0] = stream;
            data.CopyTo(frame.AsMemory(1));
            await SendAsync(frame.AsMemory(0, data.Length + 1), WebSocketMessageType.Binary, cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    public Task SendAsync(AttachedMessage message, CancellationToken cancellationToken = default) =>
        SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, Json), WebSocketMessageType.Text, cancellationToken);

    private async Task SendAsync(ReadOnlyMemory<byte> bytes, WebSocketMessageType type, CancellationToken cancellationToken)
    {
        await _sending.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(bytes, type, endOfMessage: true, cancellationToken);
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>The next message, a stream's bytes or an <see cref="AttachedMessage"/>; null when the other end has closed.</summary>
    public async Task<Received?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        var buffer = new byte[32 * 1024];
        using var whole = new MemoryStream();
        while (true)
        {
            var received = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            whole.Write(buffer, 0, received.Count);
            if (whole.Length > MaxMessage)
            {
                throw new InvalidDataException("A message of the command's connection is too large.");
            }

            if (!received.EndOfMessage)
            {
                continue;
            }

            var bytes = whole.ToArray();
            return received.MessageType == WebSocketMessageType.Text
                ? new Received(0, default, JsonSerializer.Deserialize<AttachedMessage>(bytes, Json))
                : new Received(bytes.Length > 0 ? bytes[0] : Input, bytes.Length > 0 ? bytes.AsMemory(1) : default, null);
        }
    }

    /// <summary>Says that nothing more is sent. The other end may be gone already, which is no matter by then.</summary>
    public async Task EndAsync()
    {
        try
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or IOException)
        {
            // Closed by the other end first.
        }
    }

    /// <summary>One message received.</summary>
    /// <param name="Stream">For bytes, the stream they are of.</param>
    /// <param name="Data">The bytes, as they were sent.</param>
    /// <param name="Message">What is said and is of no stream; null for bytes.</param>
    public sealed record Received(byte Stream, ReadOnlyMemory<byte> Data, AttachedMessage? Message);
}
