using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>This map event is a practice battle. The server tells it to a player who entered the campaign, and to everyone in the
/// battle before its mission starts.</summary>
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
