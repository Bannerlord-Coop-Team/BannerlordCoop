using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>
/// Server to one player, when they enter the campaign and before the answer to a join request: the map event is a practice battle.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkPracticeBattleMarked : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    public NetworkPracticeBattleMarked(string mapEventId)
    {
        MapEventId = mapEventId;
    }
}
