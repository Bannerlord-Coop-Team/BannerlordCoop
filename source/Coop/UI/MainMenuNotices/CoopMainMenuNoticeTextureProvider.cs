using GameInterface.Services.UI.MainMenuNotices;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.TwoDimension;

namespace Coop.UI.MainMenuNotices
{
    /// <summary>
    /// Loads a main menu notice image from the notices cache folder, the way vanilla's OnlineImageTextureProvider
    /// loads its downloaded images. Lives in Coop.dll because Gauntlet only finds texture providers in assemblies
    /// that are already loaded when GauntletUISubModule starts.
    /// </summary>
    public class CoopMainMenuNoticeTextureProvider : TextureProvider
    {
        private string imageFile;
        private Texture texture;

        public string ImageFile
        {
            get => imageFile;
            set
            {
                if (value == imageFile) return;
                imageFile = value;
                texture = Load(value);
            }
        }

        protected override Texture OnGetTextureForRender(TwoDimensionContext twoDimensionContext, string name)
        {
            return texture;
        }

        private static Texture Load(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;

            var folder = new PlatformDirectoryPath(PlatformFileType.User, MainMenuNoticeCache.FolderPath);
            var engineTexture = TaleWorlds.Engine.Texture.CreateTextureFromPath(new PlatformFilePath(folder, fileName));
            return engineTexture == null ? null : new Texture(new EngineTexture(engineTexture));
        }
    }
}
