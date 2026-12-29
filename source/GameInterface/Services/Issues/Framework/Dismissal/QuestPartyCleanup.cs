using Common;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages.Leave;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>
/// On the server call Track after spawning a temporary party and its optional temporary hero.
/// Clear the quest references and call RemoveWhenFree on dismissal or completion, after ending any staged battle.
/// </summary>
internal sealed class QuestPartyCleanup : IHandler
{
    private readonly IMessageBroker broker;
    private readonly HashSet<MobileParty> tracked = new();
    private readonly HashSet<MobileParty> pending = new();
    private readonly HashSet<Hero> trackedHeroes = new();
    private readonly HashSet<Hero> pendingHeroes = new();

    public QuestPartyCleanup(IMessageBroker broker)
    {
        this.broker = broker;
        broker.Subscribe<LoadedMapEventsCleaned>(Loaded);
        broker.Subscribe<MapEventFinalized>(Finalized);
    }

    public void Dispose()
    {
        broker.Unsubscribe<LoadedMapEventsCleaned>(Loaded);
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
            if (pending.Add(party)) RemoveParty(party);
        }
        if (temporaryHero != null)
        {
            trackedHeroes.Remove(temporaryHero);
            if (pendingHeroes.Add(temporaryHero)) RemoveHero(temporaryHero);
        }
    }

    // Active quests are dismissed on restart, even when quest patches are disabled. Save their parties
    // together with those still fighting for an already dismissed quest, independently of the issue.
    internal void SyncData(IDataStore store)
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

    private void Loaded(MessagePayload<LoadedMapEventsCleaned> payload) => Drain();

    private void Finalized(MessagePayload<MapEventFinalized> payload)
    {
        // The party that triggered finalization can still be in its MapEventSide setter.
        if (pending.Count + pendingHeroes.Count > 0) GameThread.EnqueueSafe(Drain);
    }

    private void Drain()
    {
        foreach (var party in pending.ToArray()) RemoveParty(party);
        foreach (var hero in pendingHeroes.ToArray()) RemoveHero(hero);
    }

    private void RemoveParty(MobileParty party)
    {
        if (party.IsActive && party.MapEvent != null) return;
        if (!pending.Remove(party) || !party.IsActive) return;

        // Vanilla's party removal skips the player character.
        foreach (var troop in party.PrisonRoster.GetTroopRoster().ToList())
        {
            var hero = troop.Character.HeroObject;
            if (hero?.PartyBelongedToAsPrisoner == party.Party) EndCaptivityAction.ApplyByPeace(hero);
        }
        DestroyPartyAction.Apply(null, party);
    }

    private void RemoveHero(Hero hero)
    {
        if (hero.IsAlive && (hero.PartyBelongedTo?.MapEvent != null || hero.PartyBelongedToAsPrisoner?.MapEvent != null)) return;
        if (pendingHeroes.Remove(hero) && hero.IsAlive) KillCharacterAction.ApplyByRemove(hero);
    }
}
