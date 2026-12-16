using Coop.Api.Messaging;

namespace Coop.Api;

/// <summary>
/// Published on a client, on the game thread, once it has finished loading into the campaign, including after a
/// reconnect. Use it to ask the server for state the client needs. The server publishes <see cref="PlayerJoined"/>
/// for the same moment.
/// </summary>
public sealed record ClientJoined : IEvent;
