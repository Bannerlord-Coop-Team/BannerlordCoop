using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Wraps text that is not a template, such as an exception message, a file path or a server reason.
/// </summary>
public static class LiteralText
{
    /// <summary>
    /// TextObject parses braces as template tokens and would cut or garble the text, so they become parentheses.
    /// </summary>
    public static TextObject From(string text) =>
        new TextObject((text ?? string.Empty).Replace('{', '(').Replace('}', ')'));

    /// <summary>
    /// The server's raw reason when it sent one, otherwise the localized fallback.
    /// </summary>
    public static TextObject OrFallback(string reason, TextObject fallback) =>
        string.IsNullOrWhiteSpace(reason) ? fallback : From(reason);
}
