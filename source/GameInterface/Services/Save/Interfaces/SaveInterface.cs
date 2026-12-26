using Common.Logging;
using GameInterface.Services.Banners.Extensions;
using GameInterface.Services.Save.Data;
using Serilog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;
using TaleWorlds.SaveSystem;

namespace GameInterface.Services.Heroes.Interfaces;

public interface ISaveInterface : IGameAbstraction
{
    SaveResults SaveCurrentGame();

    /// <summary>Returns the written campaign and its sidecar. Success only requires the campaign file.</summary>
    SaveResults SaveCurrentGameToFile(string saveName);

    /// <summary>Writes the player campaign. The caller verifies the session through CoopSessionWritten.</summary>
    SaveResults SaveCurrentGameToFile(string saveName, CampaignSaveMetaDataArgs metadata);
    CampaignSaveMetaDataArgs GetWorldSaveMetaData(string saveName);

    /// <summary>True when the campaign file or its sidecar already exists under this name.</summary>
    bool SaveExists(string saveName);

    /// <summary>True when a campaign's SaveHandler can take a queued save.</summary>
    bool CanQueueSave { get; }

    /// <summary>True while the campaign's SaveHandler has a save queued or running.</summary>
    bool IsSaving { get; }

    /// <summary>Queues a named save on the campaign's SaveHandler. False when no campaign is loaded.</summary>
    bool TryQueueSave(string saveName);

    /// <summary>The slot every save of an ironman campaign goes to, or null when the campaign is not ironman.</summary>
    string IronmanSaveName { get; }

    /// <summary>The server's reusable slot for player-requested saves, or null without a campaign.</summary>
    string CampaignSaveName { get; }
}

internal class SaveInterface : ISaveInterface
{
    private readonly ILogger Logger = LogManager.GetLogger<SaveInterface>();

    public bool CanQueueSave => Campaign.Current?.SaveHandler != null;

    public bool IsSaving => Campaign.Current?.SaveHandler?.IsSaving == true;

    public string IronmanSaveName =>
        CampaignOptions.IsIronmanMode ? Campaign.Current?.SaveHandler?.IronmanModSaveName : null;

    public string CampaignSaveName => CanQueueSave
        ? MBSaveLoad.ActiveSaveSlotName ?? IronmanSaveName ?? MBSaveLoad.GetNextAvailableSaveName()
        : null;

    public bool TryQueueSave(string saveName)
    {
        var saveHandler = Campaign.Current?.SaveHandler;
        if (saveHandler == null) return false;

        saveHandler.SaveAs(saveName);
        return true;
    }

    public SaveResults SaveCurrentGame()
    {
        var saveDriver = new CoopInMemSaveDriver();
        var result = SaveCurrentGame("TransferSave", saveDriver);
        return new SaveResults(
            result.Success,
            result.Success ? saveDriver.Data : Array.Empty<byte>(),
            result.CampaignId);
    }

    public CampaignSaveMetaDataArgs GetWorldSaveMetaData(string saveName)
    {
        // Vanilla builds the save preview from the main hero and party. A hosted world has neither on the map.
        var campaign = Campaign.Current;
        var entries = new List<KeyValuePair<string, string>>
        {
            new("UniqueGameId", campaign.UniqueGameId ?? string.Empty),
            new("NewGameVersion", campaign.NewGameVersion ?? string.Empty),
            new("IronmanMode", CampaignOptions.IsIronmanMode ? "1" : "0"),
            new("DayLong", campaign.Models.CampaignTimeModel.CampaignStartTime.ElapsedDaysUntilNow.ToString(CultureInfo.InvariantCulture)),
            new("CharacterName", saveName),
            new("ClanBannerCode", saveName.ToSeededDefaultBanner().Serialize()),
        };
        CampaignEventDispatcher.Instance.CollectMetadataEntries(entries);
        return new CampaignSaveMetaDataArgs(ModuleHelper.GetActiveModules().Select(module => module.Id).ToArray(), entries.ToArray());
    }

    public SaveResults SaveCurrentGameToFile(string saveName) =>
        SaveCurrentGameToFile(saveName, null, includeSidecar: true);

    public SaveResults SaveCurrentGameToFile(string saveName, CampaignSaveMetaDataArgs metadata) =>
        SaveCurrentGameToFile(saveName, metadata, includeSidecar: false);

    private SaveResults SaveCurrentGameToFile(string saveName, CampaignSaveMetaDataArgs? metadata, bool includeSidecar)
    {
        if (string.IsNullOrWhiteSpace(saveName))
            throw new ArgumentException("Save name cannot be empty.", nameof(saveName));

        var files = new SaveFileNames(saveName);
        // Reports need a fresh attachment. A player save can overwrite a session that an open reader won't let us delete.
        if (includeSidecar) DeleteSaveFile(files.SidecarFileName);

        var result = WriteCampaignFile(saveName, metadata);
        if (!result.Success || !includeSidecar) return result;

        // The dedicated server file helper can throw on reads. Reports can still attach the campaign.
        try
        {
            return new SaveResults(true, result.Data, result.CampaignId, ReadSaveFile(files.SidecarFileName));
        }
        catch (Exception exception)
        {
            return new SaveResults(true, result.Data, result.CampaignId, null, exception);
        }
    }

