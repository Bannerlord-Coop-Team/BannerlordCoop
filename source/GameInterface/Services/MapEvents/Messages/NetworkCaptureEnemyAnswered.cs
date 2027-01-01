using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>
/// Sent by the server when it is done with a "Capture the enemy." click, whatever came of it. Until then the player can't
/// use the encounter menu.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkCaptureEnemyAnswered : ICommand
{
    /// <summary>Why the server refused, or null when the battle is won or was already over.</summary>
    [ProtoMember(1)]
    public readonly CaptureEnemyDeniedReason? DeniedReason;

    public NetworkCaptureEnemyAnswered(CaptureEnemyDeniedReason? deniedReason)
    {
        DeniedReason = deniedReason;
    }
}

public enum CaptureEnemyDeniedReason
{
    EnemyCanFight,
    MissionUnderway,
    SimulationUnderway,
}
