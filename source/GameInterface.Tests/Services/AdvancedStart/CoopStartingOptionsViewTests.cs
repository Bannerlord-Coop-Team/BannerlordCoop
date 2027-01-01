using GameInterface.Services.AdvancedStart;
using SandBox.AdvancedStartOptions;
using TaleWorlds.Localization;
using Xunit;
using StartOptions = SandBox.AdvancedStartOptions.AdvancedStartOptions;

namespace GameInterface.Tests.Services.AdvancedStart;

public class CoopStartingOptionsViewTests
{
    private static readonly TextObject Reason = new TextObject("Taken");

    [Fact]
    public void TryFindLockedPick_PickedItemLocked_ReturnsItWithItsReason()
    {
        var options = new StartOptions();
        options.Add(CreateList("StartType", picked: "king", locked: "trader"));
        options.Add(CreateList("KingdomId", picked: "vlandia", locked: "vlandia"));

        Assert.True(CoopStartingOptionsView.TryFindLockedPick(options, out var option, out string pick, out var reason));
        Assert.Equal("KingdomId", option.StringId);
        Assert.Equal("vlandia", pick);
        Assert.Same(Reason, reason);
    }

    [Fact]
    public void TryFindLockedPick_LockedPickInAHiddenList_IsIgnored()
    {
        var options = new StartOptions();
        options.Add(CreateList("StartType", picked: "outlaw", locked: "king"));
        // An outlaw start hides the kingdom list, so its locked pick can't stop the player from joining.
        options.Add(CreateList("KingdomId", picked: "vlandia", locked: "vlandia", hidden: true));

        Assert.False(CoopStartingOptionsView.TryFindLockedPick(options, out _, out _, out _));
    }

    private static ListAdvancedStartOption CreateList(string id, string picked, string locked, bool hidden = false)
    {
        ListAdvancedStartOption.ListItemCondition Lock(string item) => (StartOptions _, out TextObject reason) =>
        {
            reason = item == locked ? Reason : null;
            return item == locked;
        };

        var items = new[] { (picked, Lock(picked)), (locked, Lock(locked)) };
        return new ListAdvancedStartOption(id, "start", items, _ => hidden, picked);
    }
}
