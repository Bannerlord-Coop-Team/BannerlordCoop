using Autofac;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.Locations;
using GameInterface.Services.Time.UI;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using GameInterface.Services.UI.PlayerNameplates;
using Missions;
using Missions.Agents;
using Missions.Battles;
using Missions.Services.Network;
using Missions.Taverns;
using Missions.Tournaments;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises actual controller graphs while the client session stays alive.</summary>
public class MissionLifetimeTests : MissionTestEnvironment
{
    public MissionLifetimeTests(ITestOutputHelper output) : base(output, numClients: 1) { }

    [Theory]
    [InlineData(typeof(CoopBattleController), 0)]
    [InlineData(typeof(CoopBattleController), 1)]
    [InlineData(typeof(CoopBattleController), 2)]
    [InlineData(typeof(CoopLocationsController), 0)]
    [InlineData(typeof(CoopLocationsController), 1)]
    [InlineData(typeof(CoopLocationsController), 2)]
    [InlineData(typeof(CoopTournamentController), 0)]
    [InlineData(typeof(CoopTournamentController), 1)]
    [InlineData(typeof(CoopTournamentController), 2)]
    public void EndedMissionGraphsAreCollectibleBeforeSessionShutdown(Type controllerType, int exitPath)
    {
        var client = Clients.Single();
        var references = new List<WeakReference>();
        client.Call(() =>
        {
            for (int i = 0; i < 3; i++)
                references.AddRange(CreateAndEnd(client, controllerType, exitPath));
        });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(references, reference => Assert.False(reference.IsAlive));
        GC.KeepAlive(client.Container);
    }

    [Fact]
    public void IncompleteUpdateStream_RequestsAuthoritativeTournamentLeave()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.Single();
        SetControllerId(client, "host");

        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.Shell.CurrentState = Mission.State.Continuing;
            using var controller = client.Resolve<CoopTournamentController>();
            controller.Mission = mission.Shell;
            var host = new TournamentContestantData(
                "host-slot", "character", 1, "host", "Host", true, false, true, null);
            var snapshot = new TournamentSessionSnapshot(
                "session", "mission", "town", "scene", "prize", TournamentSessionPhase.LiveMatch,
                7, 1, "match", "host", Array.Empty<string>(), new[] { host }, Array.Empty<string>(),
                Array.Empty<TournamentPlayerChoiceData>(), Array.Empty<TournamentRoundData>(),
                0, 0, 1, false, false, null);
            controller.Initialize(snapshot, ObjectHelper.SkipConstructor<CoopTournamentBehavior>(),
                new CoopTournamentFightMissionController(null), mission.Shell);
            client.Resolve<IMissionContext>().MarkUpdateStreamIncomplete("peer");

            controller.OnPreMissionTick(0f);
            controller.OnPreMissionTick(0f);

            Assert.Equal(new[] { (snapshot.SessionId, snapshot.Revision) },
                client.NetworkSentMessages.GetMessages<NetworkRequestLeaveActiveTournament>()
                    .Select(request => (request.SessionId, request.ExpectedRevision)));
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> CreateAndEnd(EnvironmentInstance client, Type controllerType, int exitPath)
    {
        CoopMissionController controller;
        PlayerNameplateMissionView nameplates;
        MissionMapTimeView mapTime;
        if (controllerType == typeof(CoopLocationsController))
        {
            var behaviors = client.Resolve<IEnumerable<ILocationMissionBehavior>>().ToArray();
            controller = behaviors.OfType<CoopLocationsController>().Single();
            nameplates = behaviors.OfType<PlayerNameplateMissionView>().Single();
            mapTime = behaviors.OfType<MissionMapTimeView>().Single();
        }
        else
        {
            controller = (CoopMissionController)client.Container.Resolve(controllerType);
            if (controller is CoopBattleController battle)
            {
                nameplates = battle.PlayerNameplateView;
                mapTime = battle.MapTimeView;
            }
            else if (controller is CoopTournamentController tournament)
            {
                nameplates = tournament.PlayerNameplateView;
                mapTime = tournament.MapTimeView;
            }
            else
                throw new InvalidOperationException($"Unsupported mission controller: {controller.GetType().Name}");
        }
        var nameplateResolver = typeof(PlayerNameplateMissionView)
            .GetField("controllerResolver", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(nameplates)!;
        var component = (ICoopMissionComponent)typeof(CoopMissionController)
            .GetField("coopMissionComponent", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(controller)!;
        var references = new List<WeakReference>
        {
            new WeakReference(controller), new WeakReference(component),
            new WeakReference(nameplates), new WeakReference(mapTime), new WeakReference(nameplateResolver),
            new WeakReference(component.AgentMovementHandler), new WeakReference(component.AgentActionHandler),
            new WeakReference(component.MissileHandler), new WeakReference(component.WeaponDropHandler),
            new WeakReference(component.WeaponPickupHandler), new WeakReference(component.AgentDeathHandler)
        };
        if (controller is CoopLocationsController)
        {
            var item = MissionTestObjects.CreateWorldItem();
            client.Resolve<INetworkWorldItemRegistry>().Register(Guid.NewGuid(), item);
            references.Add(new WeakReference(item));
        }
        if (exitPath == 0) controller.OnEndMissionInternal();
        else if (exitPath == 1) controller.OnRemoveBehavior();
        else controller.Dispose();
        controller.OnEndMissionInternal();
        controller.OnRemoveBehavior();
        controller.Dispose();
        return references;
    }
}
