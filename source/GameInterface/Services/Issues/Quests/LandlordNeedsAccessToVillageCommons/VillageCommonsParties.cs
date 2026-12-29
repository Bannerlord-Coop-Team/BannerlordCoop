using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Tracks the escort and its pursuers and sends their ids only to the owner.</summary>
internal interface IVillageCommonsParties
{
    void TrackAndSend(Quest quest);
    void Remove(Quest quest);
}

/// <inheritdoc cref="IVillageCommonsParties"/>
internal class VillageCommonsParties : IVillageCommonsParties
{
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly IPlayerManager players;
    private readonly IQuestPartyCleanup cleanup;

    public VillageCommonsParties(INetwork network, IObjectManager objects,
        IIssueOwnerResolver owners, IPlayerManager players, IQuestPartyCleanup cleanup)
    {
        this.network = network;
        this.objects = objects;
        this.owners = owners;
        this.players = players;
        this.cleanup = cleanup;
    }

    public void Remove(Quest quest)
    {
        var herders = quest._herdersMobileParty;
        var rival = quest._rivalMobileParty;
        // Dismissal can run while the quest is ongoing. Destruction must not trigger another ending.
        quest._herdersMobileParty = null;
        quest._rivalMobileParty = null;
        cleanup.RemoveWhenFree(herders);
        cleanup.RemoveWhenFree(rival);
    }

    public void TrackAndSend(Quest quest)
    {
        cleanup.Track(quest._herdersMobileParty);
        cleanup.Track(quest._rivalMobileParty);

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
