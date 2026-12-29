using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobilePartyAIs;
internal class MobilePartyAiSync : IAutoSync
{
    public MobilePartyAiSync(AutoSyncRegistry autoSyncBuilder)
    {
        autoSyncBuilder.AddField(AccessTools.Field(typeof(MobilePartyAi), nameof(MobilePartyAi._isDisabled)));
        // CreatePoachersParty and TickInternal can inline these writes to _isDisabled before AutoSync patches them.
        autoSyncBuilder.AddInlinableWriter(typeof(MobilePartyAi), AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.DisableAi)));
        autoSyncBuilder.AddInlinableWriter(typeof(MobilePartyAi), AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.EnableAi)));

        //autoSyncBuilder.AddProperty(AccessTools.Property(typeof(MobilePartyAi), nameof(MobilePartyAi.DefaultBehavior)));
    }
}
