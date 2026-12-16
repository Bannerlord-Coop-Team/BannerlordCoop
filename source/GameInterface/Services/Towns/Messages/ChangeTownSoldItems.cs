using Coop.Api.Messaging;
using GameInterface.Services.Towns.Data;

namespace GameInterface.Services.Towns.Messages
{
    /// <summary>
    /// Used when the SoldItems changes in a Town.
    /// </summary>
    public record ChangeTownSoldItems : ICommand
    {
        public string TownId { get; }
        public SellLogData[] LogList { get; }

        public ChangeTownSoldItems(string townId, SellLogData[] logList)
        {
            TownId = townId;
            LogList = logList;
        }
    }
}
