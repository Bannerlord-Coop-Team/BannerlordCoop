using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using HarmonyLib;
using LiteNetLib;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// The dedicated server's map scene has no battle terrain index map, so its own map patch lookup is always default.
/// The field battle scene then comes from the patch the requesting client sends, checked against the scene list.
/// </summary>
public class FieldBattleScenePatchTests : MapEventTestBase
{
    private const string IndexZeroScene = "e2e_index_0_scene";
    private const string IndexFiveScene = "e2e_index_5_scene";
    private const string NavalIndexNineScene = "e2e_naval_index_9_scene";

    public FieldBattleScenePatchTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void FieldBattleStart_ServerWithoutMapPatches_UsesRequesterPatchScene()
    {
        var client = Clients.First();
        var (heroId, partyId) = CreatePlayerHeroParty("Attacker");
        var battle = CreateServerMapEvent(attackerId: partyId);
        TestEnvironment.ConnectRegisteredPlayer(client, "Attacker");

        var start = WithServerScenes(new MapPatchData(), () =>
        {
            Server.Call(() => Server.GetRegisteredObject<Hero>(heroId).HitPoints = 100);
            return Assert.Single(RequestAttack(client.NetPeer, new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(), (int)BattleStartMode.Mission, battle.MapEventId, partyId,
                5, new Vec2(0.4f, 0.6f))));
        });

