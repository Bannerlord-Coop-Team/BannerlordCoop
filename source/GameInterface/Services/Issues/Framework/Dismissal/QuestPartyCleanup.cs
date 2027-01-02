using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <inheritdoc cref="IQuestPartyCleanup"/>
internal sealed class QuestPartyCleanup : IQuestPartyCleanup, IHandler
{
    private readonly IMessageBroker broker;
    private readonly HashSet<MobileParty> tracked = new();
    private readonly HashSet<MobileParty> pending = new();

    public QuestPartyCleanup(IMessageBroker broker)
    {
        this.broker = broker;
        broker.Subscribe<MapEventFinalized>(Finalized);
    }

    public void Dispose()
    {
        broker.Unsubscribe<MapEventFinalized>(Finalized);
        tracked.Clear();
        pending.Clear();
    }

    public void Track(MobileParty party)
    {
        if (party != null) tracked.Add(party);
    }

    public void RemoveWhenFree(MobileParty party)
    {
        if (party == null) return;
        tracked.Remove(party);
        if (pending.Add(party)) GameThread.RunSafe(() => RemoveParty(party));
    }

    // Active quests are dismissed on restart, even when quest patches are disabled. Save their parties
    // together with those still fighting for an already dismissed quest, independently of the issue.
    public void SyncData(IDataStore store)
    {
        List<MobileParty> saved = null;
        if (store.IsSaving)
        {
            tracked.RemoveWhere(party => !party.IsActive);
            saved = tracked.Union(pending).Where(party => party.IsActive).ToList();
        }
        store.SyncData("coop_quest_cleanup_parties", ref saved);
        if (!store.IsLoading) return;

        tracked.Clear();
        pending.Clear();
        if (saved != null) pending.UnionWith(saved.Where(party => party != null));
    }

    public void RemoveLoadedParties() => Drain();

    private void Finalized(MessagePayload<MapEventFinalized> payload)
    {
        // The party that triggered finalization can still be in its MapEventSide setter.
        if (pending.Count > 0) GameThread.EnqueueSafe(Drain);
    }

    private void Drain()
    {
        foreach (var party in pending.ToArray())
            GameThread.RunSafe(() => RemoveParty(party));
    }

    private void RemoveParty(MobileParty party)
    {
        if (!party.IsActive)
        {
            pending.Remove(party);
            return;
        }

        var battle = party.MapEvent;
        if (battle.IsStagedAiBattle()) battle.FinalizeEvent();

        var isFighting = party.MapEvent != null;
        if (isFighting) return;

        // Vanilla's party removal skips the player character.
        foreach (var troop in party.PrisonRoster.GetTroopRoster().ToList())
        {
            var hero = troop.Character.HeroObject;
            if (hero?.PartyBelongedToAsPrisoner == party.Party) EndCaptivityAction.ApplyByPeace(hero);
        }
        DestroyPartyAction.Apply(null, party);
        pending.Remove(party);
    }
}