    protected virtual SaveResults WriteCampaignFile(string saveName, CampaignSaveMetaDataArgs? metadata)
    {
        var result = SaveCurrentGame(saveName, new FileDriver(), metadata);
        if (!result.Success) return result;

        var data = ReadSaveFile(new SaveFileNames(saveName).CampaignFileName);
        if (data == null || data.Length == 0) return ReportSaveFailure("saved game file");
        return new SaveResults(true, data, result.CampaignId);
    }

    public bool SaveExists(string saveName)
    {
        var files = new SaveFileNames(saveName);
        return FileHelper.FileExists(FileDriver.GetSaveFilePath(files.CampaignFileName))
            || FileHelper.FileExists(FileDriver.GetSaveFilePath(files.SidecarFileName));
    }

    private static byte[] ReadSaveFile(string fileName) =>
        FileHelper.GetFileContent(FileDriver.GetSaveFilePath(fileName));

    private static void DeleteSaveFile(string fileName)
    {
        var path = FileDriver.GetSaveFilePath(fileName);
        FileHelper.DeleteFile(path);
        // FileHelper discards the platform helper's deletion result.
        if (FileHelper.FileExists(path))
            throw new IOException("Save file could not be deleted: " + fileName);
    }

    private SaveResults SaveCurrentGame(string saveName, ISaveDriver saveDriver, CampaignSaveMetaDataArgs? metadata = null)
    {
        if (Game.Current == null) return ReportSaveFailure(nameof(Game.Current));
        if (Campaign.Current == null) return ReportSaveFailure(nameof(Campaign.Current));
        if (Campaign.Current.SaveHandler == null) return ReportSaveFailure(nameof(Campaign.Current.SaveHandler));

        var dataArgs = metadata ?? Campaign.Current.SaveHandler.GetSaveMetaData();
        var metaData = MBSaveLoad.GetSaveMetaData(dataArgs);
        EnsureUsableGameVersion(metaData);

        CampaignEventDispatcher.Instance.OnBeforeSave();

        var saveResult = SaveResult.GeneralFailure;
        Game.Current.Save(metaData, saveName, saveDriver, result => saveResult = result);
        return new SaveResults(
            saveResult == SaveResult.Success,
            Array.Empty<byte>(),
            Campaign.Current?.UniqueGameId);
    }

    /// <summary>
    /// Headless hosts (the dedicated-server engine) ship no
    /// Parameters/Version.xml, so MBSaveLoad.CurrentVersion — and with it the
    /// "ApplicationVersion" this metadata was just stamped with — is Empty
    /// (i-1.-1.-1.-1). A client loading the transferred save then treats it as
    /// pre-1.3.0 and runs per-object legacy migration into members that don't
    /// exist in a modern save (MobileParty.OnLateLoad NRE). Re-stamp unusable
    /// version entries with the Native module's version, which every host has.
    /// </summary>
    private void EnsureUsableGameVersion(MetaData metaData)
    {
        if (GetVersion(metaData, "ApplicationVersion").Major > 0) return;

        var nativeVersion = ModuleHelper.GetModuleInfo("Native")?.Version ?? ApplicationVersion.Empty;
        if (nativeVersion.Major <= 0)
        {
            Logger.Error("Save metadata has no usable game version and the Native module version is unusable too; " +
                "clients will fail to load the transferred save.");
            return;
        }

        metaData["ApplicationVersion"] = nativeVersion.ToString();
        Logger.Information("Repaired transfer-save game version to {Version} (host had none)", nativeVersion);

        // The creation-version entry is only poisoned when the campaign itself was
        // created on a version-less host; repair it by the same rule.
        if (GetVersion(metaData, "NewGameVersion").Major <= 0)
        {
            metaData["NewGameVersion"] = nativeVersion.ToString();
        }
    }

    private static ApplicationVersion GetVersion(MetaData metaData, string key)
    {
        try
        {
            if (metaData.TryGetValue(key, out string value) && !string.IsNullOrEmpty(value))
            {
                return ApplicationVersion.FromString(value);
            }
        }
        catch (Exception)
        {
            // unparsable — treat as unusable
        }
        return ApplicationVersion.Empty;
    }

    /// <summary>
    /// Helper method for reporting save failures
    /// </summary>
    /// <param name="nullObjectName">Name of null object</param>
    /// <returns>Empty byte array</returns>
    private SaveResults ReportSaveFailure(string nullObjectName)
    {
        Logger.Error($"Failed to package game save. {nullObjectName} was Null.");
        return new SaveResults(false, Array.Empty<byte>(), null);
    }
}

public class SaveResults
{
    public bool Success { get; }
    public byte[] Data { get; }
    public string CampaignId { get; }
    public byte[] SidecarData { get; }
    public bool HasSidecar => SidecarData != null && SidecarData.Length > 0;
    /// <summary>The read failure when the campaign was saved but its sidecar could not be read.</summary>
    public Exception SidecarReadError { get; }

    public SaveResults(bool success, byte[] data, string saveId, byte[] sidecarData = null, Exception sidecarReadError = null)
    {
        Success = success;
        Data = data;
        CampaignId = saveId;
        SidecarData = sidecarData;
        SidecarReadError = sidecarReadError;
    }
}
