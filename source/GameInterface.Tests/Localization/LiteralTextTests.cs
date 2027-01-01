using GameInterface.Localization;
using Xunit;

namespace GameInterface.Tests.Localization;

public class LiteralTextTests
{
    [Fact]
    public void From_BracesBecomeParentheses()
    {
        string text = LiteralText.From("Bad value {NAME} in {=x}").ToString();

        Assert.Equal("Bad value (NAME) in (=x)", text);
    }
}
