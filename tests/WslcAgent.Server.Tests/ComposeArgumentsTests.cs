using Berpiztu.Wslc.Compose;

namespace WslcAgent.Server.Tests;

/// <summary>
/// wslc-compose reads a line as Docker Compose does: each of these was
/// tried on Docker Compose 5.8.1. Nothing is run, only read.
/// </summary>
public sealed class ComposeArgumentsTests
{
    private static Arguments Parse(string line) => Arguments.Parse(line.Split(' '));

    private static string Refusal(string line) => Assert.Throws<UsageException>(() => Parse(line).Check()).Message;

    [Fact]
    public void What_follows_the_service_of_a_run_is_the_container_s()
    {
        var run = Arguments.Parse(["run", "--rm", "-e", "A=1", "-v", "./x:/x", "build", "sh", "-c", "ls -v", "--help"]);

        Assert.True(run.Has(Arguments.Remove));
        Assert.Equal(["A=1"], run.Values(Arguments.Env));
        Assert.Equal(["./x:/x"], run.Values(Arguments.Volume));
        Assert.Equal(["build"], run.Services);
        Assert.Equal(["sh", "-c", "ls -v", "--help"], run.Inside);
        Assert.False(run.Has(Arguments.Help));
        Assert.False(run.Has(Arguments.VersionFlag));
    }

    [Fact]
    public void Exec_reads_its_letters_joined_and_its_own_options()
    {
        var shell = Parse("exec -it web bash");
        Assert.True(shell.Has(Arguments.Interactive) && shell.Has(Arguments.Tty));
        Assert.Equal(["web"], shell.Services);
        Assert.Equal(["bash"], shell.Inside);

        var asRoot = Arguments.Parse(["exec", "-u", "root", "--workdir", "/app", "web", "sh", "-c", "id -u"]);
        Assert.Equal(["root"], asRoot.Values(Arguments.User));
        Assert.Equal(["/app"], asRoot.Values(Arguments.WorkingFolder));
        Assert.Equal("", asRoot.Directory);
        Assert.Equal(["sh", "-c", "id -u"], asRoot.Inside);
    }

    [Fact]
    public void A_letter_is_its_command_s()
    {
        var run = Parse("-p shop run -p 80:80 web");
        Assert.Equal("shop", run.Project);
        Assert.Equal(["80:80"], run.Values(Arguments.Publish));

        var logs = Parse("-f a.yml logs -f -t --tail 20 web");
        Assert.Equal("a.yml", logs.File);
        Assert.True(logs.Has(Arguments.Follow) && logs.Has(Arguments.Timestamps));
        Assert.Equal(20, logs.Tail);
        Assert.Equal(["web"], logs.Services);

        Assert.True(Parse("down -v").Has(Arguments.Volumes));
        Assert.Equal("json", Parse("version -f json").Format);
    }

    [Theory]
    [InlineData("up -dt 5 web")]
    [InlineData("up -t5 -d web")]
    [InlineData("up web -d -t=5")]
    [InlineData("up -d --timeout=5 -- web")]
    public void A_value_may_be_stuck_to_its_letter_and_options_stand_before_or_after_the_service(string line)
    {
        var up = Parse(line);

        Assert.True(up.Has(Arguments.Detach));
        Assert.Equal(["5"], up.Values(Arguments.TimeoutOption));
        Assert.Equal(["web"], up.Services);
    }

    [Fact]
    public void Everything_else_of_the_line_is_read()
    {
        var up = Parse("-f a.yml -f b.yml -p other up -d --wait web");
        Assert.Equal(["a.yml", "b.yml"], up.Values(Arguments.FileOption));
        Assert.Equal("other", up.Project);
        Assert.True(up.Has(Arguments.Wait));
        Assert.Empty(up.NotThereYet);

        var down = Parse("down -v --rmi local");
        Assert.True(down.Has(Arguments.Volumes));
        Assert.Equal(["local"], down.Values("rmi"));

        // The general options are taken after the command too, as wslc-compose always did and Docker does not.
        Assert.Equal("shop", Parse("up -p shop").Project);
        Assert.Equal("C:/shop", Parse("--workdir C:/shop up").Directory);
    }

    [Fact]
    public void A_switch_may_be_given_as_true_or_false()
    {
        Assert.False(Parse("up -d --detach=false").Has(Arguments.Detach));
        Assert.True(Parse("up --detach=true").Has(Arguments.Detach));
        Assert.Contains("true or false", Refusal("up --detach=maybe"));
    }

    [Fact]
    public void What_changes_nothing_of_the_result_is_let_go()
    {
        var build = Parse("build --builder x --build-arg A=1");
        build.Check();

        Assert.Equal(["builder"], build.LetGo);
        Assert.Empty(build.NotThereYet);
    }

    [Fact]
    public void The_version_is_asked_for_with_no_command()
    {
        Assert.True(Parse("-v").Has(Arguments.VersionFlag));
        Assert.True(Parse("--version").Has(Arguments.VersionFlag));

        // Before a down it is not the volumes, which a down would remove.
        Assert.False(Parse("-v down").Has(Arguments.Volumes));
    }

    [Theory]
    [InlineData("run --rm build", "wslc-compose has no 'run' yet.")]
    [InlineData("stats --no-stream", "wslc-compose has no 'stats' yet.")]
    [InlineData("nosuch --rm", "Unknown command: nosuch")]
    [InlineData("up --inventada", "Unknown option: --inventada")]
    [InlineData("up -Z", "Unknown option: -Z")]
    [InlineData("ps --no-cache", "'ps' does not take --no-cache.")]
    [InlineData("up -v", "'up' does not take -v.")]
    [InlineData("--wait up", "--wait is an option of a command: it goes after it.")]
    [InlineData("logs --tail", "--tail needs a value.")]
    [InlineData("up --build --no-build", "--build and --no-build do not go together.")]
    [InlineData("up -d --attach web", "--detach and --attach do not go together.")]
    [InlineData("up --no-recreate --scale web=2", "wslc-compose up has no --no-recreate, --scale yet. Nothing was done.")]
    [InlineData("up --dry-run --no-recreate", "wslc-compose up has no --no-recreate yet. Nothing was done.")]
    [InlineData("ps --format {{.ID}}", "wslc-compose ps has --format table and json, and not '{{.ID}}' yet. Nothing was done.")]
    [InlineData("exec web", "'exec' takes a service and the command to run in its container.")]
    [InlineData("exec --privileged web ls", "wslc cannot give a command extended privileges: exec has no --privileged on WSLC. Nothing was done.")]
    [InlineData("stop -t soon", "--timeout is a number of seconds, not 'soon'.")]
    public void What_is_wrong_is_what_the_message_names(string line, string message) => Assert.Equal(message, Refusal(line));
}
