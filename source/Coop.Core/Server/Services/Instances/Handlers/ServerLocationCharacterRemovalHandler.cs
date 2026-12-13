using Common;
using Common.Logging;
using Common.Messaging;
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

            var settlement = party.CurrentSettlement;
            if (settlement?.LocationComplex?.GetListOfLocations().Contains(location) != true)
            {
                Logger.Debug("NPC removal location {Location} is not in {Player}'s settlement", request.LocationId, player.ControllerId);
                return;
            }
            if (!LocationInstanceId.TryDerive(objectManager, settlement, location, out var instanceId)) return;
            if (!hostRegistry.TryGet(instanceId, out var host))
            {
                Logger.Debug("Ignoring NPC removal: no host for {Instance}", instanceId);
                return;
            }
            if (!missionManager.GetMembers().Contains((player.ControllerId, instanceId, peer)))
            {
                Logger.Debug("Ignoring NPC removal: {Player} is not in mission {Instance}", player.ControllerId, instanceId);
                return;
            }
            if (host.HostControllerId != player.ControllerId)
            {
                Logger.Warning("Ignoring NPC removal: {Player} is a member of {Instance} but not its host",
                    player.ControllerId, instanceId);
                return;
            }

            bool removed = roster.TryRemoveMissionNpc(location, request.EntryId, out var entry);
            if (!removed)
            {
                Logger.Debug("No synced NPC {Entry} in {Instance}", request.EntryId, instanceId);
                return;
            }
            messageBroker.Publish(location, new LocationCharacterRemoved(location, entry.Character, request.EntryId));
        }, context: nameof(Handle_NetworkRequestRemoveLocationCharacter));
    }
}