        Assert.Equal(IndexFiveScene, start.MissionInitializer.SceneName);
        Assert.Equal(0.4f, start.MissionInitializer.PatchCoordinates.X);
        Assert.Equal(0.6f, start.MissionInitializer.PatchCoordinates.Y);
    }

    [Fact]
    public void FieldBattleStart_ServerWithMapPatches_IgnoresRequesterPatch()
    {
        var battle = CreateServerMapEvent();
        var ownPatch = new MapPatchData { sceneIndex = 0, normalizedCoordinates = new Vec2(0.5f, 0.5f) };

        var record = WithServerScenes(ownPatch, () =>
        {
            MissionInitializerRecord created = default;
            Server.Call(() => created = new FieldBattleMissionInitializer().Create(
                Server.GetRegisteredObject<MapEvent>(battle.MapEventId), 1, default,
                new MapPatchData { sceneIndex = 5, normalizedCoordinates = new Vec2(0.4f, 0.6f) }));
            return created;
        });

        Assert.Equal(IndexZeroScene, record.SceneName);
        Assert.Equal(0.5f, record.PatchCoordinates.X);
    }

    [Theory]
    [InlineData(9)] // a naval scene's index on a land battle
    [InlineData(42)] // an index this server lists no scene for
    public void FieldBattleStart_ServerWithoutMapPatches_IgnoresUnlistedRequesterPatch(int sceneIndex)
    {
        var battle = CreateServerMapEvent();

        var record = WithServerScenes(new MapPatchData(), () =>
        {
            MissionInitializerRecord created = default;
            Server.Call(() => created = new FieldBattleMissionInitializer().Create(
                Server.GetRegisteredObject<MapEvent>(battle.MapEventId), 1, default,
                new MapPatchData { sceneIndex = sceneIndex, normalizedCoordinates = new Vec2(0.4f, 0.6f) }));
            return created;
        });

        Assert.Equal(IndexZeroScene, record.SceneName);
        Assert.Equal(0f, record.PatchCoordinates.X);
        Assert.Equal(0f, record.PatchCoordinates.Y);
    }

    [Fact]
    public void BattleStartRequest_CarriesClientMapPatchAtBattlePosition()
    {
        var client = Clients.First();
        var battle = CreateServerMapEvent();
        var patch = new MapPatchData { sceneIndex = 5, normalizedCoordinates = new Vec2(0.4f, 0.6f) };
        // A claimed mission makes the server reject the auto-resolve, so the request round trip has no side effects.
        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(battle.MapEventId)));

        try
        {
            client.NetworkSentMessages.Clear();
            Server.NetworkSentMessages.Clear();
            client.Call(() =>
            {
                var campaign = Campaign.Current;
                var previousScene = campaign._mapSceneWrapper;
                var mapEvent = client.GetRegisteredObject<MapEvent>(battle.MapEventId);
                var previousPosition = mapEvent.Position;
                // A position no party shares, so only a lookup at the battle position gets the patch.
                var battlePosition = new CampaignVec2(new Vec2(3f, 4f), isOnLand: true);
                var map = new Mock<IMapScene>();
                map.Setup(scene => scene.GetMapPatchAtPosition(in battlePosition)).Returns(patch);
                try
                {
                    mapEvent.Position = battlePosition;
                    campaign._mapSceneWrapper = map.Object;
                    var coordinator = UseBattleStartCoordinatorOf(client);
                    Assert.False(coordinator.RequestBlocking(BattleStartMode.Simulation, battle.MapEventId,
                        battle.AttackerPartyId));
                }
                finally
                {
                    campaign._mapSceneWrapper = previousScene;
                    mapEvent.Position = previousPosition;
                }
            }, MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(battle.MapEventId));
        }

        // The server's refusal came back, so the request did not just time out.
        Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleStartRequest>());
        Assert.Equal(5, request.MapPatchSceneIndex);
        Assert.Equal(0.4f, request.MapPatchCoordinates.X);
        Assert.Equal(0.6f, request.MapPatchCoordinates.Y);
    }

    private NetworkStartAttackMission[] RequestAttack(NetPeer peer, NetworkBattleStartRequest request)
    {
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.PropertyGetter(typeof(MBGameManager), nameof(MBGameManager.UnitSpawnPrioritization)))
            .ToArray();

        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(peer, request), disabledMethods);

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        return Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().ToArray();
    }

    /// <summary>
    /// Runs <paramref name="action"/> with a server map scene whose patch lookup returns <paramref name="serverPatch"/>
    /// and a scene list of a land index 0 scene, a land index 5 scene and a naval index 9 scene.
    /// </summary>
    private T WithServerScenes<T>(MapPatchData serverPatch, Func<T> action)
    {
        var previousManager = GameSceneDataManager.Instance;
        IMapScene? previousScene = null;
        DifficultyModel? previousDifficulty = null;
        MapWeatherModel? previousWeather = null;

        Server.Call(() =>
        {
            var campaign = Campaign.Current;
            previousScene = campaign._mapSceneWrapper;
            previousDifficulty = campaign.Models.DifficultyModel;
            previousWeather = campaign.Models.MapWeatherModel;

            var map = new Mock<IMapScene>();
            map.Setup(scene => scene.GetMapPatchAtPosition(in It.Ref<CampaignVec2>.IsAny)).Returns(serverPatch);
            campaign._mapSceneWrapper = map.Object;
            campaign.Models.DifficultyModel = Mock.Of<DifficultyModel>();
            campaign.Models.MapWeatherModel = Mock.Of<MapWeatherModel>();
        });

        var manager = new GameSceneDataManager();
        manager._singleplayerBattleScenes.Add(Scene(IndexZeroScene, 0, isNaval: false));
        manager._singleplayerBattleScenes.Add(Scene(IndexFiveScene, 5, isNaval: false));
        manager._singleplayerBattleScenes.Add(Scene(NavalIndexNineScene, 9, isNaval: true));
        GameSceneDataManager.Instance = manager;

        try
        {
            return action();
        }
        finally
        {
            GameSceneDataManager.Instance = previousManager;
            Server.Call(() =>
            {
                var campaign = Campaign.Current;
                campaign._mapSceneWrapper = previousScene;
                campaign.Models.DifficultyModel = previousDifficulty;
                campaign.Models.MapWeatherModel = previousWeather;
            });
        }
    }

    private static SingleplayerBattleSceneData Scene(string sceneId, int mapIndex, bool isNaval) =>
        new(sceneId, TerrainType.Plain, new List<TerrainType> { TerrainType.Plain }, ForestDensity.None,
            new List<int> { mapIndex }, isNaval);
}
