using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.PartyBases.Extensions;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.SiegeEvents;

/// <summary>Server only. The opening deployment lasts until the mission empties, across host changes.</summary>
public interface ISiegeDeploymentRoster : IGameAbstraction
{
    void RecordStart(string id, MapEvent battle, IEnumerable<(string Controller, MapEventParty Member)> participants);
    void Enter(string id, string controller);
    bool WasInvited(string id, string controller, MapEventParty member, out bool entered);
    bool IsKeepOpen(string id);
    /// <summary>Moves an invited party outside if it missed the opening and someone else has entered.</summary>
    void RecordStartSent(string id, string controller);
    /// <summary>After the keep opens, a player who has yet to enter it is still leaving the walls.</summary>
    bool IsWallsDeparture(string id, string controller);
    /// <summary>Removes the invitation so the party deploys outside if it rejoins the walls battle.</summary>
    void Depart(string id, string controller);
    bool DeploysOutside(string id, PartyBase party);
    void Forget(string id);
}

internal sealed class SiegeDeploymentRoster : ISiegeDeploymentRoster
{
    private sealed class Opening
    {
        public Dictionary<string, MapEventParty> Invited;
        public readonly HashSet<string> Entered = new();
        public HashSet<PartyBase> OpeningParties;
        public bool IsKeep;
    }

    // Membership events arrive on the network thread while the game thread records starts and builds reserves.
    private readonly object gate = new();
    private readonly Dictionary<string, Opening> openings = new();

    public void RecordStart(string id, MapEvent battle, IEnumerable<(string Controller, MapEventParty Member)> participants)
    {
        lock (gate)
        {
            var opening = new Opening
            {
                Invited = participants.ToDictionary(p => p.Controller, p => p.Member),
                IsKeep = battle.IsSiegeKeepStage()
            };
            openings[id] = opening;

            // Neither a keep nor an ambush has exterior ground for new parties.
            if (battle.IsClosedToNewParties()) return;

            var openingParties = new HashSet<PartyBase>();
            opening.OpeningParties = openingParties;
            foreach (var entry in battle.AttackerSide.Parties)
                openingParties.Add(entry.Party);
            foreach (var entry in battle.DefenderSide.Parties)
            {
                var mobile = entry.Party.MobileParty;
                bool startsInside = mobile == null || mobile.IsGarrison || mobile.IsMilitia ||
                    (mobile.CurrentSettlement != null && mobile.CurrentSettlement == battle.MapEventSettlement);
                if (startsInside) openingParties.Add(entry.Party);
            }
            // A player still on the campaign side but offline at the start will join late.
            openingParties.RemoveWhere(party => party.IsPlayerParty() && !opening.Invited.ContainsValue(battle.FindMapEventParty(party)));
        }
    }

    public void Enter(string id, string controller)
    {
        lock (gate)
        {
            if (openings.TryGetValue(id, out var opening)) opening.Entered.Add(controller);
        }
    }

    public bool WasInvited(string id, string controller, MapEventParty member, out bool entered)
    {
        lock (gate)
        {
            entered = false;
            if (!openings.TryGetValue(id, out var opening) ||
                !opening.Invited.TryGetValue(controller, out var invited) || invited != member) return false;

            entered = opening.Entered.Contains(controller);
            return true;
        }
    }

    public bool IsKeepOpen(string id)
    {
        lock (gate)
            return openings.TryGetValue(id, out var opening) && opening.IsKeep;
    }

    public void RecordStartSent(string id, string controller)
    {
        lock (gate)
        {
            // Overlapping opening clicks keep their positions. Once someone has entered, even a
            // broadcast triggered by another player must put a missed walls entrant outside.
            if (openings.TryGetValue(id, out var opening) && opening.Entered.Count > 0 &&
                !opening.Entered.Contains(controller) && opening.Invited.TryGetValue(controller, out var member))
                opening.OpeningParties?.Remove(member.Party);
        }
    }

    public bool IsWallsDeparture(string id, string controller)
    {
        lock (gate)
            return openings.TryGetValue(id, out var opening) && opening.IsKeep && !opening.Entered.Contains(controller);
    }

    public void Depart(string id, string controller)
    {
        lock (gate)
        {
            if (!openings.TryGetValue(id, out var opening) || !opening.Invited.TryGetValue(controller, out var member)) return;
            opening.Invited.Remove(controller);
            // A later start is broadcast to everyone, even when another player requested it.
            opening.OpeningParties?.Remove(member.Party);
        }
    }

    public bool DeploysOutside(string id, PartyBase party)
    {
        lock (gate)
        {
            if (!openings.TryGetValue(id, out var opening) || opening.OpeningParties == null) return false;
            if (!opening.OpeningParties.Contains(party)) return true;
            return party.MobileParty?.AttachedTo is { } leader && !opening.OpeningParties.Contains(leader.Party);
        }
    }

    public void Forget(string id)
    {
        lock (gate) openings.Remove(id);
    }
}
