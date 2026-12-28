using Autofac;
using Common.Util;
using GameInterface.Services.Kingdoms.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.Kingdoms.Extentions;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using Moq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Kingdoms;

/// <summary>
/// Drives AI war and alliance proposals through the live <see cref="Kingdom.AddDecision"/> patch on the server.
/// </summary>
public class OfflineFactionProtectionFlowTests : IDisposable
{
    private const string RulerControllerId = "OfflineFactionRuler";
    private const string VoterControllerId = "OfflineFactionVoter";
    private const float StartingInfluence = 500f;

    // Queuing an alliance vote checks and scores the alliance from state this harness leaves unset. The gate reads neither.
    private static readonly MethodBase[] AllianceVoteMethods =
    {
        AccessTools.Method(typeof(DefaultAllianceModel), nameof(DefaultAllianceModel.GetSupportScoreOfStartingAllianceForClan)),
        AccessTools.Method(typeof(DefaultAllianceModel), nameof(DefaultAllianceModel.CanMakeAlliance)),
    };

    private readonly ModOptionsData options = new();
    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private IEnumerable<EnvironmentInstance> Clients => TestEnvironment.Clients;

    private readonly string aiKingdomId;
    private readonly string aiClanId;
    private readonly string playerKingdomId;
    private readonly string voterClanId;

    public OfflineFactionProtectionFlowTests(ITestOutputHelper output)
    {
        var config = new Mock<IModConfig>();
        config.SetupGet(c => c.Data).Returns(new ModConfigData { ModOptions = options });
        TestEnvironment = new E2ETestEnvironment(output,
            configureDependencies: builder => builder.RegisterInstance(config.Object).As<IModConfig>());

        aiKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        playerKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        aiClanId = CreateLedClan("OfflineFactionAiClan", controllerId: null);
        ConfigureClanInKingdom(aiClanId, aiKingdomId);

        // A connected player vassal makes the AI kingdom queue the vote instead of resolving it at once.
        voterClanId = CreateLedClan(VoterControllerId, VoterControllerId);
        ConfigureClanInKingdom(voterClanId, aiKingdomId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), VoterControllerId);

