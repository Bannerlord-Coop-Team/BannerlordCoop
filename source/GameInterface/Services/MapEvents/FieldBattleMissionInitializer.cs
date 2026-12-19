using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents;

internal class FieldBattleMissionInitializer : IBattleMissionInitializer
{
    public int Priority => 0;

    public bool CanHandle(MapEvent mapEvent) => true;

    public MissionInitializerRecord Create(MapEvent battle, int randomTerrainSeed, AtmosphereInfo atmosphereOnCampaign,
        MapPatchData? requesterMapPatch = null)
    {
        bool isNavalEncounter = battle.IsNavalMapEvent;
        CampaignVec2 position = battle.Position;

        IMapScene mapSceneWrapper = Campaign.Current.MapSceneWrapper;
        MapPatchData mapPatchAtPosition = mapSceneWrapper.GetMapPatchAtPosition(position);

        // The dedicated server's map scene has no battle terrain index map, so its lookup is always default and every
        // field battle would get the index 0 scene. Use the requester's patch instead, if it names a listed scene.
        if (mapPatchAtPosition.Equals(default(MapPatchData)) &&
            requesterMapPatch is MapPatchData requested && IsUsableMapPatch(requested, isNavalEncounter))
        {
            mapPatchAtPosition = requested;
        }

        string battleScene = GetBattleSceneForMapPatch(mapPatchAtPosition, position, isNavalEncounter);
        MissionInitializerRecord record = new MissionInitializerRecord(battleScene);
        TerrainType faceTerrainType2 = Campaign.Current.MapSceneWrapper.GetFaceTerrainType(position.Face);
        record.TerrainType = (int)faceTerrainType2;
        record.DamageToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier();
        record.DamageFromPlayerToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier();
        record.NeedsRandomTerrain = false;
        record.PlayingInCampaignMode = true;

        // Seed chosen server-side and carried in NetworkStartAttackMission so every
        // client uses the same terrain seed for this battle.
        record.RandomTerrainSeed = randomTerrainSeed;
        record.AtmosphereOnCampaign = atmosphereOnCampaign;
        record.SceneHasMapPatch = true;
        record.DecalAtlasGroup = 2;
        record.PatchCoordinates = mapPatchAtPosition.normalizedCoordinates;
        position = battle.AttackerSide.LeaderParty.Position;
        Vec2 v2 = position.ToVec2();
        position = battle.DefenderSide.LeaderParty.Position;
        record.PatchEncounterDir = (v2 - position.ToVec2()).Normalized();

        return record;
    }

    /// <summary>A client-sent patch must name a scene this server lists for the encounter kind and stay on the map.</summary>
    internal static bool IsUsableMapPatch(MapPatchData mapPatch, bool isNavalEncounter)
    {
        Vec2 coordinates = mapPatch.normalizedCoordinates;
        if (!IsUnitRange(coordinates.X) || !IsUnitRange(coordinates.Y))
            return false;

        return GameSceneDataManager.Instance?.SingleplayerBattleScenes?.Any(scene =>
            scene.IsNaval == isNavalEncounter && scene.MapIndices.Contains(mapPatch.sceneIndex)) == true;
    }

    // NaN fails both comparisons, and infinities are outside the range.
    private static bool IsUnitRange(float value) => value >= 0f && value <= 1f;

    private static string GetBattleSceneForMapPatch(MapPatchData mapPatch, CampaignVec2 position, bool isNavalEncounter)
    {
        var battleScenes = GameSceneDataManager.Instance.SingleplayerBattleScenes
            .Where(scene => scene.MapIndices.Contains(mapPatch.sceneIndex) && scene.IsNaval == isNavalEncounter)
            .ToMBList();

        if (battleScenes.Count == 1)
        {
            return battleScenes[0].SceneID;
        }

        if (battleScenes.IsEmpty())
        {
            Campaign.Current.MapSceneWrapper.GetEnvironmentTerrainTypesCount(in position, out TerrainType terrainType);
            battleScenes = GameSceneDataManager.Instance.SingleplayerBattleScenes
                .Where(scene => scene.Terrain == terrainType && scene.IsNaval == isNavalEncounter)
                .ToMBList();

            if (battleScenes.IsEmpty())
            {
                battleScenes = GameSceneDataManager.Instance.SingleplayerBattleScenes
                    .Where(scene => scene.IsNaval == isNavalEncounter)
                    .ToMBList();
            }

            if (battleScenes.IsEmpty())
            {
                battleScenes = GameSceneDataManager.Instance.SingleplayerBattleScenes.ToMBList();
            }
        }
        else if (battleScenes.Count > 1 && isNavalEncounter)
        {
            Campaign.Current.MapSceneWrapper.GetEnvironmentTerrainTypesCount(in position, out TerrainType terrainType);
            var terrainBattleScenes = battleScenes.Where(scene => scene.Terrain == terrainType).ToMBList();
            if (!terrainBattleScenes.IsEmpty())
            {
                battleScenes = terrainBattleScenes;
            }
        }

        return battleScenes.GetRandomElement().SceneID;
    }
}
