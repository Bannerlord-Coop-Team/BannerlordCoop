using Common.Logging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit.Abstractions;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace E2E.Tests.Services.Issues;

public class GangLeaderNeedsToOffloadStolenGoodsAcceptTests : IDisposable
{
    // The quest is built without its constructor, so only the hideout reveal of the accept runs its vanilla body
    private static readonly MethodBase[] AcceptSteps =
    {
        AccessTools.Method(typeof(QuestBase), nameof(QuestBase.StartQuest)),
        AccessTools.Method(typeof(QuestBase), nameof(QuestBase.AddLog)),
        AccessTools.Method(typeof(QuestBase), nameof(QuestBase.AddTrackedObject)),
        AccessTools.PropertyGetter(typeof(Quest), nameof(Quest.PlayerStartsQuestLogText)),
    };

    private readonly string hideoutId;

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance ClientA => TestEnvironment.Clients.First();

    public GangLeaderNeedsToOffloadStolenGoodsAcceptTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
        RecompileAccept();

        hideoutId = TestEnvironment.CreateRegisteredObject<Settlement>();
        ClientA.Call(() => ClientA.GetRegisteredObject<Settlement>(hideoutId)._isVisible = false);
    }

    // The accept was built before AutoSync patched the setter and skips it, so a throwaway patch rebuilds it to call the managed setter
    private static void RecompileAccept()
    {
        var accept = AccessTools.Method(typeof(Quest), nameof(Quest.QuestAcceptedConsequences));
        var harmony = new Harmony($"e2e.stolen-goods-accept.{Guid.NewGuid():N}");
        harmony.Patch(accept,
            prefix: new HarmonyMethod(typeof(GangLeaderNeedsToOffloadStolenGoodsAcceptTests), nameof(NoOp)));
        harmony.UnpatchAll(harmony.Id);
    }

    private static void NoOp() { }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    [Fact]
    public void AcceptRevealsTheHideoutOnTheOwnerWithoutManagedWriteError()
    {
        int errorCount = 0;
        Action<string> captureError = message =>
        {
            if (message.Contains("Client updated managed") && message.Contains("Settlement.IsVisible"))
                Interlocked.Increment(ref errorCount);
        };
        OutputSinkManager.AddLogCallback(captureError);

        try
        {
            ClientA.Call(() =>
            {
                var quest = ObjectHelper.SkipConstructor<Quest>();
                var hideout = ClientA.GetRegisteredObject<Settlement>(hideoutId);
                AccessTools.Field(typeof(Quest), nameof(Quest._questHideout)).SetValue(quest, hideout);

                quest.QuestAcceptedConsequences();
            }, AcceptSteps);

            Assert.Equal(0, Volatile.Read(ref errorCount));
            Assert.Single(ClientA.InternalMessages.GetMessages<QuestAcceptanceStarted>());
            ClientA.Call(() => Assert.True(ClientA.GetRegisteredObject<Settlement>(hideoutId).IsVisible));

            // Any other client write of the hideout still logs
            ClientA.Call(() => ClientA.GetRegisteredObject<Settlement>(hideoutId).IsVisible = false);
            Assert.Equal(1, Volatile.Read(ref errorCount));
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(captureError);
        }
    }
}
