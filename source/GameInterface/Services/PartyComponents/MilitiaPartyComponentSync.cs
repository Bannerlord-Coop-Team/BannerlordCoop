using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party.PartyComponents;

namespace GameInterface.Services.PartyComponents;
internal class MilitiaPartyComponentSync : IAutoSync
{
    public MilitiaPartyComponentSync(AutoSyncRegistry autoSyncBuilder)
    {
        autoSyncBuilder.AddProperty(AccessTools.Property(typeof(MilitiaPartyComponent), nameof(MilitiaPartyComponent.Settlement)));
    }
}
