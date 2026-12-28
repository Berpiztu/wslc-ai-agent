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
    [InlineData("pause web", "'pause' cannot be done on WSLC: wslc cannot pause a container.")]
    [InlineData("run --rm", "'run' takes a service.")]
    [InlineData("cp web:/a", "'cp' takes what to copy and where to, one of them SERVICE:PATH.")]
    [InlineData("scale web", "A scale is SERVICE=NUMBER, not 'web'.")]
    [InlineData("nosuch --rm", "Unknown command: nosuch")]
    [InlineData("up --inventada", "Unknown option: --inventada")]
    [InlineData("up -Z", "Unknown option: -Z")]
    [InlineData("ps --no-cache", "'ps' does not take --no-cache.")]
    [InlineData("up -v", "'up' does not take -v.")]
    [InlineData("--wait up", "--wait is an option of a command: it goes after it.")]
    [InlineData("logs --tail", "--tail needs a value.")]
    [InlineData("up --build --no-build", "--build and --no-build do not go together.")]
    [InlineData("up -d --attach web", "--detach and --attach do not go together.")]
    [InlineData("build --check --dry-run", "wslc-compose build cannot do --check: wslc has nothing for it. Nothing was done.")]
    [InlineData("ls --format {{.Name}}", "wslc-compose ls has --format table and json, not '{{.Name}}'. Nothing was done.")]
    [InlineData("exec web", "'exec' takes a service and the command to run in its container.")]
    [InlineData("exec --privileged web ls", "wslc-compose exec cannot do --privileged: wslc has nothing for it. Nothing was done.")]
    [InlineData("stop -t soon", "--timeout is a number of seconds, not 'soon'.")]
    public void What_is_wrong_is_what_the_message_names(string line, string message) => Assert.Equal(message, Refusal(line));

    [Theory]
    [InlineData("{{.Name}}: {{.State | upper}}", "web: RUNNING")]
    [InlineData("{{json .Name}} {{len .Name}}", "\"web\" 3")]
    [InlineData("{{if eq .State \"running\"}}up{{else}}down{{end}}{{if .Health}} {{.Health}}{{end}}", "up")]
    [InlineData("{{if and (eq .State \"running\") (ne .Name \"db\")}}yes{{end}}", "yes")]
    [InlineData("a {{- .Name -}} b", "awebb")]
    public void A_template_prints_what_it_names(string template, string printed) => Assert.Equal(printed, OutputTemplate.Render(template, Row));

    [Theory]
    [InlineData("{{.Nothing}}")]
    [InlineData("{{range .}}{{end}}")]
    [InlineData("{{if .Name}}")]
    public void What_a_template_cannot_do_is_refused(string template) => Assert.Throws<UsageException>(() => OutputTemplate.Render(template, Row));

    private static readonly Dictionary<string, object?> Row = new() { ["Name"] = "web", ["State"] = "running", ["Health"] = "" };

    /// <summary>
    /// Every command and option of Docker Compose has its place here: done,
    /// the same, not there yet or impossible. The list is what its
    /// <c>--help</c> says; with a newer Compose it is made again, and this
    /// says what it brought.
    /// </summary>
    [Fact]
    public void Every_command_and_option_of_docker_compose_is_known()
    {
        var unknown = new List<string>();
        foreach (var line in FakeWslcRunner.Fixture("docker-compose-5.8.1.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var (command, options) = (line.Split(':')[0], line.Split(':', 2)[1].Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (ComposeOptions.WhyNot(command) is not null)
            {
                continue;
            }

            unknown.AddRange(ComposeOptions.Of(command) is { } known ? options.Where(option => !known.Has(option)).Select(option => $"{command} --{option}") : [command]);
        }

        Assert.Empty(unknown);
    }

    [Fact]
    public void Numbers_of_containers_are_read_from_a_scale_and_from_its_option()
    {
        Assert.Equal(new Dictionary<string, int> { ["web"] = 3, ["db"] = 0 }, Parse("scale web=3 db=0").Scales);
        Assert.Equal(["web", "db"], Parse("scale web=3 db=0").Services);
        Assert.Equal(2, Parse("up -d --scale web=2").Scales["web"]);
        Assert.True(Parse("attach --sig-proxy=false web").IsOff(Arguments.SigProxy));
    }

    [Theory]
    [InlineData("web:/etc/app.conf", "web", "/etc/app.conf")]
    [InlineData("C:\\src\\a.txt", null, null)]
    [InlineData("./a.txt", null, null)]
    [InlineData("-", null, null)]
    public void A_place_in_a_container_is_told_from_a_path_of_windows(string text, string? service, string? path)
    {
        var placed = Commands.InContainer(text);

        Assert.Equal((service, path), (placed?.Service, placed?.Path));
    }

    [Fact]
    public void A_moment_is_a_date_seconds_or_how_long_ago()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero), Moment.Of("2026-12-28T10:00:00Z"));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(90), Moment.Of("90"));
        Assert.InRange((DateTimeOffset.UtcNow - Moment.Of("1h30m")).TotalMinutes, 89.9, 90.1);
        Assert.Throws<UsageException>(() => Moment.Of("soon"));
    }

    [Theory]
    [InlineData("node_modules/a/b.js", true)]
    [InlineData(".git/HEAD", true)]
    [InlineData("src/app.log", true)]
    [InlineData("src/app.js", false)]
    public void What_a_watch_leaves_out(string file, bool ignored) => Assert.Equal(ignored, ServiceWatch.IsIgnored(file, ["node_modules/", "*.log"]));

    [Fact]
    public void A_watch_may_name_what_alone_it_follows()
    {
        Assert.True(ServiceWatch.IsIncluded("src/a.ts", ["*.ts"]));
        Assert.False(ServiceWatch.IsIncluded("src/a.md", ["*.ts"]));
        Assert.True(ServiceWatch.IsIncluded("src/a.md", []));
    }

    [Fact]
    public void The_ports_of_an_inspect_are_read_wherever_it_keeps_them() =>
        Assert.Equal([("80/tcp", "127.0.0.1:8080")], Commands.Published("""[{"NetworkSettings":{},"Ports":{"80/tcp":[{"HostIp":"127.0.0.1","HostPort":"8080"}],"81/tcp":null}}]"""));
}
