namespace Coop.Core.Common.Network;

/// <summary>Writes a <see cref="DisconnectReasons"/> code with the server owner's own reason after it, and reads it back.</summary>
internal interface IDisconnectReasonFormat
{
    /// <summary>The code alone when <paramref name="detail"/> is null or blank, else the code, a colon and the detail.
    /// The detail is cut to <see cref="DisconnectReasons.MaxDetailLength"/> UTF-16 units, one fewer when the cut would
    /// split an emoji or other surrogate pair, so the shown reason can hold fewer characters.</summary>
    string WithDetail(string code, string? detail);

    /// <summary>The code of a reason <see cref="WithDetail"/> wrote, with its detail, or null when it carried none.</summary>
    string? ReadCode(string? reason, out string? detail);
}

/// <inheritdoc cref="IDisconnectReasonFormat"/>
internal sealed class DisconnectReasonFormat : IDisconnectReasonFormat
{
    // No code has a colon, so the first one ends the code and a reason may hold its own.
    private const char DetailSeparator = ':';

    public string WithDetail(string code, string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return code;

        const int max = DisconnectReasons.MaxDetailLength;
        if (detail!.Length > max)
        {
            detail = detail.Substring(0, char.IsHighSurrogate(detail[max - 1]) ? max - 1 : max);
        }

        return code + DetailSeparator + detail;
    }

    public string? ReadCode(string? reason, out string? detail)
    {
        detail = null;
        int separator = reason?.IndexOf(DetailSeparator) ?? -1;
        if (separator < 0) return reason;

        detail = reason!.Substring(separator + 1);
        return reason.Substring(0, separator);
    }
}
