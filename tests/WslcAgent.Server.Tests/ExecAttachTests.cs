using Microsoft.AspNetCore.Mvc.Testing;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Containers;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>A command's streams and its exit code are what a script goes by: a byte changed on the way, or a code lost, is not seen by anyone.</summary>
public sealed class ExecAttachTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task A_command_s_streams_go_untouched_and_its_code_comes_last()
    {
        byte[] typed = [0, 255, 13, 10, 195], printed = [1, 0, 254, 13, 10, 26], wrong = [2, 27, 91];
        var session = new Session(printed, wrong, exitCode: 7);
        using var agent = factory.Agent(new FakeWslcRunner { Attached = (_, _) => session });
        using var web = await agent.Server.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/api/v1/containers/web/exec/attach"), CancellationToken.None);
        var socket = new AttachedSocket(web);

        await socket.SendAsync(new AttachedMessage(AttachedMessage.Begin, new AttachedStart(["cat"])));
        await socket.SendAsync(AttachedSocket.Input, typed);
        await socket.SendAsync(new AttachedMessage(AttachedMessage.EndOfInput));

        var streams = new Dictionary<byte, List<byte>> { [AttachedSocket.Output] = [], [AttachedSocket.Error] = [] };
        AttachedMessage? last = null;
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (last is null && await socket.ReceiveAsync(patience.Token) is { } received)
        {
            last = received.Message;
            if (last is null)
            {
                streams[received.Stream].AddRange(received.Data.ToArray());
            }
        }

        Assert.Equal(typed, session.Typed);
        Assert.Equal(printed, streams[AttachedSocket.Output]);
        Assert.Equal(wrong, streams[AttachedSocket.Error]);
        Assert.Equal((AttachedMessage.Exit, 7), (last!.Type, last.Code));
    }

    [Fact]
    public void The_command_is_given_to_wslc_word_by_word()
    {
        var start = new AttachedStart(["sh", "-c", "ls -v"], ["A=1 ", "B="], "root", "/app");

        Assert.Equal(
            ["exec", "--interactive", "--tty", "--env", "A=1 ", "--env", "B=", "--user", "root", "--workdir", "/app", "web", "sh", "-c", "ls -v"],
            AttachedCommands.ExecArgs("web", start, terminal: true));
        Assert.Equal(["exec", "--detach", "web", "ls"], AttachedCommands.ExecArgs("web", new AttachedStart(["ls"], Detach: true), terminal: false));
    }

    /// <summary><c>wslc container export</c> refuses a container that runs, which Docker exports as any other.</summary>
    [Fact]
    public async Task A_running_container_is_exported_from_the_session()
    {
        byte[] packed = [0, 13, 10, 255, 26];
        IReadOnlyList<string> asked = [];
        var runner = new FakeWslcRunner
        {
            Attached = (args, _) =>
            {
                asked = args;
                return new Session(packed, [], exitCode: 0);
            },
        }.Answer("container inspect web --format json", FakeWslcRunner.Fixture("container-inspect.json"));
        using var agent = factory.Agent(runner);
        using var client = agent.CreateClient();

        Assert.Equal(packed, await client.GetByteArrayAsync("api/v1/containers/web/export"));
        Assert.Equal(["system", "session", "run", "sh", "-c"], asked.Take(5));
        Assert.Contains("grep -ls 5b5598e8c4fd ", asked[5]);
        Assert.DoesNotContain(runner.Calls, call => call is ["container", "export", ..]);
    }

    /// <summary>A command over pipes that ends once it has been given all it had to read.</summary>
    private sealed class Session(byte[] output, byte[] error, int exitCode) : IWslcSession
    {
        private readonly TypedStream _input = new();

        public byte[] Typed => _input.ToArray();

        public IReadOnlyList<string> Args => ["exec", "web", "cat"];

        public bool HasTerminal => false;

        public string Backend => "pipe";

        public TextWriter Input => throw new NotSupportedException();

        public TextReader Output => throw new NotSupportedException();

        public TextReader? Error => null;

        public Stream RawInput => _input;

        public Stream RawOutput { get; } = new MemoryStream(output);

        public Stream? RawError { get; } = new MemoryStream(error);

        public bool HasExited => _input.Closed.IsCompleted;

        public int ExitCode => exitCode;

        public void Resize(int columns, int rows)
        {
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) => _input.Closed.WaitAsync(cancellationToken);

        public void Kill()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class TypedStream : MemoryStream
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Closed => _closed.Task;

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            _closed.TrySetResult();
        }
    }
}
