using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.PlayerCaptivityService.Messages;

/// <summary>Clear a stale captor when the server lost the reference before release.</summary>
[ProtoContract]
internal readonly struct NetworkPlayerCaptorCleared : IEvent
{
    [ProtoMember(1)]
    public readonly string HeroId;

    public NetworkPlayerCaptorCleared(string heroId)
    {
        HeroId = heroId;
    }
}
