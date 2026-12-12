using GameInterface.Services.Save.Patches;
using GameInterface.Tests.Bootstrap;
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
// Swaps the global Debug.DebugManager, so it runs apart from every parallel test
[Collection(nameof(SaveOutputPatchesCollection))]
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

    [Fact]
    public void SuccessfulSaveWhoseStatusPrintThrows_StillCompletesAsSuccess()
    {
        var previous = Debug.DebugManager;
        var debugger = new ThrowingPrintDebugger();
        Debug.DebugManager = debugger;
        try
        {
            var (results, game) = TickActiveSave(Task.FromResult(SaveResultWithMessage.Default));

            Assert.Equal(1, debugger.Throws);
            Assert.Equal(new[] { SaveResult.Success }, results);
            Assert.Null(game._currentActiveSaveData);
        }
        finally
        {
            Debug.DebugManager = previous;
        }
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

    /// <summary>Fails every print, as a broken status log would.</summary>
    private sealed class ThrowingPrintDebugger : TestDebugger, IDebugManager
    {
        public int Throws { get; private set; }

        void IDebugManager.Print(string message, int logLevel, Debug.DebugColor color, ulong debugFilter)
        {
            Throws++;
            throw new InvalidOperationException("The status print failed");
        }
    }
}

/// <summary>Runs the save patch tests apart from parallel tests, since one swaps the global Debug.DebugManager.</summary>
[CollectionDefinition(nameof(SaveOutputPatchesCollection), DisableParallelization = true)]
public class SaveOutputPatchesCollection
{
}
