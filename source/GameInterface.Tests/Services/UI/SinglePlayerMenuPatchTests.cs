using GameInterface.Services.Save.Patches;
using GameInterface.Tests.Services.SiegeEvents;
using HarmonyLib;
using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.InitialMenu;
using Xunit;

namespace GameInterface.Tests.Services.UI;

/// <summary>Checks which main menu actions require a restart after co-op.</summary>
[Collection(nameof(CampaignCurrentCollection))]
public class SinglePlayerMenuPatchTests
{
    [Theory]
    [InlineData("ContinueCampaign", true)]
    [InlineData("CampaignResumeGame", true)]
    [InlineData("StoryModeNewGame", true)]
    [InlineData("SandBoxNewGame", true)]
    [InlineData("CoOp Campaign", false)]
    [InlineData("Join Coop Game", false)]
    [InlineData("CustomBattle", false)]
    public void OnlySinglePlayerCampaignActionsRequireRestartAfterCoop(string optionId, bool requiresRestart)
    {
        var boot = new Harmony(nameof(SinglePlayerMenuPatchTests));
        var savePatch = new Harmony(GameInterfaceModule.HarmonyId).CreateClassProcessor(typeof(SaveHandlerClientBlockPatch));
        var previous = GameStateManager._current;
        var inquiries = new List<InquiryData>();
        Action<InquiryData, bool, bool> capture = (inquiry, _, _) => inquiries.Add(inquiry);
        // The publicizer exposes the event's backing field under the same name.
        var showInquiry = typeof(InformationManager).GetEvent("OnShowInquiry")!;
        showInquiry.AddEventHandler(null, capture);
        try
        {
            var states = new GameStateManager(null, GameStateManager.GameStateManagerType.Global);
            states._gameStates.Add(new InitialState());
            GameStateManager._current = states;
            boot.PatchCategory(typeof(GameInterface).Assembly, GameInterface.HARMONY_UI_LOADING_CATEGORY);

            int executions = 0;
            var option = new InitialStateOption(optionId, new TextObject(optionId), 0,
                () => executions++, () => (false, TextObject.GetEmpty()));
            var menu = new InitialMenuOptionVM(option);
            menu.ExecuteAction();
            Assert.Equal(1, executions);
            Assert.Empty(inquiries);

            savePatch.Patch();
            menu.ExecuteAction();
            Assert.Equal(requiresRestart ? 1 : 2, executions);
            if (!requiresRestart)
            {
                Assert.Empty(inquiries);
                return;
            }

            var notice = Assert.Single(inquiries);
            Assert.Equal("Please restart Bannerlord before playing single player. Co-op changes stay active until you restart and would prevent you from saving.", notice.Text);
            Assert.True(notice.IsAffirmativeOptionShown);
            Assert.Equal("OK", notice.AffirmativeText);
            Assert.False(notice.IsNegativeOptionShown);
        }
        finally
        {
            showInquiry.RemoveEventHandler(null, capture);
            GameStateManager._current = previous;
            savePatch.Unpatch();
            boot.UnpatchAll(boot.Id);
        }
    }
}
