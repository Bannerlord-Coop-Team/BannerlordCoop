using Common;
using Common.Logging;
using Common.Messaging;
using Common.Util;
using GameInterface.Policies;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Messages.RomanceFlow;
using GameInterface.Services.Heroes.RomanceFlow;
using HarmonyLib;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Heroes.Patches;

[HarmonyPatch(typeof(ChangeRomanticStateAction))]
internal class RomanceActionPatches
{
    [HarmonyPatch(nameof(ChangeRomanticStateAction.Apply))]
    [HarmonyPrefix]
    private static bool ApplyPrefix(Hero person1, Hero person2, Romance.RomanceLevelEnum toWhat)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed()) return true;

        if (person1.IsControlledByThisInstance() || person2.IsControlledByThisInstance())
        {
            var state = Romance.GetRomanticState(person1, person2);
            MessageBroker.Instance.Publish(
                person1,
                new RomanticStateChangeRequested(
                    person1,
                    person2,
                    toWhat,
                    state?.ProgressToNextLevel ?? 0,
                    state?.LastVisit ?? 0f,
                    state?.ScoreFromPersuasion ?? 0f));

            using (new AllowedThread())
            {
                ChangeRomanticStateAction.Apply(person1, person2, toWhat);
            }
        }

        return false;
    }

    [HarmonyPatch(nameof(ChangeRomanticStateAction.Apply))]
    [HarmonyPostfix]
    private static void ApplyPostfix()
    {
        if (!ModInformation.IsServer) return;

        MessageBroker.Instance.Publish(null, new RomanceStatesChanged());
    }
}

[HarmonyPatch(typeof(MarriageAction), nameof(MarriageAction.Apply))]
internal class MarriageActionPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<MarriageActionPatches>();

    [HarmonyPrefix]
    private static bool ApplyPrefix(Hero firstHero, Hero secondHero)
    {
        if (ModInformation.IsClient) return CallOriginalPolicy.IsOriginalAllowed();
        // Vanilla turns down a hero without a clan itself, but the model throws on one.
        if (firstHero.Clan == null || secondHero.Clan == null) return true;
        if (Campaign.Current.Models.MarriageModel.GetClanAfterMarriage(firstHero, secondHero) != null) return true;

        Logger.Warning("No marriage clan for {First} and {Second}", firstHero.StringId, secondHero.StringId);
        return false;
    }

    [HarmonyFinalizer]
    private static Exception ApplyFinalizer(Hero firstHero, Hero secondHero, Exception __exception)
    {
        if (__exception == null || ModInformation.IsClient ||
            firstHero.Spouse != secondHero || secondHero.Spouse != firstHero) return __exception;
        if (!ContainerProvider.TryResolve<IMarriageCompletion>(out var completion)) return __exception;

        Logger.Error(__exception, "Interrupted marriage of {First} and {Second}", firstHero.StringId, secondHero.StringId);
        completion.Finish(firstHero, secondHero);
        return null;
    }
}
