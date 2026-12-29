using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Applies party bindings in order with the giver's other messages.</summary>
internal class VillageCommonsPartiesHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly IObjectManager objects;
    private readonly IIssueResolver issues;
    private readonly IIssueConversationGuard conversations;

    public VillageCommonsPartiesHandler(IMessageBroker broker, IObjectManager objects,
        IIssueResolver issues, IIssueConversationGuard conversations)
    {
        this.broker = broker;
        this.objects = objects;
        this.issues = issues;
        this.conversations = conversations;
        broker.Subscribe<NetworkVillageCommonsParties>(Handle);
    }

    public void Dispose() => broker.Unsubscribe<NetworkVillageCommonsParties>(Handle);

    private void Handle(MessagePayload<NetworkVillageCommonsParties> payload)
    {
        if (ModInformation.IsServer) return;
        var data = payload.What;
        GameThread.RunSafe(() => conversations.RunInOrder(() => Apply(data), data.IssueOwnerId),
            context: nameof(VillageCommonsPartiesHandler));
    }

    private void Apply(NetworkVillageCommonsParties data)
    {
        if (!issues.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
            !(issue.IssueQuest is Quest quest) ||
            !objects.TryGetObjectWithLogging<MobileParty>(data.HerdersId, out var herders)) return;

        quest._herdersMobileParty = herders;
        if (!quest.IsTracked(herders)) quest.AddTrackedObject(herders);
        if (string.IsNullOrEmpty(data.RivalId) ||
            !objects.TryGetObjectWithLogging<MobileParty>(data.RivalId, out var rival)) return;

        quest._rivalMobileParty = rival;
        if (!quest.IsTracked(rival)) quest.AddTrackedObject(rival);
    }
}
