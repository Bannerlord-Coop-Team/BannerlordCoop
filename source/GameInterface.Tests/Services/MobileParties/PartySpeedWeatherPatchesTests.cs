using Common.Util;
using GameInterface.Services.MobileParties.Patches;
using GameInterface.Tests.Services.SiegeEvents;
using HarmonyLib;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Library;
using Xunit;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace GameInterface.Tests.Services.MobileParties;

/// <summary>Checks the installed speed patches and exercises the game's cache in client-only rain.</summary>
[Collection(nameof(CampaignCurrentCollection))]
public class PartySpeedWeatherPatchesTests
{
    [Fact]
    public void LocalWeatherDoesNotAffectSpeedOrInvalidateTheCache()
    {
        var weather = new Mock<MapWeatherModel>();
        weather.Setup(model => model.GetWeatherEffectOnTerrainForPosition(It.IsAny<Vec2>()))
            .Returns(WeatherEventEffectOnTerrain.Wet);
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign._gameModels = ObjectHelper.SkipConstructor<GameModels>();
        campaign.Models.MapWeatherModel = weather.Object;
        campaign.Models.PartySpeedCalculatingModel = Mock.Of<PartySpeedModel>();

        var party = ObjectHelper.SkipConstructor<MobileParty>();
        party.Party = ObjectHelper.SkipConstructor<PartyBase>();
        party.Party.ItemRoster = new ItemRoster();
        party._itemRosterVersionNo = party.ItemRoster.VersionNo;
        party._partyPureSpeedLastCheckVersion = party.VersionNo;

        var previousCampaign = Campaign.Current;
        var harmony = new Harmony(nameof(PartySpeedWeatherPatchesTests));
        try
        {
            harmony.CreateClassProcessor(typeof(PartySpeedWeatherPatches)).Patch();

            // The cache fixture stubs the speed model, so check the real penalty sites in the patched game code.
            var model = typeof(DefaultPartySpeedCalculatingModel);
            var land = AccessTools.Method(model, nameof(DefaultPartySpeedCalculatingModel.CalculateLandBaseSpeed));
            var final = AccessTools.Method(model, nameof(DefaultPartySpeedCalculatingModel.CalculateFinalSpeed));
            var wet = AccessTools.Method(typeof(MapWeatherModel), nameof(MapWeatherModel.GetWeatherEffectOnTerrainForPosition));
            var snow = AccessTools.Method(typeof(MapWeatherModel), nameof(MapWeatherModel.GetWeatherEventInPosition));
            Assert.DoesNotContain(PatchProcessor.GetCurrentInstructions(land), code => code.Calls(wet));
            Assert.DoesNotContain(PatchProcessor.GetCurrentInstructions(final), code => code.Calls(snow));

            Campaign.Current = campaign;
            Assert.False(party.IsBaseSpeedCacheInvalid());

            party.UpdateVersionNo();
            Assert.True(party.IsBaseSpeedCacheInvalid());
            party.CalculateSpeedForPartyUnified();
            Assert.Equal(WeatherEventEffectOnTerrain.Default, party._lastWeatherTerrainEffect);
            Assert.False(party.IsBaseSpeedCacheInvalid());
        }
        finally
        {
            Campaign.Current = previousCampaign;
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
