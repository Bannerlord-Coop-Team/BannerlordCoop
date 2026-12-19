using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents.Messages.Start;

/// <summary>
/// [Client -&gt; Server] Asks the server to start the battle for a map event in a given mode (0 = live mission,
/// 1 = auto-resolve simulation; see <c>BattleStartMode</c>). The owning mode handler gates it against
/// <c>ServerBattleModeArbiter</c>, sets the battle up if accepted, and answers with <see cref="NetworkBattleStartReply"/>.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkBattleStartRequest : ICommand
{
    [ProtoMember(1)]
    public readonly string RequestId;

    [ProtoMember(2)]
    public readonly int Mode;

    [ProtoMember(3)]
    public readonly string MapEventId;

    [ProtoMember(4)]
    public readonly string AttackerPartyId;

    /// <summary>
    /// Scene index of the requester's map patch at the battle position, or null when it sent none.
    /// <see cref="MapPatch"/> rebuilds the patch.
    /// </summary>
    [ProtoMember(5)]
    public readonly int? MapPatchSceneIndex;

    [ProtoMember(6)]
    public readonly Vec2 MapPatchCoordinates;

    public NetworkBattleStartRequest(string requestId, int mode, string mapEventId, string attackerPartyId,
        MapPatchData? mapPatch = null)
    {
        RequestId = requestId;
        Mode = mode;
        MapEventId = mapEventId;
        AttackerPartyId = attackerPartyId;
        MapPatchSceneIndex = mapPatch?.sceneIndex;
        MapPatchCoordinates = mapPatch?.normalizedCoordinates ?? default;
    }

    /// <summary>The requester's map patch rebuilt from the wire fields, or null when it sent none.</summary>
    public MapPatchData? MapPatch => MapPatchSceneIndex is int sceneIndex
        ? new MapPatchData { sceneIndex = sceneIndex, normalizedCoordinates = MapPatchCoordinates }
        : null;
}
