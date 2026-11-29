using Common.Logging;
using Serilog;
using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.TwoDimension;

namespace Coop.UI.MainMenuNotices
{
    /// <summary>
    /// Loads a cached main menu notice image, the way vanilla's OnlineImageTextureProvider loads its downloaded
    /// images. Lives in Coop.dll because Gauntlet only finds texture providers in assemblies that are already
    /// loaded when GauntletUISubModule starts.
    /// </summary>
    public class CoopMainMenuNoticeTextureProvider : TextureProvider
    {
        private static readonly ILogger Logger = LogManager.GetLogger<CoopMainMenuNoticeTextureProvider>();

        private string imagePath;
        private Texture texture;

        /// <summary>The image file relative to the game's user folder, like "Configs/BannerlordCoop/Notices/a.png".</summary>
        public string ImagePath
        {
            get => imagePath;
            set
            {
                if (value == imagePath) return;
                imagePath = value;
                texture = Load(value);
            }
        }

        protected override Texture OnGetTextureForRender(TwoDimensionContext twoDimensionContext, string name)
        {
            return texture;
        }

        // Runs inside the layer's Gauntlet update, so a failure is logged and leaves the card blank.
        private static Texture Load(string path)
        {
            var separator = path?.LastIndexOf('/') ?? -1;
            if (separator <= 0 || separator == path.Length - 1) return null;

            try
            {
                var folder = new PlatformDirectoryPath(PlatformFileType.User, path.Substring(0, separator));
                var file = new PlatformFilePath(folder, path.Substring(separator + 1));
                var engineTexture = TaleWorlds.Engine.Texture.CreateTextureFromPath(file);
                return engineTexture == null ? null : new Texture(new EngineTexture(engineTexture));
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "Could not load main menu notice image {Path}", path);
                return null;
            }
        }
    }
}
