using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party.PartyComponents;

namespace GameInterface.Services.PartyComponents
{
    internal class GarrisonPartyComponentSync : IAutoSync
    {
        public GarrisonPartyComponentSync(AutoSyncRegistry autoSyncBuilder) 
        {
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(GarrisonPartyComponent), nameof(GarrisonPartyComponent.Settlement)));
        }
    }
}
