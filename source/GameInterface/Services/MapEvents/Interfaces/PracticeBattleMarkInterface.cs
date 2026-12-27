using Common.Network;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Interfaces;

/// <summary>[Server] Marks are not saved, so a player who enters the campaign has none.</summary>
public interface IPracticeBattleMarkInterface : IGameAbstraction
{
    /// <summary>Sends the player the mark of every running practice battle, to come back into or to join. A battle that starts
    /// later brings its mark along.</summary>
    void SendMarks(NetPeer peer);
}

/// <inheritdoc cref="IPracticeBattleMarkInterface"/>
internal class PracticeBattleMarkInterface : IPracticeBattleMarkInterface
{
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;

    public PracticeBattleMarkInterface(INetwork network, IObjectManager objectManager, IPracticeBattleRegistry practiceBattleRegistry)
    {
        this.network = network;
        this.objectManager = objectManager;
        this.practiceBattleRegistry = practiceBattleRegistry;
    }

    public void SendMarks(NetPeer peer) => SendMarks(peer, Campaign.Current.MapEventManager.MapEvents);

    internal void SendMarks(NetPeer peer, IEnumerable<MapEvent> runningBattles)
    {
        foreach (var mapEvent in runningBattles.Where(practiceBattleRegistry.IsPractice))
        {
            if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
                network.Send(peer, new NetworkPracticeBattleMarked(mapEventId));
        }
    }
}
