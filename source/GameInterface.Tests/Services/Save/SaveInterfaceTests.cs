using Common.Util;
using GameInterface.Services.Heroes.Interfaces;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.Save;

/// <summary>Checks the slot selected for a hosted campaign.</summary>
[Collection(ModInformationRoleCollection.Name)]
public class SaveInterfaceTests
{
    [Fact]
    public void NamedBranchesOfOneCampaignKeepSeparateSaveSlots()
    {
        var previousCampaign = Campaign.Current;
        string previousSlot = MBSaveLoad.ActiveSaveSlotName;
        try
        {
            Campaign.Current = ObjectHelper.SkipConstructor<Campaign>();
            Campaign.Current.UniqueGameId = "shared";
            Campaign.Current.SaveHandler = ObjectHelper.SkipConstructor<SaveHandler>();

            MBSaveLoad.ActiveSaveSlotName = "player_save_5262";
            Assert.Equal("player_save_5262", new SaveInterface().CampaignSaveName);
            MBSaveLoad.ActiveSaveSlotName = "player_save_5262_branch";
            Assert.Equal("player_save_5262_branch", new SaveInterface().CampaignSaveName);
        }
        finally
        {
            MBSaveLoad.ActiveSaveSlotName = previousSlot;
            Campaign.Current = previousCampaign;
        }
    }
}
