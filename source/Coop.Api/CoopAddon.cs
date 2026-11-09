namespace Coop.Api;

/// <summary>
/// The entry point of a mod's coop addon. Co-op loads each <c>*.CoopAddon.dll</c> an active module ships, creates this
/// class, and registers the co-op types in that assembly and its <see cref="PatchCategory"/> patches.
/// </summary>
public abstract class CoopAddon
{
    /// <summary>
    /// The addon API version this build of co-op runs, bumped whenever the API changes. Co-op loads an addon built
    /// against any version from <see cref="MinimumApiVersion"/> up to this one.
    /// </summary>
    public const int CurrentApiVersion = 1;

    /// <summary>
    /// The oldest addon API version this build of co-op still loads. Raised only when a change breaks addons built
    /// against older versions, so an update that only adds to the API keeps every existing addon loading.
    /// </summary>
    public const int MinimumApiVersion = 1;

    /// <summary>
    /// Put <c>[HarmonyPatchCategory(CoopAddon.HarmonyPatchCategory)]</c> on the addon's patch classes. Co-op only applies
    /// patches in this category.
    /// </summary>
    public const string HarmonyPatchCategory = "CoopAddonPatches";

    /// <summary>
    /// The addon API version this addon was built against. Implement it as <c>=&gt; CurrentApiVersion</c>, which the
    /// compiler copies into the addon.
    /// </summary>
    public abstract int ApiVersion { get; }

    /// <summary>Harmony category of the addon's patches, applied with the rest of co-op's patches.</summary>
    public virtual string PatchCategory => HarmonyPatchCategory;

    /// <summary>
    /// Registers services co-op doesn't find on its own. Handlers, coop commands and the other co-op types in the
    /// assembly are found without this.
    /// </summary>
    public virtual void Register(ICoopAddonRegistrar registrar)
    {
    }
}
