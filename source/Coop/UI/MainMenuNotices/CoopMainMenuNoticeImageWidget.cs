using TaleWorlds.GauntletUI;
using TaleWorlds.GauntletUI.BaseTypes;
using TaleWorlds.Library;

namespace Coop.UI.MainMenuNotices
{
    /// <summary>
    /// Shows one cached main menu notice image through <see cref="CoopMainMenuNoticeTextureProvider"/>. Lives in
    /// Coop.dll because Gauntlet only finds widget types in assemblies that are already loaded when
    /// GauntletUISubModule starts.
    /// </summary>
    public class CoopMainMenuNoticeImageWidget : TextureWidget
    {
        private PlatformFilePath imagePath;

        public CoopMainMenuNoticeImageWidget(UIContext context) : base(context)
        {
            TextureProviderName = nameof(CoopMainMenuNoticeTextureProvider);
        }

        /// <summary>The image file relative to the game's user folder.</summary>
        [Editor(false)]
        public PlatformFilePath ImagePath
        {
            get => imagePath;
            set
            {
                if (value.Equals(imagePath)) return;
                imagePath = value;
                OnPropertyChanged<object>(value, nameof(ImagePath));
                SetTextureProviderProperty(nameof(CoopMainMenuNoticeTextureProvider.ImagePath), value);
            }
        }
    }
}
