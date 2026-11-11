using Common;
using Common.Logging;
using GameInterface.Policies;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Patches the <c>&lt;ServerOnly&gt;</c> methods of a <see cref="CoopAddonManifest"/>. If one fails, all of that
/// manifest's patches are removed, the same as a coop addon's patch category.
/// </summary>
internal class ManifestPatchRegistration : IHarmonyPatchRegistration
{
    private static readonly ILogger Logger = LogManager.GetLogger<ManifestPatchRegistration>();
    private static readonly MethodInfo ServerOnlyPrefixMethod = AccessTools.Method(typeof(ManifestPatchRegistration), nameof(ServerOnlyPrefix));

    private readonly string manifestName;
    private readonly IEnumerable<MethodInfo> serverOnlyMethods;

    public ManifestPatchRegistration(string manifestName, IEnumerable<MethodInfo> serverOnlyMethods)
    {
        this.manifestName = manifestName;
        this.serverOnlyMethods = serverOnlyMethods;
    }

    public void Apply(Harmony harmony)
    {
        var patched = new List<MethodInfo>();
        try
        {
            foreach (var method in serverOnlyMethods)
            {
                harmony.Patch(method, prefix: new HarmonyMethod(ServerOnlyPrefixMethod));
                patched.Add(method);
            }
        }
        catch (Exception e)
        {
            foreach (var method in patched)
                harmony.Unpatch(method, ServerOnlyPrefixMethod);

            Logger.Error(e, "Skipping the patches of {Module}'s {File}, one failed to apply", manifestName, CoopAddonManifest.FileName);
        }
    }

    // Received messages still run the method, so a change the server sends isn't blocked.
    private static bool ServerOnlyPrefix() => CallOriginalPolicy.IsOriginalAllowed() || ModInformation.IsServer;
}
