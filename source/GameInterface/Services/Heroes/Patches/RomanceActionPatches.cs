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
using TaleWorlds.CampaignSystem.Party;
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
    private static bool ApplyPrefix(Hero firstHero, Hero secondHero,
        out (IMarriageCompletion Completion, Clan Clan, MobileParty LordParty) __state)
    {
        __state = default;
        if (ModInformation.IsClient) return CallOriginalPolicy.IsOriginalAllowed();
        if (!ContainerProvider.TryResolve<IMarriageCompletion>(out var completion)) return true;
        if (!completion.CanMarry(firstHero, secondHero, out var clan)) return false;

        // Only a call that started with two unmarried heroes may recover or clear their links.
        var moving = firstHero.Clan == clan ? secondHero : firstHero;
        var party = moving.PartyBelongedTo;
        __state = (completion, clan, party?.LeaderHero == moving && party.IsLordParty ? party : null);
        return true;
    }

    [HarmonyFinalizer]
    private static Exception ApplyFinalizer(Hero firstHero, Hero secondHero, Exception __exception,
        (IMarriageCompletion Completion, Clan Clan, MobileParty LordParty) __state)
    {
        if (__exception == null || __state.Completion == null ||
            firstHero.Spouse != secondHero || secondHero.Spouse != firstHero) return __exception;

        Logger.Error(__exception, "Interrupted marriage of {First} and {Second}", firstHero.StringId, secondHero.StringId);
        if (__state.Completion.IsComplete(firstHero, secondHero))
        {
            // A romance listener can throw after the level changed but before the sync postfix.
            MessageBroker.Instance.Publish(null, new RomanceStatesChanged());
            return null;
        }

        try
        {
            if (__state.Completion.Finish(firstHero, secondHero, __state.Clan, __state.LordParty)) return null;
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Could not finish interrupted marriage of {First} and {Second}", firstHero.StringId, secondHero.StringId);
        }

        firstHero.Spouse = null;
        return __exception;
    }
}
