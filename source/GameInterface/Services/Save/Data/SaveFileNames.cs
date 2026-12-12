namespace GameInterface.Services.Save.Data;

/// <summary>The campaign and co-op session files for one save slot.</summary>
public readonly struct SaveFileNames
{
    public const string CampaignExtension = ".sav";
    public const string SidecarExtension = ".json";

    public string Campaign { get; }
    public string Sidecar { get; }

    public SaveFileNames(string saveName)
    {
        Campaign = saveName + CampaignExtension;
        Sidecar = saveName + SidecarExtension;
    }
}
