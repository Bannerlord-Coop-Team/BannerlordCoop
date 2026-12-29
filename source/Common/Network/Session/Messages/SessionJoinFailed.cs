using Coop.Api.Messaging;

namespace Common.Network.Session.Messages;

/// <summary>
/// A discovery-initiated join could not produce usable join info.
/// </summary>
public record SessionJoinFailed : IEvent
{
    public SessionJoinFailureReason Reason { get; }

    /// <summary>The host's advertised mod version; set only for <see cref="SessionJoinFailureReason.ModVersionMismatch"/>.</summary>
    public string HostModVersion { get; }

    public SessionJoinFailed(SessionJoinFailureReason reason, string hostModVersion = null)
    {
        Reason = reason;
        HostModVersion = hostModVersion;
    }
}
