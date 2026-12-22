using System.Text.Json.Serialization;

namespace GameInterface.Services.UI.HostingOptions;

/// <summary>Stores whether the player chose to skip the hosting options popup.</summary>
public class HostingOptionsPreference
{
    [JsonPropertyName("doNotShowAgain")]
    public bool DoNotShowAgain { get; set; }
}
