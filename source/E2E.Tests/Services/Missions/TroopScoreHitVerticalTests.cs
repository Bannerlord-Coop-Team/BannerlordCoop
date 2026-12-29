using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// The score-hit end of the battle vertical, for both battle shapes:
/// <list type="bullet">
/// <item>Live (player) battle — the client controlling the troop that was HIT applies the blow, so its
/// <c>CoopAgentOrigin.OnScoreHit</c> is the single reporter; the report travels to the server
/// (<c>NetworkTroopScoreHit</c>) and the accounted <c>ContributionToBattle</c> comes back through the
/// <c>_contributionToBattle</c> autosync. The reporting client applies nothing locally.</item>
/// <item>Simulation — the server runs <c>MapEventParty.OnTroopScoreHit</c> natively (the prefix passes the
/// server through) and the autosync broadcasts the result; clients never report.</item>
/// </list>
/// </summary>
public class TroopScoreHitVerticalTests : MissionTestEnvironment
{
    private const int ScoreHitXp = 40;

    public TroopScoreHitVerticalTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ReportedTroopScoreHit_AfterAttackerKilled_UpdatesContributionEverywhere()
    {
        var (partyId, troopSeed, victimId) = SetupScoredBattleOnServer();

        int serverContribution = 0;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));
            var attacker = Server.GetRegisteredObject<CharacterObject>("e2e_attacker");
            Assert.True(Server.ObjectManager.TryGetId(attacker, out string attackerId));
            var captain = Server.CreateRegisteredObject<CharacterObject>("e2e_captain");
            Assert.True(Server.ObjectManager.TryGetId(captain, out string captainId));

            // A casualty report from another client can arrive before this projectile's delayed hit.
            party.Troops.OnTroopKilled(new UniqueTroopDescriptor(troopSeed));
            Assert.Contains(party.Troops, element =>
                element.Descriptor.UniqueSeed == troopSeed && element.IsKilled);

            int before = party.ContributionToBattle;

            // The blow-applying client reports the hit; the server accounts it.
            Server.Resolve<IMessageBroker>().Publish(this,
                new NetworkTroopScoreHit(partyId, attackerId, victimId, damage: 30, isFatal: true, isSimulatedHit: false, attackerWeapon: null, captainId: captainId));

            Assert.True(party.ContributionToBattle > before,
                $"Server contribution did not increase (before={before}, after={party.ContributionToBattle})");
            serverContribution = party.ContributionToBattle;

            // The fallback descriptor for a killed attacker still hands the captain to the xp model.
            var xpModel = Assert.IsType<FixedCombatXpModel>(Campaign.Current.Models.CombatXpModel);
            Assert.Same(captain, xpModel.LastCaptain);

            // The non-hero attacker banked the hit's xp in the authoritative roster.
            foreach (var element in party.Troops)
            {
                if (element.Troop != attacker) continue;
                Assert.True(element.XpGained > 0, "Attacker troop gained no xp from the scored hit");
            }
        });

        AssertClientsConvergedOn(partyId, serverContribution);
    }

    [Fact]
    public void LiveBattleScoreHit_WhenAnotherSoldierOfTheSameTypeDies_OnlyTheSurvivorKeepsXp()
    {
        var (partyId, firstSeed, _) = SetupScoredBattleOnServer(attackerCount: 2);
        int secondSeed = 0;
        int contributionBefore = 0;
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MapEventParty>(partyId);
            var attacker = Server.GetRegisteredObject<CharacterObject>("e2e_attacker");
            contributionBefore = party.ContributionToBattle;
            secondSeed = party.Troops.Single(element =>
                element.Troop == attacker && element.Descriptor.UniqueSeed != firstSeed).Descriptor.UniqueSeed;
        });

        var reporter = Clients.First();
        reporter.Call(() =>
        {
            var party = reporter.GetRegisteredObject<MapEventParty>(partyId);
            var attacker = reporter.CreateRegisteredObject<CharacterObject>("e2e_attacker");
            attacker.Culture = ObjectHelper.SkipConstructor<CultureObject>();
            var victim = reporter.CreateRegisteredObject<CharacterObject>("e2e_victim");

            IAgentOriginBase first = new CoopAgentOrigin(attacker, party.Party, 0, null, new UniqueTroopDescriptor(firstSeed));
            IAgentOriginBase second = new CoopAgentOrigin(attacker, party.Party, 0, null, new UniqueTroopDescriptor(secondSeed));
            first.OnScoreHit(victim, null, 30, false, false, null);
            second.OnScoreHit(victim, null, 30, false, false, null);
            reporter.Resolve<INetwork>().SendAll(new NetworkRequestBattleCasualty(
                partyId, "e2e_attacker", wounded: false, troopSeed: secondSeed));

            // The second soldier's last arrow lands after he dies.
            second.OnScoreHit(victim, null, 30, false, false, null);
        });

        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MapEventParty>(partyId);
            Assert.Equal(3 * ScoreHitXp, party.ContributionToBattle - contributionBefore);
            Assert.True(party.Troops[new UniqueTroopDescriptor(secondSeed)].IsKilled);
            Assert.Equal(ScoreHitXp, party.Troops[new UniqueTroopDescriptor(firstSeed)].XpGained);
        });
    }

    [Fact]
    public void LiveBattleScoreHit_AfterServerRosterReflatten_AppliesOnceWithCurrentDescriptorAndConverges()
    {
        var (partyId, troopSeed, _) = SetupScoredBattleOnServer();
        int contributionBefore = 0;
        int xpBefore = 0;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));

            // Battle setup can re-flatten after the reserve descriptor was handed to the spawning client.
            party.Update();
            Assert.DoesNotContain(party.Troops, element => element.Descriptor.UniqueSeed == troopSeed);
        });

        var reporter = Clients.First();

        // The reporter is the client controlling the troop that was hit: it holds the attacker as a puppet
        // whose CoopAgentOrigin carries the server-minted descriptor. Give it local identities to report with.
        reporter.Call(() =>
        {
            var attacker = reporter.CreateRegisteredObject<CharacterObject>("e2e_attacker");
            attacker.Culture = ObjectHelper.SkipConstructor<CultureObject>();
            reporter.CreateRegisteredObject<CharacterObject>("e2e_victim");
        });

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));
            var attacker = Server.GetRegisteredObject<CharacterObject>("e2e_attacker");
            var victim = Server.GetRegisteredObject<CharacterObject>("e2e_victim");

            contributionBefore = party.ContributionToBattle;
            xpBefore = party.Troops
                .Where(element => element.Troop == attacker)
                .Sum(element => element.XpGained);
        });

        reporter.Call(() =>
        {
            Assert.True(reporter.ObjectManager.TryGetObject<MapEventParty>(partyId, out var clientParty));
            var attacker = reporter.GetRegisteredObject<CharacterObject>("e2e_attacker");
            var victim = reporter.GetRegisteredObject<CharacterObject>("e2e_victim");

            // The origin still carries the old spawn descriptor. The report must use attacker character
            // identity so the server selects the replacement descriptor from its current roster.
            IAgentOriginBase origin = new CoopAgentOrigin(attacker, clientParty.Party, 0, null, new UniqueTroopDescriptor(troopSeed));

            origin.OnScoreHit(victim, null, damage: 30, isFatal: true, isTeamKill: false, attackerWeapon: null);

            // Hits that contribute nothing are not reported at all.
            origin.OnScoreHit(victim, null, damage: 30, isFatal: false, isTeamKill: true, attackerWeapon: null);
            origin.OnScoreHit(victim, null, damage: 0, isFatal: false, isTeamKill: false, attackerWeapon: null);

            // A troop whose party is not in a battle (teardown) reports nothing rather than throwing.
            IAgentOriginBase strayOrigin = new CoopAgentOrigin(attacker, ObjectHelper.SkipConstructor<PartyBase>(), 0, null, new UniqueTroopDescriptor(troopSeed));
            strayOrigin.OnScoreHit(victim, null, damage: 30, isFatal: false, isTeamKill: false, attackerWeapon: null);

            Assert.Equal(1, reporter.InternalMessages.GetMessageCount<OnTroopScoreHitAttempted>());
        });

        // Exactly one report crossed the wire and the server applied it once.
        Assert.Equal(1, Server.InternalMessages.GetMessageCount<NetworkTroopScoreHit>());

        int serverContribution = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));
            var attacker = Server.GetRegisteredObject<CharacterObject>("e2e_attacker");
            int contributionDelta = party.ContributionToBattle - contributionBefore;
            int xpDelta = party.Troops
                .Where(element => element.Troop == attacker)
                .Sum(element => element.XpGained) - xpBefore;
            var victim = Server.GetRegisteredObject<CharacterObject>("e2e_victim");
            int expectedXp = Campaign.Current.Models.CombatXpModel.GetXpFromHit(
                attacker,
                null,
                victim,
                party.Party,
                30,
                true,
                CombatXpModel.MissionTypeEnum.Battle).RoundedResultNumber;
            Assert.True(expectedXp > 0, "The fixture hit must produce XP");
            Assert.Equal(expectedXp, contributionDelta);
            Assert.Equal(expectedXp, xpDelta);
            serverContribution = party.ContributionToBattle;
        });

        // Every client — including the reporter, which applied nothing locally — converges on the server value.
        AssertClientsConvergedOn(partyId, serverContribution);
    }

    [Fact]
    public void LiveBattleScoreHit_WithFormationCaptain_PassesTheCaptainToTheServerXpModel()
    {
        var (partyId, troopSeed, _) = SetupScoredBattleOnServer();

        Server.Call(() => Server.CreateRegisteredObject<CharacterObject>("e2e_captain"));

        var reporter = Clients.First();
        reporter.Call(() =>
        {
            var attacker = reporter.CreateRegisteredObject<CharacterObject>("e2e_attacker");
            attacker.Culture = ObjectHelper.SkipConstructor<CultureObject>();
            reporter.CreateRegisteredObject<CharacterObject>("e2e_victim");
            reporter.CreateRegisteredObject<CharacterObject>("e2e_captain");
        });

        reporter.Call(() =>
        {
            Assert.True(reporter.ObjectManager.TryGetObject<MapEventParty>(partyId, out var clientParty));
            var attacker = reporter.GetRegisteredObject<CharacterObject>("e2e_attacker");
            var victim = reporter.GetRegisteredObject<CharacterObject>("e2e_victim");
            var captain = reporter.GetRegisteredObject<CharacterObject>("e2e_captain");

            IAgentOriginBase origin = new CoopAgentOrigin(attacker, clientParty.Party, 0, null, new UniqueTroopDescriptor(troopSeed));
            origin.OnScoreHit(victim, captain, damage: 30, isFatal: true, isTeamKill: false, attackerWeapon: null);
        });

        Assert.Equal(1, Server.InternalMessages.GetMessageCount<NetworkTroopScoreHit>());

        Server.Call(() =>
        {
            // The captain goes to the xp model for the captain perk bonus.
            var captain = Server.GetRegisteredObject<CharacterObject>("e2e_captain");
            var xpModel = Assert.IsType<FixedCombatXpModel>(Campaign.Current.Models.CombatXpModel);
            Assert.Same(captain, xpModel.LastCaptain);
        });
    }

    [Fact]
    public void SimulatedScoreHit_OnServer_AppliesNativelyAndBroadcasts()
    {
        var (partyId, troopSeed, _) = SetupScoredBattleOnServer();

        int serverContribution = 0;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));
            var victim = Server.GetRegisteredObject<CharacterObject>("e2e_victim");

            int before = party.ContributionToBattle;

            // The map-battle simulation calls the scorer natively on the server; the prefix passes it through.
            party.OnTroopScoreHit(new UniqueTroopDescriptor(troopSeed), victim, 30, isFatal: true, isTeamKill: false, null, isSimulatedHit: true, captain: null);

            Assert.True(party.ContributionToBattle > before,
                $"Server contribution did not increase (before={before}, after={party.ContributionToBattle})");
            serverContribution = party.ContributionToBattle;
        });

        AssertClientsConvergedOn(partyId, serverContribution);
    }

    [Fact]
    public void RepeatedScoreHitsInOneTick_SendLatestContributionOnce()
    {
        var (partyId, troopSeed, _) = SetupScoredBattleOnServer();
        uint partyHandle = Server.GetHandle<MapEventParty>(partyId);

        Server.NetworkSentMessages.Clear();

        int serverContribution = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));
            var victim = Server.GetRegisteredObject<CharacterObject>("e2e_victim");

            party.OnTroopScoreHit(new UniqueTroopDescriptor(troopSeed), victim, 10, isFatal: false, isTeamKill: false, null, isSimulatedHit: true, captain: null);
            party.OnTroopScoreHit(new UniqueTroopDescriptor(troopSeed), victim, 20, isFatal: false, isTeamKill: false, null, isSimulatedHit: true, captain: null);
            party.OnTroopScoreHit(new UniqueTroopDescriptor(troopSeed), victim, 30, isFatal: true, isTeamKill: false, null, isSimulatedHit: true, captain: null);

            serverContribution = party.ContributionToBattle;
        });

        Assert.DoesNotContain(Server.NetworkSentMessages, message => IsContributionMessageFor(message, partyHandle));

        FlushCoalescer();

        Assert.Single(Server.NetworkSentMessages, message => IsContributionMessageFor(message, partyHandle));
        AssertClientsConvergedOn(partyId, serverContribution);
    }

    [Fact]
    public void LastPartyLeave_FlushesPendingContributionBeforeMapEventDestroy()
    {
        var (partyId, troopSeed, _) = SetupScoredBattleOnServer();
        uint partyHandle = Server.GetHandle<MapEventParty>(partyId);

        string? partyBaseId = null;
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyId, out var party));
            Assert.True(Server.ObjectManager.TryGetId(party.Party, out partyBaseId));
            var victim = Server.GetRegisteredObject<CharacterObject>("e2e_victim");

            party.OnTroopScoreHit(new UniqueTroopDescriptor(troopSeed), victim, 30,
                isFatal: true, isTeamKill: false, null, isSimulatedHit: true, captain: null);
        });

        Assert.NotNull(partyBaseId);
        Assert.DoesNotContain(Server.NetworkSentMessages, message => IsContributionMessageFor(message, partyHandle));

        // The leave and finalization paths run normally; only the campaign-map locatable scan is unavailable headlessly.
        Server.Call(
            () => Server.Resolve<IMessageBroker>().Publish(this, new NetworkRequestLeaveBattle(partyBaseId!)),
            new[] { AccessTools.Method(typeof(MapEvent), "ResetUnsuitablePartiesThatWereTargetingThisMapEvent") });

        var messages = Server.NetworkSentMessages.Messages;
        int contributionIndex = messages.FindIndex(message => IsContributionMessageFor(message, partyHandle));
        int destroyIndex = messages.FindIndex(message => message is NetworkDestroyInstance<MapEvent>);
        int leaveIndex = messages.FindIndex(message => message is NetworkPartyLeftBattle);

        Assert.Single(messages, message => IsContributionMessageFor(message, partyHandle));
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkDestroyInstance<MapEvent>>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        Assert.True(contributionIndex < destroyIndex,
            $"Contribution packet index {contributionIndex} was not before destroy index {destroyIndex}");
        Assert.True(contributionIndex < leaveIndex,
            $"Contribution packet index {contributionIndex} was not before leave index {leaveIndex}");
    }

    private static bool IsContributionMessageFor(IMessage message, uint partyHandle)
    {
        if (message.GetType().Name != "MapEventParty__contributionToBattle_SetNetworkMessage") return false;

        var instanceId = (uint)AccessTools.Property(message.GetType(), "InstanceId").GetValue(message)!;
        return instanceId == partyHandle;
    }

    /// <summary>
    /// Stands up a coop battle whose attacker-side party holds flattened troops, ready to be scored
    /// against: returns the party's id, the first troop's roster descriptor seed and the victim character's id
    /// (both characters registered on the server as "e2e_attacker"/"e2e_victim").
    /// </summary>
    private (string partyId, int troopSeed, string victimId) SetupScoredBattleOnServer(int attackerCount = 1)
    {
        var (mapEventId, _) = SetupCoopBattle("attacker", "defender");

        EnsureServerCampaignModels(ScoreHitXp);

        string? partyId = null;
        string? victimId = null;
        int troopSeed = 0;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            var party = mapEvent.AttackerSide.Parties[0];
            Assert.True(Server.ObjectManager.TryGetId(party, out partyId));

            // The attacker troop fights for the party; the victim only needs a coop identity to be resolved
            // by id on the server (the xp model reads its stats off the bare character). The attacker needs
            // a culture — the xp model's perk pass dereferences troop.Culture when the party has a leader.
            var attacker = Server.CreateRegisteredObject<CharacterObject>("e2e_attacker");
            attacker.Culture = ObjectHelper.SkipConstructor<CultureObject>();
            var victim = Server.CreateRegisteredObject<CharacterObject>("e2e_victim");
            Assert.True(Server.ObjectManager.TryGetId(victim, out victimId));

            // Flatten the battle roster the way the engine does; the score hit is keyed on the descriptor
            // seed the roster minted for the troop.
            party.Party.MemberRoster.AddToCounts(attacker, attackerCount);
            party.Update();

            bool found = false;
            foreach (var element in party.Troops)
            {
                if (element.Troop != attacker) continue;
                troopSeed = element.Descriptor.UniqueSeed;
                found = true;
                break;
            }
            Assert.True(found, "Attacker troop missing from the flattened battle roster");
        });

        Assert.NotNull(partyId);
        Assert.NotNull(victimId);

        return (partyId!, troopSeed, victimId!);
    }

    /// <summary>The _contributionToBattle autosync broadcast the server value to every client's copy.</summary>
    private void AssertClientsConvergedOn(string partyId, int serverContribution)
    {
        FlushCoalescer();

        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEventParty>(partyId, out var clientParty));
                Assert.Equal(serverContribution, clientParty.ContributionToBattle);
            });
        }
    }
}
