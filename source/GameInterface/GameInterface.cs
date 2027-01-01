using Common.Logging;
using GameInterface.AutoSync;
using GameInterface.Services.Addons;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace GameInterface;

public interface IGameInterface : IDisposable
{
    void PatchAll();
    void PatchGameStarted();
    void UnpatchAll();
}

public class GameInterface : IGameInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<GameInterface>();

    public const string HARMONY_STATIC_FIXES_CATEGORY = "HarmonyStaticFixes";
    public const string HARMONY_UI_LOADING_CATEGORY = "UILoadingPatches";

    // Applied at boot by CoopMod so it is active before native first-time minor-faction initialization
    public const string HARMONY_CONFIGURED_MINOR_FACTION_CATEGORY = "ConfiguredMinorFactionPatches";

    public const string HARMONY_GAME_STARTED_CATEGORY = "GameStartedPatches";

    // Quest framework and per-quest patches, applied only while the quest feature flag is on
    public const string HARMONY_QUESTS_CATEGORY = "QuestPatches";

    // War Sails (NavalDLC) campaign patches, applied only while NavalDLC co-op is active
    public const string HARMONY_NAVAL_CATEGORY = "NavalPatches";

    private const string PatchingFailedEarlierMessage =
        "Patching failed earlier in this session. Restart Bannerlord before joining or hosting again.";

    internal static bool gameStartedPatchesApplied;

    // Patches outlive the container, so a later attempt would otherwise take the reconnect path over a partial install.
    private static readonly ConcurrentDictionary<string, Exception> failedPatchAttempts =
        new ConcurrentDictionary<string, Exception>();

    private readonly Harmony harmony;
    private readonly IAutoSyncPatchCollector patchCollector;
    private readonly IAutoSyncPatcher autoSyncPatcher;
    private readonly IGameInterfacePatchInstaller patchInstaller;
    private readonly IEnumerable<HarmonyPatchCategoryRegistration> patchCategories;
    private readonly IEnumerable<AddonPatchRegistration> addonPatches;

    public GameInterface(
        Harmony harmony,
        IAutoSyncPatchCollector patchCollector,
        IAutoSyncPatcher autoSyncPatcher,
        IGameInterfacePatchInstaller patchInstaller,
        IEnumerable<HarmonyPatchCategoryRegistration> patchCategories,
        IEnumerable<AddonPatchRegistration> addonPatches)
    {
        this.harmony = harmony;
        this.patchCollector = patchCollector;
        this.autoSyncPatcher = autoSyncPatcher;
        this.patchInstaller = patchInstaller;
        this.patchCategories = patchCategories;
        this.addonPatches = addonPatches;
    }

    public void Dispose()
    {
    }

    public void PatchAll()
    {
        if (failedPatchAttempts.TryGetValue(harmony.Id, out Exception earlierFailure))
        {
            throw new InvalidOperationException(PatchingFailedEarlierMessage, earlierFailure);
        }

        if (Harmony.HasAnyPatches(harmony.Id))
        {
            // Reconnect skips the install below, so handlers torn down on disconnect must be rebound here.
            autoSyncPatcher.RebindHandlers();
            ApplyAddonPatches();
            return;
        }

        try
        {
            PatchAllCore();
        }
        catch (Exception e)
        {
            // UnpatchAll is disabled, so whatever was applied before the failure stays for the whole process.
            if (Harmony.HasAnyPatches(harmony.Id))
            {
                failedPatchAttempts.TryAdd(harmony.Id, e);
            }

            throw;
        }
    }

    private void PatchAllCore()
    {
        var step = Stopwatch.StartNew();
        // First, because a method patched earlier can get a synced setter inlined, which skips the setter's sync patch.
        autoSyncPatcher.DetourSetters();

        patchInstaller.Install(harmony);

        foreach (HarmonyPatchCategoryRegistration patchCategory in patchCategories)
        {
            // Left for PatchGameStarted, which runs once AutoSync has patched its targets.
            if (patchCategory.Category == HARMONY_GAME_STARTED_CATEGORY) continue;

            patchCategory.Apply(harmony);
        }

        ApplyAddonPatches();
        Logger.Information("Applied co-op and addon patches in {ApplyTime} ms", step.ElapsedMilliseconds);

        autoSyncPatcher.PatchAll();
    }

    // Runs every session, since each lists the addons whose patches failed.
    private void ApplyAddonPatches()
    {
        foreach (AddonPatchRegistration addonPatch in addonPatches)
        {
            addonPatch.Apply();
        }
    }

    public void PatchGameStarted()
    {
        if (gameStartedPatchesApplied) return;

        harmony.PatchCategory(typeof(GameInterface).Assembly, HARMONY_GAME_STARTED_CATEGORY);
        if (AutoSyncPatcher.Assembly != null)
            harmony.PatchCategory(AutoSyncPatcher.Assembly, HARMONY_GAME_STARTED_CATEGORY);
        foreach (var patchCategory in patchCategories.Where(registration => registration.Category == HARMONY_GAME_STARTED_CATEGORY))
            patchCategory.Apply(harmony);
        gameStartedPatchesApplied = true;
    }

    public void UnpatchAll()
    {
        // Disabled: container disposal relies on patches staying live through teardown.
        return;

        patchCollector.UnpatchAll();
        harmony.UnpatchAll();
    }
}
