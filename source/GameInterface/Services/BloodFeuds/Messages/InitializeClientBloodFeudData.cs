using Coop.Api.Messaging;
using GameInterface.Services.BloodFeuds.Data;

namespace GameInterface.Services.BloodFeuds.Messages;

public readonly struct InitializeClientBloodFeudData : IEvent
{
    public readonly BloodFeudPlayerData BloodFeudPlayerData;

    public InitializeClientBloodFeudData(BloodFeudPlayerData bloodFeudPlayerData)
    {
        BloodFeudPlayerData = bloodFeudPlayerData;
    }
}
