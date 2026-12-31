using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Weather.Messages;

/// <summary>One changed cell or the full grid, in the weather model's row-major cache order.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkWeatherUpdate : IMessage
{
    [ProtoMember(1)]
    public readonly int StartIndex;

    [ProtoMember(2)]
    public readonly byte[] Events;

    public NetworkWeatherUpdate(int startIndex, byte[] events)
    {
        StartIndex = startIndex;
        Events = events;
    }
}
