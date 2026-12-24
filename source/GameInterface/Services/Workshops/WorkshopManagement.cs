using Common;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops.Messages;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;

namespace GameInterface.Services.Workshops;

public interface IWorkshopManagement
{
    bool CanBuy(Hero actor);
    bool CanManage(Hero actor, Workshop workshop);
    bool CanUseWarehouse(Hero actor, Settlement settlement, out Hero owner);
    void AssignPurchased(Hero actor, Workshop workshop);
}

internal interface IWorkshopStewardship
{
    bool HasRole(Hero member);
    bool IsAssigned(Hero member, Workshop workshop);
    void RequestRole(Hero member, bool grant);
    void RequestAssignment(Hero member, Workshop workshop, bool assign);
}

internal sealed class WorkshopManagement : IWorkshopManagement, IWorkshopStewardship
{
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IMessageBroker messageBroker;
    private Dictionary<string, string> stewardClans = new();
    private Dictionary<string, WorkshopStewardAssignment> assignments = new();

    public WorkshopManagement(IObjectManager objectManager, INetwork network, IMessageBroker messageBroker)
    {
        this.objectManager = objectManager;
        this.network = network;
        this.messageBroker = messageBroker;
    }

    public bool CanBuy(Hero actor) => actor?.Clan?.Leader is Hero leader && (actor == leader || HasRole(actor));

    public bool HasRole(Hero member) => member?.Clan is Clan clan && member.IsAlive && member != clan.Leader &&
        stewardClans.TryGetValue(member.StringId, out var clanId) && clanId == clan.StringId;

    public bool CanManage(Hero actor, Workshop workshop)
    {
        if (actor == null || workshop?.Owner is not Hero owner) return false;
        return actor == owner || (actor.Clan != null && actor.Clan == owner.Clan && actor == actor.Clan.Leader) ||
            IsAssigned(actor, workshop);
    }

    public bool IsAssigned(Hero member, Workshop workshop) =>
        workshop?.Owner is Hero owner && owner == member?.Clan?.Leader && HasRole(member) &&
        objectManager.TryGetId(workshop, out var workshopId) &&
        assignments.TryGetValue(workshopId, out var assignment) && assignment.OwnerId == owner.StringId &&
        assignment.MemberId == member.StringId;

    public bool CanUseWarehouse(Hero actor, Settlement settlement, out Hero owner)
    {
        owner = null;
        if (actor == null || settlement?.Town == null) return false;

        foreach (var workshop in actor.OwnedWorkshops)
        {
            if (workshop.Settlement != settlement || workshop.Owner != actor) continue;
            owner = actor;
            return true;
        }

        if (actor.Clan?.Leader is not Hero leader || !HasRole(actor)) return false;
        foreach (var workshop in leader.OwnedWorkshops)
        {
            if (workshop.Settlement != settlement || !IsAssigned(actor, workshop)) continue;
            owner = leader;
            return true;
        }

        return false;
    }

    public void AssignPurchased(Hero actor, Workshop workshop)
    {
        if (ModInformation.IsClient) return;
        var leader = actor?.Clan?.Leader;
        if (leader != null) SetAssignment(leader, actor, workshop, assign: true);
    }

    public void RequestRole(Hero member, bool grant)
    {
        if (objectManager.TryGetIdWithLogging(member, out var memberId))
            network.SendAll(new RequestWorkshopStewardRole(memberId, grant));
    }

    public void RequestAssignment(Hero member, Workshop workshop, bool assign)
    {
        if (objectManager.TryGetIdWithLogging(member, out var memberId) &&
            objectManager.TryGetIdWithLogging(workshop, out var workshopId))
            network.SendAll(new RequestWorkshopStewardAssignment(memberId, workshopId, assign));
    }

