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

public class SaveOutputPatchesTests
{
    [Fact]
    public void FaultedBackgroundSave_CompletesOnceAsFailed()
    {
        var game = (Game)FormatterServices.GetUninitializedObject(typeof(Game));
        game._gameEntitySystem = new EntitySystem<GameHandler>();
        var output = SaveOutput.CreateContinuing(
            Task.FromException<SaveResultWithMessage>(new IOException("saveauto1.sav is read only")));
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

        Assert.Equal(new[] { SaveResult.GeneralFailure }, results);
    }

    [Fact]
    public void Finalizer_WithoutException_KeepsTheResult()
    {
        var output = SaveOutput.CreateFailed(Array.Empty<SaveError>(), SaveResult.NoSpace);

        Assert.Null(SaveOutputPatches.Finalizer(output, null));
        Assert.Equal(SaveResult.NoSpace, output.Result);
    }
}
