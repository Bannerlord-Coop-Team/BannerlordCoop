using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Sent by the server when an enemy can't be captured because it can still fight or the battle is being fought.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkCaptureEnemyDenied : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    [ProtoMember(2)]
    public readonly CaptureEnemyDeniedReason Reason;

    public NetworkCaptureEnemyDenied(string mapEventId, CaptureEnemyDeniedReason reason)
    {
        MapEventId = mapEventId;
        Reason = reason;
    }
}

public enum CaptureEnemyDeniedReason
{
    EnemyCanFight,
    MissionUnderway,
    SimulationUnderway,
}
