using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Locations;
using Moq;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Xunit;

namespace GameInterface.Tests.Services.Locations;

/// <summary>Checks that confirming an NPC forgets a local clear's record of its id.</summary>
public class LocationNpcRosterTests
{
    [Fact]
    public void ConfirmingAConfirmedEntry_ForgetsALocalClearOfItsId()
    {
        var roster = new LocationNpcRoster(Mock.Of<IMessageBroker>());
        var entry = ObjectHelper.SkipConstructor<LocationCharacter>();
        roster.Register(entry, "1");
        // A rebuilt copy of the same NPC in another location can be cleared there while this entry stays confirmed.
        roster.RecordLocallyCleared("1");
        Assert.True(roster.WasRemoved("1"));

        roster.Confirm(entry);

        Assert.False(roster.WasRemoved("1"));
    }
}
