#if DEBUG
using Coop.Api.Commands;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.Villages.Commands;
using GameInterface.Utils.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Armies.Commands;

/// <summary>Stages two friendly factions on one side before a separate declaration of war.</summary>
public sealed class ArmyAttachedBattleFixtureCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly ITimeControlInterface time;
    private readonly IMessageBroker messageBroker;

    public ArmyAttachedBattleFixtureCommand(ICommandObjectResolver resolver, ITimeControlInterface time, IMessageBroker messageBroker)
    {
        this.resolver = resolver;
        this.time = time;
        this.messageBroker = messageBroker;
    }

    public string Prefix => "coop.debug.army";
    public string Name => "attached_battle";
    public string Description => "Stages a bandit battle with an AI leader, an attached player and another kingdom's player.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("settlement", "Army target in the follower's kingdom, such as town_ES1."),
        new ExpectedArgs("follower", "Controller id of the player joining the AI army."),
        new ExpectedArgs("ally", "Controller id of the second attacker from a kingdom at peace with the first."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (time.GetTimeControl() != TimeControlEnum.Pause)
            return CoopCommandResult.Fail("Pause a disposable campaign first.");
        if (!resolver.TryResolveSettlement(args[0], out var target, out var error) ||
            !MapEventDebugCommands.TryGetPlayerParty(args[1], requireReady: true, out var objects, out var follower, out error) ||
            !MapEventDebugCommands.TryGetPlayerParty(args[2], requireReady: true, out _, out var ally, out error))
            return CoopCommandResult.Fail(error);

        if (target.MapFaction is not Kingdom first || ally.MapFaction is not Kingdom second ||
            first == second || FactionManager.IsAtWarAgainstFaction(first, second))
            return CoopCommandResult.Fail("Choose a target and an ally in different kingdoms at peace.");
        if (!IsReadyOnLand(follower, first) || !IsReadyOnLand(ally, second))
            return CoopCommandResult.Fail("Need two idle land parties, the first in the target's kingdom.");

        var leader = MobileParty.AllLordParties.FirstOrDefault(p => !p.IsPlayerParty() && IsReadyOnLand(p, first));
        var bandit = MapEventDebugCommands.FindSharedBanditEnemy(first, second, follower.Position.ToVec2());
        if (leader == null || bandit == null)
            return CoopCommandResult.Fail("No idle AI leader or common bandit enemy.");

        foreach (var party in new[] { leader, ally, bandit })
        {
            party.Position = follower.Position;
            messageBroker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true));
        }

        first.CreateArmy(leader.LeaderHero, target, Army.ArmyTypes.Defender);
        var army = leader.Army;
        if (army == null || !objects.TryGetId(army, out var armyId))
            return CoopCommandResult.Fail("Army creation failed, discard this test campaign.");
        follower.Army = army;
        army.AddPartyToMergedParties(follower);

        StartBattleAction.Apply(leader.Party, bandit.Party);
        var battle = leader.MapEvent;
        if (battle?.IsFieldBattle != true || follower.AttachedTo != leader ||
            follower.MapEventSide != battle.AttackerSide || !objects.TryGetId(battle, out var eventId))
            return CoopCommandResult.Fail("Attached party did not enter a registered field battle, discard this test campaign.");

        StartBattleAction.Apply(ally.Party, bandit.Party);
        if (ally.MapEventSide != battle.AttackerSide)
            return CoopCommandResult.Fail("Second player did not join the attacking side, discard this test campaign.");

        return CoopCommandResult.Ok($"event={eventId} army={armyId} leader={resolver.DisplayId(leader)} follower={resolver.DisplayId(follower)} " +
            $"ally={resolver.DisplayId(ally)} first={resolver.DisplayId(first)} second={resolver.DisplayId(second)}");
    }

    private static bool IsReadyOnLand(MobileParty party, Kingdom faction) =>
        ArmyRemovalFixtureSetupCommand.IsIdleAlliedLord(party, faction) && MapEventDebugCommands.IsOnLand(party);
}
#endif
