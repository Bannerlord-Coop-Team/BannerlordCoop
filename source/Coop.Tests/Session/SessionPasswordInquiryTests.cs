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
        var hiddenAt = new List<int>();
        var inquiry = new SessionPasswordInquiry(prompts.Add, () => hiddenAt.Add(prompts.Count));
        var prompt = new TextObject("Password");

        inquiry.Show(JoinIntent.PlayerDirect, prompt, joins.Add);
        var stale = Assert.Single(prompts);
        // A Direct attempt tears down the old session. Steam asks before starting one.
        if (nextJoin == JoinIntent.PlayerDirect) inquiry.Invalidate();
        inquiry.Show(nextJoin, prompt, joins.Add);

        // The game queues a second inquiry behind the first, so the old one has to close before the new one shows.
        Assert.Equal(1, Assert.Single(hiddenAt));

        stale.AffirmativeAction("stale");
        stale.NegativeAction();
        prompts[1].AffirmativeAction("current");

        Assert.Equal("current", Assert.Single(joins));
    }

    [Fact]
    public void SteamCancel_CallsCancelOnceAndAllowsAnotherPrompt()
    {
        var prompts = new List<TextInquiryData>();
        var joins = new List<string>();
        var inquiry = new SessionPasswordInquiry(prompts.Add, () => { });
        var prompt = new TextObject("Password");
        int cancellations = 0;

        inquiry.Show(JoinIntent.PlayerSteam, prompt, join: joins.Add, cancel: () => cancellations++);
        Assert.Single(prompts).NegativeAction();

        Assert.Equal(1, cancellations);
        Assert.Empty(joins);
        inquiry.Show(JoinIntent.PlayerSteam, prompt, join: joins.Add, cancel: () => cancellations++);
        Assert.Equal(2, prompts.Count);
    }
}
