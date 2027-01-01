using Common.Commands;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.BugReporting;
using GameInterface.Services.BugReporting.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Unstuck;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.UI.Patches;
using System.Reflection;
using TaleWorlds.Library;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MobileParties;

/// <summary>
/// Verifies the dedicated unstuck flow: coop.unstuck forwards a
/// <see cref="NetworkRequestPlayerUnstuck"/> to the server, the server force-applies each exit
/// independently for the sending connection's registered player and replies to that connection
/// with <see cref="NetworkPlayerUnstuckResult"/>, and the requesting
/// client runs local cleanup and publishes <see cref="PlayerUnstuckCompleted"/>.
/// </summary>
public class UnstuckCommandTests : MapEventTestBase
{
    private EnvironmentInstance Client => TestEnvironment.Clients.First();
    private EnvironmentInstance SecondClient => TestEnvironment.Clients.Skip(1).First();

    public UnstuckCommandTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Unstuck_OnServerWithoutAPlayer_AsksForThePlayer()
    {
        string output = null;
        Server.Call(() =>
        {
            output = ExecuteUnstuck(Server);
        });

        Assert.Equal("On the server coop.unstuck needs the player to unstick. " +
            "Usage: coop.unstuck <controller id or \"hero name\">. coop.debug.players.list shows the current ids.", output);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkRequestPlayerUnstuck>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
    }

    [Fact]
    public void UnstuckCommand_OnClient_SendsRequestToServer()
    {
        var player = SetupRegisteredMainHeroAndParty();

        string output = null;
        Client.Call(() =>
        {
            output = ExecuteUnstuck(Client);
        });

        Assert.Contains("Unstuck request sent", output);
        Assert.Single(Client.InternalMessages.GetMessages<PlayerUnstuckRequested>());

        var request = Assert.Single(Client.NetworkSentMessages.GetMessages<NetworkRequestPlayerUnstuck>());
        Assert.Equal(player.PartyId, request.PartyId);
        Assert.Equal(player.HeroId, request.HeroId);
    }

    [Fact]
    public void EscapeMenuUnstuck_ConfirmYes_SendsTheSameRequestAsTheCommand()
    {
        var player = SetupRegisteredMainHeroAndParty();

        var shownInquiries = new List<InquiryData>();
        Action<InquiryData, bool, bool> onShowInquiry = (data, _, _) => shownInquiries.Add(data);
        EventInfo showInquiryEvent = typeof(InformationManager).GetEvent(
            "OnShowInquiry",
            BindingFlags.Public | BindingFlags.Static);
        showInquiryEvent.AddEventHandler(null, onShowInquiry);
        try
        {
            Client.Call(() => EscapeMenuCoopOptionsPatch.ShowUnstuckConfirm());

            var inquiry = Assert.Single(shownInquiries);
            Assert.Empty(Client.NetworkSentMessages.GetMessages<NetworkRequestPlayerUnstuck>());

            Client.Call(() => inquiry.AffirmativeAction());
        }
        finally
        {
            showInquiryEvent.RemoveEventHandler(null, onShowInquiry);
        }

        Assert.Single(Client.InternalMessages.GetMessages<PlayerUnstuckRequested>());

        var request = Assert.Single(Client.NetworkSentMessages.GetMessages<NetworkRequestPlayerUnstuck>());
        Assert.Equal(player.PartyId, request.PartyId);
        Assert.Equal(player.HeroId, request.HeroId);
    }

