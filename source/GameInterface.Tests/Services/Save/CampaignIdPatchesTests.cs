using Common;
using Common.Messaging;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Save.Patches;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.SaveSystem.Load;
using Xunit;

namespace GameInterface.Tests.Services.Save;

/// <summary>
/// Checks that the save and load patches put the campaign's own id on GameSaved and GameLoaded.
/// </summary>
[Collection(ModInformationRoleCollection.Name)]
public class CampaignIdPatchesTests
{
    private const string SaveName = nameof(CampaignIdPatchesTests);

    [Fact]
    public void LoadPostfix_PublishesTheCampaignIdOfTheLoadedRoot()
    {
        var result = new LoadResult { Root = GameOf("Campaign_Root"), Successful = true };
        var saveName = SaveName;
        var published = new List<GameLoaded>();
        Action<MessagePayload<GameLoaded>> capture = payload => { if (payload.What.SaveName == SaveName) published.Add(payload.What); };
        MessageBroker.Instance.Subscribe(capture);
        try
        {
            LoadPatches.Postfix(null!, ref result, ref saveName);
        }
        finally
        {
            MessageBroker.Instance.Unsubscribe(capture);
        }

        Assert.Equal("Campaign_Root", Assert.Single(published).CampaignId);
    }

    [Fact]
    public void SavePrefix_OnServer_PublishesTheCampaignIdOfTheSavedGame()
    {
        var saveName = SaveName;
        var published = new List<GameSaved>();
        Action<MessagePayload<GameSaved>> capture = payload => { if (payload.What.SaveName == SaveName) published.Add(payload.What); };
        bool originalIsServer = ModInformation.IsServer;
        MessageBroker.Instance.Subscribe(capture);
        try
        {
            ModInformation.IsServer = true;
            SavePatches.Prefix(GameOf("Campaign_Saved"), ref saveName);
        }
        finally
        {
            ModInformation.IsServer = originalIsServer;
            MessageBroker.Instance.Unsubscribe(capture);
        }

        Assert.Equal("Campaign_Saved", Assert.Single(published).CampaignId);
    }

    private static Game GameOf(string campaignId)
    {
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign.UniqueGameId = campaignId;
        var game = ObjectHelper.SkipConstructor<Game>();
        game.GameType = campaign;
        return game;
    }
}
