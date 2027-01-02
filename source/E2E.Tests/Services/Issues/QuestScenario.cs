using Common.Util;
using Coop.Core.Server.Services.MobileParties.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using System.Reflection;
using AllowedIssue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;

namespace E2E.Tests.Services.Issues;

internal sealed class QuestScenario
{
    public const string IssueId = "issue_scenario";
    public const string ControllerA = "player-A";
    public const string ControllerB = "player-B";

    public static readonly Type IssueType = typeof(AllowedIssue);

    private readonly E2ETestEnvironment testEnvironment;
    private readonly Func<EnvironmentInstance, Hero, IssueBase>? issueFactory;

    public string NotableId { get; }
    public Player PlayerA { get; }
    public Player PlayerB { get; }
    public string OwnerHeroId => PlayerA.HeroId;
    public string OwnerPartyId => PlayerA.MobilePartyId;
    public string OtherHeroId => PlayerB.HeroId;
    public string OtherPartyId => PlayerB.MobilePartyId;

    public EnvironmentInstance Server => testEnvironment.Server;
    public EnvironmentInstance ClientA => testEnvironment.Clients.First();
    public EnvironmentInstance ClientB => testEnvironment.Clients.Last();

    public QuestScenario(E2ETestEnvironment testEnvironment,
        Func<EnvironmentInstance, Hero, IssueBase>? createIssue = null)
    {
        this.testEnvironment = testEnvironment;
        issueFactory = createIssue;

        NotableId = testEnvironment.CreateRegisteredObject<Hero>();

        PlayerA = RegisterPlayer(ClientA, ControllerA);
        PlayerB = RegisterPlayer(ClientB, ControllerB);

        foreach (var instance in new[] { Server, ClientA, ClientB })
        {
            AddIssue(instance, NotableId, IssueId, createIssue);
        }
    }

    public QuestScenario(E2ETestEnvironment testEnvironment, Action<EnvironmentInstance, string> setupIssue)
    {
        this.testEnvironment = testEnvironment;
        NotableId = testEnvironment.CreateRegisteredObject<Hero>();
        PlayerA = RegisterPlayer(ClientA, ControllerA);
        PlayerB = RegisterPlayer(ClientB, ControllerB);
        foreach (var instance in new[] { Server, ClientA, ClientB })
            instance.Call(() => setupIssue(instance, NotableId));
    }

    // Gives another hero an issue nobody has taken, on every machine
    public void AddIssue(string heroId, string issueId)
    {
        foreach (var instance in new[] { Server, ClientA, ClientB })
        {
            AddIssue(instance, heroId, issueId, null);
        }
    }

    public QuestScenario(E2ETestEnvironment testEnvironment, Func<Hero, IssueBase> issueFactory)
        : this(testEnvironment, (_, hero) => issueFactory(hero))
    {
    }

    public void Accept(EnvironmentInstance client, IEnumerable<MethodBase>? disabledMethods = null) =>
        AcceptIssue(client, NotableId, disabledMethods);

