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

        private PlatformFilePath imagePath;
        private Texture texture;

        /// <summary>The cached image path supplied by the notice view model.</summary>
        public PlatformFilePath ImagePath
        {
            get => imagePath;
            set
            {
                if (value.Equals(imagePath)) return;
                imagePath = value;
                texture = Load(value);
            }
        }

        protected override Texture OnGetTextureForRender(TwoDimensionContext twoDimensionContext, string name)
        {
            return texture;
        }

        // Runs inside Gauntlet's update. An image failure leaves its slot blank.
        private static Texture Load(PlatformFilePath path)
        {
            if (string.IsNullOrEmpty(path.FileName)) return null;

            try
            {
                var engineTexture = TaleWorlds.Engine.Texture.CreateTextureFromPath(path);
                if (engineTexture != null) return new Texture(new EngineTexture(engineTexture));

                Logger.Warning("Could not load main menu notice image {Path}", path);
                return null;
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "Could not load main menu notice image {Path}", path);
                return null;
            }
        }
    }
}
