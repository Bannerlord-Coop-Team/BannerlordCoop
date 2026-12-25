using Missions.Agents.Extensions;
using TaleWorlds.MountAndBlade;

namespace Missions.Naval;

/// <summary>
/// [Game thread] PuppetDeathPatch enforces death ownership. The ram transpiler calls this helper
/// so checklist 21 can count the puppets spared by a ram impact in DEBUG builds.
/// </summary>
internal static class NavalRamKills
{
    /// <summary>Vanilla's ram kill blow, except on another owner's puppet, which that owner kills from its own view of the impact.</summary>
    internal static void DieUnlessPuppet(Agent agent, Blow blow, Agent.KillInfo killInfo)
    {
        if (NavalMissionTracker.IsActiveHere() && agent.IsPuppet())
        {
#if DEBUG
            NavalContactProbe.CountSparedRamPuppet(agent);
#endif
            return;
        }

        agent.Die(blow, killInfo);
    }
}
