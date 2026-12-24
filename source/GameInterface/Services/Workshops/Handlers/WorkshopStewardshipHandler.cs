using Common;
using Common.Network;
using Common.Network.Messages;
using Coop.Api.Messaging;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.GameMenus;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Workshops.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;

namespace GameInterface.Services.Workshops.Handlers;

internal sealed class WorkshopStewardshipHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly WorkshopManagement management;
    private readonly IMenuOptionsRefresher menuRefresher;

    public WorkshopStewardshipHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager,
        IPlayerManager playerManager, WorkshopManagement management, IMenuOptionsRefresher menuRefresher)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.management = management;
        this.menuRefresher = menuRefresher;

        messageBroker.Subscribe<RequestWorkshopStewardRole>(HandleRole);
        messageBroker.Subscribe<RequestWorkshopStewardAssignment>(HandleAssignment);
        messageBroker.Subscribe<NetworkWorkshopStewardshipSnapshot>(HandleSnapshot);
        messageBroker.Subscribe<PlayerConnectionStateChanged>(HandleConnectionChanged);
        messageBroker.Subscribe<WorkshopOwnerChanged>(HandleOwnerChanged);
        messageBroker.Subscribe<ClanManagementChanged>(HandleClanChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RequestWorkshopStewardRole>(HandleRole);
        messageBroker.Unsubscribe<RequestWorkshopStewardAssignment>(HandleAssignment);
        messageBroker.Unsubscribe<NetworkWorkshopStewardshipSnapshot>(HandleSnapshot);
        messageBroker.Unsubscribe<PlayerConnectionStateChanged>(HandleConnectionChanged);
        messageBroker.Unsubscribe<WorkshopOwnerChanged>(HandleOwnerChanged);
        messageBroker.Unsubscribe<ClanManagementChanged>(HandleClanChanged);
    }

    private void HandleRole(MessagePayload<RequestWorkshopStewardRole> payload)
    {
        if (ModInformation.IsClient) return;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetSenderHero(payload.Who, out var leader) ||
                !objectManager.TryGetObjectWithLogging<Hero>(payload.What.MemberId, out var member)) return;

            management.SetRole(leader, member, payload.What.Grant);
        });
    }

    private void HandleAssignment(MessagePayload<RequestWorkshopStewardAssignment> payload)
    {
        if (ModInformation.IsClient) return;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetSenderHero(payload.Who, out var leader) ||
                !objectManager.TryGetObjectWithLogging<Hero>(payload.What.MemberId, out var member) ||
                !objectManager.TryGetObjectWithLogging<Workshop>(payload.What.WorkshopId, out var workshop)) return;

            management.SetAssignment(leader, member, workshop, payload.What.Assign);
        });
    }

    private void HandleSnapshot(MessagePayload<NetworkWorkshopStewardshipSnapshot> payload)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            management.ApplySnapshot(payload.What);
            menuRefresher.RefreshMenuOptions(Campaign.Current?.CurrentMenuContext);
        });
    }

    private void HandleConnectionChanged(MessagePayload<PlayerConnectionStateChanged> payload)
    {
        if (ModInformation.IsServer)
            GameThread.RunSafe(() => network.SendAll(management.CreateSnapshot()));
    }

    private void HandleOwnerChanged(MessagePayload<WorkshopOwnerChanged> payload)
    {
        if (ModInformation.IsServer)
            GameThread.RunSafe(() => management.OnOwnerChanged(payload.What.Workshop, payload.What.OldOwner));
    }

    private void HandleClanChanged(MessagePayload<ClanManagementChanged> payload)
    {
        if (ModInformation.IsServer && payload.What.Clan is Clan clan &&
            (payload.What.Sections & ClanManagementRefresh.Members) != 0)
            GameThread.RunSafe(() => management.RemoveDepartedStewards(clan));
    }
}