    [Fact]
    public void EscapeMenuUnstuck_ConfirmYesAfterTheCampaignIsGone_SendsNothingAndDoesNotThrow()
    {
        SetupRegisteredMainHeroAndParty();

        var shownInquiries = new List<InquiryData>();
        Action<InquiryData, bool, bool> onShowInquiry = (data, _, _) => shownInquiries.Add(data);
        EventInfo showInquiryEvent = typeof(InformationManager).GetEvent(
            "OnShowInquiry",
            BindingFlags.Public | BindingFlags.Static);
        showInquiryEvent.AddEventHandler(null, onShowInquiry);
        try
        {
            Client.Call(() => EscapeMenuCoopOptionsPatch.ShowUnstuckConfirm());

            var inquiry = Assert.Single(shownInquiries);

            // A server disconnect ends the campaign while the popup stays open. Client.Call
            // restores Campaign.Current afterwards.
            Client.Call(() =>
            {
                Campaign.Current = null;
                inquiry.AffirmativeAction();
            });
        }
        finally
        {
            showInquiryEvent.RemoveEventHandler(null, onShowInquiry);
        }

        Assert.Empty(Client.InternalMessages.GetMessages<PlayerUnstuckRequested>());
        Assert.Empty(Client.NetworkSentMessages.GetMessages<NetworkRequestPlayerUnstuck>());
    }

