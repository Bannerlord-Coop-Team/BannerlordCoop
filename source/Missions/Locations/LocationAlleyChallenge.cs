using Common.Logging;
using Missions.Messages;
using SandBox;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.MountAndBlade;

namespace Missions.Locations;

/// <summary>Waits for all the thugs in one alley before vanilla collects the two sides.</summary>
internal sealed class LocationAlleyChallenge
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationAlleyChallenge>();
    private readonly ILocationSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly ILocationAgentBindingMap bindings;
    private Alley waitingAlley;
    private float deadline;

    public bool Waiting => waitingAlley != null;
    public bool CollectingAlley { get; private set; }
    public Action OpeningHit { get; private set; }

    public LocationAlleyChallenge(ILocationSession session, INetworkAgentRegistry registry, ILocationAgentBindingMap bindings)
    {
        this.session = session;
        this.registry = registry;
        this.bindings = bindings;
    }

    public void Begin(Alley alley, Action openingHit, LocationFightMember[] members, Func<Guid, bool> isDead)
    {
        if (alley == null || !session.HasInstance) return;
        waitingAlley = alley;
        OpeningHit = openingHit;
        deadline = Mission.Current.CurrentTime + 10f;
        Tick(false, members, isDead);
    }

    public void Tick(bool fighting, LocationFightMember[] members, Func<Guid, bool> isDead)
    {
        if (!Waiting) return;
        if (Mission.Current.CurrentTime >= deadline)
        {
            Logger.Warning("[LocationFight] Timed out waiting for alley members in {InstanceId}", session.InstanceId);
            waitingAlley = null;
            OpeningHit = null;
            return;
        }
        if (fighting) return;
        // The roster and spawn batches arrive independently. Retry an incomplete group next tick.
        if (Agent.Main == null || !Agent.Main.IsActive()) return;
        var present = new HashSet<Guid>();
        string alleyId = null;
        foreach (var agent in Mission.Current.Agents)
        {
            if (!agent.IsHuman || !agent.IsActive() ||
                agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.MemberOfAlley != waitingAlley) continue;
            if (!registry.TryGetAgentInfo(agent, out var info) || !bindings.TryGet(info.AgentId, out var binding)) return;
            var id = binding.RosterEntry?.AlleyId;
            if (id == null || (alleyId != null && alleyId != id)) return;
            alleyId = id;
            present.Add(info.AgentId);
        }
        if (alleyId == null || !LocationFightHistory.HasWholeAlley(members, alleyId, present, isDead)) return;

        var alley = waitingAlley;
        waitingAlley = null;
        CollectingAlley = true;
        try
        {
            Mission.Current.GetMissionBehavior<MissionAlleyHandler>().StartCommonAreaBattle(alley);
        }
        finally
        {
            CollectingAlley = false;
            OpeningHit = null;
        }
    }
}
