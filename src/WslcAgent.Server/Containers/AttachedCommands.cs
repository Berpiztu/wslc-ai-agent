using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Containers;

/// <summary>
/// Commands run inside a container for a caller that has them as its own
/// (<c>wslc-compose exec</c>, <c>run</c> and <c>attach</c>): its terminal, or its input, output and errors
/// byte for byte, and the code the command ends with. Unlike the shells of the
/// pages (<see cref="ExecTerminals"/>) they are nobody's to come back to and
/// have no time limit. When the caller goes, a command with a terminal has its
/// terminal closed, as one in a window that is closed; one without goes on to
/// its end inside the container, with nothing more to read.
/// </summary>
public sealed class AttachedCommands(IWslcRunner wslc, ICliActivity activity, ILogger<AttachedCommands> logger)
{
    /// <summary>What the caller is given to close its end once it has the exit code.</summary>
    private static readonly TimeSpan Farewell = TimeSpan.FromSeconds(2);

    /// <summary>A command inside a container that is running.</summary>
    public Task ExecAsync(WebSocket webSocket, string container, CancellationToken aborted) =>
        ServeAsync(webSocket, (start, _) =>
        {
            var terminal = start.Terminal && !start.Detach && wslc.SupportsTerminal;
            return Task.FromResult((ExecArgs(container, start, terminal), terminal));
        }, outlives: true, aborted);

    /// <summary>What a container that is running runs itself. The caller gone, it goes on as it was, and so nothing has to stay for it.</summary>
    public Task AttachAsync(WebSocket webSocket, string container, CancellationToken aborted) =>
        ServeAsync(webSocket, async (start, ct) =>
        {
            var id = WslcArgs.Require(container, "container");
            var terminal = start.Terminal && wslc.SupportsTerminal && await HasTerminalAsync(id, ct);
            return (["container", "attach", id], terminal);
        }, outlives: false, aborted);

    /// <summary>A container made and not started yet, started with its caller's terminal or streams.</summary>
    public Task StartAsync(WebSocket webSocket, string container, CancellationToken aborted) =>
        ServeAsync(webSocket, (start, _) =>
            Task.FromResult((new List<string> { "container", "start", "--attach", "--interactive", WslcArgs.Require(container, "container") }, start.Terminal && wslc.SupportsTerminal)),
            outlives: true, aborted);

