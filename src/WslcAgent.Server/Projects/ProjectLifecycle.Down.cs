using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Projects;

/// <summary>
/// Down: what of a project goes, and its removal. As Compose does it: the
/// services named go with the ones that depend on them, and the containers a
/// <c>run</c> made, with those of services the file no longer has, only when
/// asked for.
/// </summary>
public sealed partial class ProjectLifecycle
{
    /// <summary>
    /// Removes the project: its containers, then its networks, then, when
    /// <paramref name="request"/> says so and never otherwise, its
    /// volumes; and the file kept for it once nothing of it failed to go.
    /// Asked to stop them, each container is stopped first, the dependents
    /// before what they depend on, and not killed.
    /// Networks and volumes external to the project are not its own, and stay.
    /// </summary>
    public async Task<ProjectResult> DownAsync(string name, ProjectDownRequest request, CancellationToken cancellationToken = default)
    {
        // What goes here is not missing: a list read meanwhile would have the rest of the project started again.
        gaps.Hold(name);
        try
        {
            return await TakeDownAsync(name, request, cancellationToken);
        }
        finally
        {
            gaps.Release(name);
        }
    }

    private async Task<ProjectResult> TakeDownAsync(string name, ProjectDownRequest request, CancellationToken cancellationToken)
    {
        // After a down nothing is kept of the project: its volumes, left there then, are known from the file sent.
        var plan = await dependencies.PlanAsync(name, cancellationToken)
            ?? (request.File is { } file ? await dependencies.SentAsync(name, file, cancellationToken) : null);
        var all = await MembersAsync(name, plan, cancellationToken, oneOffs: true);
        var named = request.Services ?? [];
        if (named.FirstOrDefault(service => plan?.Services.All(other => other.Name != service) != false && all.All(member => ServiceOf(member) != service)) is { } unknown)
        {
            throw new ArgumentException($"Project {name} has no service '{unknown}'.");
        }

        var only = WithDependents(plan, named);
        var members = all.Where(member => Goes(member, plan, only, request.RemoveOrphans)).Reverse().ToList();
        var left = all.Except(members).ToList();
        var images = ImagesOf(name, plan, request, only);

        // The networks go once no service is left on them, stopped or not: one that is started again needs its own.
        var networkNames = only.Count > 0 && left.Any(member => member.OneOff.Length == 0) ? []
            : await ThereAsync(plan?.Networks.Where(network => !network.External).Select(network => network.Name),
                () => networks.NamesAsync(cancellationToken));
        var volumeNames = !request.Volumes ? []
            : await ThereAsync(plan?.Volumes.Where(volume => !volume.External && !UsedByOthers(plan, volume.Name, only)).Select(volume => volume.Name),
                () => volumes.NamesAsync(cancellationToken));
        if (request.DryRun)
        {
            return new ProjectResult(name,
            [
                .. members.Select(member => member.Name), .. images.Select(image => $"image {image}"),
                .. networkNames.Select(network => $"network {network}"), .. volumeNames.Select(volume => $"volume {volume}"),
            ]);
        }

        var done = new List<string>();
        var failed = new List<string>();
        foreach (var member in members)
        {
            await TryAsync(member.Name, done, failed, async () =>
            {
                if (request.Stop && member.IsRunning)
                {
                    await containers.StopAsync(member.Id, cancellationToken, request.Timeout);
                }

                await containers.RemoveAsync(member.Id, force: true, cancellationToken);
            });
        }

        var notes = await RemoveImagesAsync(images, done, cancellationToken);

        // A container that was left holds what it uses: that it stays is what was asked for, and no failure.
        var stayed = new List<string>();
        foreach (var network in networkNames)
        {
            await TryAsync($"network {network}", done, left.Count > 0 ? stayed : failed, () => networks.RemoveAsync(network, cancellationToken));
        }

        foreach (var volume in volumeNames)
        {
            await TryAsync($"volume {volume}", done, left.Count > 0 ? stayed : failed, () => volumes.RemoveAsync(volume, cancellationToken));
        }

        notes.AddRange(stayed.Select(why => $"Not removed, as containers of the project are left: {why}"));
        if (failed.Count == 0 && stayed.Count == 0 && (only.Count == 0 || left.All(member => member.OneOff.Length > 0)))
        {
            store.Forget(name);
        }
        else
        {
            store.LetGo(name, [.. (only.Count > 0 ? only : plan?.Services.Select(service => service.Name) ?? []).Where(service => members.Where(member => member.Service == service).All(member => done.Contains(member.Name)))]);
        }

        return Result(name, "down", done, failed, notes);
    }

