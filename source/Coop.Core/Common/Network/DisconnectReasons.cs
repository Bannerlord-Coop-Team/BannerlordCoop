using Common.Network;

namespace Coop.Core.Common.Network;

/// <summary>
/// The reason codes the server sends with a disconnect, which the client reads back to show why it was dropped. A
/// code can carry the server owner's own reason (<see cref="IDisconnectReasonFormat"/>), shown below its sentence.
/// </summary>
internal static class DisconnectReasons
{
    public const string JoinReplayAppliedTimeout = "JoinReplayAppliedTimeout";
    public const string JoinBaselineLimit = "JoinBaselineLimit";
    public const string JoinReplayQueueLimit = "JoinReplayQueueLimit";
    public const string JoinCampaignEntryTimeout = "JoinCampaignEntryTimeout";
    public const string ServerRestarting = "ServerRestarting";
    public const string BattleHostUnresponsive = "BattleHostUnresponsive";
    public const string PlayerBlacklisted = "PlayerBlacklisted";
    public const string NotWhitelisted = "NotWhitelisted";
    public const string AccessListUnreadable = "AccessListUnreadable";
    public const string PlayerKicked = "PlayerKicked";

    /// <summary>The longest owner's reason a code carries, so the longest code with it fits
    /// <see cref="PeerTerminator.MaxReasonLength"/>.</summary>
    public const int MaxDetailLength = 100;
}
