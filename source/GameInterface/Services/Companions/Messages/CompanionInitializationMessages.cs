using Coop.Api.Messaging;

namespace GameInterface.Services.Companions.Messages;

public record InitializeClientCompanionData : IEvent
{
    public CompanionPlayerData CompanionPlayerData;

    public InitializeClientCompanionData(CompanionPlayerData companionPlayerData)
    {
        CompanionPlayerData = companionPlayerData;
    }
}