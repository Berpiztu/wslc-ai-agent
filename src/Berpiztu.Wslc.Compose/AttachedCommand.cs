using System.Net.WebSockets;
using System.Text;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// A command inside a container, as if it ran here: this console is its
/// terminal, or, without one, what this command reads and prints is what that
/// one does, byte for byte; and it ends with that one's code. Stopped here
/// with Ctrl+C when there is no terminal to pass it on, the command goes on
/// inside the container, as it does under Docker.
/// </summary>
/// <param name="reads">What is typed here goes to it; false, only what it prints comes.</param>
/// <param name="silent">What it prints on its output is not shown.</param>
internal sealed class AttachedCommand(CancellationToken stop, bool reads = true, bool silent = false)
{
    /// <summary>A silent command is not taken for a dead connection, by this end or by a proxy between the two.</summary>
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(20), Answered = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan WindowLookedAt = TimeSpan.FromMilliseconds(250);

    /// <param name="start">The command; its terminal is this console, when it asks for one and there is one.</param>
    public async Task<int> RunAsync(Uri address, AttachedStart start)
    {
        using var web = new ClientWebSocket();
        web.Options.KeepAliveInterval = Heartbeat;
        web.Options.KeepAliveTimeout = Answered;
        try
        {
            await web.ConnectAsync(address, stop);
        }
        catch (WebSocketException ex)
        {
            throw new CommandFailed($"The agent did not take the command: {ex.Message}");
        }

        using var over = new CancellationTokenSource();
        using var console = start.Terminal ? RawConsole.Open() : null;
        var socket = new AttachedSocket(web);
        try
        {
            await socket.SendAsync(new AttachedMessage(AttachedMessage.Begin, console is null
                ? start with { Terminal = false }
                : start with { Columns = Console.WindowWidth, Rows = Console.WindowHeight }), stop);
            if (!start.Detach && reads)
            {
                // Not waited for at the end: it is waiting for a key, or for a file to go on.
                _ = Task.Factory.StartNew(() => TypeAsync(socket, console, over.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            if (console is not null)
            {
                _ = FollowWindowAsync(socket, over.Token);
            }

            return await ShowAsync(socket, console is not null);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or InvalidOperationException)
        {
            throw new CommandFailed($"The connection with the command was lost: {ex.Message}");
        }
        finally
        {
            await over.CancelAsync();
        }
    }

    /// <summary>What the command prints, on the stream it is of, until it ends; its code.</summary>
    private async Task<int> ShowAsync(AttachedSocket socket, bool terminal)
    {
        var output = Console.OpenStandardOutput();
        var error = Console.OpenStandardError();
        // A console takes characters, and one may come in two messages.
        var decoder = Encoding.UTF8.GetDecoder();
        while (await socket.ReceiveAsync(stop) is { } received)
        {
            switch (received.Message)
            {
                case null when silent && received.Stream == AttachedSocket.Output:
                    break;
                case null when terminal:
                    var text = new char[Encoding.UTF8.GetMaxCharCount(received.Data.Length)];
                    Console.Out.Write(text, 0, decoder.GetChars(received.Data.Span, text, flush: false));
                    Console.Out.Flush();
                    break;
                case null:
                    var stream = received.Stream == AttachedSocket.Error ? error : output;
                    await stream.WriteAsync(received.Data, stop);
                    await stream.FlushAsync(stop);
                    break;
                case { Type: AttachedMessage.Exit } ended:
                    await socket.EndAsync();
                    return ended.Code;
                case { Type: AttachedMessage.Failed } failed:
                    throw new CommandFailed(failed.Text);
            }
        }

        throw new CommandFailed("The connection with the command was closed before it ended.");
    }

    /// <summary>What is typed here, or what this command is given to read, to the other end.</summary>
    private static async Task TypeAsync(AttachedSocket socket, RawConsole? console, CancellationToken over)
    {
        try
        {
            if (console is not null)
            {
                while (!over.IsCancellationRequested && console.Read() is { Length: > 0 } keys)
                {
                    await socket.SendAsync(AttachedSocket.Input, keys, over);
                }

                return;
            }

            using var input = Console.OpenStandardInput();
            var buffer = new byte[16 * 1024];
            while (await input.ReadAsync(buffer, over) is > 0 and var count)
            {
                await socket.SendAsync(AttachedSocket.Input, buffer.AsMemory(0, count), over);
            }

            await socket.SendAsync(new AttachedMessage(AttachedMessage.EndOfInput), over);
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or IOException or OperationCanceledException)
        {
            // The command ended, or the connection did: whoever shows its output says so.
        }
    }

    /// <summary>The window's size, told each time it changes: Windows gives a program no word of it.</summary>
    private static async Task FollowWindowAsync(AttachedSocket socket, CancellationToken over)
    {
        try
        {
            var told = (Console.WindowWidth, Console.WindowHeight);
            while (true)
            {
                await Task.Delay(WindowLookedAt, over);
                var now = (Console.WindowWidth, Console.WindowHeight);
                if (now != told)
                {
                    told = now;
                    await socket.SendAsync(new AttachedMessage(AttachedMessage.Resize, Columns: now.WindowWidth, Rows: now.WindowHeight), over);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or IOException or OperationCanceledException)
        {
            // Over, as above.
        }
    }
}
