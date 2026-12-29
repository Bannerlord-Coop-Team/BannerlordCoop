using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using System;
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
    // A henchman can survive the party that spawned with him.
    private readonly HashSet<Hero> trackedHeroes = new();
    private readonly HashSet<Hero> pendingHeroes = new();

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
        trackedHeroes.Clear();
        pendingHeroes.Clear();
    }

    public void Track(MobileParty party, Hero temporaryHero = null)
    {
        if (party != null) tracked.Add(party);
        if (temporaryHero != null) trackedHeroes.Add(temporaryHero);
    }

    public void RemoveWhenFree(MobileParty party, Hero temporaryHero = null)
    {
        if (party != null)
        {
            tracked.Remove(party);
            if (pending.Add(party)) GameThread.RunSafe(() => RemoveParty(party));
        }
        if (temporaryHero != null)
        {
            trackedHeroes.Remove(temporaryHero);
            if (pendingHeroes.Add(temporaryHero)) GameThread.RunSafe(() => RemoveHero(temporaryHero));
        }
    }

    // Active quests are dismissed on restart, even when quest patches are disabled. Save their parties
    // and heroes together with those still fighting for an already dismissed quest.
    public void SyncData(IDataStore store)
    {
        Sync(store, "coop_quest_cleanup_parties", tracked, pending, party => party.IsActive);
        Sync(store, "coop_quest_cleanup_heroes", trackedHeroes, pendingHeroes, hero => hero.IsAlive);
    }

    private static void Sync<T>(IDataStore store, string key, HashSet<T> tracked, HashSet<T> pending,
        Func<T, bool> alive) where T : class
    {
        List<T> saved = null;
        if (store.IsSaving)
        {
            tracked.RemoveWhere(item => !alive(item));
            saved = tracked.Union(pending).Where(alive).ToList();
        }
        store.SyncData(key, ref saved);
        if (!store.IsLoading) return;

        tracked.Clear();
        pending.Clear();
        if (saved != null) pending.UnionWith(saved.Where(item => item != null));
    }

    public void RemoveLoadedParties() => Drain();

    private void Finalized(MessagePayload<MapEventFinalized> payload)
    {
        // The party that triggered finalization can still be in its MapEventSide setter.
        if (pending.Count > 0 || pendingHeroes.Count > 0) GameThread.EnqueueSafe(Drain);
    }

    private void Drain()
    {
        foreach (var party in pending.ToArray())
            GameThread.RunSafe(() => RemoveParty(party));
        foreach (var hero in pendingHeroes.ToArray())
            GameThread.RunSafe(() => RemoveHero(hero));
    }

    private void RemoveHero(Hero hero)
    {
        if (hero.IsAlive)
        {
            if (hero.PartyBelongedTo?.MapEvent != null || hero.PartyBelongedToAsPrisoner?.MapEvent != null) return;
            KillCharacterAction.ApplyByRemove(hero);
        }
        if (hero.IsDead) pendingHeroes.Remove(hero);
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
