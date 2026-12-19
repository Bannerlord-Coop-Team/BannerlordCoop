using HarmonyLib;
using Missions;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>An army patch that stops registering fails silently in the game.</summary>
public class ArmyPatchRegistrationTests : MissionTestEnvironment
{
    public ArmyPatchRegistrationTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void StartupAttachesEveryArmyPatchToItsNativeMethod()
    {
        var attached = Harmony.GetAllPatchedMethods().Select(Harmony.GetPatchInfo)
            .SelectMany(info => info.Prefixes.Concat(info.Postfixes)).Select(patch => patch.PatchMethod).ToHashSet();

        var declared = typeof(MissionModule).Assembly.GetTypes()
            .Where(type => type.GetCustomAttributes(false).OfType<HarmonyPatchCategory>()
                .Any(category => category.info.category == MissionModule.ArmyPatchCategory))
            .SelectMany(AccessTools.GetDeclaredMethods)
            .Where(method => method.IsDefined(typeof(HarmonyPrefix), false) || method.IsDefined(typeof(HarmonyPostfix), false))
            .ToArray();

        Assert.NotEmpty(declared);
        Assert.All(declared, method => Assert.Contains(method, attached));
    }
}
