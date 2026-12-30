namespace GameInterface.Services.Save.Data;

/// <summary>The campaign and co-op session files for one save slot.</summary>
public readonly struct SaveFileNames
{
    public const string CampaignExtension = ".sav";
    public const string SidecarExtension = ".json";

    public string CampaignFileName { get; }
    public string SidecarFileName { get; }

    public SaveFileNames(string saveName)
    {
        CampaignFileName = saveName + CampaignExtension;
        SidecarFileName = saveName + SidecarExtension;
    }
}
