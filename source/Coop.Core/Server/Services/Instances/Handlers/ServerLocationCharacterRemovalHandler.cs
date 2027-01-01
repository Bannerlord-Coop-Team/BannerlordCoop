using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Hosting;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Missions;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace Coop.Core.Server.Services.Instances.Handlers;

/// <summary>Accepts synced NPC removals only from the current host of the sender's location mission.</summary>
internal sealed class ServerLocationCharacterRemovalHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServerLocationCharacterRemovalHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IMissionManager missionManager;
    private readonly ILocationHostRegistry hostRegistry;
    private readonly ILocationNpcRoster roster;

    public ServerLocationCharacterRemovalHandler(IMessageBroker messageBroker, IObjectManager objectManager,
        IPlayerManager playerManager, IMissionManager missionManager,
        ILocationHostRegistry hostRegistry, ILocationNpcRoster roster)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.missionManager = missionManager;
        this.hostRegistry = hostRegistry;
        this.roster = roster;

        messageBroker.Subscribe<NetworkRequestRemoveLocationCharacter>(Handle_NetworkRequestRemoveLocationCharacter);
    }

    public void Dispose() =>
        messageBroker.Unsubscribe<NetworkRequestRemoveLocationCharacter>(Handle_NetworkRequestRemoveLocationCharacter);

    private void Handle_NetworkRequestRemoveLocationCharacter(MessagePayload<NetworkRequestRemoveLocationCharacter> payload)
    {
        if (payload.Who is not NetPeer peer) return;
        var request = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetCurrentPlayer(peer, out var player))
            {
                Logger.Debug("Ignoring NPC removal from stale or unregistered peer {Peer}", peer);
                return;
            }
            if (!objectManager.TryGetObjectWithLogging(player.MobilePartyId, out MobileParty party)) return;
            if (!objectManager.TryGetObjectWithLogging(request.LocationId, out Location location)) return;

            if (!LocationInstanceId.TryDerive(objectManager, party.CurrentSettlement, location, out var instanceId))
            {
                Logger.Information("Ignoring NPC removal: cannot derive mission instance for {Player} at {Location}",
                    player.ControllerId, request.LocationId);
                return;
            }
            if (!hostRegistry.TryGet(instanceId, out var host))
            {
                Logger.Information("Ignoring NPC removal: no host for {Instance}", instanceId);
                return;
            }
            bool isMember = missionManager.TryGetControllers(instanceId, out var members) &&
                members.Contains(player.ControllerId);
            if (!isMember)
            {
                Logger.Information("Ignoring NPC removal: {Player} is not in mission {Instance}",
                    player.ControllerId, instanceId);
                return;
            }
            if (host.HostControllerId != player.ControllerId)
            {
                Logger.Warning("Ignoring NPC removal: {Player} is a member of {Instance} but not its host",
                    player.ControllerId, instanceId);
                return;
            }

            if (!roster.TryRemoveMissionNpc(location, request.EntryId))
            {
                Logger.Information("Ignoring NPC removal: no synced NPC {Entry} in {Instance}", request.EntryId, instanceId);
            }
        }, context: nameof(Handle_NetworkRequestRemoveLocationCharacter));
    }
}
