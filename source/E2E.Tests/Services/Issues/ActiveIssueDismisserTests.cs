using Coop.Api.Messaging;
using Common.Network.Messages;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Registry.Messages;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.UI.Notifications;
using HarmonyLib;
using Helpers;
using LiteNetLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.SaveSystem;
using Xunit.Abstractions;
using AllowedIssue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;
using UnregisteredIssue = E2E.Tests.Services.Issues.NeverRegisteredIssue;

namespace E2E.Tests.Services.Issues;

public class ActiveIssueDismisserTests : IDisposable
{
    private const string IssueId = "issue_dismiss";
    private const string ControllerId = "player-A";

    // Synthetic heroes have no encyclopedia entries; journal callbacks and assertions still run.
    private static readonly MethodBase[] JournalTextLinks =
    {
        AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)),
    };

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private EnvironmentInstance Client => TestEnvironment.Clients.First();
    private EnvironmentInstance OtherClient => TestEnvironment.Clients.Last();

    public ActiveIssueDismisserTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    private static IssueBase AddIssue(EnvironmentInstance instance, string notableId, IssueBase.IssueState state, bool registeredType = true)
    {
        IssueBase issue = null!;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(notableId, out var notable));

            using (new AllowedThread())
            {
                issue = registeredType ? new AllowedIssue(notable, null) : new UnregisteredIssue(notable);
                issue.StringId = IssueId;
                issue._issueState = state;

                Campaign.Current.IssueManager._issues.Add(notable, issue);
                notable.OnIssueCreatedForHero(issue);
            }
        });

        return issue;
    }

    private static bool HasIssue(EnvironmentInstance instance, string notableId)
    {
        var hasIssue = false;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            hasIssue = notable.Issue != null;
        });

        return hasIssue;
    }

    private string RegisterPlayer(string controllerId)
    {
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() => Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(controllerId, heroId, partyId, "", ""))));

        return heroId;
    }

    private void SetOwner(string notableId, string controllerId)
    {
        Server.Call(() => Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(notableId, IssueId, controllerId)));
    }

    private bool HasOwner(string notableId)
    {
        var hasOwner = false;

        Server.Call(() => hasOwner = Server.Resolve<IIssueOwnershipRegistry>().TryGetOwner(notableId, IssueId, out _));

        return hasOwner;
    }

    private void PublishServerStarted(EnvironmentInstance instance)
    {
        instance.Call(() => instance.Resolve<IMessageBroker>().Publish(this, new AllGameObjectsRegistered()), JournalTextLinks);
    }

    private void PublishDisconnected(EnvironmentInstance instance, EnvironmentInstance leaver)
    {
        instance.Call(() => instance.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(leaver.NetPeer, default(DisconnectInfo))), JournalTextLinks);
    }

    [Theory]
    [InlineData(IssueBase.IssueState.SolvingWithQuestSolution)]
    [InlineData(IssueBase.IssueState.SolvingWithLordSolution)]
    public void ServerStart_DismissesAnIssueNobodyOwns(IssueBase.IssueState state)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var issue = AddIssue(Server, notableId, state);
        JournalLogEntry archive = null!;
        Server.Call(() =>
        {
            archive = new JournalLogEntry(new TextObject("Unattributed saved issue"), issue.IssueOwner, null, false, issue);
            archive.Update(new TaleWorlds.Library.MBList<JournalLog>());
            Campaign.Current.LogEntryHistory._logs.Add(archive);
        });

        PublishServerStarted(Server);

        Assert.False(HasIssue(Server, notableId));
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        // The save held no owner for this issue, so dismissal drops the open journal row.
        Server.Call(() => Assert.DoesNotContain(archive, Campaign.Current.LogEntryHistory.GameActionLogs));
    }

    [Theory]
    [InlineData(IssueBase.IssueState.SolvingWithQuestSolution)]
    [InlineData(IssueBase.IssueState.SolvingWithLordSolution)]
    public void ServerStart_DiscardsSavedUnendedHistoryOfTheDismissedIssue(IssueBase.IssueState state)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var issue = AddIssue(Server, notableId, state);
        Server.Call(() =>
        {
            var entry = new PlayerJournalLogEntry(new JournalLogEntry(new TextObject("Saved quest"), null, null, false),
                ControllerId, issue);
            entry.Update(new MBList<JournalLog> { new JournalLog(CampaignTime.Zero, new TextObject("Accepted quest")) },
                IssueBase.IssueUpdateDetails.PlayerStartedIssueQuestClassicSolution);
            var unrelated = new JournalLogEntry(new TextObject("Earlier completed quest"), null, null, false);
            unrelated.Update(new MBList<JournalLog>(), QuestBase.QuestCompleteDetails.Success);
            var history = new LogEntryHistory();
            history._logs.Add(entry);
            history._logs.Add(unrelated);
            var restored = RoundTripHistory(history);
            Assert.False(Assert.IsType<PlayerJournalLogEntry>(restored.GameActionLogs[0]).IsEnded());
            Campaign.Current.LogEntryHistory._logs.Clear();
            Campaign.Current.LogEntryHistory._logs.AddRange(restored.GameActionLogs);
        });

        PublishServerStarted(Server);
        TestEnvironment.FlushCoalescer();
        LogEntryHistory serverSave = null!;
        Server.Call(() => serverSave = RoundTripHistory(Campaign.Current.LogEntryHistory));
        foreach (var client in TestEnvironment.Clients)
        {
            client.Call(() =>
            {
                var restored = RoundTripHistory(serverSave);
                Campaign.Current.LogEntryHistory._logs.Clear();
                Campaign.Current.LogEntryHistory._logs.AddRange(restored.GameActionLogs);
            });
        }
        TestEnvironment.FlushCoalescer();
        foreach (var client in TestEnvironment.Clients)
        {
            client.Call(() =>
            {
                var entry = Assert.IsType<JournalLogEntry>(Assert.Single(Campaign.Current.LogEntryHistory.GameActionLogs));
                Assert.Equal("Earlier completed quest", entry.Title.ToString());
            });
        }
        Assert.False(HasIssue(Server, notableId));
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    private static LogEntryHistory RoundTripHistory(LogEntryHistory history)
    {
        var driver = new InMemDriver();
        var metadata = new MetaData { ["ApplicationVersion"] = "v1.4.8.0" };
        var saved = SaveManager.Save(history, metadata, "dismissed_history", driver);
        Assert.True(saved.Successful);
        var loaded = SaveManager.Load("dismissed_history", driver);
        Assert.True(loaded.Successful);
        return Assert.IsType<LogEntryHistory>(loaded.Root);
    }

    [Fact]
    public void ServerStart_DismissesATroopsIssueNobodyOwnsAndFreesTheCompanion()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();
        var issue = AddIssue(Server, notableId, IssueBase.IssueState.SolvingWithAlternativeSolution);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(companionId, out var companion));

            using (new AllowedThread())
            {
                issue.AlternativeSolutionSentTroops.AddToCounts(companion.CharacterObject, 1);
                companion.ChangeState(Hero.CharacterStates.Disabled);
            }

            Assert.Equal(Hero.CharacterStates.Disabled, companion.HeroState);
        });

        PublishServerStarted(Server);

        Assert.False(HasIssue(Server, notableId));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(companionId, out var companion));
            Assert.Equal(Hero.CharacterStates.Active, companion.HeroState);
        });
    }

    [Fact]
    public void ServerStart_PutsTheCompanionOfATroopsIssueInTheNotablesSettlement()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var issue = AddIssue(Server, notableId, IssueBase.IssueState.SolvingWithAlternativeSolution);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(notableId, out var notable));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(companionId, out var companion));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            using (new AllowedThread())
            {
                notable.StayingInSettlement = settlement;
                issue.AlternativeSolutionSentTroops.AddToCounts(companion.CharacterObject, 1);
                companion.ChangeState(Hero.CharacterStates.Disabled);
            }

            Assert.Null(companion.CurrentSettlement);
        });

        PublishServerStarted(Server);

        Assert.False(HasIssue(Server, notableId));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(companionId, out var companion));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.Equal(Hero.CharacterStates.Active, companion.HeroState);
            Assert.Same(settlement, companion.CurrentSettlement);
        });
    }

    [Fact]
    public void ServerStart_KeepsIdleIssuesAndIssuesOfUnregisteredTypes()
    {
        var idleNotableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var unregisteredNotableId = TestEnvironment.CreateRegisteredObject<Hero>();
        AddIssue(Server, idleNotableId, IssueBase.IssueState.Ongoing);
        AddIssue(Server, unregisteredNotableId, IssueBase.IssueState.SolvingWithQuestSolution, registeredType: false);

        PublishServerStarted(Server);

        Assert.True(HasIssue(Server, idleNotableId));
        Assert.True(HasIssue(Server, unregisteredNotableId));
    }

    [Fact]
    public void SaveAndRestart_KeepsATroopsIssueWhoseOwnerIsOffline()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(ControllerId);
        AddIssue(Server, notableId, IssueBase.IssueState.SolvingWithAlternativeSolution);
        SetOwner(notableId, ControllerId);

        ReloadOwners(notableId);
        PublishServerStarted(Server);

        Assert.True(HasIssue(Server, notableId));
        Assert.True(HasOwner(notableId));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Theory]
    [InlineData(IssueBase.IssueState.SolvingWithQuestSolution)]
    [InlineData(IssueBase.IssueState.SolvingWithLordSolution)]
    public void SaveAndRestart_DropsTheOwnerOfADismissedQuest(IssueBase.IssueState state)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(ControllerId);
        AddIssue(Server, notableId, state);
        SetOwner(notableId, ControllerId);

        ReloadOwners(notableId);
        PublishServerStarted(Server);

        Assert.False(HasIssue(Server, notableId));
        Server.Call(() => Assert.Empty(Server.Resolve<IIssueOwnershipRegistry>().GetAll()));
    }

    // Saves the owners through vanilla's behavior, forgets them as a stopped server does, and loads them again
    private void ReloadOwners(string notableId)
    {
        Server.Call(() =>
        {
            var records = new Dictionary<string, object>();
            var ownership = Server.Resolve<IIssueOwnershipRegistry>();
            new IssuesCampaignBehavior().SyncData(new TestDataStore(true, records));
            ownership.Remove(notableId);
            Assert.Empty(ownership.GetAll());
            new IssuesCampaignBehavior().SyncData(new TestDataStore(false, records));
        });
        Assert.True(HasOwner(notableId));
    }

    [Fact]
    public void ServerStart_KeepsAQuestIssueWhoseOwnerIsConnected()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(ControllerId);
        TestEnvironment.ConnectRegisteredPlayer(Client, ControllerId);
        AddIssue(Server, notableId, IssueBase.IssueState.SolvingWithQuestSolution);
        SetOwner(notableId, ControllerId);

        PublishServerStarted(Server);

        Assert.True(HasIssue(Server, notableId));
        Assert.True(HasOwner(notableId));
    }

    [Theory]
    [InlineData(IssueBase.IssueState.SolvingWithQuestSolution)]
    [InlineData(IssueBase.IssueState.SolvingWithLordSolution)]
    public void PlayerDisconnected_DismissesTheIssueOfAnOwnerThatLeftAndEveryClientEndsIt(IssueBase.IssueState state)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(ControllerId);
        TestEnvironment.ConnectRegisteredPlayer(Client, ControllerId);
        AddIssue(Server, notableId, state);
        AddIssue(Client, notableId, state);
        AddIssue(OtherClient, notableId, state);
        SetOwner(notableId, ControllerId);

        Server.Call(() => Server.Resolve<IPlayerManager>().ClearPeer(Client.NetPeer));
        PublishDisconnected(Server, Client);

        Assert.False(HasIssue(Server, notableId));
        Assert.False(HasIssue(Client, notableId));
        Assert.False(HasIssue(OtherClient, notableId));
        Assert.False(HasOwner(notableId));

        var finalized = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Equal(notableId, finalized.IssueOwnerId);
        Assert.Equal(IssueId, finalized.IssueId);
        Assert.Equal(IssueOutcome.QuestCancel, finalized.Outcome);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Dismissal_WithRetainedOwnerEndsTheServerArchive(bool atStartup, bool lordSolution)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        var ownerHeroId = RegisterPlayer(ControllerId);
        TestEnvironment.ConnectRegisteredPlayer(Client, ControllerId);
        var issue = AddIssue(Server, notableId, lordSolution
            ? IssueBase.IssueState.SolvingWithLordSolution : IssueBase.IssueState.SolvingWithQuestSolution);
        SetOwner(notableId, ControllerId);
        JournalLogEntry archive = null!;
        JournalLogEntry unrelated = null!;

        Server.Call(() =>
        {
            var journals = new JournalLogsCampaignBehavior();
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[] { journals }));
            journals.RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var owner));
            if (!lordSolution)
            {
                using (new AllowedThread())
                    issue.IssueQuest = new UnstartedQuest("quest_dismiss_archive", issue.IssueOwner);
            }
            using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
            {
                if (!lordSolution)
                    CampaignEventDispatcher.Instance.OnIssueUpdated(issue, IssueBase.IssueUpdateDetails.PlayerStartedIssueQuestClassicSolution, owner);
                if (lordSolution)
                    issue.AddLog(new JournalLog(CampaignTime.Zero, new TextObject("Follow the caravan")));
                else
                    issue.IssueQuest.AddLog(new TextObject("Follow the caravan"));
            }
            archive = Assert.Single(Campaign.Current.LogEntryHistory.GetGameActionLogs<JournalLogEntry>(entry => entry.IsRelatedTo(issue)));
            unrelated = new JournalLogEntry(new TextObject("Unrelated active quest"), null, null, false);
            Campaign.Current.LogEntryHistory._logs.Add(unrelated);
            Assert.False(archive.IsEnded());
            if (!lordSolution)
                Assert.Equal(IssueBase.IssueUpdateDetails.PlayerStartedIssueQuestClassicSolution, archive._lastIssueStatus);
            Assert.DoesNotContain(issue.IssueQuest, Campaign.Current.QuestManager.Quests);
            Server.Resolve<IPlayerManager>().ClearPeer(Client.NetPeer);
        }, JournalTextLinks);

        if (atStartup)
            PublishServerStarted(Server);
        else
            PublishDisconnected(Server, Client);

        Server.Call(() =>
        {
            var ended = Assert.Single(Campaign.Current.LogEntryHistory.GetGameActionLogs<JournalLogEntry>(entry => entry.IsRelatedTo(issue)));
            Assert.Same(archive, ended);
            Assert.Equal(ControllerId, Assert.IsType<PlayerJournalLogEntry>(ended).OwnerControllerId);
            Assert.Equal(IssueBase.IssueUpdateDetails.IssueCancel, ended._lastIssueStatus);
            if (!lordSolution)
                Assert.Equal(QuestBase.QuestCompleteDetails.Cancel, ended._questCompletionDetail);
            Assert.True(ended.IsEnded());
            Assert.True(ended.IsEndedUnsuccessfully());
            Assert.Equal("Follow the caravan", Assert.Single(ended.GetEntries()).LogText.ToString());
            Assert.False(unrelated.IsEnded());
            Assert.Null(issue.IssueOwner.Issue);
        });
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(IssueBase.IssueState.SolvingWithQuestSolution)]
    [InlineData(IssueBase.IssueState.SolvingWithLordSolution)]
    public void PlayerDisconnected_KeepsTheIssueOfAnOwnerThatIsStillConnected(IssueBase.IssueState state)
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(ControllerId);
        TestEnvironment.ConnectRegisteredPlayer(Client, ControllerId);
        AddIssue(Server, notableId, state);
        SetOwner(notableId, ControllerId);

        PublishDisconnected(Server, OtherClient);

        Assert.True(HasIssue(Server, notableId));
        Assert.True(HasOwner(notableId));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Fact]
    public void PlayerDisconnected_KeepsATroopsIssueOfAnOwnerThatLeft()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(ControllerId);
        AddIssue(Server, notableId, IssueBase.IssueState.SolvingWithAlternativeSolution);
        SetOwner(notableId, ControllerId);

        PublishDisconnected(Server, Client);

        Assert.True(HasIssue(Server, notableId));
        Assert.True(HasOwner(notableId));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Fact]
    public void Clients_IgnoreBothEvents()
    {
        var notableId = TestEnvironment.CreateRegisteredObject<Hero>();
        AddIssue(Client, notableId, IssueBase.IssueState.SolvingWithQuestSolution);

        PublishServerStarted(Client);
        PublishDisconnected(Client, OtherClient);

        Assert.True(HasIssue(Client, notableId));
        Assert.Empty(Client.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    private sealed class TestDataStore : IDataStore
    {
        private readonly Dictionary<string, object> records;
        public bool IsSaving { get; }
        public bool IsLoading => !IsSaving;

        public TestDataStore(bool isSaving, Dictionary<string, object> records)
        {
            IsSaving = isSaving;
            this.records = records;
        }

        public bool SyncData<T>(string key, ref T data)
        {
            if (IsSaving)
            {
                records[key] = data!;
                return true;
            }
            if (!records.TryGetValue(key, out var value)) return false;
            data = (T)value;
            return true;
        }
    }
}
