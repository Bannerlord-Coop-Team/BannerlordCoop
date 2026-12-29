using E2E.Tests.Environment;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.UI;

/// <summary>Checks the client's greeting scan while a clan is closing.</summary>
public class DeclareWarLogEntryTests : IDisposable
{
    private readonly E2ETestEnvironment environment;

    public DeclareWarLogEntryTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void GetRelevantComment_LeaderLostClan_StillFindsTheNextRebellion()
    {
        var client = environment.Clients.First();
        var retiringId = environment.CreateRegisteredObject<Hero>();
        var rebelId = environment.CreateRegisteredObject<Hero>();
        environment.Server.Call(() =>
        {
            var retiring = environment.Server.GetRegisteredObject<Hero>(retiringId);
            var rebel = environment.Server.GetRegisteredObject<Hero>(rebelId);
            retiring.Clan.SetLeader(retiring);
            rebel.Clan.SetLeader(rebel);
            rebel.Clan.IsRebelClan = true;
        });

        var history = new LogEntryHistory();
        client.Call(() =>
        {
            var closing = client.GetRegisteredObject<Hero>(retiringId).Clan;
            var rebels = client.GetRegisteredObject<Hero>(rebelId).Clan;
            history._logs.Add(new DeclareWarLogEntry(closing, rebels) { Id = 1 });
            history._logs.Add(new DeclareWarLogEntry(rebels, closing) { Id = 2 });
        });

        // Stop between the two updates sent by LeaderlessClanResolver.CloseClan.
        environment.Server.Call(() => environment.Server.GetRegisteredObject<Hero>(retiringId).Clan = null);
        client.Call(() =>
        {
            var retiring = client.GetRegisteredObject<Hero>(retiringId);
            Assert.Same(retiring, ((DeclareWarLogEntry)history._logs[0]).Faction1.Leader);
            Assert.Null(retiring.Clan);

            var rebel = client.GetRegisteredObject<Hero>(rebelId);
            var agent = new Mock<IAgent>();
            agent.SetupGet(x => x.Character).Returns(rebel.CharacterObject);
            Campaign.Current.ConversationManager._conversationAgents.Add(agent.Object);

            var entry = history.GetRelevantComment(rebel, out _, out var comment);

            Assert.Same(history._logs[1], entry);
            Assert.Equal("str_comment_we_have_rebelled", comment);
            Assert.Equal(2L, rebel.LastExaminedLogEntryID);
        });
    }
}
