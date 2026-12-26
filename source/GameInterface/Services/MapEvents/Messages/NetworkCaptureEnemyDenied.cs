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
    public readonly BattleConclusionDeniedReason Reason;

    public NetworkCaptureEnemyDenied(string mapEventId, BattleConclusionDeniedReason reason)
    {
        MapEventId = mapEventId;
        Reason = reason;
    }
}
