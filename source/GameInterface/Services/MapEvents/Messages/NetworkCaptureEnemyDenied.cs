using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Sent by the server when a player can't end the battle by capturing the enemy.</summary>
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
    /// <summary>A mission or simulation owns the battle.</summary>
    BattleUnderway
}
