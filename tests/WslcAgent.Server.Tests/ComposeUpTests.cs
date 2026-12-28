using System.Net;
using System.Net.Http.Json;
using Berpiztu.Wslc.Compose;
using Microsoft.AspNetCore.Mvc.Testing;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Projects;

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

    /// <summary>The plan the agent makes for the services the line names.</summary>
    private static ComposePlan Plan(string line) =>
        ComposeReader.Read(Yaml, new ComposeSource("", @"C:\apps\shop", new Dictionary<string, string>(), [], _ => null) { Services = Arguments.Parse(line.Split(' ')).Services });
}
