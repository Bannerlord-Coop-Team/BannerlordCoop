using Common;
using Common.Messaging;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Save.Patches;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.SaveSystem;
using TaleWorlds.SaveSystem.Load;
using Xunit;

namespace GameInterface.Tests.Services.Save;

/// <summary>
/// Calls vanilla SaveManager.Load and Game.Save with the load and save patches applied, and checks the
/// campaign id they put on GameLoaded and GameSaved.
/// </summary>
[Collection(ModInformationRoleCollection.Name)]
public class CampaignIdPatchesTests
{
    private const string SaveName = nameof(CampaignIdPatchesTests);
    private const string LoadedCampaignId = "Campaign_Root";

    [Fact]
    public void Load_PublishesTheCampaignIdOfTheLoadedRoot()
    {
        var load = AccessTools.Method(typeof(SaveManager), nameof(SaveManager.Load), new[] { typeof(string), typeof(ISaveDriver), typeof(bool) });
        var published = new List<GameLoaded>();
        Action<MessagePayload<GameLoaded>> capture = payload => { if (payload.What.SaveName == SaveName) published.Add(payload.What); };
        MessageBroker.Instance.Subscribe(capture);
        try
        {
            RunPatched(typeof(LoadPatches), load, nameof(SkipLoad), () => SaveManager.Load(SaveName, null!, true));
        }
        finally
        {
            MessageBroker.Instance.Unsubscribe(capture);
        }

        Assert.Equal(LoadedCampaignId, Assert.Single(published).CampaignId);
    }

    [Fact]
    public void Save_OnServer_PublishesTheCampaignIdOfTheSavedGame()
    {
        var game = GameOf("Campaign_Saved");
        var save = AccessTools.Method(typeof(Game), nameof(Game.Save));
        var published = new List<GameSaved>();
        Action<MessagePayload<GameSaved>> capture = payload => { if (payload.What.SaveName == SaveName) published.Add(payload.What); };
        bool originalIsServer = ModInformation.IsServer;
        MessageBroker.Instance.Subscribe(capture);
        try
        {
            ModInformation.IsServer = true;
            RunPatched(typeof(SavePatches), save, nameof(SkipSave), () => game.Save(new MetaData(), SaveName, null!, _ => { }));
        }
        finally
        {
            ModInformation.IsServer = originalIsServer;
            MessageBroker.Instance.Unsubscribe(capture);
        }

        Assert.Equal("Campaign_Saved", Assert.Single(published).CampaignId);
    }

    // Applies the patch class under its own owner, with a last-running prefix that stands in for the native work.
    private static void RunPatched(Type patches, MethodBase original, string skipPrefix, Action call)
    {
        var harmony = new Harmony($"{nameof(CampaignIdPatchesTests)}.{Guid.NewGuid():N}");
        try
        {
            harmony.CreateClassProcessor(patches).Patch();
            harmony.Patch(original, prefix: new HarmonyMethod(typeof(CampaignIdPatchesTests), skipPrefix) { priority = Priority.Last });
            call();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    // Hands back the prepared result in place of reading this test's save, so the real postfix sees a loaded root.
    private static bool SkipLoad(string saveName, ref LoadResult __result)
    {
        if (saveName != SaveName) return true;
        __result = new LoadResult { Root = GameOf(LoadedCampaignId), Successful = true };
        return false;
    }

    // Skips native serialization of this test's save; the save patch's prefix has already run.
    private static bool SkipSave(string saveName) => saveName != SaveName;

    private static Game GameOf(string campaignId)
    {
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign.UniqueGameId = campaignId;
        var game = ObjectHelper.SkipConstructor<Game>();
        game.GameType = campaign;
        return game;
    }
}
