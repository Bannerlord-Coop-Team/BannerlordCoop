using System;

namespace Coop.Api;

/// <summary>
/// Put <c>[assembly: CoopAddonFor("ModuleId")]</c> on an addon that gives another module's mod co-op support. Co-op skips
/// the addon when that module isn't active, or when a higher priority addon is for the same module. Without it, an addon
/// is for the module it ships in.
/// </summary>
/// <remarks>
/// When several active addons are for one module, co-op loads the one shipped in that module, then one shipped in the
/// co-op module, then the first one in module load order. When that addon doesn't load, co-op tries the next.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class CoopAddonForAttribute : Attribute
{
    /// <summary>Names the module this addon is for by the id in its <c>SubModule.xml</c>.</summary>
    public CoopAddonForAttribute(string moduleId)
    {
        ModuleId = moduleId;
    }

    /// <summary>The id of the module this addon is for.</summary>
    public string ModuleId { get; }
}
