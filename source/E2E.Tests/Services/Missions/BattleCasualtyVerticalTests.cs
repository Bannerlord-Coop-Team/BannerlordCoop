using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Phase D: the "back up to the server" end of the battle vertical. A battle casualty reported by an owner
/// (<c>NetworkRequestBattleCasualty</c>) must be applied to the SERVER's authoritative map-event roster — the
/// point where the mission-side outcome syncs back to the campaign. Exercises the real server pipeline
/// (<c>BattleCasualtyHandler</c> resolving the troop character through <c>IObjectManager</c> →
/// <c>MapEventParty.OnTroopKilled</c>), including the character-keyed matching that fixed the descriptor-churn
/// KeyNotFound crash. The casualty is addressed purely by coop object id — never a raw StringId.
/// </summary>
public class BattleCasualtyVerticalTests : MissionTestEnvironment
{
    public BattleCasualtyVerticalTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ReportedBattleCasualty_ReducesServerMapEventRoster()
    {
        var (mapEventId, _) = SetupCoopBattle("attacker", "defender");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            var (party, partyId, troop, troopId) = AddTwoDefenderTroops(mapEvent);

            int casualtiesBefore = mapEvent.DefenderSide.TroopCasualties;

            int applied = 0;
            var broker = Server.Resolve<IMessageBroker>();
            broker.Subscribe<OnTroopKilledAttempted>(_ => applied++);

            // An owner reports one of them as a (non-wounded) casualty, addressed by the character's object id.
            broker.Publish(this, new NetworkRequestBattleCasualty(partyId, troopId, wounded: false));

            Assert.True(applied > 0, "BattleCasualtyHandler did not apply the casualty on the server");
            Assert.Equal(1, CountLive(party.Troops, troop)); // one killed in the authoritative roster
            Assert.Equal(casualtiesBefore + 1, mapEvent.DefenderSide.TroopCasualties);
        });
    }

    [Fact]
    public void ReportedKill_InPracticeBattle_IsAppliedAsWound()
    {
        var (mapEventId, _) = SetupCoopBattle("attacker", "defender");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Server.Resolve<IPracticeBattleRegistry>().Mark(mapEvent);
            var (party, partyId, troop, troopId) = AddTwoDefenderTroops(mapEvent);
            int casualtiesBefore = mapEvent.DefenderSide.TroopCasualties;

            int killed = 0;
            int wounded = 0;
            var broker = Server.Resolve<IMessageBroker>();
            // The broker holds subscriptions weakly, so these references keep them alive until they are removed.
            Action<MessagePayload<OnTroopKilledAttempted>> countKill = _ => killed++;
            Action<MessagePayload<OnTroopWoundedAttempted>> countWound = _ => wounded++;
            broker.Subscribe(countKill);
            broker.Subscribe(countWound);
            try
            {
                // The owner's model reported a death, but a practice battle never kills.
                broker.Publish(this, new NetworkRequestBattleCasualty(partyId, troopId, wounded: false));
            }
            finally
            {
                broker.Unsubscribe(countKill);
                broker.Unsubscribe(countWound);
            }

            Assert.Equal(0, killed);
            Assert.Equal(1, wounded);
            Assert.Single(party.Troops, e => e.Troop == troop && IsWounded(e));
            Assert.Single(party.Troops, e => e.Troop == troop && !IsWounded(e) && !e.IsKilled);
            var rosterEntry = party.Party.MemberRoster.GetTroopRoster().Single(e => e.Character == troop);
            Assert.Equal(2, rosterEntry.Number);
            Assert.Equal(1, rosterEntry.WoundedNumber);
            Assert.Equal(casualtiesBefore + 1, mapEvent.DefenderSide.TroopCasualties);
        });
    }

    [Fact]
    public void ClientArmyJoinReplay_SendsNoRostersToServer()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("attacker", "defender");

        string joinerId = null!;
        string armyId = null!;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyIds[0], out var leader));
            var army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leader, Army.ArmyTypes.Raider);
            Assert.True(Server.ObjectManager.TryGetId(army, out armyId));
            var joiner = GameObjectCreator.CreateInitializedObject<MobileParty>();
            Assert.True(Server.ObjectManager.TryGetId(joiner, out joinerId));
        }, MapEventDisabledMethods);
        RegisterAsPlayerParty("joiner", CreateRegisteredObject<Hero>(), joinerId);

        foreach (var instance in Clients) instance.NetworkSentMessages.Clear();

        // A player joining an army from the encounter menu. Every client replays the merge (ArmyHandler) under
        // AllowedThread, which attaches the party to the battling leader and runs the native AddPartyInternal there.
        Server.SimulateMessage(Clients.First().NetPeer, new NetworkAddMobilePartyInArmy(armyId, joinerId, true));

        foreach (var instance in Clients)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(joinerId, out var joiner));
                Assert.Same(mapEvent.AttackerSide, joiner.Party.MapEventSide);
            });
            Assert.Empty(instance.NetworkSentMessages.GetMessages<NetworkUpdateMapEventParty>());
            Assert.Empty(instance.NetworkSentMessages.GetMessages<NetworkAddInvolvedParties>());
        }
    }

    // Two of one registered troop in the defender's party, the coop identity an owner's casualty is keyed on. The
    // flattened battle roster is built the way the engine does, since a casualty changes the member roster too.
    private (MapEventParty Party, string PartyId, CharacterObject Troop, string TroopId) AddTwoDefenderTroops(MapEvent mapEvent)
    {
        var party = mapEvent.DefenderSide.Parties[0];
        Assert.True(Server.ObjectManager.TryGetId(party, out var partyId));
        var troop = Server.CreateRegisteredObject<CharacterObject>("e2e_troop");
        Assert.True(Server.ObjectManager.TryGetId(troop, out var troopId));

        party.Party.MemberRoster.AddToCounts(troop, 2);
        party.Update();
        Assert.Equal(2, CountLive(party.Troops, troop));
        return (party, partyId, troop, troopId);
    }

    private static bool IsWounded(FlattenedTroopRosterElement element)
        => element.State == RosterTroopState.Wounded || element.State == RosterTroopState.WoundedInThisBattle;

    private static int CountLive(FlattenedTroopRoster roster, CharacterObject troop)
    {
        int n = 0;
        foreach (var element in roster)
            if (!element.IsKilled && element.Troop == troop) n++;
        return n;
    }
}
