using System.Net;
using System.Net.Http.Json;
using Berpiztu.Wslc.Compose;
using Microsoft.AspNetCore.Mvc.Testing;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Containers;
using WslcAgent.Server.Projects;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>What an up builds and whose logs it shows: a build left out unasked, or done unasked, is only seen in what the containers run.</summary>
public sealed class ComposeUpTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Yaml = """
        name: shop
        services:
          web:
            image: shop-web:1
            build: .
            depends_on: [db]
          worker:
            image: shop-worker:1
            build:
              context: .
              target: worker
          db:
            image: postgres:16
        """;

    /// <summary>A machine with nothing on it but the image of web.</summary>
    private static FakeWslcRunner Machine() => new FakeWslcRunner()
        .AnswerWhen(args => args.Contains("list"), "")
        .AnswerWhen(args => args.Contains("stats"), "")
        .Answer("image inspect shop-web:1", """[{"Id":"sha256:1"}]""");

    private Task<HttpResponseMessage> PreviewAsync(string build) =>
        factory.ClientWith(Machine()).PostAsJsonAsync("/api/v1/projects/preview",
            new ProjectUpRequest(new ComposePlanRequest(Yaml: Yaml, Folder: TestHost.TempDataDirectory()), Build: build));

    [Theory]
    [InlineData(ProjectUpRequest.BuildAll, "shop-web:1,shop-worker:1", "")]
    [InlineData(ProjectUpRequest.BuildMissing, "shop-worker:1", "web")]
    public async Task A_window_s_save_builds_every_image_and_an_up_the_ones_not_there(string build, string builds, string notBuilt)
    {
        var answer = await PreviewAsync(build);
        var preview = await answer.Content.ReadFromJsonAsync<ProjectPreview>();

        Assert.Equal(builds, string.Join(',', preview!.Builds.Order(StringComparer.Ordinal)));
        Assert.Equal(notBuilt, string.Join(',', preview.NotBuilt!));
    }

    [Fact]
    public async Task Asked_to_build_none_an_image_not_there_refuses_it()
    {
        var answer = await PreviewAsync(ProjectUpRequest.BuildNone);

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Contains("shop-worker:1", await answer.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("up", "")]
    [InlineData("up web", "web")]
    [InlineData("up --attach-dependencies web", "db,web")]
    [InlineData("up --attach db web", "db")]
    [InlineData("up --no-attach db --no-attach worker", "web")]
    [InlineData("up --no-attach web web", null)]
    public void The_logs_shown_are_the_ones_chosen(string line, string? shown)
    {
        var services = AttachedServices.Of(Arguments.Parse(line.Split(' ')), Plan(line));

        Assert.Equal(shown, services is null ? null : string.Join(',', services.Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void A_service_the_up_does_not_take_cannot_be_attached_to() =>
        Assert.Throws<CommandFailed>(() => AttachedServices.Of(Arguments.Parse(["up", "--attach", "worker", "web"]), Plan("up web")));

    [Fact]
    public void A_service_may_be_taken_without_the_ones_it_depends_on()
    {
        var source = new ComposeSource("", @"C:\apps\shop", new Dictionary<string, string>(), [], _ => null) { Services = ["web"], NoDependencies = true };

        Assert.Equal(["web"], ComposeReader.Read(Yaml, source).Services.Where(service => service.Enabled).Select(service => service.Name));
    }

    [Fact]
    public void A_forced_recreate_is_of_the_services_named_or_of_all()
    {
        var all = new ProjectUpRequest(new ComposePlanRequest(), ForceRecreate: true);
        var named = all with { File = new ComposePlanRequest(Services: ["web"]) };

        Assert.True(ProjectRunner.Forced(all, "db"));
        Assert.True(ProjectRunner.Forced(named, "web"));
        Assert.False(ProjectRunner.Forced(named, "db"));
        Assert.False(ProjectRunner.Forced(named with { ForceRecreate = false }, "web"));
        Assert.True(ProjectRunner.Forced(named with { ForceRecreate = false, RecreateDependencies = true }, "db"));
    }

    [Fact]
    public void A_build_argument_given_takes_the_place_of_the_file_s() =>
        Assert.Equal(["B=2", "A=9", "C=3"], ProjectRunner.BuildArgs(["A=1", "B=2"], ["A=9", "C=3"]));

    [Theory]
    [InlineData("running", "", false, false, true)]
    [InlineData("running", "", true, false, false)]
    [InlineData("running", "starting", true, false, false)]
    [InlineData("running", "healthy", true, false, true)]
    [InlineData("running", "", false, true, false)]
    [InlineData("exited", "", false, true, true)]
    [InlineData("created", "", false, false, false)]
    public void A_service_is_ready_when_it_runs_is_healthy_or_ended_as_it_should(string state, string health, bool hasCheck, bool ends, bool ready) =>
        Assert.Equal(ready, ServiceWait.IsReady(Container(state, health), hasCheck, ends));

    [Theory]
    [InlineData("exited", "", false)]
    [InlineData("running", "unhealthy", true)]
    public void A_service_that_cannot_be_ready_ends_the_wait(string state, string health, bool hasCheck) =>
        Assert.Throws<CommandFailed>(() => ServiceWait.IsReady(Container(state, health), hasCheck, ends: false));

    private static ContainerSummary Container(string state, string health)
    {
        var status = state == "exited" ? "Exited (0) 2 seconds ago" : "Up 2 seconds";
        var row = $$"""{"ID":"1","Names":"shop-web","State":"{{state}}","Status":"{{status}}","HealthStatus":"{{health}}"}""";
        return ContainerService.ToSummary(WslcJson.ParseRows(row)[0]);
    }

    /// <summary>The plan the agent makes for the services the line names.</summary>
    private static ComposePlan Plan(string line) =>
        ComposeReader.Read(Yaml, new ComposeSource("", @"C:\apps\shop", new Dictionary<string, string>(), [], _ => null) { Services = Arguments.Parse(line.Split(' ')).Services });
}
