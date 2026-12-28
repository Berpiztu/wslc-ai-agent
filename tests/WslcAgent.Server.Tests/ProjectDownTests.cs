using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Projects;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>What a down removes is gone: one container more than Compose would take is a task cut short, or a database.</summary>
public sealed class ProjectDownTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task A_down_leaves_a_run_s_container_and_an_orphan_unless_asked()
    {
        Assert.Equal(["db", "mail", "web"], (await RemovedAsync(new ProjectDownRequest(RemoveOrphans: false))).Order());
        Assert.Equal(["db", "mail", "old", "task", "web"], (await RemovedAsync(new ProjectDownRequest(RemoveOrphans: true))).Order());
        // Who does not say, a page or an older client, takes the whole project away, as before.
        Assert.Equal(5, (await RemovedAsync(new ProjectDownRequest())).Count);
    }

    [Fact]
    public async Task A_down_of_a_service_takes_its_dependents_and_the_project_goes_on_without_them()
    {
        Assert.Equal(["web", "db"], await RemovedAsync(new ProjectDownRequest(Services: ["db"], RemoveOrphans: false), kept: ["mail"]));
        Assert.Equal(["web"], await RemovedAsync(new ProjectDownRequest(Services: ["web"]), kept: ["db", "mail"]));
    }

    [Fact]
    public async Task A_dry_run_removes_nothing()
    {
        Assert.Empty(await RemovedAsync(new ProjectDownRequest(DryRun: true), kept: ["db", "web", "mail"]));
    }

    [Fact]
    public async Task A_down_with_volumes_after_another_down_takes_them_from_the_file_sent()
    {
        var runner = new FakeWslcRunner()
            .Answer("volume list --format json", """{"Name":"shop_data"}""")
            .AnswerWhen(_ => true, "");
        using var agent = factory.Agent(runner);
        using var client = agent.CreateClient();
        var file = new ComposePlanRequest(Yaml: """
            services:
              db:
                image: img
                volumes: ["data:/data"]
            volumes:
              data:
            """);

        // Known by its name alone, there is nothing of it here.
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("api/v1/projects/shop/down", new ProjectDownRequest(Volumes: true))).StatusCode);

        // Without being asked for they stay, and nothing left to remove is no failure.
        (await client.PostAsJsonAsync("api/v1/projects/shop/down", new ProjectDownRequest(File: file))).EnsureSuccessStatusCode();
        Assert.DoesNotContain(runner.Calls, call => call is ["volume", "remove", ..]);

        (await client.PostAsJsonAsync("api/v1/projects/shop/down", new ProjectDownRequest(Volumes: true, File: file))).EnsureSuccessStatusCode();
        Assert.Contains(runner.Calls, call => call is ["volume", "remove", "shop_data"]);
    }

    /// <summary>The containers a down removed, in order, by the service or the name each is known by here; and what is kept of the project after it.</summary>
    private async Task<List<string>> RemovedAsync(ProjectDownRequest request, string[]? kept = null)
    {
        var runner = new FakeWslcRunner()
            .Answer("container list --all --format json", string.Join('\n', Row("db", "service=db"), Row("web", "service=web"), Row("mail", "service=mail"), Row("old", "service=old"), Row("task", "oneoff=web")))
            .AnswerWhen(_ => true, "");
        using var agent = factory.Agent(runner);
        using var client = agent.CreateClient();
        var folder = Path.Combine(agent.Services.GetRequiredService<IOptions<WslcOptions>>().Value.DataDirectory, "projects", "shop");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "compose.yaml"), """
            services:
              db:
                image: img
              web:
                image: img
                depends_on: [db]
              mail:
                image: img
            """);
        await File.WriteAllTextAsync(Path.Combine(folder, "project.json"),
            """{"name": "shop", "file": "", "folder": "", "variables": [], "profiles": [], "savedAt": "2026-10-20T00:00:00Z", "services": ["db", "web", "mail"]}""");

        (await client.PostAsJsonAsync("api/v1/projects/shop/down", request)).EnsureSuccessStatusCode();

        Assert.Equal(kept, agent.Services.GetRequiredService<ProjectStore>().Read("shop")?.Services);
        return [.. runner.Calls.Where(call => call is ["container", "rm", ..]).Select(call => call[^1]["id-".Length..])];
    }

    private static string Row(string name, string label) =>
        $$"""{"ID":"id-{{name}}","Names":"shop-{{name}}","Image":"img","State":"running","Status":"Up","Labels":"ai.berpiztu.wslc.project=shop,ai.berpiztu.wslc.{{label}}"}""";
}
