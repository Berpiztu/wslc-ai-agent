using WslcAgent.Server.Backups;
using WslcAgent.Server.Containers;

namespace WslcAgent.Server.Updates;

/// <summary>
/// The agent's work that stopping it would cut short: file transfers waiting
/// or travelling, and backups and restores running. An update of the agent and
/// a restart of it both wait until there is none.
/// </summary>
public sealed class AgentWork(ContainerTransfers transfers, IEnumerable<BackupService> backups)
{
    public int InFlight => transfers.InFlight + backups.Sum(kind => kind.InFlight);
}
