using Common.Messaging;
using GameInterface.Services.GameDebug.Handlers;
using GameInterface.Services.GameDebug.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.Localization;
using Xunit;

namespace GameInterface.Tests.Services.GameDebug;

public class InformationMessageHandlerTests
{
    [Fact]
    public void ShowLocalizedInformation_RendersWhenTheGameThreadRunsIt()
    {
        using var messageBroker = new MessageBroker();
        var gameThread = new Queue<Action>();
        var shown = new List<string>();
        using var handler = new InformationMessageHandler(messageBroker, gameThread.Enqueue, shown.Add);
        TextObject votes = new TextObject("Votes: {COUNT}").SetTextVariable("COUNT", 1);

        messageBroker.Publish(this, new ShowLocalizedInformation(votes));
        votes.SetTextVariable("COUNT", 2);

        Assert.Empty(shown);
        gameThread.Dequeue().Invoke();
        Assert.Equal(new[] { "Votes: 2" }, shown);
    }
}
