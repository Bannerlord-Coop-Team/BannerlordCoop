using Coop.Api.Messaging;

namespace GameInterface.Services.Villages.Messages;

/// <summary>
/// Used to let the gameinterface know to change the tradebound village
/// </summary>
public record ChangeVillageTradeBound : ICommand
{
    public string VillageId { get; }
    public string TradeBoundID { get; }

    public ChangeVillageTradeBound(string villageId, string tradeBoundID)
    {
        VillageId = villageId;
        TradeBoundID = tradeBoundID;
    }

}
