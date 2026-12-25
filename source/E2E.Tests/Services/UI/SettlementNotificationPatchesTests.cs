using E2E.Tests.Environment;
using GameInterface.Services.UI.Notifications.Messages;
using SandBox.ViewModelCollection.Nameplate.NameplateNotifications.SettlementNotificationTypes;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit.Abstractions;

namespace E2E.Tests.Services.UI;

/// <summary>A recruit reaches the clients once, whichever settlement nameplates listen on the host.</summary>
public class SettlementNotificationPatchesTests : IDisposable
{
    private readonly E2ETestEnvironment testEnvironment;

    public SettlementNotificationPatchesTests(ITestOutputHelper output)
    {
        testEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose() => testEnvironment.Dispose();

    [Fact]
    public void Recruit_WithNameplatesOfOtherSettlementsListening_IsSentOnce()
    {
        const int amount = 3;
        var server = testEnvironment.Server;
        var recruiterId = testEnvironment.CreateRegisteredObject<Hero>();
        var troopId = testEnvironment.CreateRegisteredObject<CharacterObject>();
        var settlementId = testEnvironment.CreateRegisteredObject<Settlement>();
        var otherSettlementIds = new[]
        {
            testEnvironment.CreateRegisteredObject<Settlement>(),
            testEnvironment.CreateRegisteredObject<Settlement>(),
        };

        server.Call(() =>
        {
            foreach (var otherSettlementId in otherSettlementIds)
            {
                new SettlementNameplateNotificationsVM(server.GetRegisteredObject<Settlement>(otherSettlementId)).RegisterEvents();
            }

            CampaignEventDispatcher.Instance.OnTroopRecruited(
                server.GetRegisteredObject<Hero>(recruiterId),
                server.GetRegisteredObject<Settlement>(settlementId),
                recruitmentSource: null,
                server.GetRegisteredObject<CharacterObject>(troopId),
                amount);
        });

        var message = Assert.Single(server.NetworkSentMessages.GetMessages<NetworkNotifyTroopRecruited>());
        Assert.Equal(settlementId, message.SettlementId);
        Assert.Equal(amount, message.Amount);
    }
}
