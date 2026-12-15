using Common.Logging;
using GameInterface.Services.Heroes.Interfaces;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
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
    private static readonly ILogger Logger = LogManager.GetLogger<CampaignSaveRunner>();
    private readonly ISaveInterface saves;
    private readonly ICoopSaveManager saveManager;
    private string saveName;

    public CampaignSaveRunner(ISaveInterface saves, ICoopSaveManager saveManager)
    {
        this.saves = saves;
        this.saveManager = saveManager;
    }

    // Keep the first available slot for a new campaign that hasn't loaded a named save.
    public string SaveName => saveName ??= saves.CampaignSaveName;
    public bool IsSaving => saves.IsSaving;

    public bool TrySave(CampaignSaveRequest request)
    {
        string slot = Path.Combine(saveManager.DefaultPath, request.SaveName);
        var backups = new List<(string Path, string Backup)>();
        bool started = false;
        bool success = false;
        try
        {
            // Game.Save writes the session first, and the engine can still replace the campaign if that fails.
            foreach (string path in new[] { slot + ".sav", slot + saveManager.FileType })
            {
                string backup = null;
                if (File.Exists(path))
                {
                    backup = path + "." + Path.GetRandomFileName();
                    File.Copy(path, backup);
                }
                backups.Add((path, backup));
            }

            started = true;
            success = saves.SaveCurrentGameToFile(request.SaveName, request.Metadata).Success && request.SessionWritten;
        }
        finally
        {
            foreach (var (path, backup) in backups)
                FinishFile(path, backup, started && !success);
        }

        request.Completed(success);
        return true;
    }

    private static void FinishFile(string path, string backup, bool restore)
    {
        try
        {
            if (!restore)
            {
                if (backup != null) File.Delete(backup);
            }
            else if (backup == null) File.Delete(path);
            else if (!File.Exists(path)) File.Move(backup, path);
            else
            {
                try
                {
                    File.Replace(backup, path, null);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A reader can allow writes while denying the delete access needed by Replace.
                    using (var source = File.OpenRead(backup))
                    using (var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                        source.CopyTo(target);

                    File.Delete(backup);
                }
            }
        }
        catch (Exception ex)
        {
            // A locked file must not prevent restoring its sibling. Keep its snapshot for recovery.
            Logger.Error(ex, "Could not finish save for {Path}, previous copy at {Backup}", path, backup);
        }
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
