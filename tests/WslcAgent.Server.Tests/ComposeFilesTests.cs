using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Projects;

namespace WslcAgent.Server.Tests;

/// <summary>Several files read as one, and a service lent to a run: a value taken from the wrong file, or a run taken for the service's own container, shows only in what runs.</summary>
public sealed class ComposeFilesTests
{
    private const string Shop = @"C:\apps\shop";

    private static ComposePlan Plan(string[] files, params (string Path, string Text)[] others)
    {
        var there = others.ToDictionary(file => file.Path, file => file.Text, StringComparer.OrdinalIgnoreCase);
        var whole = ComposeFiles.Whole([.. files.Select(text => new ComposeFiles.Written(text, Shop))], there.GetValueOrDefault);
        return ComposeReader.Read(whole, new ComposeSource("", Shop, new Dictionary<string, string> { ["TAG"] = "9" }, [], _ => null));
    }

    [Fact]
    public void A_later_file_goes_over_the_ones_before()
    {
        var plan = Plan(["""
            services:
              web:
                image: web:1
                command: one two
                environment: [A=1, B=2]
                ports: ["80:80"]
                volumes: ["data:/data", "./src:/src"]
                depends_on: [db]
              db:
                image: db:1
            volumes:
              data:
            """, """
            services:
              web:
                image: web:${TAG}
                command: three
                environment:
                  B: "3"
                ports: ["81:81"]
                volumes: ["other:/data"]
            volumes:
              other:
            """]);

        var web = plan.Services.Single(service => service.Name == "web");
        Assert.Equal("web:9", web.Launch.Image);
        Assert.Equal("three", web.Launch.Command);
        Assert.Equal(["A=1", "B=3"], web.Launch.Env.Order());
        Assert.Equal(2, web.Launch.Publish.Count);
        Assert.Equal(2, web.Launch.Volumes.Count);
        Assert.DoesNotContain(web.Launch.Volumes, mount => mount.Contains("data:/data"));
        Assert.Equal(["db"], web.DependsOn.Select(dependency => dependency.Service));
    }

    [Fact]
    public void A_key_may_be_taken_away_or_replaced_whole()
    {
        var web = Plan(["services:\n  web:\n    image: web\n    ports: [\"80:80\"]\n    environment: {A: \"1\"}\n",
            "services:\n  web:\n    ports: !reset []\n    environment: !override {B: \"2\"}\n"]).Services.Single();

        Assert.Empty(web.Launch.Publish);
        Assert.Equal(["B=2"], web.Launch.Env);
    }