    [Fact]
    public void PlayerBugReport_RequestsDiagnosticLogsFromEveryConnectedClient()
    {
        var requester = SetupRegisteredMainHeroAndParty();
        var secondHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var secondCharacterId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var secondPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            Assert.True(playerManager.AddPlayer(new Player(
                "bug-report-requester",
                requester.HeroId,
                requester.PartyId,
                null,
                requester.CharacterId)));
            Assert.True(playerManager.AddPlayer(new Player(
                "bug-report-second",
                secondHeroId,
                secondPartyId,
                null,
                secondCharacterId)));
            playerManager.BindRegisteredPeer("bug-report-requester", Client.NetPeer);
            playerManager.BindRegisteredPeer("bug-report-second", SecondClient.NetPeer);
        });

        SecondClient.Call(() => ((IDisposable)SecondClient.Resolve<IBugReportService>()).Dispose());

        Server.SimulateMessage(
            Client.NetPeer,
            new NetworkRequestBugReport(
                "Party is stuck",
                "Leaving Danustica keeps reopening the town menu."));

        Assert.Collection(
            Server.NetworkSentMessages.GetMessages<NetworkRequestBugReportLogs>(),
            _ => { },
            _ => { });
    }

    [Fact]
    public void RepeatedBugReportWhileCollectionIsActive_DoesNotRequestLogsAgain()
    {
        var requester = SetupRegisteredMainHeroAndParty();
        var secondHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var secondCharacterId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var secondPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            Assert.True(playerManager.AddPlayer(new Player(
                "repeated-report-requester",
                requester.HeroId,
                requester.PartyId,
                null,
                requester.CharacterId)));
            Assert.True(playerManager.AddPlayer(new Player(
                "repeated-report-second",
                secondHeroId,
                secondPartyId,
                null,
                secondCharacterId)));
            playerManager.BindRegisteredPeer("repeated-report-requester", Client.NetPeer);
            playerManager.BindRegisteredPeer("repeated-report-second", SecondClient.NetPeer);
        });

        Client.Call(() => ((IDisposable)Client.Resolve<IBugReportService>()).Dispose());
        SecondClient.Call(() => ((IDisposable)SecondClient.Resolve<IBugReportService>()).Dispose());

        var request = new NetworkRequestBugReport(
            "Party is stuck",
            "Leaving Danustica keeps reopening the town menu.");
        Server.SimulateMessage(Client.NetPeer, request);
        Server.SimulateMessage(Client.NetPeer, request);

        Assert.Equal(
            2,
            Server.NetworkSentMessages.GetMessages<NetworkRequestBugReportLogs>().Count());
        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBugReportResult>());
        Assert.Contains("already in progress", result.Message);
    }

    [Fact]
    public void ServerUnstuckRequest_NamingAnotherPlayersParty_UnsticksOnlyTheRequester()
    {
        var requester = SetupRegisteredMainHeroAndParty();
        var other = CreatePlayerIds();
        RegisterOnServer(requester, "unstuck-requester", Client);
        RegisterOnServer(other, "unstuck-other", SecondClient);
        StageArmyAndSettlement(requester.PartyId, other.PartyId);

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(other.PartyId, other.HeroId));

        Server.Call(() =>
        {
            var requesterParty = Server.GetRegisteredObject<MobileParty>(requester.PartyId);
            Assert.Null(requesterParty.Army);
            Assert.Null(requesterParty.CurrentSettlement);

            var otherParty = Server.GetRegisteredObject<MobileParty>(other.PartyId);
            Assert.NotNull(otherParty.Army);
            Assert.NotNull(otherParty.CurrentSettlement);
        });

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkRemovePartyInArmy>());
        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Equal(requester.PartyId, result.PartyId);
        Assert.Contains(result.Actions, action => action.Contains("army"));
        Assert.Contains(result.Actions, action => action.Contains("settlement"));

        Assert.Single(Client.InternalMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Single(Client.InternalMessages.GetMessages<PlayerUnstuckCompleted>());
        Assert.Empty(SecondClient.InternalMessages.GetMessages<NetworkPlayerUnstuckResult>());
    }

    [Fact]
    public void ServerUnstuckRequest_NamingAnAiPartyInBattle_LeavesItInTheBattle()
    {
        var requester = SetupRegisteredMainHeroAndParty();
        RegisterOnServer(requester, "unstuck-requester", Client);
        var battle = CreateServerMapEvent();

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(battle.AttackerPartyId, null));

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        Server.Call(() =>
        {
            var attacker = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            Assert.Same(Server.GetRegisteredObject<MapEvent>(battle.MapEventId), attacker.MapEvent);
        });

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Equal(requester.PartyId, result.PartyId);
        Assert.Contains(result.Actions, action => action.Contains("No server-side stuck state"));
    }

    [Fact]
    public void ServerUnstuckRequest_NamingAnotherCaptiveHero_DoesNotReleaseIt()
    {
        var requester = SetupRegisteredMainHeroAndParty();
        var other = CreatePlayerIds();
        RegisterOnServer(requester, "unstuck-requester", Client);
        RegisterOnServer(other, "unstuck-other", SecondClient);

        Server.Call(() =>
        {
            var hero = Server.GetRegisteredObject<Hero>(other.HeroId);
            using (new AllowedThread())
            {
                hero._heroState = Hero.CharacterStates.Prisoner;
            }
        });

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(requester.PartyId, other.HeroId));

        Server.Call(() => Assert.True(Server.GetRegisteredObject<Hero>(other.HeroId).IsPrisoner));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.DoesNotContain(result.Actions, action => action.Contains("captivity release"));
    }

    [Fact]
    public void ServerUnstuckRequest_FromUnregisteredPeer_AppliesNothing()
    {
        var player = SetupRegisteredMainHeroAndParty();
        StageArmyAndSettlement(player.PartyId);

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(player.PartyId, player.HeroId));

        AssertStillInArmyAndSettlement(player.PartyId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkRemovePartyInArmy>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
    }

    [Fact]
    public void ServerUnstuckRequest_WithoutSourcePeer_AppliesNothing()
    {
        var player = SetupRegisteredMainHeroAndParty();
        RegisterOnServer(player, "unstuck-requester", Client);
        StageArmyAndSettlement(player.PartyId);

        Server.SimulateMessage(this, new NetworkRequestPlayerUnstuck(player.PartyId, player.HeroId));

        AssertStillInArmyAndSettlement(player.PartyId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkRemovePartyInArmy>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServerUnstuckRequest_WithLiveCaptor_KeepsCaptivityAndRestoresItOnTheClient(bool settlement)
    {
        var player = SetupRegisteredMainHeroAndParty();
        RegisterOnServer(player, "unstuck-requester", Client);
        var captorId = settlement
            ? TestEnvironment.CreateRegisteredObject<Settlement>()
            : TestEnvironment.CreateRegisteredObject<MobileParty>();

        // The client missed the capture. The server still has the prisoner.
        Server.Call(() =>
        {
            var hero = Server.GetRegisteredObject<Hero>(player.HeroId);
            var captor = settlement
                ? Server.GetRegisteredObject<Settlement>(captorId).Party
                : Server.GetRegisteredObject<MobileParty>(captorId).Party;
            using (new AllowedThread())
            {
                if (captor.IsMobile) captor.MobileParty.IsActive = true;
                hero._heroState = Hero.CharacterStates.Prisoner;
                hero.PartyBelongedToAsPrisoner = captor;
            }
        });

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(player.PartyId, player.HeroId));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Equal(player.HeroId, result.HeroId);
        Assert.Equal(UnstuckCaptivity.Held, result.Captivity);
        Assert.NotNull(result.CaptorPartyId);
        Assert.Single(Client.InternalMessages.GetMessages<PlayerUnstuckCompleted>());
        foreach (var instance in new[] { Server, Client })
        {
            instance.Call(() =>
            {
                var hero = instance.GetRegisteredObject<Hero>(player.HeroId);
                Assert.True(hero.IsPrisoner);
                Assert.Same(instance.GetRegisteredObject<PartyBase>(result.CaptorPartyId), hero.PartyBelongedToAsPrisoner);
            });
        }
    }

    [Fact]
    public void ServerUnstuckRequest_WhenThePlayerCaptorIsOffline_KeepsCaptivity()
    {
        var (heroId, partyId) = CreatePlayerHeroParty("unstuck-requester");
        TestEnvironment.ConnectRegisteredPlayer(Client, "unstuck-requester");
        var (_, captorId) = CreatePlayerHeroParty("offline-captor");
        DefeatPlayerPartyInBattle(heroId, partyId, captorId);
        TestEnvironment.FlushCoalescer();
        Server.Call(() =>
        {
            using (new AllowedThread())
                Server.GetRegisteredObject<MobileParty>(captorId).IsActive = false;
        });

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(partyId, heroId));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Equal(UnstuckCaptivity.Held, result.Captivity);
        Assert.True(Server.GetRegisteredObject<Hero>(heroId).IsPrisoner);
        AssertCaptivity(Server, heroId, captorId);
        AssertPlayerPrisonerCount(Server, captorId, heroId, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServerUnstuckRequest_AfterCaptorLoss_RestoresThePlayerParty(bool lostReference)
    {
        var (heroId, partyId) = CreatePlayerHeroParty("unstuck-requester");
        TestEnvironment.ConnectRegisteredPlayer(Client, "unstuck-requester");
        var captorId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        DefeatPlayerPartyInBattle(heroId, partyId, captorId);
        TestEnvironment.FlushCoalescer();
        AssertCaptivity(Server, heroId, captorId);
        var releases = new List<Hero>();
        Server.Call(() =>
        {
            CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(this,
                (hero, _, _, _, _) => releases.Add(hero));
            using (new AllowedThread())
            {
                Server.GetRegisteredObject<MobileParty>(captorId).IsActive = false;
                if (lostReference)
                    Server.GetRegisteredObject<Hero>(heroId).PartyBelongedToAsPrisoner = null;
            }
        });

        try
        {
            AssertCaptivity(SecondClient, heroId, captorId);
            AssertPlayerPrisonerCount(SecondClient, captorId, heroId, 1);
            Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(partyId, heroId));
            TestEnvironment.FlushCoalescer();
        }
        finally
        {
            Server.Call(() => CampaignEvents.HeroPrisonerReleased.ClearListeners(this));
        }

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Equal(UnstuckCaptivity.Free, result.Captivity);
        Assert.Single(result.Actions, action => action.StartsWith("Applied captivity release"));
        Assert.Same(Server.GetRegisteredObject<Hero>(heroId), Assert.Single(releases));
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() => Assert.False(instance.GetRegisteredObject<Hero>(heroId).IsPrisoner));
            AssertCaptivity(instance, heroId, null);
            AssertPlayerPrisonerCount(instance, captorId, heroId, 0);
        }
        AssertPlayerPartyRestored(Server, heroId, partyId);
    }

    [Fact]
    public void ServerUnstuckRequest_WithMapEvent_RemovesPartyAndBroadcastsLeave()
    {
        var player = SetupRegisteredMainHeroAndParty();
        RegisterOnServer(player, "unstuck-requester", Client);
        var mapEventContext = CreateServerMapEvent();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.PartyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventContext.MapEventId, out var mapEvent));

            party.Party.MapEventSide = mapEvent.AttackerSide;

            Assert.Same(mapEvent, party.MapEvent);
        }, MapEventDisabledMethods);

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(player.PartyId, player.HeroId));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.PartyId, out var party));
            Assert.Null(party.MapEvent);
        });

        var leave = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        Assert.False(leave.LeaveSiege);

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Contains(result.Actions, action => action.Contains("map event"));
    }

    [Fact]
    public void ServerUnstuckRequest_WithNothingStuck_ReportsClean()
    {
        var player = SetupRegisteredMainHeroAndParty();
        RegisterOnServer(player, "unstuck-requester", Client);

        Server.SimulateMessage(Client.NetPeer, new NetworkRequestPlayerUnstuck(player.PartyId, player.HeroId));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerUnstuckResult>());
        Assert.Equal(player.PartyId, result.PartyId);
        Assert.NotNull(result.Actions);
        Assert.Contains(result.Actions, action => action.Contains("No server-side stuck state"));
    }

    [Fact]
    public void ClientUnstuckResult_WhenOnlyTheClientIsCaptive_ClearsCaptivityAndPublishesCompleted()
    {
        var player = SetupRegisteredMainHeroAndParty();
        var captorId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        Client.Call(() =>
        {
            using (new AllowedThread())
            {
                Hero.MainHero._heroState = Hero.CharacterStates.Prisoner;
                var captor = Client.GetRegisteredObject<MobileParty>(captorId);
                captor.PrisonRoster.AddToCounts(Hero.MainHero.CharacterObject, 1);
                Hero.MainHero.PartyBelongedToAsPrisoner = captor.Party;
            }
        });
        AssertPlayerPrisonerCount(Client, captorId, player.HeroId, 1);

        Client.SimulateMessage(this, new NetworkPlayerUnstuckResult(player.PartyId, new[] { "server action" }, UnstuckCaptivity.Free, player.HeroId, null));

        Client.Call(() =>
        {
            Assert.True(Hero.MainHero.IsActive);
            Assert.Null(Hero.MainHero.PartyBelongedToAsPrisoner);
        });
        AssertPlayerPrisonerCount(Client, captorId, player.HeroId, 0);

        var completed = Assert.Single(Client.InternalMessages.GetMessages<PlayerUnstuckCompleted>());
        Assert.Equal(player.PartyId, completed.PartyId);
        Assert.Contains("server action", completed.Actions);
    }

    [Fact]
    public void ClientUnstuckResult_WhenTheCaptorIsMissing_ReportsTheFailureAndKeepsTheEncounter()
    {
        var player = SetupRegisteredMainHeroAndParty();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var captorId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string captorPartyId = null!;
        Client.Call(() =>
        {
            var captor = Client.GetRegisteredObject<MobileParty>(captorId).Party;
            Assert.True(Client.ObjectManager.TryGetId(captor, out captorPartyId));
            Assert.True(Client.ObjectManager.Remove(captor));
            using (new AllowedThread())
                MobileParty.MainParty.SetCurrentSettlementDirectly(Client.GetRegisteredObject<Settlement>(settlementId));
        });

        Client.SimulateMessage(this, new NetworkPlayerUnstuckResult(player.PartyId, new[] { "server action" },
            UnstuckCaptivity.Held, player.HeroId, captorPartyId));

        var completed = Assert.Single(Client.InternalMessages.GetMessages<PlayerUnstuckCompleted>());
        Assert.Contains("server action", completed.Actions);
        Assert.Contains(completed.Actions, line => line.Contains($"Captor {captorPartyId} was not found."));
        Assert.Contains("You are still a prisoner.", completed.Actions);
        Client.Call(() => Assert.Same(Client.GetRegisteredObject<Settlement>(settlementId), MobileParty.MainParty.CurrentSettlement));
    }

    [Fact]
    public void ClientUnstuckResult_ForOtherParty_IsIgnored()
    {
        SetupRegisteredMainHeroAndParty();
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Client.SimulateMessage(this, new NetworkPlayerUnstuckResult(otherPartyId, new[] { "server action" }, UnstuckCaptivity.Unknown, null, null));

        Assert.Empty(Client.InternalMessages.GetMessages<PlayerUnstuckCompleted>());
    }

    private record PlayerIds(string HeroId, string CharacterId, string PartyId);

    /// <summary>
    /// Points the client's main hero and main party at server-registered objects so the unstuck
    /// flow can resolve coop ids (the environment's default main hero is client-local and
    /// unregistered).
    /// </summary>
    private PlayerIds SetupRegisteredMainHeroAndParty()
    {
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var characterId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Client.Call(() =>
        {
            Assert.True(Client.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));
            Assert.True(Client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));

            using (new AllowedThread())
            {
                character.HeroObject = hero;
                hero.PartyBelongedTo = party;
                Game.Current.PlayerTroop = character;
                Campaign.Current.MainParty = party;
            }
        });

        return new PlayerIds(heroId, characterId, partyId);
    }

    private PlayerIds CreatePlayerIds() => new PlayerIds(
        TestEnvironment.CreateRegisteredObject<Hero>(),
        TestEnvironment.CreateRegisteredObject<CharacterObject>(),
        TestEnvironment.CreateRegisteredObject<MobileParty>());

    /// <summary>Registers the player on the server and links it to the client's connection.</summary>
    private void RegisterOnServer(PlayerIds player, string controllerId, EnvironmentInstance client)
    {
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            Assert.True(playerManager.AddPlayer(new Player(
                controllerId,
                player.HeroId,
                player.PartyId,
                null,
                player.CharacterId)));
            playerManager.BindRegisteredPeer(controllerId, client.NetPeer);
        });
    }

    /// <summary>Puts each party in one AI-led army and one settlement on the server.</summary>
    private void StageArmyAndSettlement(params string[] partyIds)
    {
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var leaderPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var town = Server.GetRegisteredObject<Town>(townId);
            var kingdom = Server.GetRegisteredObject<Kingdom>(kingdomId);
            var leaderParty = Server.GetRegisteredObject<MobileParty>(leaderPartyId);

            // Created outside AllowedThread so the army registers with the object manager.
            var army = new Army(kingdom, leaderParty, Army.ArmyTypes.Patrolling);
            Assert.True(Server.ObjectManager.TryGetId(army, out _));

            using (new AllowedThread())
            {
                // The builder settlement has no component; the native leave calls
                // SettlementComponent.OnPartyLeft, so wire the (no-op) town component.
                settlement.SettlementComponent = town;

                // Keep the leader in the army so removing the player does not cascade into a disband.
                if (!army._parties.Contains(leaderParty)) army._parties.Add(leaderParty);

                foreach (var partyId in partyIds)
                {
                    var party = Server.GetRegisteredObject<MobileParty>(partyId);
                    army._parties.Add(party);
                    party._army = army;

                    try
                    {
                        party.CurrentSettlement = settlement;
                    }
                    catch (NullReferenceException)
                    {
                        party.SetCurrentSettlementDirectly(settlement);
                    }
                }
            }
        });
    }

    private void AssertStillInArmyAndSettlement(string partyId)
    {
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            Assert.NotNull(party.Army);
            Assert.NotNull(party.CurrentSettlement);
        });
    }

    private static string ExecuteUnstuck(EnvironmentInstance instance)
    {
        return instance.Resolve<ICoopCommandRegistry>()
            .ProcessCommand("coop.unstuck", new CoopCommandArgsFactory().FromValues(Array.Empty<string>())).Output;
    }

}
