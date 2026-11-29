using TaleWorlds.GauntletUI;
using TaleWorlds.GauntletUI.BaseTypes;

namespace Coop.UI.MainMenuNotices
{
    /// <summary>
    /// Shows one cached main menu notice image through <see cref="CoopMainMenuNoticeTextureProvider"/>. Lives in
    /// Coop.dll because Gauntlet only finds widget types in assemblies that are already loaded when
    /// GauntletUISubModule starts.
    /// </summary>
    public class CoopMainMenuNoticeImageWidget : TextureWidget
    {
        private string imageFile;

        public CoopMainMenuNoticeImageWidget(UIContext context) : base(context)
        {
            TextureProviderName = nameof(CoopMainMenuNoticeTextureProvider);
        }

        [Editor(false)]
        public string ImageFile
        {
            get => imageFile;
            set
            {
                if (value == imageFile) return;
                imageFile = value;
                OnPropertyChanged(value, nameof(ImageFile));
                SetTextureProviderProperty(nameof(CoopMainMenuNoticeTextureProvider.ImageFile), value);
            }
        }
    }
}
