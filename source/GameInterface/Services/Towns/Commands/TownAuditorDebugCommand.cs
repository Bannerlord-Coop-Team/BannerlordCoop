using Coop.Api.Commands;
using Autofac;
using Common;
using Common.Messaging;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Towns.Data;
using GameInterface.Services.Towns.Messages;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
namespace GameInterface.Services.Towns.Commands;

public class TownAuditorDebugCommand
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    /// <summary>
    /// Attempts to get the ObjectManager
    /// </summary>
    /// <param name="objectManager">Resolved ObjectManager, will be null if unable to resolve</param>
    /// <returns>True if ObjectManager was resolved, otherwise False</returns>
    private static bool TryGetObjectManager(out IObjectManager objectManager)
    {
        objectManager = null;
        if (ContainerProvider.TryGetContainer(out var container) == false) return false;

        return container.TryResolve(out objectManager);
    }

    // coop.debug.town.auditor
    /// <summary>
    /// Send all the Town values that have been sync to the server to find mismatches values
    /// </summary>
    /// <param name="args">actually none are being used..</param>
    /// <returns>strings of all the towns</returns>
    public sealed class AuditorCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.town";

        public string Name => "auditor";

        public string Description => "Runs the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            StringBuilder stringBuilder = new StringBuilder();

            if (ModInformation.IsServer)
            {
                return Failed("The town Auditor debug command can only be called by a Client");
            }
            if (TryGetObjectManager(out var objectManager) == false)
            {
                return Failed("Unable to resolve ObjectManager");

            }
            Settlement first_settlement = Campaign.Current.CampaignObjectManager.Settlements
                        .First();

            var message = new TownAuditorSent(getAllTownInfo(objectManager, stringBuilder));
            MessageBroker.Instance.Publish(first_settlement, message);

            stringBuilder.Append("Debug command done.");
            return Succeeded(stringBuilder.ToString());


        }
    }

    public static List<TownAuditorData> getAllTownInfo(IObjectManager objectManager, StringBuilder stringBuilder = null)
    {
        List<TownAuditorData> auditorDatas;
        IEnumerable<Settlement> settlements = Campaign.Current.CampaignObjectManager.Settlements
                    .Where(settlement => settlement.IsTown);
        auditorDatas = new List<TownAuditorData>();
        foreach (Settlement settlement in settlements)
        {
            if (objectManager.TryGetObject(settlement.Town.StringId, out Town town) == false)
            {
                stringBuilder.Append($"ID: '{settlement.Town.StringId}' not found");
            }
            else
            {
                Fief fief = town.Settlement.SettlementComponent as Fief;

                TownAuditorData auditorData = new TownAuditorData(
                    townStringId: town.StringId,
                    name: town.Name.ToString(),
                    governor: (town.Governor != null) ? town.Governor.Name.ToString() : "null",
                    lastCapturedBy: (town.LastCapturedBy != null) ? town.LastCapturedBy.Name.ToString() : "null",
                    prosperity: town.Prosperity,
                    loyalty: town.Loyalty,
                    security: town.Security,
                    inRebelliousState: town.InRebelliousState,
                    garrisonAutoRecruitmentIsEnabled: town.GarrisonAutoRecruitmentIsEnabled,
                    foodStocks: fief.FoodStocks,
                    tradeTaxAccumulated: town.TradeTaxAccumulated,
                    sellLogList: town._soldItems);

                auditorDatas.Add(auditorData);
            }
        }
        return auditorDatas;
    }
}
