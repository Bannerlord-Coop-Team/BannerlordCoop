using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Sends party bindings only to the player who accepted the escort.</summary>
internal interface IVillageCommonsParties
{
    void Send(Quest quest);
}

/// <summary>Publishes party ids after the server creates each party.</summary>
internal class VillageCommonsParties : IVillageCommonsParties
{
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly IPlayerManager players;

    public VillageCommonsParties(INetwork network, IObjectManager objects,
        IIssueOwnerResolver owners, IPlayerManager players)
    {
        this.network = network;
        this.objects = objects;
        this.owners = owners;
        this.players = players;
    }

    public void Send(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetIdWithLogging(issue.IssueOwner, out var giverId) ||
            !owners.TryGetOwnerControllerId(issue, out var controllerId) ||
            !players.TryGetPeer(controllerId, out var peer) ||
            !objects.TryGetIdWithLogging(quest._herdersMobileParty, out var herdersId)) return;

        string rivalId = null;
        if (quest._rivalMobileParty != null && !objects.TryGetIdWithLogging(quest._rivalMobileParty, out rivalId)) return;
        network.Send(peer, new NetworkVillageCommonsParties(giverId, issue.StringId, herdersId, rivalId));
    }
}
