using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.GameDebug.Messages;
using TaleWorlds.Localization;

namespace Coop.Core.Client.Services.AdvancedStart.Handlers;

/// <summary>
/// Tells the player when the server couldn't apply the start they picked.
/// </summary>
internal class ClientAdvancedStartHandler : IHandler
{
    private readonly IMessageBroker messageBroker;

    public ClientAdvancedStartHandler(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;

        messageBroker.Subscribe<NetworkAdvancedStartNotApplied>(Handle_NetworkAdvancedStartNotApplied);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkAdvancedStartNotApplied>(Handle_NetworkAdvancedStartNotApplied);
    }

    private void Handle_NetworkAdvancedStartNotApplied(MessagePayload<NetworkAdvancedStartNotApplied> obj)
    {
        messageBroker.Publish(this, new ShowLocalizedInformation(
            new TextObject("{=str_coop_advanced_start_not_applied}Your starting option couldn't be applied.")));
    }
}
