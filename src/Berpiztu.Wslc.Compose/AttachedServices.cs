using WslcAgent.ApiClient.Contracts;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// The services whose logs an <c>up</c> that stays shows, chosen as Compose
/// chooses them: the ones it was given with <c>--attach</c>, or else the ones
/// it brings up (with <c>--attach-dependencies</c>, those they depend on
/// too), and never the ones of <c>--no-attach</c>. What is brought up is the
/// same whatever is shown.
/// </summary>
internal static class AttachedServices
{
    /// <summary>The services to show; empty for the whole project, null for none of them.</summary>
    public static IReadOnlyList<string>? Of(Arguments arguments, ComposePlan plan)
    {
        var only = arguments.Values(Arguments.Attach);
        var without = arguments.Values(Arguments.NoAttach);
        var withNeeded = arguments.Has(Arguments.AttachDependencies);
        if (only.Count == 0 && without.Count == 0 && !withNeeded)
        {
            return arguments.Services;
        }

        // The plan takes the services named and the ones they depend on.
        var taken = plan.Services.Where(service => service.Enabled).Select(service => service.Name).ToList();
        if (only.Except(taken, StringComparer.Ordinal).ToList() is { Count: > 0 } strangers)
        {
            throw new CommandFailed($"Cannot attach to services this up does not take: {string.Join(", ", strangers)}. The ones it takes: {string.Join(", ", taken)}.");
        }

        var shown = only.Count > 0 ? only : withNeeded || arguments.Services.Count == 0 ? taken : arguments.Services;
        return shown.Except(without, StringComparer.Ordinal).ToList() is { Count: > 0 } some ? some : null;
    }
}
