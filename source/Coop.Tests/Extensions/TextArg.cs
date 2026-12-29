using Moq;
using TaleWorlds.Localization;

namespace Coop.Tests.Extensions;

/// <summary>
/// Moq matchers for <see cref="TextObject"/> arguments, which compare by reference.
/// </summary>
internal static class TextArg
{
    /// <summary>
    /// Matches a <see cref="TextObject"/> that renders to <paramref name="expected"/>.
    /// </summary>
    public static TextObject Rendered(string expected) =>
        It.Is<TextObject>(text => text != null && text.ToString() == expected);
}
