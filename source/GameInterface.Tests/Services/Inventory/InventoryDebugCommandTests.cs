#if DEBUG
using Autofac;
using Common;
using Common.Commands;
using GameInterface.Services.Inventory.Commands;
using GameInterface.Services.ObjectManager;
using Moq;
using Serilog;
using System;
using Xunit;

namespace GameInterface.Tests.Services.Inventory;

/// <summary>An inventory debug command that refuses a request while running prints its own reason through the registry.</summary>
[Collection(ModInformationRoleCollection.Name)]
public class InventoryDebugCommandTests : IDisposable
{
    private readonly bool wasServer = ModInformation.IsServer;
    private readonly bool hadContainer;
    private readonly ILifetimeScope previousContainer;
    private readonly IContainer container;

    public InventoryDebugCommandTests()
    {
        hadContainer = ContainerProvider.TryGetContainer(out previousContainer);
        var builder = new ContainerBuilder();
        builder.RegisterInstance(new Mock<IObjectManager>().Object).As<IObjectManager>();
        container = builder.Build();
        ContainerProvider.SetContainer(container);
    }

    public void Dispose()
    {
        ModInformation.IsServer = wasServer;
        if (hadContainer) ContainerProvider.SetContainer(previousContainer);
        else ContainerProvider.Clear();
        container.Dispose();
    }

    // No game state runs in a test process, so the inventory counts as closed.
    [Theory]
    [InlineData(false, "done", "Inventory is not open.")]
    [InlineData(false, "cancel", "Inventory is not open.")]
    [InlineData(true, "food_read", "Supply the registered client party id on the server.")]
    [InlineData(true, "food_tick", "Player party not found.", "unknown_party")]
    public void RefusedCommand_ReturnsItsOwnReasonWithCommandFailed(bool isServer, string name, string expectedReason, params string[] args)
    {
        ModInformation.IsServer = isServer;
        var commands = new ICoopCommand[]
        {
            new InventoryDoneCommand(), new InventoryCancelCommand(), new InventoryFoodReadCommand(), new InventoryFoodTickCommand(),
        };
        var registry = new CoopCommandRegistry(commands, new LoggerConfiguration().CreateLogger());

        var result = registry.ProcessCommand($"coop.debug.inventory.{name}", new CoopCommandArgsFactory().FromValues(args));

        Assert.False(result.Succeeded);
        Assert.Equal(expectedReason, result.Output);
        Assert.Equal("command_failed", result.ErrorCode);
    }
}
#endif
