using TaleWorlds.GauntletUI;
using TaleWorlds.GauntletUI.BaseTypes;

namespace Coop.UI.MainMenuNotices
{
    /// <summary>
    /// Holds the row of notice images and moves to the selected one by switching to state "Notice{index}", so the
    /// prefab's VisualDefinition animates the slide with Gauntlet's own transitions. Lives in Coop.dll because
    /// Gauntlet only finds widget types in assemblies that are already loaded when GauntletUISubModule starts.
    /// </summary>
    public class CoopMainMenuNoticeSlideWidget : Widget
    {
        private int selectedIndex = -1;

        public CoopMainMenuNoticeSlideWidget(UIContext context) : base(context)
        {
        }

        [Editor(false)]
        public int SelectedIndex
        {
            get => selectedIndex;
            set
            {
                if (value == selectedIndex) return;
                selectedIndex = value;
                OnPropertyChanged(value, nameof(SelectedIndex));
                SetState("Notice" + value);
            }
        }
    }
}
