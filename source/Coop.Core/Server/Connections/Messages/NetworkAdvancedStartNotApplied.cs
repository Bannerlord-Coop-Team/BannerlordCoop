using Coop.Api.Messaging;
using ProtoBuf;

namespace Coop.Core.Server.Connections.Messages;

/// <summary>
/// Tells a joiner that the server couldn't apply the start they picked, so they have the default start.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public record NetworkAdvancedStartNotApplied : IEvent
{
}
