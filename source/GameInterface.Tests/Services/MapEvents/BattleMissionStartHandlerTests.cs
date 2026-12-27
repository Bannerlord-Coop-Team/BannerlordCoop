using GameInterface.Services.MapEvents.Handlers;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class BattleMissionStartHandlerTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void IsNavalBattleAdmitted_RequiresNavalDlcOnlyForNavalMapEvents(bool isNaval, bool navalEnabled, bool expected)
    {
        Assert.Equal(expected, BattleMissionStartHandler.IsNavalBattleAdmitted(isNaval, navalEnabled));
    }
}
