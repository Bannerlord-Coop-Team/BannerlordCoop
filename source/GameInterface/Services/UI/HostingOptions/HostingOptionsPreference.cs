using GameInterface.Services.UI.CoopOptions;
using System.Text.Json.Serialization;

namespace GameInterface.Services.UI.HostingOptions;

/// <summary>Stores whether the player chose to skip the hosting options popup.</summary>
public class HostingOptionsPreference
{
    public const string TabId = "Hosting";
    public const string SectionId = "HostingOptionsPopup";

    [JsonPropertyName("doNotShowAgain")]
    public bool DoNotShowAgain { get; set; }

    public static bool IsSkipped(CoopOptionsData options)
    {
        return options.TryGetSection(TabId, SectionId, out HostingOptionsPreference saved) &&
               saved.DoNotShowAgain;
    }
}
