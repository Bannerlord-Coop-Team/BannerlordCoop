using GameInterface.Services.Save.Patches;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.SaveSystem.Save;
using Xunit;

namespace GameInterface.Tests.Services.Save;

/// <summary>Ticks vanilla Game with a background save in progress and the PrintStatus finalizer applied.</summary>
public class SaveOutputPatchesTests
{
    [Fact]
    public void FaultedBackgroundSave_CompletesOnceAsFailedAndClearsTheActiveSave()
    {
        var (results, game) = TickActiveSave(
            Task.FromException<SaveResultWithMessage>(new IOException("saveauto1.sav is read only")));

        Assert.Equal(new[] { SaveResult.GeneralFailure }, results);
        Assert.Null(game._currentActiveSaveData);
    }

    [Fact]
    public void CompletedBackgroundSave_KeepsItsOwnResult()
    {
        var (results, game) = TickActiveSave(Task.FromResult(new SaveResultWithMessage(SaveResult.NoSpace, string.Empty)));

        Assert.Equal(new[] { SaveResult.NoSpace }, results);
        Assert.Null(game._currentActiveSaveData);
    }

    private static (List<SaveResult> Results, Game Game) TickActiveSave(Task<SaveResultWithMessage> backgroundSave)
    {
        var game = (Game)FormatterServices.GetUninitializedObject(typeof(Game));
        game._gameEntitySystem = new EntitySystem<GameHandler>();
        // Not the current manager, so OnTick skips the state and handler ticks and only finishes the save
        game.GameStateManager = (GameStateManager)FormatterServices.GetUninitializedObject(typeof(GameStateManager));
        var results = new List<SaveResult>();
        game._currentActiveSaveData = new Tuple<SaveOutput, Action<SaveResult>>(
            SaveOutput.CreateContinuing(backgroundSave), results.Add);

        var harmony = new Harmony($"{nameof(SaveOutputPatchesTests)}.{Guid.NewGuid():N}");
        try
        {
            harmony.CreateClassProcessor(typeof(SaveOutputPatches)).Patch();

            game.OnTick(0f);
            game.OnTick(0f);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        return (results, game);
    }
}
