using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Resolvers;

internal class IssueOwnerResolver : IIssueOwnerResolver
{
    private readonly IObjectManager objectManager;
    private readonly IIssueOwnershipRegistry ownership;
    private readonly IPlayerManager playerManager;
    private readonly IControllerIdProvider controller;

    public IssueOwnerResolver(
        IObjectManager objectManager,
        IIssueOwnershipRegistry ownership,
        IPlayerManager playerManager,
        IControllerIdProvider controller)
    {
        this.objectManager = objectManager;
        this.ownership = ownership;
        this.playerManager = playerManager;
        this.controller = controller;
    }

    public bool TryResolveOwnerHero(IssueBase issue, out Hero ownerHero)
    {
        ownerHero = null;

        return TryResolveOwnerPlayer(issue, out var player) &&
            objectManager.TryGetObject(player.HeroId, out ownerHero);
    }

    public bool TryResolveOwnerParty(IssueBase issue, out MobileParty ownerParty)
    {
        ownerParty = null;
        return TryResolveOwnerPlayer(issue, out var player) &&
            objectManager.TryGetObjectWithLogging(player.MobilePartyId, out ownerParty);
    }

    public bool TryResolveRequestingOwner(IssueBase issue, NetPeer peer, out string controllerId, out Hero ownerHero, out MobileParty ownerParty)
    {
        controllerId = null;
        ownerHero = null;
        ownerParty = null;

        if (!playerManager.TryGetPlayer(peer, out var player) ||
            !TryGetOwnerControllerId(issue, out var ownerId) || ownerId != player.ControllerId) return false;

        if (!objectManager.TryGetObjectWithLogging(player.HeroId, out ownerHero) ||
            !objectManager.TryGetObjectWithLogging(player.MobilePartyId, out ownerParty)) return false;

        controllerId = ownerId;
        return true;
    }

    private bool TryResolveOwnerPlayer(IssueBase issue, out Player player)
    {
        player = null;
        return TryGetOwnerControllerId(issue, out var controllerId) &&
            playerManager.TryGetPlayer(controllerId, out player);
    }

    public bool TryGetOwnerControllerId(IssueBase issue, out string controllerId)
    {
        controllerId = null;

        if (!objectManager.TryGetId(issue.IssueOwner, out var issueOwnerId))
        {
            return false;
        }

        return ownership.TryGetOwner(issueOwnerId, issue.StringId, out controllerId);
    }

    public bool IsLocalOwner(IssueBase issue) =>
        TryGetOwnerControllerId(issue, out var owner) && owner == controller.ControllerId;
}
