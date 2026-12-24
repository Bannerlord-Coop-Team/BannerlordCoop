using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops;
using GameInterface.Services.Workshops.Messages;
using Moq;
using ProtoBuf;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using Xunit;

namespace GameInterface.Tests.Services.Workshops;

public class WorkshopStewardshipSnapshotTests
{
    [Fact]
    public void EmptySnapshotRevokesDelegationWithoutRevokingOwnership()
    {
        var clan = ObjectHelper.SkipConstructor<Clan>();
        var leader = ObjectHelper.SkipConstructor<Hero>();
        var steward = ObjectHelper.SkipConstructor<Hero>();
        using (new AllowedThread())
        {
            clan.StringId = "steward_test_clan";
            leader.StringId = "steward_test_leader";
            steward.StringId = "steward_test_member";
        }
        leader._clan = clan;
        clan._leader = leader;
        steward._clan = clan;
        steward._heroState = Hero.CharacterStates.Active;
        var workshop = ObjectHelper.SkipConstructor<Workshop>();
        workshop._owner = leader;
        string workshopId = "Workshop_steward_test_town_1";
        var objects = new Mock<IObjectManager>();
        objects.Setup(manager => manager.TryGetId(workshop, out workshopId)).Returns(true);
        var management = new WorkshopManagement(objects.Object, Mock.Of<INetwork>(), Mock.Of<IMessageBroker>());

        management.ApplySnapshot(Serializer.DeepClone(new NetworkWorkshopStewardshipSnapshot(
            new() { [steward.StringId] = clan.StringId },
            new() { [workshopId] = new WorkshopStewardAssignment(leader.StringId, steward.StringId) })));
        Assert.True(management.CanManage(steward, workshop));

        management.ApplySnapshot(Serializer.DeepClone(new NetworkWorkshopStewardshipSnapshot(new(), new())));

        Assert.False(management.CanBuy(steward));
        Assert.False(management.CanManage(steward, workshop));
        Assert.True(management.CanManage(leader, workshop));
    }
}
