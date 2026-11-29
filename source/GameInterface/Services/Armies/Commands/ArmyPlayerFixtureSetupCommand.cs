#if DEBUG
using Common;
using Common.Commands;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using Newtonsoft.Json;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Armies.Commands;

/// <summary>
/// Stages a player-led army with two allied lord parties attached, so a save can carry it into a battle.
/// </summary>
public sealed class ArmyPlayerFixtureSetupCommand : ICoopCommand
{
    private readonly IObjectManager objectManager;
    private readonly ITimeControlInterface timeControl;
    private readonly ICommandObjectResolver resolver;
    private readonly IPlayerManager playerManager;

    public ArmyPlayerFixtureSetupCommand(
        IObjectManager objectManager,
        ITimeControlInterface timeControl,
        ICommandObjectResolver resolver,
        IPlayerManager playerManager)
    {
        this.objectManager = objectManager;
        this.timeControl = timeControl;
        this.resolver = resolver;
        this.playerManager = playerManager;
    }

    public string Prefix => "coop.debug.army";
    public string Name => "player_fixture_setup";
    public string Description => "Stages a player-led army with two allied lord parties attached in a disposable paused campaign.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("controllerId", "The controller id of the player who leads the army, such as testclient."),
        new ExpectedArgs("settlementId", "Settlement name or id whose kingdom supplies the lords, such as town_ES1 or Danustica; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (ModInformation.IsClient || args.Count != 2 || timeControl.GetTimeControl() != TimeControlEnum.Pause)
            return Failed("Run on the paused server with a controller id and one settlement name or id.");
        if (!playerManager.TryGetPlayer(args[0], out var player) ||
            !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var leader))
            return Failed($"No registered party for controller {args[0]}.");
        if (leader.LeaderHero == null || leader.Army != null || leader.MapEvent != null || leader.CurrentSettlement != null)
            return Failed("The player must lead their own party outside an army, battle and settlement.");
        if (!resolver.TryResolveSettlement(args[1], out var settlement, out var error))
            return Failed(error);
        if (settlement.MapFaction is not Kingdom kingdom)
            return Failed("The settlement must resolve to a kingdom.");

        var members = MobileParty.AllLordParties.Where(p => p.IsActive && p.MapFaction == kingdom
            && p.LeaderHero != null && !p.IsPlayerParty() && p.Army == null && p.AttachedTo == null
            && p.AttachedParties.Count == 0 && p.MapEvent == null && p.CurrentSettlement == null
            && p.BesiegerCamp == null && objectManager.TryGetId(p, out _))
            .OrderBy(p => p.StringId, StringComparer.Ordinal).Take(2).ToArray();
        if (members.Length != 2)
            return Failed("Need two clean registered allied lord parties. No state was changed.");

        // Setup uses vanilla with patches live so the fixture objects retain network identities.
        kingdom.CreateArmy(leader.LeaderHero, settlement, Army.ArmyTypes.Defender);
        var army = leader.Army;
        if (army == null || !objectManager.TryGetId(army, out var armyId))
            return Failed("Fixture army was not registered; discard this test campaign.");
        foreach (var member in members)
        {
            member.Position = leader.Position;
            member.Army = army;
            army.AddPartyToMergedParties(member);
        }

        objectManager.TryGetId(leader, out var leaderId);
        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            armyId, armyName = army.Name.ToString(), leaderId, leaderStringId = leader.StringId,
            memberIds = members.Select(m => objectManager.TryGetId(m, out var id) ? id : null).ToArray(),
            memberStringIds = members.Select(m => m.StringId).ToArray(),
            memberNames = members.Select(m => m.Name.ToString()).ToArray(),
            troops = army.TotalManCount,
        }));
    }

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}
#endif
