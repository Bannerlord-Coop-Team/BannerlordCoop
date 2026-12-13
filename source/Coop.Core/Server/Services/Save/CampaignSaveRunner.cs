using GameInterface.Services.Heroes.Interfaces;
using System;
using TaleWorlds.Core;

namespace Coop.Core.Server.Services.Save;

/// <summary>Persists the hosted world on the game thread using the host's save path.</summary>
public interface ICampaignSaveRunner
{
    string SaveName { get; }
    bool IsSaving { get; }

    /// <summary>False refuses the request. Otherwise call Completed once, after the write finishes.</summary>
    bool TrySave(CampaignSaveRequest request);
}

/// <summary>Writes directly like save_as on an in-game server. The dedicated server supplies its own runner.</summary>
internal class CampaignSaveRunner : ICampaignSaveRunner
{
    private readonly ISaveInterface saves;
    private string saveName;

    public CampaignSaveRunner(ISaveInterface saves)
    {
        this.saves = saves;
    }

    // Keep the first available slot for a new campaign that hasn't loaded a named save.
    public string SaveName => saveName ??= saves.CampaignSaveName;
    public bool IsSaving => saves.IsSaving;

    public bool TrySave(CampaignSaveRequest request)
    {
        var result = saves.SaveCurrentGameToFile(request.SaveName, request.Metadata);
        request.Completed(result.Success);
        return true;
    }
}

/// <summary>The Game.Save prefix records the session write before the host commits the campaign file.</summary>
public sealed class CampaignSaveRequest
{
    public string SaveName { get; }
    public CampaignSaveMetaDataArgs Metadata { get; }
    public bool SessionWritten { get; internal set; }
    public Action<bool> Completed { get; }

    internal CampaignSaveRequest(string saveName, CampaignSaveMetaDataArgs metadata, Action<bool> completed)
    {
        SaveName = saveName;
        Metadata = metadata;
        Completed = completed;
    }
}
