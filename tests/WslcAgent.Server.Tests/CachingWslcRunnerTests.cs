using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>The read cache: what it keeps, what it never keeps, and what empties it — a list left stale after a change would go unnoticed.</summary>
public sealed class CachingWslcRunnerTests
{
    private const string Stats = "container stats --all --format json";
    private const string List = "container list --all --format json";

    private static CachingWslcRunner Cache(FakeWslcRunner runner)
    {
        var options = Options.Create(new WslcOptions { DataDirectory = TestHost.TempDataDirectory(), ReadCacheSeconds = 30 });
        return new CachingWslcRunner(runner, new SelectedSession(options), options, NullLogger<CachingWslcRunner>.Instance);
    }

    private static Task<WslcResult> Run(IWslcRunner runner, string commandLine) => runner.RunAsync(commandLine.Split(' '));

    [Fact]
    public async Task Whole_list_reads_are_launched_once_until_something_changes()
    {
        var runner = new FakeWslcRunner().Answer(Stats, "{}").Answer(List, "{}").Answer("container rm --force web", "");
        var cache = Cache(runner);

        await Run(cache, Stats);
        await Run(cache, List);
        await Run(cache, Stats);
        await Run(cache, List);
        Assert.Equal(1, runner.Calls.Count(call => string.Join(' ', call) == Stats));
        Assert.Equal(1, runner.Calls.Count(call => string.Join(' ', call) == List));

        await Run(cache, "container rm --force web");
        await Run(cache, List);
        Assert.Equal(2, runner.Calls.Count(call => string.Join(' ', call) == List));
    }

    [Fact]
    public async Task Stats_with_a_row_cut_short_are_not_kept()
    {
        var runner = new FakeWslcRunner().Answer(Stats, "{\"ID\":\"a\"}\n{\"ID\":\"b");
        var cache = Cache(runner);

        await Run(cache, Stats);
        await Run(cache, Stats);

        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task A_list_does_not_join_one_launched_before_a_change()
    {
        using var begun = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var lists = 0;
        var runner = new FakeWslcRunner()
            .Answer("container rm --force web", "")
            .AnswerWhen(args => args.Contains("list"), _ =>
            {
                // The first one is still being read when the change comes.
                if (Interlocked.Increment(ref lists) == 1)
                {
                    begun.Set();
                    goOn.Wait(TimeSpan.FromSeconds(20));
                }
            });
        var cache = Cache(runner);

        var before = Run(cache, List);
        Assert.True(begun.Wait(TimeSpan.FromSeconds(10)));
        await Run(cache, "container rm --force web");
        await Run(cache, List).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, lists);
        goOn.Set();
        await before;
    }

    [Fact]
    public async Task One_containers_stats_and_other_reads_always_run()
    {
        var runner = new FakeWslcRunner().Answer("container stats web --format json", "{}").Answer("container inspect web --format json", "[]");
        var cache = Cache(runner);

        await Run(cache, "container stats web --format json");
        await Run(cache, "container stats web --format json");
        await Run(cache, "container inspect web --format json");
        await Run(cache, "container inspect web --format json");

        Assert.Equal(4, runner.Calls.Count);
    }
}
