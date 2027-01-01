using Common.Messaging;
using Common.Network.Session;
using GameInterface.Localization;
using GameInterface.Services.UI;
using GameInterface.Services.UI.Messages;
using SandBox.View;
using SandBox.ViewModelCollection.SaveLoad;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View;
using TaleWorlds.SaveSystem;
using TaleWorlds.ScreenSystem;
using TaleWorlds.TwoDimension;

namespace Coop.UI.LoadGameUI
{
	class SelectedGameVM : SavedGameVM
	{
		private readonly Action<SavedGameVM> _onDelete;
		private readonly Action<SavedGameVM> _onSelection;
		public SelectedGameVM(SaveGameFileInfo save, bool isSaving, Action<SavedGameVM> onDelete, Action<SavedGameVM> onSelection, Action onCancelLoadSave, Action onDone) :
			base(save, isSaving, onDelete, onSelection, onCancelLoadSave, onDone)
		{
			_onDelete = onDelete;
			_onSelection = onSelection;
		}

        public new void ExecuteDelete()
		{
			_onDelete(this);
		}

		public new void ExecuteSelection()
		{
			_onSelection(this);
		}

		public new void ExecuteSaveLoad()
		{
            if (IsCorrupted || IsDisabled)
                return;

            string publicText = new TextObject("{=str_coop_host_visibility_public}Public").ToString();
            string publicHint = new TextObject("{=str_coop_host_visibility_public_hint}Listed in Server Discovery for everyone.").ToString();
            string friendsText = new TextObject("{=str_coop_host_visibility_friends}Friends Only").ToString();
            string friendsHint = new TextObject("{=str_coop_host_visibility_friends_hint}Listed in Server Discovery for your Steam friends only.").ToString();
            string noneText = new TextObject("{=str_coop_host_visibility_none}None").ToString();
            string noneHint = new TextObject("{=str_coop_host_visibility_none_hint}" +
                "Hidden from Server Discovery; Steam joins, direct connections, and owner loopback still work.").ToString();
            var visibilityOptions = new List<InquiryElement>
            {
                new InquiryElement(ServerVisibility.Public, publicText, null, true, publicHint),
                new InquiryElement(ServerVisibility.FriendsOnly, friendsText, null, true, friendsHint),
                new InquiryElement(ServerVisibility.None, noneText, null, true, noneHint),
            };

            string title = new TextObject("{=str_coop_host_visibility_title}Server visibility").ToString();
            string body = new TextObject("{=str_coop_host_visibility_body}Choose who can discover this server.").ToString();
            string continueText = SharedTexts.Continue.ToString();
            string cancelText = SharedTexts.Cancel.ToString();
            MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                title,
                body,
                visibilityOptions,
                isExitShown: true,
                minSelectableOptionCount: 1,
                maxSelectableOptionCount: 1,
                continueText,
                cancelText,
                selected => ShowPasswordInquiry((ServerVisibility)selected.Single().Identifier),
                _ => { }),
                pauseGameActiveState: true);
        }

        private void ShowPasswordInquiry(ServerVisibility visibility)
        {
            string title = CoopMenuTexts.ServerPasswordTitle.ToString();
            string body = new TextObject("{=str_coop_host_password_body}" +
                "Set an optional password for this server. Leave it blank to allow anyone to join.").ToString();
            string hostText = new TextObject("{=str_coop_host_host}Host").ToString();
            string cancelText = SharedTexts.Cancel.ToString();
            InformationManager.ShowTextInquiry(new TextInquiryData(
                title,
                body,
                true,
                true,
                hostText,
                cancelText,
                password => StartHosting(password, visibility),
                () => { },
                shouldInputBeObfuscated: true,
                textCondition: PasswordInputValidator.ValidatePasswordInput));
        }

        private void StartHosting(string password, ServerVisibility visibility)
        {
            if (Game.Current != null)
            {
                ScreenManager.PopScreen();
                GameStateManager.Current.CleanStates(0);
                GameStateManager.Current = Module.CurrentModule.GlobalGameStateManager;
            }

            // The handler decides spawn-managed (Steam) vs in-process hosting.
            MessageBroker.Instance.Publish(this,
                new AttemptHost(Save.Name, password ?? string.Empty, visibility));
        }
	}

	class CoopLoadUI : SaveLoadVM
	{
        public CoopLoadUI() : base(false, false)
        {
            InitializeSandboxSaves();
            OnSaveSelection(GetSavedGames()?.FirstOrDefault());
            RefreshValues();
        }

        // Replaces SaveLoadVM.InitializeAsync (async as of v1.4.7): synchronous so the
        // list exists before the screen shows, restricted to sandbox campaigns, and
        // builds SelectedGameVM entries directly instead of re-wrapping the base list.
        private void InitializeSandboxSaves()
        {
            var categorizedGroupName = new TextObject("{=nVGqjtaa}Campaign {ID}", null);
            var uncategorizedGroupName = new TextObject("{=uncategorized_save}Uncategorized", null);

            var saves = MBSaveLoad.GetSaveFiles(save => !save.IsCorrupted && IsSandboxSave(save));

            int campaignNumber = 0;
            foreach (var group in saves
                .GroupBy(save => save.MetaData.GetUniqueGameId())
                .OrderByDescending(g => g.Max(save => save.MetaData.GetCreationTime())))
            {
                var groupVM = new SavedGameGroupVM();
                if (string.IsNullOrWhiteSpace(group.Key))
                {
                    groupVM.IdentifierID = uncategorizedGroupName.ToString();
                }
                else
                {
                    campaignNumber++;
                    categorizedGroupName.SetTextVariable("ID", campaignNumber);
                    groupVM.IdentifierID = categorizedGroupName.ToString();
                }

                foreach (var save in group.OrderByDescending(s => s.MetaData.GetCreationTime()))
                {
                    groupVM.SavedGamesList.Add(new SelectedGameVM(save, IsSaving, OnDeleteSavedGame, OnSaveSelection, OnCancelLoadSave, ExecuteDone));
                }

                SaveGroups.Add(groupVM);
            }

            CanCreateNewSave = !MBSaveLoad.IsMaxNumberOfSavesReached();
            IsSearchAvailable = true;
        }

        // Sandbox sessions start with the StoryMode module deactivated
        // (StoryModeViewSubModule.OnBeforeGameStart), so a save listing StoryMode
        // among its modules is a story campaign.
        private static bool IsSandboxSave(SaveGameFileInfo save)
        {
            return !save.MetaData.GetModules()
                .Any(module => string.Equals(module, "StoryMode", StringComparison.OrdinalIgnoreCase));
        }

        private new void OnSaveSelection(SavedGameVM saveGame)
        {
            if (saveGame != CurrentSelectedSave)
            {
                if (CurrentSelectedSave != null)
                {
                    CurrentSelectedSave.IsSelected = false;
                }
                // The movie's details panel (hero tableau via MainHeroVisualCode, banner,
                // stats) binds the base CurrentSelectedSave [DataSourceProperty]; it must
                // be set through the property so the binding refreshes.
                CurrentSelectedSave = saveGame;
                if (CurrentSelectedSave != null)
                {
                    CurrentSelectedSave.IsSelected = true;
                }
                IsAnyItemSelected = CurrentSelectedSave != null;
                IsActionEnabled = IsAnyItemSelected && !CurrentSelectedSave.IsCorrupted && !CurrentSelectedSave.IsDisabled;
            }
        }

        public new void ExecuteLoadSave()
        {
            (CurrentSelectedSave as SelectedGameVM)?.ExecuteSaveLoad();
        }

        private new void ExecuteDone()
        {
            ScreenManager.PopScreen();
        }

        private new void OnCancelLoadSave()
        {
        }

        private new void OnDeleteSavedGame(SavedGameVM savedGame)
        {
            string titleText = new TextObject("{=QHV8aeEg}Delete Save", null).ToString();
            string text = new TextObject("{=HH2mZq8J}Are you sure you want to delete this save game?", null).ToString();
            InformationManager.ShowInquiry(new InquiryData(titleText, text, true, true, new TextObject("{=aeouhelq}Yes", null).ToString(), new TextObject("{=8OkPHu4f}No", null).ToString(), delegate ()
            {
                MBSaveLoad.DeleteSaveGame(savedGame.Save.Name);
                GetSavedGames().Remove(savedGame);
                OnSaveSelection(GetSavedGames().FirstOrDefault());
            }, null, ""), false);
        }

        private MBBindingList<SavedGameVM> GetSavedGames() => SaveGroups.FirstOrDefault()?.SavedGamesList;
	}

	public class CoopLoadScreen : SaveLoadScreen
	{
		public CoopLoadScreen() : base(false)
		{
		}
	}

	[OverrideView(typeof(CoopLoadScreen))]
	public class CoopLoadGameGauntletScreen : ScreenBase
	{
        private GauntletLayer _gauntletLayer;
        private CoopLoadUI _dataSource;
        private SpriteCategory _spriteCategory;

        public CoopLoadGameGauntletScreen() { }

		protected override void OnInitialize()
		{
			base.OnInitialize();
			_dataSource = new CoopLoadUI();
            _dataSource.SetDeleteInputKey(HotKeyManager.GetCategory("GenericPanelGameKeyCategory").GetHotKey("Delete"));
            _dataSource.SetDoneInputKey(HotKeyManager.GetCategory("GenericPanelGameKeyCategory").GetHotKey("Confirm"));
            _dataSource.SetCancelInputKey(HotKeyManager.GetCategory("GenericPanelGameKeyCategory").GetHotKey("Exit"));

            Game.Current?.GameStateManager.RegisterActiveStateDisableRequest(this);

            SpriteData spriteData = UIResourceManager.SpriteData;
            TwoDimensionEngineResourceContext resourceContext = UIResourceManager.ResourceContext;
            ResourceDepot uiresourceDepot = UIResourceManager.ResourceDepot;
            _spriteCategory = spriteData.SpriteCategories["ui_saveload"];
            _spriteCategory.Load(resourceContext, uiresourceDepot);

            _gauntletLayer = new GauntletLayer("GauntletLayer", 1);
            _gauntletLayer.LoadMovie("SaveLoadScreen", _dataSource);
			_gauntletLayer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
            _gauntletLayer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
            _gauntletLayer.IsFocusLayer = true;
            _gauntletLayer.Input.RegisterHotKeyCategory(HotKeyManager.GetCategory("GenericPanelGameKeyCategory"));
            ScreenManager.TrySetFocus(_gauntletLayer);
            AddLayer(_gauntletLayer);
		}

        protected override void OnFrameTick(float dt)
        {
            base.OnFrameTick(dt);
            if (!_dataSource.IsBusyWithAnAction)
            {
                if (_gauntletLayer.Input.IsHotKeyReleased("Exit"))
                {
                    _dataSource.ExecuteDone();
                    return;
                }
                if (_gauntletLayer.Input.IsHotKeyPressed("Confirm") && !_gauntletLayer.IsFocusedOnInput())
                {
                    _dataSource.ExecuteLoadSave();
                    return;
                }
                if (_gauntletLayer.Input.IsHotKeyPressed("Delete") && !_gauntletLayer.IsFocusedOnInput())
                {
                    _dataSource.DeleteSelectedSave();
					return;
                }
            }
        }

        protected override void OnFinalize()
        {
            base.OnFinalize();
            Game.Current?.GameStateManager.UnregisterActiveStateDisableRequest(this);
            RemoveLayer(_gauntletLayer);
            _gauntletLayer.IsFocusLayer = false;
            ScreenManager.TryLoseFocus(_gauntletLayer);
            _gauntletLayer = null;
            _dataSource.OnFinalize();
            _dataSource = null;
            _spriteCategory.Unload();
            Utilities.SetForceVsync(false);
        }
    }
}
