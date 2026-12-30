using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.PartyBases.Extensions;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.SiegeEvents;

/// <summary>Server game thread. The opening deployment lasts until the mission empties, across host changes.</summary>
public interface ISiegeDeploymentRoster : IGameAbstraction
{
    void RecordStart(string id, MapEvent battle, IEnumerable<(string Controller, MapEventParty Member)> participants);
    bool WasInvited(string id, MapEventParty member);
    void Depart(string id, string controller);
    bool DeploysOutside(string id, PartyBase party);
    void Forget(string id);
}

internal sealed class SiegeDeploymentRoster : ISiegeDeploymentRoster
{
    private readonly Dictionary<string, Dictionary<string, MapEventParty>> invited = new();
    private readonly Dictionary<string, HashSet<PartyBase>> native = new();

    public void RecordStart(string id, MapEvent battle, IEnumerable<(string Controller, MapEventParty Member)> participants)
    {
        var opening = participants.ToDictionary(p => p.Controller, p => p.Member);
        invited[id] = opening;
        if (battle.IsClosedToNewParties())
        {
            native.Remove(id);
            return;
        }

        var parties = new HashSet<PartyBase>();
        native[id] = parties;
        foreach (var entry in battle.AttackerSide.Parties)
            parties.Add(entry.Party);
        foreach (var entry in battle.DefenderSide.Parties)
        {
            var mobile = entry.Party.MobileParty;
            if (mobile == null || mobile.IsGarrison || mobile.IsMilitia ||
                (mobile.CurrentSettlement != null && mobile.CurrentSettlement == battle.MapEventSettlement))
                parties.Add(entry.Party);
        }
        // A player still on the campaign side but offline at the start will join late.
        parties.RemoveWhere(party => party.IsPlayerParty() && !opening.ContainsValue(battle.FindMapEventParty(party)));
    }

    public bool WasInvited(string id, MapEventParty member) =>
        invited.TryGetValue(id, out var opening) && opening.ContainsValue(member);

    public void Depart(string id, string controller)
    {
        if (!invited.TryGetValue(id, out var opening) || !opening.TryGetValue(controller, out var member)) return;
        opening.Remove(controller);
        // A later start is broadcast to everyone, even when another player requested it.
        if (native.TryGetValue(id, out var parties)) parties.Remove(member.Party);
    }

    public bool DeploysOutside(string id, PartyBase party)
    {
        if (!native.TryGetValue(id, out var parties)) return false;
        if (!parties.Contains(party)) return true;
        return party.MobileParty?.AttachedTo is { } leader && !parties.Contains(leader.Party);
    }

    public void Forget(string id)
    {
        invited.Remove(id);
        native.Remove(id);
    }
}
