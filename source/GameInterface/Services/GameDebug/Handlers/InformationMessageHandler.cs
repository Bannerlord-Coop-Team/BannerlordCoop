using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Localization;
using GameInterface.Services.GameDebug.Messages;
using Serilog;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.GameDebug.Handlers;

/// <summary>
/// Shows information messages in the message log on the game thread.
/// </summary>
internal class InformationMessageHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<InformationMessageHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly Action<Action> runOnGameThread;
    private readonly Action<string> showInformation;

    public InformationMessageHandler(IMessageBroker messageBroker)
        : this(
            messageBroker,
            action => GameThread.Run(action),
            rendered => InformationText.Display(rendered))
    {
    }

    internal InformationMessageHandler(IMessageBroker messageBroker, Action<Action> runOnGameThread, Action<string> showInformation)
    {
        this.messageBroker = messageBroker;
        this.runOnGameThread = runOnGameThread;
        this.showInformation = showInformation;

        messageBroker.Subscribe<SendInformationMessage>(Handle);
        messageBroker.Subscribe<ShowLocalizedInformation>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<SendInformationMessage>(Handle);
        messageBroker.Unsubscribe<ShowLocalizedInformation>(Handle);
    }

    private void Handle(MessagePayload<SendInformationMessage> payload)
    {
        string text = payload.What.Text;
        ShowInformation(() => text);
    }

    private void Handle(MessagePayload<ShowLocalizedInformation> payload)
    {
        TextObject text = payload.What.Text;
        ShowInformation(() => text.ToString());
    }

    private void ShowInformation(Func<string> render)
    {
        // DisplayMessage touches UI and rendering a TextObject is not thread-safe, so both run on the main thread.
        // No campaign guard: these messages also fire outside a loaded campaign (connecting, disconnected, etc.).
        runOnGameThread(() =>
        {
            try
            {
                showInformation(render());
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to display information message");
            }
        });
    }
}
