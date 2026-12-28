using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Projects;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>
/// A project whose container was taken away around the agent (a script that
/// removed it to run one of its own under the name) is incomplete: a gap that
/// stopped being seen would leave the project looking whole with a service gone.
/// </summary>
public sealed class ProjectGapsTests
{
    [Fact]
    public async Task A_service_of_the_kept_file_with_no_container_marks_every_member_and_its_name_holder()
    {
        var gaps = Gaps();

        var rows = await gaps.AnnotateAsync([Member("getemails"), Loose("shop-backend")], complete: true);

        Assert.Equal(["backend"], rows[0].MissingServices);
        Assert.Null(rows[1].MissingServices);
        // The kept file names backend's container shop-backend: the loose one took its place.
        Assert.Equal("service backend of project shop", rows[1].HoldsNameOf);
    }

    [Fact]
    public async Task A_project_being_saved_or_a_partial_list_has_no_gap()
    {
        var gaps = Gaps();
        Assert.Null((await gaps.AnnotateAsync([Member("getemails")], complete: false))[0].MissingServices);

        gaps.Hold("shop");
        Assert.Null((await gaps.AnnotateAsync([Member("getemails")], complete: true))[0].MissingServices);
        gaps.Release("shop");
        Assert.NotNull((await gaps.AnnotateAsync([Member("getemails")], complete: true))[0].MissingServices);
    }

    [Fact]
    public async Task A_list_begun_before_a_save_ended_says_nothing_of_the_project()
    {
        var gaps = Gaps();
        var opened = 0;
        gaps.Opened += _ => opened++;

        // backend is being recreated as the list is read, and is back by the time it is looked at.
        gaps.Hold("shop");
        var reading = gaps.Reading();
        gaps.Release("shop");
        Assert.Null((await gaps.AnnotateAsync([Member("getemails")], complete: true, reading: reading))[0].MissingServices);
        Assert.Equal(0, opened);

        // One begun after it does, and an old list does not close the gap it found.
        await gaps.AnnotateAsync([Member("getemails")], complete: true, reading: gaps.Reading());
        await gaps.AnnotateAsync([Member("getemails"), Member("backend")], complete: true, reading: reading);
        Assert.NotNull(gaps.Of("shop"));
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task A_container_the_agent_was_asked_to_remove_has_nothing_started_again()
    {
        var data = TestHost.TempDataDirectory();
        var gaps = Gaps(data);
        var opened = 0;
        gaps.Opened += _ => opened++;
        await gaps.AnnotateAsync([Member("getemails"), Member("backend")], complete: true);

        gaps.TakenAway("id-backend");
        Assert.NotNull((await gaps.AnnotateAsync([Member("getemails")], complete: true))[0].MissingServices);
        Assert.Equal(0, opened);

        // Nor by an agent that starts after it.
        gaps = Gaps(data);
        gaps.Opened += _ => opened++;
        await gaps.AnnotateAsync([Member("getemails")], complete: true);
        Assert.Equal(0, opened);

        // Made again, and then taken away by something else.
        await gaps.AnnotateAsync([Member("getemails"), Member("backend") with { Id = "other" }], complete: true);
        await gaps.AnnotateAsync([Member("getemails")], complete: true);
        Assert.Equal(1, opened);
    }

    private static ProjectGaps Gaps(string? data = null)
    {
        var options = Options.Create(new WslcOptions { DataDirectory = data ?? TestHost.TempDataDirectory() });
        var folder = Path.Combine(options.Value.DataDirectory, "projects", "shop");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "compose.yaml"), """
            services:
              backend:
                image: img
                container_name: shop-backend
              getemails:
                image: img
            """);
        File.WriteAllText(Path.Combine(folder, "project.json"),
            """{"name": "shop", "file": "", "folder": "", "variables": [], "profiles": [], "savedAt": "2026-10-20T00:00:00Z", "services": ["backend", "getemails"]}""");
        var store = new ProjectStore(options);
        return new ProjectGaps(store, new ProjectDependencies(store, new ProjectService(), new FakeWslcRunner()), NullLogger<ProjectGaps>.Instance);
    }

    private static ContainerSummary Member(string service) =>
        new($"id-{service}", $"shop-{service}", "img", "running", "Up", "", "", "", [], "", "", "", "", Project: "shop", Service: service);

    /// <summary>The one a script made under the service's name: of no project.</summary>
    private static ContainerSummary Loose(string name) =>
        new($"id-loose-{name}", name, "img", "running", "Up", "", "", "", [], "", "", "", "");
}
