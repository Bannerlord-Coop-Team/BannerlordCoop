using Coop.Api;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;

namespace E2E.TestAddon;

/// <summary>Gives each <see cref="AddonThing"/> the server creates an id, and a copy on every client.</summary>
internal class AddonThingRegistry : CoopObjectRegistry<AddonThing>
{
    public override IEnumerable<MethodBase> Constructors => AccessTools.GetDeclaredConstructors(typeof(AddonThing));

    public override void RegisterAllObjects()
    {
    }
}
