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

/// <summary>Runs vanilla Game.OnSaveCompleted with the PrintStatus finalizer applied.</summary>
public class SaveOutputPatchesTests
{
    [Fact]
    public void FaultedBackgroundSave_CompletesOnceAsFailed()
    {
        var results = CompleteSave(
            Task.FromException<SaveResultWithMessage>(new IOException("saveauto1.sav is read only")));

        Assert.Equal(new[] { SaveResult.GeneralFailure }, results);
    }

    [Fact]
    public void SuccessfulBackgroundSave_StillCompletesAsSuccess()
    {
        var results = CompleteSave(Task.FromResult(SaveResultWithMessage.Default));

        Assert.Equal(new[] { SaveResult.Success }, results);
    }

    private static List<SaveResult> CompleteSave(Task<SaveResultWithMessage> backgroundSave)
    {
        var game = (Game)FormatterServices.GetUninitializedObject(typeof(Game));
        game._gameEntitySystem = new EntitySystem<GameHandler>();
        var output = SaveOutput.CreateContinuing(backgroundSave);
        var results = new List<SaveResult>();

        var harmony = new Harmony($"{nameof(SaveOutputPatchesTests)}.{Guid.NewGuid():N}");
        try
        {
            harmony.CreateClassProcessor(typeof(SaveOutputPatches)).Patch();

            game.OnSaveCompleted(output, results.Add);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        return results;
    }
}
