using E2E.Tests.Util;
using Common.Util;
using E2E.Tests.Environment;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Tests.Utils;
using HarmonyLib;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

/// <summary>Checks shared world-event routing and cached absent listeners.</summary>
public class QuestWorldEventRelayTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;

    public QuestWorldEventRelayTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(environment);
    }

    public void Dispose() => environment.Dispose();

    [Theory]
    [InlineData(MapEvent.BattleTypes.IsForcingSupplies, 1)]
    [InlineData(MapEvent.BattleTypes.IsForcingVolunteers, 1)]
    [InlineData(MapEvent.BattleTypes.FieldBattle, 0)]
    [InlineData(MapEvent.BattleTypes.Raid, 0)]
    public void OnlyCoercionMapEventsReachTheQuest(MapEvent.BattleTypes battleType, int expected)
    {
        scenario.Server.Call(() =>
        {
            var quest = AttachListenerQuest();
            var mapEvent = (MapEvent)RuntimeHelpers.GetUninitializedObject(typeof(MapEvent));
            mapEvent.SetBattleType(battleType);

            // Isolate the relay from unrelated dispatcher listeners that require a fully staged battle.
            typeof(QuestWorldEventRelayPatches).GetMethod("OnMapEventStartedPostfix", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object?[] { mapEvent, null, null });

            Assert.Equal(expected, quest.MapEvents);
        });
    }

    [Fact]
    public void HeroDeathRelayInvokesTheMatchingListenerOnceAsOwner()
    {
        scenario.Server.Call(() =>
        {
            var quest = AttachListenerQuest();
            typeof(QuestWorldEventRelayPatches).GetMethod("OnHeroKilledPostfix", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object?[] { quest.QuestGiver, null, KillCharacterAction.KillCharacterActionDetail.None, false });

            Assert.Equal(1, quest.Deaths);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CaptureRelayUsesTheOwnersRegisteredPartyOrNoPartyAndRestoresTheCaller(bool partyRegistered)
    {
        scenario.Server.Call(() =>
        {
            var quest = AttachListenerQuest();
            var owner = scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var ownerParty = owner.PartyBelongedTo;
            var captor = scenario.Server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
            var captorParty = captor.PartyBelongedTo;
            using (new AllowedThread())
            {
                owner.PartyBelongedTo = null;
                owner._heroState = Hero.CharacterStates.Prisoner;
                owner.PartyBelongedToAsPrisoner = captorParty.Party;
            }
            if (!partyRegistered) Assert.True(scenario.Server.ObjectManager.Remove(ownerParty));

            using (new MainHeroSubstitutionScope(captor, captorParty))
            {
                CampaignEventDispatcher.Instance.OnHeroPrisonerTaken(captorParty.Party, owner);

                var call = Assert.Single(quest.Captures);
                Assert.Same(owner, call.Hero);
                Assert.Same(partyRegistered ? ownerParty : null, call.Party);
                Assert.Same(captor, Hero.MainHero);
                Assert.Same(captorParty, MobileParty.MainParty);
            }
        });
    }

    [Fact]
    public void MissingListenerIsRecordedAndSkippedOnSubsequentEvents()
    {
        scenario.Server.Call(() =>
        {
            AttachListenerQuest();
            var relay = scenario.Server.Resolve<IQuestEventRelay>();
            relay.Relay("AbsentListener", Type.EmptyTypes);
            relay.Relay("AbsentListener", Type.EmptyTypes);

            var missing = (ConcurrentDictionary<(Type, string), byte>)typeof(QuestEventRelay)
                .GetField("MissingListeners", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            Assert.True(missing.ContainsKey((typeof(ListenerQuest), "AbsentListener")));
        });
    }

    [Fact]
    public void MapEventStartedKeepsSharedAndRequiredNonForcingRelays()
    {
        scenario.Server.Call(() =>
        {
            var method = AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted));
            var patches = Harmony.GetPatchInfo(method);

            Assert.Contains(patches.Postfixes, patch => patch.PatchMethod.DeclaringType?.Name == "QuestWorldEventRelayPatches");
            Assert.Contains(patches.Postfixes, patch => patch.PatchMethod.DeclaringType?.Name == "LadysKnightOutEventPatches");
            Assert.Contains(patches.Postfixes, patch => patch.PatchMethod.DeclaringType?.Name == "LesserNobleRevoltWorldEventPatches");
            Assert.DoesNotContain(patches.Postfixes, patch =>
                new[] { "MerchantOutlawsEventPatches", "VillageNeedsToolsWorldEventPatches" }
                    .Contains(patch.PatchMethod.DeclaringType?.Name));
        });
    }

    private ListenerQuest AttachListenerQuest()
    {
        Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var giver));
        Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(scenario.OwnerHeroId, out var owner));
        Assert.True(scenario.Server.ObjectManager.TryGetObject<MobileParty>(scenario.OwnerPartyId, out var party));
        using (new AllowedThread()) owner.PartyBelongedTo = party;
        var quest = new ListenerQuest(giver, owner);
        giver.Issue.IssueQuest = quest;
        Assert.True(scenario.Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
        return quest;
    }

    /// <summary>Records the exact owner context in which shared listeners execute.</summary>
    private sealed class ListenerQuest : UnstartedQuest
    {
        private readonly Hero expectedOwner;
        public int Deaths { get; private set; }
        public int MapEvents { get; private set; }
        public List<(Hero Hero, MobileParty? Party)> Captures { get; } = new();

        public ListenerQuest(Hero giver, Hero expectedOwner) : base("relay_quest", giver) => this.expectedOwner = expectedOwner;

        private void OnHeroPrisonerTaken(PartyBase capturer, Hero prisoner)
        {
            Captures.Add((Hero.MainHero, MobileParty.MainParty));
        }

        private void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool showNotification)
        {
            Assert.Same(expectedOwner, Hero.MainHero);
            Deaths++;
        }

        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
        {
            Assert.Same(expectedOwner.PartyBelongedTo, MobileParty.MainParty);
            MapEvents++;
        }
    }
}
