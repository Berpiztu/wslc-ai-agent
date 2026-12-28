using System.Text.Json;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>The images of a project, pulled, pushed and listed, and its volumes.</summary>
internal sealed partial class Commands
{
    /// <summary>The services a pull or a push is of: the ones named, or all of them, and the ones they depend on only when asked.</summary>
    private List<ComposeService> Chosen(ComposePlan plan) =>
        [.. plan.Services.Where(service => service.Enabled && (arguments.Services.Count == 0 || arguments.Has(Arguments.IncludeDeps) || arguments.Services.Contains(service.Name, StringComparer.Ordinal)))];

    private async Task<int> PullAsync()
    {
        var plan = (await _file.ReadAsync(Stop)).Plan;
        var policy = arguments.Last(Arguments.Policy);
        if (policy is not ("" or "always" or "missing"))
        {
            throw new UsageException($"--policy takes missing or always, not '{policy}'.");
        }

        var there = policy == "missing" ? (await Api.GetImagesAsync(Stop)).Images.Select(image => image.Reference).ToHashSet(StringComparer.Ordinal) : [];
        var services = Chosen(plan).Where(service => !there.Contains(Tagged(service.Launch.Image))).ToList();
        var failed = 0;
        foreach (var image in services.GroupBy(service => service.Launch.Image, StringComparer.Ordinal))
        {
            // One built here may be in a registry too: it is asked for, and not finding it is no failure.
            var built = image.All(service => service.Build is not null);
            if ((built && arguments.Has(Arguments.IgnoreBuildable)) || DryRun([$"would pull image {image.Key}"]))
            {
                continue;
            }

            try
            {
                SayMoving($"Pulling {image.Key}");
                await Api.PullImageAsync(image.Key, cancellationToken: Stop);
                Pulled($"Pulled {image.Key}");
            }
            catch (AgentApiException ex)
            {
                Pulled(null);
                Terminal.Warning($"{image.Key}: {ex.Message}{(built ? " It is built from this file: wslc-compose build." : "")}");
                failed += built || arguments.Has(Arguments.IgnorePullFailures) ? 0 : 1;
            }
        }

        return failed == 0 ? Program.Ok : throw new CommandFailed($"{failed} of the images could not be pulled.");
    }

    private async Task<int> PushAsync()
    {
        var plan = (await _file.ReadAsync(Stop)).Plan;
        var there = (await Api.GetImagesAsync(Stop)).Images.Select(image => image.Reference).ToHashSet(StringComparer.Ordinal);

        // What is pushed is what is built: the rest came from a registry.
        foreach (var image in Chosen(plan).Where(service => service.Build is not null).Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal))
        {
            if (!there.Contains(Tagged(image)))
            {
                if (arguments.Has(Arguments.IgnoreMissing))
                {
                    continue;
                }

                throw new CommandFailed($"Image {image} is not on the agent's machine: build it first (wslc-compose build).");
            }

            await PushedAsync(image);
        }

        return Program.Ok;
    }

    private async Task PushedAsync(string image)
    {
        if (DryRun([$"would push image {image}"]))
        {
            return;
        }

        SayMoving($"Pushing {image}");
        await Api.PushImageAsync(image, cancellationToken: Stop);
        Pulled($"Pushed {image}");
    }

    private void SayMoving(string text)
    {
        if (!arguments.Has(Arguments.Quiet))
        {
            Terminal.Moving(text);
        }
    }

    private void Pulled(string? text)
    {
        if (text is not null && !arguments.Has(Arguments.Quiet))
        {
            Terminal.Settled(text);
        }
    }

    /// <summary>A reference with its tag: <c>latest</c> when it names none.</summary>
    private static string Tagged(string image) =>
        image.Contains('@') || image.LastIndexOf(':') > image.LastIndexOf('/') ? image : $"{image}:latest";

    /// <summary>The images the project's containers were made from, a line a container.</summary>
    private async Task<int> ImagesAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var images = (await Api.GetImagesAsync(Stop)).Images;
        var rows = (await OfProjectAsync(project)).Select(container => (Container: container, Image: images.FirstOrDefault(image => image.Reference == Tagged(container.Image)))).ToList();
        if (arguments.Has(Arguments.Quiet))
        {
            foreach (var id in rows.Select(row => row.Image?.Id).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                Terminal.Line(id);
            }

            return Program.Ok;
        }

        if (Json())
        {
            Terminal.Line(JsonSerializer.Serialize(rows.Select(row => new
            {
                ID = row.Image?.Id ?? "", ContainerName = row.Container.Name, Repository = row.Image?.Repository ?? row.Container.Image, Tag = row.Image?.Tag ?? "",
                row.Container.Platform, Size = row.Image?.Size ?? "", Created = row.Image?.CreatedAt ?? "",
            })));
            return Program.Ok;
        }

        Table.Write(["CONTAINER", "REPOSITORY", "TAG", "PLATFORM", "IMAGE ID", "SIZE", "CREATED"], [.. rows.Select(row => new[]
        {
            row.Container.Name, row.Image?.Repository ?? row.Container.Image, row.Image?.Tag ?? "", row.Container.Platform, row.Image?.Id ?? "", row.Image?.Size ?? "", row.Image?.CreatedSince ?? "",
        })]);
        return Program.Ok;
    }

    /// <summary>The volumes the project made, by the label they carry; of the services named, the ones their containers use.</summary>
    private async Task<int> VolumesAsync()
    {
        var project = await _file.ProjectNameAsync(Stop);
        var volumes = (await Api.GetVolumesAsync(Stop)).Volumes.Where(volume => volume.Labels.Split(',').Contains($"ai.berpiztu.wslc.project={project}")).ToList();
        if (arguments.Services.Count > 0)
        {
            var plan = (await _file.ReadAsync(Stop)).Plan;
            var used = plan.Services.Where(service => arguments.Services.Contains(service.Name, StringComparer.Ordinal)).SelectMany(service => service.Launch.Volumes).Select(mount => mount.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
            volumes = volumes.Where(volume => used.Contains(volume.Name)).ToList();
        }

        if (OutputTemplate.Is(arguments.Format) && !arguments.Has(Arguments.Quiet))
        {
            OutputTemplate.Write(arguments.Format, [.. volumes.Select(volume => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = volume.Name, ["Driver"] = volume.Driver, ["Mountpoint"] = volume.Mountpoint, ["Labels"] = volume.Labels, ["Scope"] = volume.Scope,
            })]);
            return Program.Ok;
        }

        if (arguments.Has(Arguments.Quiet) || Json())
        {
            foreach (var volume in volumes)
            {
                Terminal.Line(Json() ? JsonSerializer.Serialize(new { volume.Name, volume.Driver, volume.Mountpoint, volume.Labels, volume.Scope }) : volume.Name);
            }

            return Program.Ok;
        }

        Table.Write(["VOLUME NAME", "DRIVER"], [.. volumes.Select(volume => new[] { volume.Name, volume.Driver })]);
        return Program.Ok;
    }
}
