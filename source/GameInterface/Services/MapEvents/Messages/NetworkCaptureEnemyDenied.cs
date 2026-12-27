using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Sent by the server when an enemy can't be captured because it can still fight or the battle is being fought.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkCaptureEnemyDenied : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    /// <summary>Whether the enemy can still fight; otherwise a mission or simulation owns the battle.</summary>
    [ProtoMember(2)]
    public readonly bool EnemyCanFight;

    public NetworkCaptureEnemyDenied(string mapEventId, bool enemyCanFight)
    {
        MapEventId = mapEventId;
        EnemyCanFight = enemyCanFight;
    }
}
