using Common.Network;

namespace Coop.Core.Common.Network;

/// <summary>
/// The reason codes the server sends with a disconnect, which the client reads back to show why it was dropped. A
/// code can carry the server owner's own reason after a colon, which the client shows below its sentence.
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

    // No code has a colon, so the first one ends the code.
    private const char DetailSeparator = ':';

    /// <summary>The code alone when <paramref name="detail"/> is null or blank, else the code and the detail, cut to
    /// <see cref="MaxDetailLength"/> without splitting a character.</summary>
    public static string WithDetail(string code, string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return code;

        if (detail!.Length > MaxDetailLength)
        {
            int length = char.IsHighSurrogate(detail[MaxDetailLength - 1]) ? MaxDetailLength - 1 : MaxDetailLength;
            detail = detail.Substring(0, length);
        }

        return code + DetailSeparator + detail;
    }

    /// <summary>The code of a reason <see cref="WithDetail"/> wrote, with its detail, or null when it carried none.</summary>
    public static string? ReadCode(string? reason, out string? detail)
    {
        detail = null;
        int separator = reason?.IndexOf(DetailSeparator) ?? -1;
        if (separator < 0) return reason;

        detail = reason!.Substring(separator + 1);
        return reason.Substring(0, separator);
    }
}
