using Common.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// The join encounter options ("Help the attackers" / "Help the defenders") can be refreshed on a client before
/// the server has set the battle up there, with no encountered party or a side with no leader party yet. Native
/// <c>PlayerEncounter.EncounteredBattle</c> and the leader reads throw then, so the refresh must refuse the option.
/// </summary>
public class EncounterJoinOptionTests : MapEventTestBase
{
    private const string HelpAttackersCondition = "game_menu_join_encounter_help_attackers_on_condition";
    private const string HelpDefendersCondition = "game_menu_join_encounter_help_defenders_on_condition";

    public EncounterJoinOptionTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(HelpAttackersCondition)]
    [InlineData(HelpDefendersCondition)]
    public void JoinCondition_BeforeEncounteredPartyIsSet_IsRefusedInsteadOfThrowing(string conditionName)
    {
        var client = Clients.First();
        SetMockPlayerEncounter(client);

        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current._encounteredParty);

            var (shown, args) = InvokeJoinCondition(conditionName);

            Assert.False(shown);
            Assert.False(args.IsEnabled);
            Assert.Equal("Waiting for the server to set up the battle.", args.Tooltip?.ToString());
        }, MapEventDisabledMethods);
    }

    /// <summary>A client's map event sides and their leader parties arrive after the battle itself, and vanilla
    /// reads the leader of the side not being joined.</summary>
    [Theory]
    [InlineData(HelpAttackersCondition, BattleSideEnum.Defender)]
    [InlineData(HelpDefendersCondition, BattleSideEnum.Attacker)]
    public void JoinCondition_BeforeLeaderPartyArrives_IsRefusedInsteadOfThrowing(string conditionName, BattleSideEnum unsetSide)
    {
        var client = Clients.First();
        var ctx = CreateServerMapEvent();
        SetMockPlayerEncounter(client, ctx.AttackerPartyId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            Assert.Same(mapEvent, PlayerEncounter.EncounteredBattle);
            using (new AllowedThread())
                mapEvent.GetMapEventSide(unsetSide).LeaderParty = null;

            var (shown, args) = InvokeJoinCondition(conditionName);

            Assert.False(shown);
            Assert.False(args.IsEnabled);
            Assert.Equal("Waiting for the server to set up the battle.", args.Tooltip?.ToString());
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(HelpAttackersCondition, false)]
    [InlineData(HelpDefendersCondition, false)]
    [InlineData(HelpAttackersCondition, true)]
    [InlineData(HelpDefendersCondition, true)]
    public void JoinCondition_WhileJoinOrCancelIsOpen_DisablesOptionWithTooltip(string conditionName, bool cancelled)
    {
        var client = Clients.First();
        var ctx = CreateServerMapEvent();
        SetMockPlayerEncounter(client, ctx.AttackerPartyId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            var mainParty = Campaign.Current.MainParty.Party;
            var joinRequests = client.Resolve<IBattleJoinRequestTracker>();
            Assert.True(joinRequests.TryStart(mainParty, mapEvent, ctx.MapEventId, "req-1"));
            if (cancelled)
                Assert.True(joinRequests.TryCancel(mainParty, mapEvent, out _, out _));

            var (shown, args) = InvokeJoinConditionPostfix(conditionName);

            Assert.True(shown);
            Assert.False(args.IsEnabled);
            Assert.Equal(JoinEncounterConditionPatch.JoinRequestPendingTooltip.ToString(), args.Tooltip?.ToString());

            if (cancelled)
                Assert.True(joinRequests.EndCancelled("req-1"));
            else
                Assert.True(joinRequests.TryComplete(mainParty, "req-1"));

            var (shownAfter, argsAfter) = InvokeJoinConditionPostfix(conditionName);
            Assert.True(shownAfter);
            Assert.True(argsAfter.IsEnabled);
        }, MapEventDisabledMethods);
    }

    /// <summary>Runs the real (Harmony patched) join condition in the calling instance's scope.</summary>
    private static (bool shown, MenuCallbackArgs args) InvokeJoinCondition(string conditionName)
    {
        var behavior = new EncounterGameMenuBehavior();
        var args = new MenuCallbackArgs((MenuContext)null, null);

        var method = AccessTools.Method(typeof(EncounterGameMenuBehavior), conditionName);
        Assert.NotNull(method);

        var shown = (bool)method.Invoke(behavior, new object[] { args });
        return (shown, args);
    }

    private static (bool shown, MenuCallbackArgs args) InvokeJoinConditionPostfix(string conditionName)
    {
        var originalMethod = AccessTools.Method(typeof(EncounterGameMenuBehavior), conditionName);
        Assert.NotNull(originalMethod);

        var postfix = AccessTools.Method(typeof(JoinEncounterConditionPatch), "Postfix");
        Assert.NotNull(postfix);

        var args = new MenuCallbackArgs((MenuContext)null!, null) { IsEnabled = true };
        var invocationArgs = new object[] { originalMethod, args, true };
        postfix.Invoke(null, invocationArgs);
        return ((bool)invocationArgs[2], args);
    }
}