    private async Task<bool> HasTerminalAsync(string container, CancellationToken cancellationToken)
    {
        var inspected = await wslc.RunAsync(["container", "inspect", container, "--format", "json"], cancellationToken: cancellationToken);
        var root = WslcJson.ParseRows(inspected.Stdout).FirstOrDefault();
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Config", out var config) && config.GetString("Tty").Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One command from its first message to its exit code. One that <paramref name="outlives"/> its caller goes on without it.</summary>
    private async Task ServeAsync(WebSocket webSocket, Func<AttachedStart, CancellationToken, Task<(List<string> Args, bool Terminal)>> command, bool outlives, CancellationToken aborted)
    {
        var socket = new AttachedSocket(webSocket);
        IWslcSession session;
        try
        {
            if (await socket.ReceiveAsync(aborted) is not { Message: { Type: AttachedMessage.Begin, Start: { } start } })
            {
                throw new ArgumentException("The connection must begin with the command to run.");
            }

            var (args, terminal) = await command(start, aborted);
            session = wslc.StartAttached(args, terminal, start.Columns, start.Rows);
        }
        catch (Exception ex) when (ex is WslcException or WslcNotFoundException or ArgumentException or IOException or JsonException)
        {
            await RefusedAsync(socket, ex.Message);
            return;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Gone before it said what to run.
            return;
        }

        // The command may outlast its caller, and the request does not wait for it then.
        var gone = new CancellationTokenSource();
        await using var _ = aborted.Register(gone.Cancel);
        var bridge = BridgeAsync(socket, session, gone, outlives);
        await Task.WhenAny(bridge, GoneAsync(gone.Token));
    }

    /// <summary><c>exec [--detach | --interactive [--tty]] [--env]… [--user] [--workdir] ID COMMAND…</c>.</summary>
    internal static List<string> ExecArgs(string container, AttachedStart start, bool terminal)
    {
        if (start.Command.Count == 0)
        {
            throw new ArgumentException("A command to run is required.");
        }

        var args = new List<string> { "exec" }
            .Flag("--detach", start.Detach)
            .Flag("--interactive", !start.Detach)
            .Flag("--tty", terminal);
        foreach (var variable in start.Env ?? [])
        {
            // As it is, spaces included.
            args.AddRange(["--env", variable]);
        }

        args.Option("--user", start.User).Option("--workdir", start.Workdir);
        args.Add(WslcArgs.Require(container, "container"));
        args.AddRange(start.Command);
        return args;
    }

    /// <summary>The command to its end, its streams carried both ways while the caller is there.</summary>
    private async Task BridgeAsync(AttachedSocket socket, IWslcSession session, CancellationTokenSource gone, bool outlives)
    {
        var trace = activity.Start(session.Args);
        var elapsed = Stopwatch.StartNew();
        try
        {
            var typed = ReadCallerAsync(socket, session, gone);
            var printed = Task.WhenAll(
                PrintAsync(session.RawOutput, AttachedSocket.Output, socket, gone),
                PrintAsync(session.RawError, AttachedSocket.Error, socket, gone));

            var ended = session.WaitForExitAsync();
            await Task.WhenAny(ended, GoneAsync(gone.Token));
            if (!ended.IsCompleted && (session.HasTerminal || !outlives))
            {
                session.Kill();
            }

            await ended;
            var code = session.ExitCode;

            // A terminal gives the last of what it shows as it is closed: read to its end meanwhile.
            await Task.WhenAll(Task.Run(session.Finish), printed);
            if (!gone.IsCancellationRequested)
            {
                await socket.SendAsync(new AttachedMessage(AttachedMessage.Exit, Code: code));
                await socket.EndAsync();
                await Task.WhenAny(typed, Task.Delay(Farewell));
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or IOException or OperationCanceledException)
        {
            logger.LogInformation("a command's caller went as it ended: {Message}", ex.Message);
        }
        finally
        {
            var code = session.HasExited ? session.ExitCode : (int?)null;
            session.Dispose();
            activity.Finish(trace, elapsed.Elapsed, code, code == 0 ? "success" : "error", "", "");
            await gone.CancelAsync();
        }
    }

    /// <summary>What the caller types, into the command, until it closes or goes.</summary>
    private static async Task ReadCallerAsync(AttachedSocket socket, IWslcSession session, CancellationTokenSource gone)
    {
        try
        {
            while (await socket.ReceiveAsync() is { } received)
            {
                switch (received.Message)
                {
                    case null when received.Stream == AttachedSocket.Input:
                        await TypeAsync(session, received.Data);
                        break;
                    case { Type: AttachedMessage.EndOfInput }:
                        EndInput(session);
                        break;
                    case { Type: AttachedMessage.Resize } window:
                        session.Resize(window.Columns, window.Rows);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidOperationException or IOException or JsonException)
        {
            // The connection broke: the same as closed.
        }

        EndInput(session);
        await gone.CancelAsync();
    }

    private static async Task TypeAsync(IWslcSession session, ReadOnlyMemory<byte> data)
    {
        try
        {
            await session.RawInput.WriteAsync(data);
            await session.RawInput.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The command reads no more, or has ended: what is typed goes nowhere, as in a pipe.
        }
    }

    /// <summary>Nothing more to read. A terminal has no such end: it is closed, or the user types it.</summary>
    private static void EndInput(IWslcSession session)
    {
        if (session.HasTerminal)
        {
            return;
        }

        try
        {
            session.RawInput.Dispose();
        }
        catch (IOException)
        {
            // The command closed its end first.
        }
    }

    /// <summary>What the command prints, to the caller; and read all the same once the caller is gone, or the command would stop at a full pipe.</summary>
    private static async Task PrintAsync(Stream? from, byte stream, AttachedSocket socket, CancellationTokenSource gone)
    {
        if (from is null)
        {
            return;
        }

        var buffer = new byte[16 * 1024];
        try
        {
            while (await from.ReadAsync(buffer) is > 0 and var count)
            {
                if (gone.IsCancellationRequested)
                {
                    continue;
                }

                try
                {
                    await socket.SendAsync(stream, buffer.AsMemory(0, count));
                }
                catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or IOException or OperationCanceledException)
                {
                    await gone.CancelAsync();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Closed under the reading: there is no more.
        }
    }

    private static async Task RefusedAsync(AttachedSocket socket, string why)
    {
        try
        {
            await socket.SendAsync(new AttachedMessage(AttachedMessage.Failed, Text: why));
            await socket.EndAsync();
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or IOException)
        {
            // Nobody left to tell.
        }
    }

    /// <summary>Completes when the caller has gone.</summary>
    private static Task GoneAsync(CancellationToken gone)
    {
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gone.Register(left.SetResult);
        return left.Task;
    }
}
