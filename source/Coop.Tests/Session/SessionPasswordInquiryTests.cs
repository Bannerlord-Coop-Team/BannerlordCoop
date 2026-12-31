using Coop.Core.Common.Session;
using System.Collections.Generic;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit;

namespace Coop.Tests.Session;

/// <summary>Exercises callbacks held by the game after a different join or host starts.</summary>
public class SessionPasswordInquiryTests
{
    [Fact]
    public void SupersededInquiry_CannotJoinOrDismissTheNextPrompt()
    {
        var prompts = new List<TextInquiryData>();
        var joins = new List<string>();
        var inquiry = new SessionPasswordInquiry();
        var prompt = new TextObject("Password");
        void Capture(TextInquiryData data, bool pause, bool prioritize) => prompts.Add(data);
        InformationManager.OnShowTextInquiry += Capture;
        try
        {
            inquiry.Show(prompt, joins.Add);
            var stale = Assert.Single(prompts);
            inquiry.Invalidate();
            inquiry.Show(prompt, joins.Add);

            stale.AffirmativeAction("stale");
            prompts[1].AffirmativeAction("current");

            Assert.Equal("current", Assert.Single(joins));
        }
        finally
        {
            InformationManager.OnShowTextInquiry -= Capture;
        }
    }
}