    public static void AcceptIssue(EnvironmentInstance client, string notableId, IEnumerable<MethodBase>? disabledMethods = null) =>
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            notable.Issue.StartIssueWithQuest();
        }, disabledMethods);

    public string AddIssue()
    {
        var notableId = testEnvironment.CreateRegisteredObject<Hero>();
        foreach (var instance in new[] { Server, ClientA, ClientB }) AddIssue(instance, notableId);
        return notableId;
    }

    public QuestBase QuestOf(EnvironmentInstance instance) => QuestOf(instance, NotableId);

    public static QuestBase QuestOf(EnvironmentInstance instance, string notableId)
    {
        QuestBase quest = null!;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            quest = notable.Issue.IssueQuest;
        });

        Assert.NotNull(quest);
        return quest;
    }

    // The owner arrived by clicking the village. The party still targets it while the menu is open.
    public void OpenVillageMenu(string menuId)
    {
        foreach (var instance in new[] { Server, ClientA, ClientB })
        {
            instance.Call(() =>
            {
                using var scope = new AllowedThread();
                var party = instance.GetRegisteredObject<MobileParty>(OwnerPartyId);
                party.IsActive = true;
                party.SetMoveGoToSettlement(party.CurrentSettlement, MobileParty.NavigationType.Default, false);
                party.PartyMoveMode = MoveModeType.Point;
                if (instance != Server)
                {
                    Assert.True(instance.Resolve<IPlayerManager>().AddPlayer(PlayerA));
                    Campaign.Current.MainParty = instance == ClientA ? party : instance.GetRegisteredObject<MobileParty>(OtherPartyId);
                }
            });
        }

        ClientA.Call(() =>
        {
            Campaign.Current.MapStateData ??= new MapStateData();
            Campaign.Current.PlayerEncounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            PlayerEncounter.Current.EncounterSettlementAux = MobileParty.MainParty.CurrentSettlement;
            var states = Game.Current.GameStateManager;
            if (states.ActiveState is not MapState map)
            {
                map = states.CreateState<MapState>();
                states._gameStates.Add(map);
            }
            map._menuContext ??= Game.Current.ObjectManager.CreateObject<MenuContext>();
            map._menuContext.GameMenu ??= ObjectHelper.SkipConstructor<GameMenu>();
            map._menuContext.GameMenu.StringId = menuId;
        });
    }

    public void AssertOwnerLeftVillage()
    {
        testEnvironment.PumpAndFlush();
        Assert.Single(ClientA.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>());
        Assert.Empty(ClientB.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>());
        foreach (var instance in new[] { Server, ClientA, ClientB })
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(OwnerPartyId);
                Assert.Null(party.CurrentSettlement);
                Assert.Null(party.TargetSettlement);
                Assert.Equal(AiBehavior.Hold, party.DefaultBehavior);
                Assert.Equal(AiBehavior.Hold, party.ShortTermBehavior);
                Assert.Equal(MoveModeType.Hold, party.PartyMoveMode);
            });
        }
        ClientA.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.CurrentMenuContext);
        });
    }

    public void ExpireQuest(EnvironmentInstance owner) => ExpireQuest(Server, owner, NotableId);

    public static void ExpireQuest(EnvironmentInstance server, EnvironmentInstance owner, string giverId)
    {
        foreach (var instance in new[] { server, owner })
        {
            var quest = QuestOf(instance, giverId);
            instance.Call(() => quest.ChangeQuestDueTime(CampaignTime.Now - CampaignTime.Hours(1)));
        }
    }

    public QuestBase AttachQuest(EnvironmentInstance instance, Func<Hero, QuestBase>? createQuest = null)
    {
        QuestBase quest = null!;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(NotableId, out var notable));

            using (new AllowedThread())
            {
                quest = createQuest == null ? new UnstartedQuest("quest_attached", notable) : createQuest(notable);
                notable.Issue.IssueQuest = quest;
            }
        });

        return quest;
    }

    // TakePrisonerAction detaches the hero before quest listeners run. The registered party may still resolve.
    public static void CaptureOwner(EnvironmentInstance server, Hero owner, MobileParty captor, bool partyRegistered)
    {
        var ownerParty = owner.PartyBelongedTo;
        using (new AllowedThread())
        {
            owner.PartyBelongedTo = null;
            owner._heroState = Hero.CharacterStates.Prisoner;
            owner.PartyBelongedToAsPrisoner = captor.Party;
        }
        if (!partyRegistered) Assert.True(server.ObjectManager.Remove(ownerParty));
    }

    // ControllerA's disabled companion and three troops are out on the issue on every machine
    public void SendTroops(string companionId, string troopId)
    {
        var rosterId = testEnvironment.CreateRegisteredObject<TroopRoster>();
        foreach (var instance in new[] { Server, ClientA, ClientB })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(NotableId, out var giver));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(OwnerHeroId, out var owner));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(OwnerPartyId, out var party));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(companionId, out var companion));
                Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                Assert.True(instance.ObjectManager.TryGetObject<TroopRoster>(rosterId, out var roster));
                using (new AllowedThread())
                {
                    party.Party.MemberRoster = roster;
                    roster.OwnerParty = party.Party;
                    owner.PartyBelongedTo = party;
                    giver.Issue._issueState = IssueBase.IssueState.SolvingWithAlternativeSolution;
                    giver.Issue.AlternativeSolutionSentTroops.AddToCounts(companion.CharacterObject, 1);
                    giver.Issue.AlternativeSolutionSentTroops.AddToCounts(troop, 3);
                    companion._heroState = Hero.CharacterStates.Disabled;
                }
                Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(NotableId, IssueId, ControllerA));
            });
        }
    }

    // Gives the giver a settlement and throws on the first N companion teleports, matching vanilla's teleport listeners.
    public Func<int> FailCompanionTeleports(object listenerOwner, int throwingTeleports)
    {
        var settlementId = testEnvironment.CreateRegisteredObject<Settlement>();
        var teleports = 0;
        Server.Call(() =>
        {
            using (new AllowedThread())
                Server.GetRegisteredObject<Hero>(NotableId).StayingInSettlement =
                    Server.GetRegisteredObject<Settlement>(settlementId);
            // Vanilla calls teleport listeners like PlayerTrackCompanionBehavior's before it activates the companion
            CampaignEvents.OnHeroTeleportationRequestedEvent.AddNonSerializedListener(listenerOwner, (_, _, _, _) =>
            {
                teleports++;
                if (teleports <= throwingTeleports) ThrowingMethodsScope.Throw();
            });
        });
        return () => teleports;
    }

    public string OwnerOnServer()
    {
        var controllerId = string.Empty;

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TryGetOwner(NotableId, IssueId, out controllerId));
        });

        return controllerId;
    }

    private Player RegisterPlayer(EnvironmentInstance client, string controllerId)
    {
        var heroId = testEnvironment.CreateRegisteredObject<Hero>();
        var partyId = testEnvironment.CreateRegisteredObject<MobileParty>();

        foreach (var instance in new[] { Server, ClientA, ClientB })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                using (new AllowedThread()) hero._partyBelongedTo = party;
            });
        }

        var player = new Player(controllerId, heroId, partyId, "", "");
        Server.Call(() => Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(player)));
        testEnvironment.ConnectRegisteredPlayer(client, controllerId);
        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
        return player;
    }

    private void AddIssue(EnvironmentInstance instance, string heroId, string issueId,
        Func<EnvironmentInstance, Hero, IssueBase>? createIssue)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));

            using (new AllowedThread())
            {
                var issue = createIssue == null ? new AllowedIssue(hero, null) : createIssue(instance, hero);
                issue.StringId = issueId;
                issue._issueState = IssueBase.IssueState.Ongoing;

                Campaign.Current.IssueManager._issues.Add(hero, issue);
                hero.OnIssueCreatedForHero(issue);
            }
        });
    }

    private void AddIssue(EnvironmentInstance instance, string notableId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(notableId, out var notable));

            using (new AllowedThread())
            {
                var issue = issueFactory?.Invoke(instance, notable) ?? new AllowedIssue(notable, null);
                issue.StringId = $"issue_scenario_{notableId}";
                issue._issueState = IssueBase.IssueState.Ongoing;
                Campaign.Current.IssueManager._issues.Add(notable, issue);
                notable.OnIssueCreatedForHero(issue);
            }
        });
    }
}