    [Fact]
    public void An_included_file_and_an_extended_service_keep_their_own_folder()
    {
        var plan = Plan(["""
            include: [infra/compose.yaml]
            services:
              web:
                extends: { file: common/base.yaml, service: base }
                image: web
            """],
            (@"C:\apps\shop\infra\compose.yaml", "services:\n  db:\n    image: db\n    build: ./db\n"),
            (@"C:\apps\shop\common\base.yaml", "services:\n  base:\n    image: base\n    restart: always\n    volumes: [\"./conf:/conf\"]\n"));

        var web = plan.Services.Single(service => service.Name == "web");
        Assert.Equal(("web", RestartPolicyInfo.Always), (web.Launch.Image, web.Launch.RestartPolicy));
        Assert.Contains(web.Launch.Volumes, mount => mount.Contains(@"shop\common\conf", StringComparison.OrdinalIgnoreCase) || mount.Contains("common/conf", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Services, service => service.Name == "db");
    }

    [Fact]
    public void A_file_alone_stays_as_it_is_and_one_that_brings_itself_in_is_refused()
    {
        const string alone = "# mine\nservices:\n  web:\n    image: web\n";
        Assert.Equal(alone, ComposeFiles.Whole([new ComposeFiles.Written(alone, Shop)], _ => null));

        Assert.Throws<ArgumentException>(() => Plan(["services:\n  web:\n    extends: web\n    image: web\n"]));
        Assert.Throws<ArgumentException>(() => Plan(["include: [a.yaml]\n"], (@"C:\apps\shop\a.yaml", "include: [a.yaml]\nservices: {}\n")));
    }

    /// <summary>What Docker Compose 5.8.1 printed of the same file (<c>config</c>), its folder written as <c>C:\demo</c>: the same keys with the same values, whatever their order.</summary>
    [Fact]
    public void The_file_as_values_is_the_one_docker_compose_prints()
    {
        var read = ComposeReader.Read(FakeWslcRunner.Fixture("compose-config-input.yaml"), new ComposeSource("", @"C:\demo", new Dictionary<string, string>(), ["p"],
            path => path.EndsWith(".envx", StringComparison.Ordinal) ? "E=5\nA=9\n" : null, Model: "resolved"));

        Assert.Equal(Flat(FakeWslcRunner.Fixture("compose-config-docker-5.8.1.yaml")), Flat(read.ModelYaml!));
    }

    private static List<string> Flat(string yaml)
    {
        var lines = new List<string>();
        var stream = new YamlDotNet.RepresentationModel.YamlStream();
        stream.Load(new StringReader(yaml));
        void Walk(YamlDotNet.RepresentationModel.YamlNode node, string path)
        {
            switch (node)
            {
                case YamlDotNet.RepresentationModel.YamlMappingNode { Children.Count: > 0 } map:
                    foreach (var pair in map.Children)
                    {
                        Walk(pair.Value, $"{path}/{pair.Key}");
                    }

                    break;
                case YamlDotNet.RepresentationModel.YamlSequenceNode list:
                    for (var index = 0; index < list.Children.Count; index++)
                    {
                        Walk(list.Children[index], $"{path}/{index}");
                    }

                    break;
                case YamlDotNet.RepresentationModel.YamlScalarNode scalar:
                    lines.Add($"{path}={(scalar.Value is "null" or "" ? "null" : scalar.Value)}");
                    break;
                default:
                    lines.Add($"{path}={{}}");
                    break;
            }
        }

        Walk(stream.Documents[0].RootNode, "");
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    [Fact]
    public void A_file_not_there_is_asked_for_by_its_path()
    {
        var refused = Assert.Throws<ArgumentException>(() => Plan(["include: [infra/compose.yaml]\nservices:\n  web: {image: web}\n"]));

        Assert.Equal($@"{ComposePlanRequest.NeedsFile}C:\apps\shop\infra\compose.yaml", refused.Message);
    }

    [Fact]
    public void A_run_takes_the_service_s_settings_and_is_not_its_container()
    {
        var service = Plan(["services:\n  web:\n    image: web\n    command: serve\n    environment: {A: \"1\", B: \"2\"}\n    ports: [\"80:80\"]\n    restart: always\n"]).Services.Single();
        var request = new ProjectRunRequest(new ComposePlanRequest(), "web", ["sh", "-c", "ls -v"], Env: ["B=3"], Remove: true, Terminal: true);

        var launch = OneOffContainers.LaunchOf("shop", service, request);
        var args = OneOffContainers.Args(launch, request);

        Assert.StartsWith("shop-web-run-", launch.Name);
        Assert.Equal(["A=1", "B=3"], launch.Env);
        Assert.Empty(launch.Publish);
        Assert.Equal(RestartPolicyInfo.No, launch.RestartPolicy);
        Assert.Equal(["container", "create", "--interactive", "--tty", "--rm", "--label", "ai.berpiztu.wslc.oneoff=web"], args.Take(7));
        Assert.Equal(["web", "sh", "-c", "ls -v"], args.TakeLast(4));
        Assert.DoesNotContain("ai.berpiztu.wslc.service=web", args);
    }

    [Fact]
    public void Labels_tell_a_run_and_the_second_container_of_a_service()
    {
        Assert.Equal("web", ProjectLabels.OneOffOf("a=b,ai.berpiztu.wslc.oneoff=web"));
        Assert.Equal(2, ProjectLabels.NumberOf("ai.berpiztu.wslc.number=2,a=b"));
        Assert.Equal(1, ProjectLabels.NumberOf("a=b"));
    }
}
