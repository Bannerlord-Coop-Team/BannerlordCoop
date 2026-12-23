using Coop.Api.Commands;
using Common.Network;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Inventory.Messages;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Commands;

/// <summary>Sells the owner's loaned goods like an applied market trade, so a run can reach each way of settling.</summary>
internal sealed class ArtOfTradeSellCoopCommand : ICoopCommand
{
    private readonly IPlayerManager players;
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly INetwork network;

    public ArtOfTradeSellCoopCommand(IPlayerManager players, IObjectManager objects, IIssueOwnerResolver owners, INetwork network)
    {
        this.players = players;
        this.objects = objects;
        this.owners = owners;
        this.network = network;
    }

    public string Prefix => "coop.debug.issues.art_of_trade";
    public string Name => "sell";
    public string Description => "Takes goods from the owner's party, pays them and sends the owner the trade, like a market sale.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("controller_id", "The quest owner's controller id."),
        new ExpectedArgs("count", "How many of the loaned goods are sold."),
        new ExpectedArgs("denars", "What the whole sale pays."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!CommandHelpers.IsServerOnlyCommand(out var error, "coop.debug.issues.art_of_trade.sell")) return Failed(error);
        var controllerId = args[0];
        if (!int.TryParse(args[1], out var count) || count <= 0 || !int.TryParse(args[2], out var denars) || denars < 0)
            return Failed("count must be positive and denars not negative.");
        if (!players.TryGetPlayer(controllerId, out var player) || !players.TryGetPeer(controllerId, out var peer) ||
            !objects.TryGetObject<Hero>(player.HeroId, out var hero) || !objects.TryGetObject<MobileParty>(player.MobilePartyId, out var party))
            return Failed($"No connected player {controllerId}.");

        var quest = Campaign.Current.IssueManager.Issues.Values.Select(issue => issue.IssueQuest).OfType<Quest>()
            .FirstOrDefault(candidate => owners.TryGetOwnerControllerId(IssueManager.GetIssueOfQuest(candidate), out var owner) && owner == controllerId);
        if (quest == null) return Failed($"{controllerId} owns no The Art of the Trade quest.");

        var item = quest._selectedItemObject;
        if (party.ItemRoster.GetItemNumber(item) < count) return Failed($"{controllerId} carries fewer than {count} {item.Name}.");
        if (!objects.TryGetId(item, out var itemId)) return Failed($"{item.Name} has no network id.");

        party.ItemRoster.AddToCounts(item, -count);
        GiveGoldAction.ApplyBetweenCharacters(null, hero, denars);
        network.Send(peer, new NetworkTradeCompleted(Array.Empty<(ItemRosterElementData, int)>(),
            new[] { (new ItemRosterElementData(new ItemObjectData(itemId, null, true), count), denars) }, true));

        return new CoopCommandResult(true, $"ART_OF_TRADE_SOLD owner={controllerId} item={itemId} count={count} denars={denars} " +
            $"carried={party.ItemRoster.GetItemNumber(item)} target={quest._targetDenarsToAchieve} goods={quest._selectedItemObjectCount}");
    }

    private static CoopCommandResult Failed(string text) => new CoopCommandResult(false, text, "command_failed");
}
