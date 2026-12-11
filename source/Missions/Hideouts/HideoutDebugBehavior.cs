#if DEBUG
using Common;
using Common.Messaging;
using Missions.Battles;
using Missions.Services.Network;
using ProtoBuf;
using TaleWorlds.MountAndBlade;

namespace Missions.Hideouts;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkHideoutTeleportToBoss : IEvent
{
    [ProtoMember(1)] public string InstanceId { get; }

    public NetworkHideoutTeleportToBoss(string instanceId) => InstanceId = instanceId;
}

/// <summary>
/// Debug-only hideout cheats. Each client owns its hero's position, so every player moves its own hero.
/// </summary>
internal sealed class HideoutDebugBehavior : MissionLogic
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly CoopHideoutMissionLogic hideout;
    private CoopBattleController battle;

    public HideoutDebugBehavior(IBattleNetwork network, IMessageBroker broker, CoopHideoutMissionLogic hideout)
    {
        this.network = network;
        this.broker = broker;
        this.hideout = hideout;
        broker.Subscribe<NetworkHideoutTeleportToBoss>(HandleTeleportToBoss);
    }

    public override void AfterStart() => battle = Mission.GetMissionBehavior<CoopBattleController>();

    public bool RequestTeleportToBoss()
    {
        if (battle == null || hideout.Native.Boss?.IsActive() != true) return false;
        network.SendAll(new NetworkHideoutTeleportToBoss(battle.Session.InstanceId));
        TeleportToBoss();
        return true;
    }

    private void TeleportToBoss()
    {
        var boss = hideout.Native.Boss;
        var hero = Mission.MainAgent;
        if (boss?.IsActive() != true || hero?.IsActive() != true) return;
        int slot = HideoutBossSceneJoin.SlotOf(hero, hideout.PlayerHeroes, leader: null);
        hero.TeleportToPosition(HideoutBossSceneJoin.BesideBoss(boss.Position, boss.GetMovementDirection(), slot));
    }

    private void HandleTeleportToBoss(MessagePayload<NetworkHideoutTeleportToBoss> payload)
    {
        var message = payload.What;
        GameThread.RunSafe(() =>
        {
            if (battle != null && message.InstanceId == battle.Session.InstanceId)
                TeleportToBoss();
        });
    }

    public override void OnRemoveBehavior()
    {
        broker.Unsubscribe<NetworkHideoutTeleportToBoss>(HandleTeleportToBoss);
        base.OnRemoveBehavior();
    }
}
#endif
