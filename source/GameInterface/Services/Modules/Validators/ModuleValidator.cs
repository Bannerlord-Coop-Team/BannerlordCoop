using Common;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace GameInterface.Services.Modules.Validators;

/// <summary>
/// Validates and compares the modules of the clients with the modules of the server. 
/// </summary>
public interface IModuleValidator
{
    /// <summary>
    /// Compares two lists of <see cref="ModuleInfo"/>, regardless of the order or sorting of the two lists. The server list specifies what the client list must fulfil. <para/>
    /// Checks that the game versions match (changeset aside), that the client has no unsupported DLC enabled, and that community modules and DLC
    /// match exactly in both directions, versions included. Official non-DLC modules, Birth and Aging Options and the DedicatedServer.* host modules are exempt from the exact match.
    /// </summary>
    /// <param name="serverModules">The server modules</param>
    /// <param name="clientModules">The client modules</param>
    /// <param name="displayNames">Optional display name per module id, only used to make the reason readable.</param>
    /// <returns>Null if the validation was successful, otherwise a reason for the failure of the validation.</returns>
    public bool Validate(IEnumerable<ModuleInfo> serverModules, IEnumerable<ModuleInfo> clientModules, out string error, IReadOnlyDictionary<string, string> displayNames = null);

    /// <summary>
    /// Ensures none of the given modules is unsupported official optional content (DLC). Birth and Aging Options is always
    /// allowed and NavalDLC only by a build that shipped the naval code; any other must be disabled on both sides.
    /// </summary>
    /// <param name="modules">The modules to check.</param>
    /// <param name="error">Null if no DLC was enabled, otherwise a reason naming the enabled DLC.</param>
    /// <returns>True if no DLC is enabled, otherwise false.</returns>
    public bool ValidateNoDlc(IEnumerable<ModuleInfo> modules, out string error);

    /// <summary>
    /// Whether a module is a DLC this process can't run: any DLC other than NavalDLC and Birth and Aging Options, or NavalDLC in a process without War Sails.
    /// </summary>
    public bool IsUnsupportedDlc(ModuleInfo module);
}

/// <inheritdoc href="IModuleValidator" />
public class ModuleValidator : IModuleValidator
{
    // Official optional modules that only add options the server's mod config owns, so they are neither rejected
    // as DLC nor required to match: either side may have them on or off. BirthAndDeath adds the life/death toggle.
    private static readonly ImmutableHashSet<string> FreelyToggledModuleIds = ImmutableHashSet.Create("BirthAndDeath");

    public bool Validate(IEnumerable<ModuleInfo> serverModules, IEnumerable<ModuleInfo> clientModules, out string error, IReadOnlyDictionary<string, string> displayNames = null)
    {
        if (!ValidateGameVersion(serverModules, clientModules, out error))
        {
            return false;
        }

        if (!ValidateNoDlc(clientModules, displayNames, out error))
        {
            return false;
        }

        serverModules = serverModules.Where(ShouldValidateModule).ToList();
        clientModules = clientModules.Where(ShouldValidateModule).ToList();

        // Every mismatch is reported at once, otherwise a joiner fixes one module per attempt.
        var errors = new List<string>();

        foreach (var serverModule in serverModules)
        {
            var clientModule = clientModules.FirstOrDefault(module => module.Id == serverModule.Id);

            if (clientModule.Id == null)
            {
                errors.Add($"To join the server the module {Describe(serverModule, displayNames)} with version '{serverModule.Version.ToString()}' is required.");
            }
            // An official DLC's change set is the engine build, which differs between the dedicated server and the game.
            else if (!serverModule.Version.IsSame(clientModule.Version, checkChangeSet: !serverModule.IsOfficial))
            {
                errors.Add($"Wrong version of module {Describe(serverModule, displayNames)} detected. Server uses '{serverModule.Version.ToString()}', client uses '{clientModule.Version.ToString()}'.");
            }
        }

        var modulesOnlyClientSide = clientModules.Where(clientModule =>
            serverModules.All(serverModule => serverModule.Id != clientModule.Id));

        errors.AddRange(modulesOnlyClientSide.Select(clientModule =>
            $"Server does not support module {Describe(clientModule, displayNames)}."));

        if (errors.Any())
        {
            error = string.Join(Environment.NewLine, errors);
            return false;
        }

        error = null;
        return true;
    }

    // 'Calradia Expanded' (CalradiaExpanded): players know the name, the id is what the files use.
    // The Coop line stays exact because the server matches on UnsupportedCoopModuleReason.
    private static string Describe(ModuleInfo module, IReadOnlyDictionary<string, string> displayNames)
    {
        string name = null;
        if (module.Id != null) displayNames?.TryGetValue(module.Id, out name);

        if (string.IsNullOrWhiteSpace(name) ||
            string.Equals(name, module.Id, StringComparison.Ordinal) ||
            string.Equals(module.Id, "Coop", StringComparison.Ordinal))
        {
            return $"'{module.Id}'";
        }

        return $"'{name}' ({module.Id})";
    }

    private static bool ShouldValidateModule(ModuleInfo module)
    {
        if (module.IsOfficial && !module.IsDlc)
        {
            return false;
        }

        if (FreelyToggledModuleIds.Contains(module.Id))
        {
            return false;
        }

        if (module.Id != null && module.Id.StartsWith("DedicatedServer.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public bool ValidateNoDlc(IEnumerable<ModuleInfo> modules, out string error) =>
        ValidateNoDlc(modules, null, out error);

    private bool ValidateNoDlc(IEnumerable<ModuleInfo> modules, IReadOnlyDictionary<string, string> displayNames, out string error)
    {
        var dlcModules = (modules ?? Enumerable.Empty<ModuleInfo>())
            .Where(IsUnsupportedDlc)
            .ToList();

        if (dlcModules.Any())
        {
            error = "DLC is not supported. Please disable the following module(s): " +
                string.Join(", ", dlcModules.Select(module => Describe(module, displayNames))) + ".";
            return false;
        }

        error = null;
        return true;
    }

    /// <inheritdoc/>
    public bool IsUnsupportedDlc(ModuleInfo module)
    {
        if (!module.IsDlc) return false;
        if (FreelyToggledModuleIds.Contains(module.Id)) return false;

        return !ModInformation.IsNavalEnabled || !ModInformation.IsNavalDlcModule(module.Id, module.IsDlc);
    }

    /// <summary>
    /// Compares the game version (the version of the official module) of the server and the client.
    /// </summary>
    private static bool ValidateGameVersion(IEnumerable<ModuleInfo> serverModules, IEnumerable<ModuleInfo> clientModules, out string error)
    {
        var serverGameModule = serverModules.FirstOrDefault(module => module.IsOfficial);
        var clientGameModule = clientModules.FirstOrDefault(module => module.IsOfficial);

        // checkChangeSet: false — a dedicated-server distribution and the Steam
        // client are different builds (changesets) of the same game version.
        if (!serverGameModule.Version.IsSame(clientGameModule.Version, false))
        {
            error = $"Wrong game version detected. Server uses '{serverGameModule.Version.ToString()}', client uses '{clientGameModule.Version.ToString()}'.";
            return false;
        }

        error = null;
        return true;
    }
}
