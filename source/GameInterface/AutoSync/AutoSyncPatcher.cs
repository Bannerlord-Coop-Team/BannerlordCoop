using Autofac;
using Coop.Api.Messaging;
using Common.Serialization;
using GameInterface.AutoSync.Builders;
using HarmonyLib;
using ProtoBuf;
using System.Linq;
using System.Reflection;

namespace GameInterface.AutoSync;

/// <summary>
/// Installs the generated AutoSync patches and binds their apply-handlers to the current container.
/// </summary>
public interface IAutoSyncPatcher
{
    /// <summary>
    /// Detours every synced property setter, so that no method patched afterwards has one inlined into it.
    /// </summary>
    void DetourSetters();

    /// <summary>Builds the generated assembly once, patches it in and binds its handlers.</summary>
    void PatchAll();

    /// <summary>Rebinds the generated handlers without re-applying the patches.</summary>
    void RebindHandlers();
}

/// <inheritdoc cref="IAutoSyncPatcher"/>
public class AutoSyncPatcher : IAutoSyncPatcher
{
    public static Assembly Assembly;

    private readonly Harmony harmony;
    private readonly AutoSyncBuilder autoSyncBuilder;
    private readonly AutoSyncHandler dynamicHandler;
    private readonly ISerializableTypeMapper serializableTypeMapper;
    private readonly AutoSyncRegistry autoSyncRegistry;

    public AutoSyncPatcher(Harmony harmony, AutoSyncBuilder autoSyncBuilder, AutoSyncHandler dynamicHandler, ISerializableTypeMapper serializableTypeMapper, AutoSyncRegistry autoSyncRegistry)
    {
        this.harmony = harmony;
        this.autoSyncBuilder = autoSyncBuilder;
        this.dynamicHandler = dynamicHandler;
        this.serializableTypeMapper = serializableTypeMapper;
        this.autoSyncRegistry = autoSyncRegistry;
    }

    /// <summary>
    /// Only required for testing to be able to rebind the handlers on client side
    /// </summary>
    /// <param name="assembly"></param>
    public void BindHandlers(Assembly assembly)
    {
        serializableTypeMapper.AddTypes(assembly.GetTypes()
        .Where(type => {
            try
            {
                return type.IsDefined(typeof(ProtoContractAttribute), inherit: false);
            }
            // Some types have malformed attributes?
            catch (CustomAttributeFormatException)
            {
                return false;
            }
        }));

        var handlers = assembly.GetTypes()
            .Where(type => type.IsAssignableTo<IHandler>());

        foreach (var handler in handlers)
        {
            dynamicHandler.RegisterHandler(handler);
        }
    }

    /// <inheritdoc/>
    public void DetourSetters()
    {
        if (!AutoSyncConfiguration.Enabled) return;

        // Diagnosis only: "none" leaves the fix out, "position" detours only the setter the siege test needs.
        string mode = System.Environment.GetEnvironmentVariable("COOP_DIAG_SETTERS") ?? "all";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int count = 0;
        foreach (var property in autoSyncRegistry.Registrations.Values.SelectMany(item => item.Properties))
        {
            if (mode == "none") break;
            if (mode == "position" && (property.Value.DeclaringType.Name != "MapEvent" || property.Value.Name != "Position")) continue;
            count++;
            // Harmony only stops the JIT from inlining a method once it detours it, and a detour doesn't need a patch.
            harmony.Patch(AccessTools.DeclaredPropertySetter(property.Value.DeclaringType, property.Value.Name));
        }
        System.AppDomain.CurrentDomain.SetData("coop.diag.setters", $"mode={mode}, {count} setters detoured in {watch.ElapsedMilliseconds}ms");
    }

    public void PatchAll()
    {
        if (!AutoSyncConfiguration.Enabled) return;

        if (Assembly == null)
            Assembly = autoSyncBuilder.Build();

        // Diagnosis only: tells whether a collection between our own patches and these changes the reflection order.
        if (System.Environment.GetEnvironmentVariable("COOP_DIAG_COLLECT") == "1") System.GC.Collect();
        System.AppDomain.CurrentDomain.SetData("coop.diag.order", string.Join(",",
            AccessTools.GetDeclaredMethods(typeof(TaleWorlds.CampaignSystem.MapEvents.MapEvent)).Select(method => method.Name)));
        (System.AppDomain.CurrentDomain.GetData("coop.diag.detours") as System.Collections.Generic.List<string>)?.Add("|AutoSync|");

        harmony.PatchAllUncategorized(Assembly);
        BindHandlers(Assembly);
    }

    /// <summary>
    /// Rebinds the generated AutoSync apply-handlers (and re-registers their serializable types) onto the
    /// current container without re-applying the Harmony patches. The patches persist for the whole process,
    /// but the handlers and type mapper are container-scoped and are torn down when a client disconnects, so
    /// on reconnect they must be rebound here - otherwise nothing subscribes and every synced update is
    /// dropped. Re-running PatchAllUncategorized on the static generated assembly would double-patch it.
    /// </summary>
    public void RebindHandlers()
    {
        if (!AutoSyncConfiguration.Enabled) return;
        if (Assembly == null) return;

        BindHandlers(Assembly);
    }
}
