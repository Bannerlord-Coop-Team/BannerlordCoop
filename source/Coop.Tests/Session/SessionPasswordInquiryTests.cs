using Coop.Core.Common.Session;
using System.Collections.Generic;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit;

namespace Coop.Tests.Session;

/// <summary>Exercises callbacks held by the game after a different join or host starts.</summary>
public class SessionPasswordInquiryTests
{
    [Theory]
    [InlineData(JoinIntent.PlayerDirect)]
    [InlineData(JoinIntent.PlayerSteam)]
    public void SupersededInquiry_CannotJoinOrDismissTheNextPrompt(JoinIntent nextJoin)
    {
        var prompts = new List<TextInquiryData>();
        var joins = new List<string>();
        var inquiry = new SessionPasswordInquiry(prompts.Add);
        var prompt = new TextObject("Password");

        inquiry.Show(JoinIntent.PlayerDirect, prompt, joins.Add);
        var stale = Assert.Single(prompts);
        // A Direct attempt tears down the old session. Steam asks before starting one.
        if (nextJoin == JoinIntent.PlayerDirect) inquiry.Invalidate();
        inquiry.Show(nextJoin, prompt, joins.Add);

        stale.AffirmativeAction("stale");
        prompts[1].AffirmativeAction("current");

        Assert.Equal("current", Assert.Single(joins));
    }
}
