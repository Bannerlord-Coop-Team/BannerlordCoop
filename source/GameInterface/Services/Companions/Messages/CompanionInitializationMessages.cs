using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Companions.Messages;

public record InitializeClientCompanionData : IEvent
{
    public CompanionPlayerData CompanionPlayerData;

    public InitializeClientCompanionData(CompanionPlayerData companionPlayerData)
    {
        CompanionPlayerData = companionPlayerData;
    }
}

[ProtoContract(SkipConstructor = true)]
public class NetworkInitializeServerCompanionDataKeys : ICommand
{
    [ProtoMember(1)]
    public string PlayerHeroId;

    public NetworkInitializeServerCompanionDataKeys(string playerHeroId)
    {
        PlayerHeroId = playerHeroId;
    }
}