using Coop.Api.Messaging;
using GameInterface.Services.GameDebug.Interfaces;
using GameInterface.Services.GameDebug.Messages;
#if DEBUG
using GameInterface.Services.GameDebug.Commands;
#endif

namespace GameInterface.Services.GameDebug.Handlers
{
    internal class SkipCharacterCreationHandler : IHandler
    {
        private readonly IDebugCharacterCreationInterface characterCreationInterface;
        private readonly IMessageBroker messageBroker;

        public SkipCharacterCreationHandler(IDebugCharacterCreationInterface characterCreationInterface, IMessageBroker messageBroker)
        {
            this.characterCreationInterface = characterCreationInterface;
            this.messageBroker = messageBroker;

            messageBroker.Subscribe<CharacterCreationStarted>(Handle);
        }

        public void Dispose()
        {
            messageBroker.Unsubscribe<CharacterCreationStarted>(Handle);
        }

        private void Handle(MessagePayload<CharacterCreationStarted> obj)
        {
#if DEBUG
            if (CharacterCreationDebugCommands.SkipEnabled)
                characterCreationInterface.SkipCharacterCreation();
#endif
        }
    }
}