    /// <summary>
    /// Whether a down takes this container. <paramref name="orphans"/> is
    /// Compose's <c>--remove-orphans</c>; null, for who does not say, takes
    /// every container of a whole project, and of services named, theirs alone.
    /// </summary>
    internal static bool Goes(ContainerSummary member, ComposePlan? plan, HashSet<string> only, bool? orphans)
    {
        var orphan = member.OneOff.Length > 0 || (plan is not null && plan.Services.All(service => service.Name != member.Service));
        if (only.Count == 0)
        {
            return !orphan || orphans != false;
        }

        return only.Contains(member.Service)
            || (orphans == true && orphan && (member.OneOff.Length == 0 || only.Contains(member.OneOff) || !member.IsRunning));
    }

    /// <summary>The services named and every one that depends on them, near or far: none can go on without what it depends on.</summary>
    internal static HashSet<string> WithDependents(ComposePlan? plan, IEnumerable<string> named)
    {
        var all = named.ToHashSet(StringComparer.Ordinal);
        while (all.Count > 0 && plan?.Services.FirstOrDefault(service => !all.Contains(service.Name) && ProjectDependencies.Needs(plan, service.Name).Any(all.Contains)) is { } dependent)
        {
            all.Add(dependent.Name);
        }

        return all;
    }

    private static string ServiceOf(ContainerSummary member) => member.OneOff.Length > 0 ? member.OneOff : member.Service;

    /// <summary>With services named: the volume is also of one that stays.</summary>
    private static bool UsedByOthers(ComposePlan? plan, string volume, HashSet<string> only) =>
        only.Count > 0 && plan?.Services.Any(service => !only.Contains(service.Name) && service.Launch.Volumes.Any(mount => mount.Split(':')[0] == volume)) == true;

    /// <summary>Those that are on the machine: a down of some services, or one that left something, may have taken the others before.</summary>
    private static async Task<List<string>> ThereAsync(IEnumerable<string>? names, Func<Task<HashSet<string>>> list)
    {
        var asked = names?.ToList() ?? [];
        if (asked.Count == 0)
        {
            return asked;
        }

        var there = await list();
        return [.. asked.Where(there.Contains)];
    }

    /// <summary>The images of the services, as <c>down --rmi</c> asks.</summary>
    private static List<string> ImagesOf(string name, ComposePlan? plan, ProjectDownRequest request, HashSet<string> only)
    {
        if (request.Images is not ("" or "local" or "all"))
        {
            throw new ArgumentException($"images is 'local' or 'all', not '{request.Images}'.");
        }

        var services = request.Images.Length == 0 ? [] : plan?.Services.Where(service => only.Count == 0 || only.Contains(service.Name)) ?? [];
        return [.. services
            .Where(service => request.Images == "all" || (service.Build is not null && service.Launch.Image == $"{name}-{service.Name}"))
            .Select(service => service.Launch.Image).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>One that something else uses stays, and is said, which fails nothing.</summary>
    private async Task<List<string>> RemoveImagesAsync(List<string> taken, List<string> done, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        foreach (var image in taken)
        {
            try
            {
                await images.RemoveAsync(image, force: false, cancellationToken);
                done.Add($"image {image}");
            }
            catch (WslcException ex)
            {
                notes.Add($"Image {image} was not removed: {ex.Message}");
            }
        }

        return notes;
    }
}