        string rulerClanId = CreateLedClan(RulerControllerId, RulerControllerId);
        ConfigureClanInKingdom(rulerClanId, playerKingdomId);
    }

    public void Dispose()
    {
        // The redirect leaves accepted offers in this process-wide set.
        CoopKingdomElection._opponentProposedAllianceDecisions.RemoveWhere(offer => offer.Kingdom?.StringId == playerKingdomId);
        TestEnvironment.Dispose();
    }

    [Fact]
    public void AiWarProposal_AgainstOfflinePlayerKingdom_IsDroppedOnTheServer()
    {
        SetWarOptionOnly(true);

        ProposeWar();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(aiClanId, out Clan aiClan));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            Assert.Empty(aiKingdom.UnresolvedDecisions);
            Assert.Equal(StartingInfluence, aiClan.Influence);
            Assert.False(FactionManager.IsAtWarAgainstFaction(aiKingdom, playerKingdom));
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddDecision>());
    }

    [Fact]
    public void AiWarProposal_AgainstOnlinePlayerKingdom_IsQueued()
    {
        SetWarOptionOnly(true);
        TestEnvironment.ConnectRegisteredPlayer(Clients.Skip(1).First(), RulerControllerId);

        ProposeWar();

        AssertWarProposalQueued();
    }

    [Fact]
    public void AiWarProposal_WithOptionOff_IsQueuedWhileRulerIsOffline()
    {
        SetWarOptionOnly(false);

        ProposeWar();

        AssertWarProposalQueued();
    }

    [Fact]
    public void AllianceCallToWar_AgainstOfflinePlayerKingdom_IsDroppedOnTheServer()
    {
        SetWarOptionOnly(true);

        StartAllianceWhileAtWarWithPlayerKingdom();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));

            Assert.Empty(aiKingdom.UnresolvedDecisions);
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddDecision>());
    }

    [Fact]
    public void AllianceCallToWar_WithOptionOff_IsQueuedWhileRulerIsOffline()
    {
        SetWarOptionOnly(false);

        StartAllianceWhileAtWarWithPlayerKingdom();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            var decision = Assert.IsType<ProposeCallToWarAgreementDecision>(Assert.Single(aiKingdom.UnresolvedDecisions));
            Assert.Same(playerKingdom, decision.KingdomToCallToWarAgainst);
        });
        Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkAddDecision>(),
            message => message.KingdomId == aiKingdomId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AllianceCallToWar_CallingInOfflinePlayerKingdom_IsDroppedWhileWarOptionIsOn(bool blockWars)
    {
        SetWarOptionOnly(blockWars);
        string enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        ConfigureClanInKingdom(CreateLedClan("OfflineFactionEnemyClan", controllerId: null), enemyKingdomId);

        StartAllianceWhileAtWar(allyKingdomId: playerKingdomId, enemyKingdomId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            if (blockWars)
            {
                Assert.Empty(aiKingdom.UnresolvedDecisions);
                return;
            }

            var decision = Assert.IsType<ProposeCallToWarAgreementDecision>(Assert.Single(aiKingdom.UnresolvedDecisions));
            Assert.Same(playerKingdom, decision.CalledKingdom);
        });
        Assert.Equal(blockWars ? 0 : 1, Server.NetworkSentMessages.GetMessages<NetworkAddDecision>().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AiAllianceOffer_RedirectedToPlayerKingdom_IsDroppedOnlyWhileRulerIsOffline(bool rulerOnline)
    {
        // An accepted AI alliance vote becomes an offer in the player kingdom, proposed by its ruling clan.
        SetOptions(blockWars: false, blockDiplomacy: true);
        if (rulerOnline) TestEnvironment.ConnectRegisteredPlayer(Clients.Skip(1).First(), RulerControllerId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(aiClanId, out Clan aiClan));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            var aiDecision = new StartAllianceDecision(aiClan, playerKingdom);
            var accepted = new StartAllianceDecision.StartAllianceDecisionOutcome(true, aiKingdom, playerKingdom);

            Assert.True(CoopKingdomElection.TryRedirectPlayerAllianceOffer(aiDecision, accepted));

            if (!rulerOnline)
            {
                Assert.Empty(playerKingdom.UnresolvedDecisions);
                Assert.DoesNotContain(CoopKingdomElection._opponentProposedAllianceDecisions, offer => offer.Kingdom == playerKingdom);
                return;
            }

            var offer = Assert.IsType<StartAllianceDecision>(Assert.Single(playerKingdom.UnresolvedDecisions));
            Assert.Same(playerKingdom.RulingClan, offer.ProposerClan);
            Assert.Same(aiKingdom, offer.KingdomToStartAllianceWith);
            Assert.Contains(offer, CoopKingdomElection._opponentProposedAllianceDecisions);
        }, AllianceVoteMethods);
        Assert.Equal(rulerOnline ? 1 : 0, Server.NetworkSentMessages.GetMessages<NetworkAddDecision>().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PeaceOffer_RedirectedToOfflinePlayerKingdom_IsSentOnlyWhenAConnectedPlayerMadeIt(bool proposedByConnectedPlayer)
    {
        // The offer is proposed by the offline ruler's clan, so the gate must judge the original proposer.
        SetOptions(blockWars: false, blockDiplomacy: true);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiClanId, out Clan aiClan));
            Assert.True(Server.ObjectManager.TryGetObject(voterClanId, out Clan connectedPlayerClan));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            var peaceDecision = new MakePeaceKingdomDecision(proposedByConnectedPlayer ? connectedPlayerClan : aiClan, playerKingdom);
            var accepted = peaceDecision.DetermineInitialCandidates()
                .OfType<MakePeaceKingdomDecision.MakePeaceDecisionOutcome>()
                .Single(outcome => outcome.ShouldPeaceBeDeclared);

            Assert.True(CoopKingdomElection.TryRedirectPlayerPeaceOffer(peaceDecision, accepted));
        });
        Assert.Equal(proposedByConnectedPlayer ? 1 : 0, Server.NetworkSentMessages.GetMessages<NetworkAddDecision>().Count());
    }

    private void SetWarOptionOnly(bool enabled) => SetOptions(blockWars: enabled, blockDiplomacy: false);

    private void SetOptions(bool blockWars, bool blockDiplomacy)
    {
        options.BlockAiWarDeclarationsOnOfflinePlayers = blockWars;
        options.BlockAiDiplomacyOnOfflinePlayers = blockDiplomacy;
    }

    private void ProposeWar()
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(aiClanId, out Clan aiClan));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            using (new AllowedThread())
            {
                aiClan._influence = StartingInfluence;
            }

            aiKingdom.AddDecision(new DeclareWarDecision(aiClan, playerKingdom));
        });
    }

    // A resolved StartAllianceDecision calls StartAlliance with no allowed-call scope, and an alliance
    // started while at war asks the ally to join through Kingdom.AddDecision.
    private void StartAllianceWhileAtWarWithPlayerKingdom()
    {
        string allyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        string allyClanId = CreateLedClan("OfflineFactionAllyClan", controllerId: null);
        ConfigureClanInKingdom(allyClanId, allyKingdomId);

        StartAllianceWhileAtWar(allyKingdomId, enemyKingdomId: playerKingdomId);
    }

    private void StartAllianceWhileAtWar(string allyKingdomId, string enemyKingdomId)
    {
        // The call-to-war cost reads Clan.PlayerClan, which this harness leaves unset. The gate never reads the cost.
        var disabledMethods = new[] { AccessTools.Method(typeof(DefaultAllianceModel), nameof(DefaultAllianceModel.GetCallToWarCost)) };

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(allyKingdomId, out Kingdom allyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(enemyKingdomId, out Kingdom enemyKingdom));

            FactionManager.DeclareWar(aiKingdom, enemyKingdom);
            using (new AllowedThread())
            {
                // Kingdoms made here are not in Kingdom.All, so the war declaration cannot refresh this cache.
                aiKingdom._factionsAtWarWith.Add(enemyKingdom);
            }
            Assert.True(aiKingdom.IsAtWarWith(enemyKingdom));

            new AllianceCampaignBehavior().StartAlliance(aiKingdom, allyKingdom);
        }, disabledMethods);
    }

    private void AssertWarProposalQueued()
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject(aiKingdomId, out Kingdom aiKingdom));
            Assert.True(Server.ObjectManager.TryGetObject(aiClanId, out Clan aiClan));
            Assert.True(Server.ObjectManager.TryGetObject(playerKingdomId, out Kingdom playerKingdom));

            var decision = Assert.IsType<DeclareWarDecision>(Assert.Single(aiKingdom.UnresolvedDecisions));
            Assert.Same(playerKingdom, decision.FactionToDeclareWarOn);
            Assert.True(aiClan.Influence < StartingInfluence, "a queued proposal pays its influence cost");
        });
        Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkAddDecision>(),
            message => message.KingdomId == aiKingdomId);
    }

    private string CreateLedClan(string name, string? controllerId)
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var characterId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject(clanId, out Clan clan));
                Assert.True(instance.ObjectManager.TryGetObject(heroId, out Hero hero));
                Assert.True(instance.ObjectManager.TryGetObject(partyId, out MobileParty party));
                Assert.True(instance.ObjectManager.TryGetObject(characterId, out CharacterObject character));

                using (new AllowedThread())
                {
                    clan.Name = new TextObject(name);
                    hero.Clan = clan;
                    clan.SetLeader(hero);
                    character.HeroObject = hero;
                    hero.PartyBelongedTo = party;
                    party.ActualClan = clan;
                }

                if (controllerId == null) return;
                Assert.True(instance.Resolve<IPlayerManager>().AddPlayer(
                    new Player(controllerId, heroId, partyId, clanId, characterId)));
            });
        }

        return clanId;
    }

    private void ConfigureClanInKingdom(string clanId, string kingdomId)
    {
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject(clanId, out Clan clan));
                Assert.True(instance.ObjectManager.TryGetObject(kingdomId, out Kingdom kingdom));

                using (new AllowedThread())
                {
                    kingdom._unresolvedDecisions ??= new MBList<KingdomDecision>();
                    kingdom._activePolicies ??= new MBList<PolicyObject>();
                    KingdomTestSetup.PlaceClanInKingdom(clan, kingdom);
                }
            });
        }
    }
}