    internal void SetRole(Hero leader, Hero member, bool grant)
    {
        if (!CanAppoint(leader, member)) return;
        if (grant)
        {
            if (HasRole(member)) return;
            stewardClans[member.StringId] = leader.Clan.StringId;
        }
        else if (!RemoveRole(member.StringId)) return;

        PublishChange(leader.Clan);
    }

    internal void SetAssignment(Hero leader, Hero member, Workshop workshop, bool assign)
    {
        if (!CanAppoint(leader, member) || !HasRole(member) || workshop?.Owner != leader ||
            !objectManager.TryGetIdWithLogging(workshop, out var workshopId)) return;

        bool assigned = assignments.TryGetValue(workshopId, out var current) &&
            current.OwnerId == leader.StringId && current.MemberId == member.StringId;
        if (assign == assigned) return;

        if (assign)
            assignments[workshopId] = new WorkshopStewardAssignment(leader.StringId, member.StringId);
        else
            assignments.Remove(workshopId);

        PublishChange(leader.Clan);
    }

    internal void OnOwnerChanged(Workshop workshop, Hero oldOwner)
    {
        if (oldOwner == null || oldOwner == workshop.Owner || !objectManager.TryGetId(workshop, out var workshopId) ||
            !assignments.TryGetValue(workshopId, out var assignment) || assignment.OwnerId != oldOwner.StringId) return;

        assignments.Remove(workshopId);
        PublishChange(oldOwner.Clan);
    }

    internal void RemoveDepartedStewards(Clan clan)
    {
        if (stewardClans.Count == 0) return;
        var departed = stewardClans.Where(entry => entry.Value == clan.StringId &&
            !clan.Heroes.Any(hero => hero.StringId == entry.Key && hero.IsAlive && hero != clan.Leader))
            .Select(entry => entry.Key).ToArray();
        if (departed.Length == 0) return;
        foreach (var memberId in departed) RemoveRole(memberId);
        PublishChange(clan);
    }

    internal NetworkWorkshopStewardshipSnapshot CreateSnapshot() => new(new(stewardClans), new(assignments));

    internal void ApplySnapshot(NetworkWorkshopStewardshipSnapshot snapshot)
    {
        stewardClans = snapshot.StewardClans ?? new();
        assignments = snapshot.Assignments ?? new();
    }

    internal void SyncData(IDataStore dataStore)
    {
        Dictionary<string, string> savedAssignments = null;
        if (dataStore.IsSaving)
        {
            savedAssignments = new Dictionary<string, string>(assignments.Count);
            foreach (var entry in assignments)
                savedAssignments[entry.Key] = entry.Value.OwnerId + "|" + entry.Value.MemberId;
        }

        dataStore.SyncData("coop_workshop_steward_clans", ref stewardClans);
        dataStore.SyncData("coop_workshop_steward_assignments", ref savedAssignments);
        if (!dataStore.IsLoading) return;

        stewardClans ??= new();
        assignments.Clear();
        if (savedAssignments == null) return;
        foreach (var entry in savedAssignments)
        {
            int separator = entry.Value.IndexOf('|');
            if (separator <= 0 || separator == entry.Value.Length - 1) continue;
            assignments[entry.Key] = new WorkshopStewardAssignment(
                entry.Value.Substring(0, separator), entry.Value.Substring(separator + 1));
        }
    }

    private static bool CanAppoint(Hero leader, Hero member) => leader?.Clan is Clan clan && clan.Leader == leader &&
        member != null && member != leader && member.Clan == clan && member.IsAlive && member.IsPlayerHero();

    private bool RemoveRole(string memberId)
    {
        if (!stewardClans.Remove(memberId)) return false;
        foreach (var workshopId in assignments.Where(entry => entry.Value.MemberId == memberId).Select(entry => entry.Key).ToArray())
            assignments.Remove(workshopId);
        return true;
    }

    private void PublishChange(Clan clan)
    {
        network.SendAll(CreateSnapshot());
        if (clan != null)
            messageBroker.Publish(this, new ClanManagementChanged(clan, ClanManagementRefresh.Income));
    }
}
