using Autofac;
using Coop.Api.Messaging;
using Common.Logging;
using Common.Serialization;
using GameInterface.AutoSync.Builders;
using HarmonyLib;
using ProtoBuf;
using Serilog;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.AutoSync;

/// <summary>
/// Installs the generated AutoSync patches and binds their apply-handlers to the current container.
/// </summary>
public interface IAutoSyncPatcher
{
    /// <summary>
    /// Detours synced property setters and small field writers before patched callers can inline them.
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
    private static readonly ILogger Logger = LogManager.GetLogger<AutoSyncPatcher>();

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

        foreach (var property in autoSyncRegistry.Registrations.Values.SelectMany(item => item.Properties))
        {
            // Harmony only stops the JIT from inlining a method once it detours it, and a detour doesn't need a patch.
            harmony.Patch(AccessTools.DeclaredPropertySetter(property.Value.DeclaringType, property.Value.Name));
        }

        // These sync through fields, so the property loop misses them.
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Kingdom), nameof(Kingdom.DeactivateKingdom)));
        harmony.Patch(AccessTools.DeclaredPropertySetter(typeof(Clan), nameof(Clan.DebtToKingdom)));
        harmony.Patch(AccessTools.DeclaredPropertySetter(typeof(Town), nameof(Town.Prosperity)));

        // CreatePoachersParty can inline DisableAi, and the generated patch visits TickInternal before EnableAi.
        harmony.Patch(AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.DisableAi)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(MobilePartyAi), nameof(MobilePartyAi.EnableAi)));
    }

    public void PatchAll()
    {
        if (!AutoSyncConfiguration.Enabled) return;

        if (Assembly == null)
            Assembly = autoSyncBuilder.Build();

        var step = Stopwatch.StartNew();
        harmony.PatchAllUncategorized(Assembly);
        var applyTime = step.ElapsedMilliseconds;

        step.Restart();
        BindHandlers(Assembly);
        Logger.Information("[AutoSync] Applied the generated patches in {ApplyTime} ms and bound their handlers in {BindTime} ms",
            applyTime, step.ElapsedMilliseconds);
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
