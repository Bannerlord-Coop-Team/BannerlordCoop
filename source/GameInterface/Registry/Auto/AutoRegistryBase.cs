using GameInterface.Services.ObjectManager;
using Serilog;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.Registry.Auto;

public interface IAutoRegistry<T> where T : class
{
    /// <summary>
    /// Constructor methods that can be used to create instances of type T.
    /// </summary>
    /// <remarks>
    /// These methods will be patched to include logic for synchronizing object creation across the network.
    /// </remarks>
    IEnumerable<MethodBase> Constructors { get; }

    /// <summary>
    /// Destruction methods that can be used to destroy instances of type T.
    /// </summary>
    /// <remarks>
    /// These methods will be patched to include logic for synchronizing object destruction across the network.
    /// </remarks>
    IEnumerable<MethodBase> DestroyMethods { get; }

    /// <summary>
    /// Registers all available objects with the underlying system or service.
    /// </summary>
    void RegisterAllObjects();

    /// <summary>
    /// Handles logic to be executed after a client object has been created.
    /// </summary>
    /// <param name="obj">The client object instance that has been created. Cannot be null.</param>
    /// <param name="id">The unique identifier associated with the created client object. Cannot be null or empty.</param>
    void OnClientCreated(T obj, string id);

    /// <summary>
    /// Handles cleanup or additional processing when a client object is destroyed.
    /// </summary>
    /// <param name="obj">The client object instance that has been destroyed. Cannot be null.</param>
    /// <param name="id">The unique identifier associated with the destroyed client object. Cannot be null or empty.</param>
    void OnClientDestroyed(T obj, string id);

    /// <summary>
    /// Handles logic to be executed after a server object has been created.
    /// </summary>
    /// <param name="obj">The server object instance that was created. Cannot be null.</param>
    /// <param name="id">The unique identifier assigned to the created server object. Cannot be null or empty.</param>
    void OnServerCreated(T obj, string id);

    /// <summary>
    /// Handles logic to be performed when a server instance is destroyed.
    /// </summary>
    /// <param name="obj">The server object that has been destroyed. Represents the instance being removed.</param>
    /// <param name="id">The unique identifier of the server instance that was destroyed.</param>
    void OnServerDestroyed(T obj, string id);
}

public abstract class AutoRegistryBase<T> : IAutoRegistry<T> where T : class
{
    public virtual bool Debug { get; } = false;

    protected readonly ILogger Logger;

    protected readonly IObjectManager objectManager;
    public AutoRegistryBase(ILogger logger, IAutoRegistryFactory autoRegistryFactory, IObjectManager objectManager)
        : this(logger, objectManager)
    {
        autoRegistryFactory.AddRegistry(this);
    }

    // For a subclass whose Constructors need its own constructor to run first, so it adds itself to the factory afterwards.
    protected AutoRegistryBase(ILogger logger, IObjectManager objectManager)
    {
        Logger = logger;
        this.objectManager = objectManager;
    }

    /// <inheritdoc/>
    public abstract IEnumerable<MethodBase> Constructors { get; }

    /// <inheritdoc/>
    public abstract IEnumerable<MethodBase> DestroyMethods { get; }

    /// <inheritdoc/>
    public abstract void OnClientCreated(T obj, string id);

    /// <inheritdoc/>
    public abstract void OnClientDestroyed(T obj, string id);

    /// <inheritdoc/>
    public abstract void OnServerCreated(T obj, string id);

    /// <inheritdoc/>
    public abstract void OnServerDestroyed(T obj, string id);

    /// <inheritdoc/>
    public abstract void RegisterAllObjects();

    private IDictionary<string, string> idRemapCollector;
    private IDictionary<string, string> idRemapOverride;

    protected bool IsCollectingIdRemap => idRemapCollector != null;

    /// <summary>
    /// Runs <see cref="RegisterAllObjects"/> in "collect" mode: instead of registering each object, records into
    /// <paramref name="map"/> the owner-derived id this registry would mint mapped to the object's current server
    /// id, for every object whose two ids differ (i.e. live-created ones). RegisterAllObjects is the single source
    /// of the owner-derived id formula, so reusing it keeps the join-time reconciliation (see AttachmentIdMapper)
    /// from re-deriving the formula and silently drifting from the registries.
    /// </summary>
    public void CollectIdRemap(IDictionary<string, string> map)
    {
        idRemapCollector = map;
        try { RegisterAllObjects(); }
        finally { idRemapCollector = null; }
    }

    /// <summary>
    /// Runs <see cref="RegisterAllObjects"/> on a joining client with <paramref name="map"/> (owner-derived id ->
    /// server id) active, so each live-created attachment is registered directly under the server's id instead of
    /// the owner-derived id this client would otherwise mint. A null map registers normally. This is the join-time
    /// counterpart to <see cref="CollectIdRemap"/>: the client adopts the server's ids during registration rather
    /// than re-keying afterward.
    /// </summary>
    public void RegisterAllObjectsWithRemap(IDictionary<string, string> map)
    {
        idRemapOverride = map;
        try { RegisterAllObjects(); }
        finally { idRemapOverride = null; }
    }

    /// <summary>
    /// Registers an existing object with the specified identifier, associating it with the current object manager.
    /// </summary>
    /// <remarks>
    /// The identifier is prefixed with the type name to prevent conflicts between objects of different
    /// types. This method is intended for scenarios where objects are created externally and need to be tracked by the
    /// object manager.
    /// </remarks>
    /// <param name="id">The unique identifier to associate with the object. This value is used to distinguish the object within the manager
    /// and must not conflict with identifiers of other types.</param>
    /// <param name="obj">The object instance to register. Cannot be null.</param>
    protected void RegisterExistingObject(string id, T obj)
    {
        id = $"{typeof(T).Name}_{id}";

        if (idRemapCollector != null)
        {
            // Collect mode: record the divergence so a joining client can register under the server's current id,
            // instead of registering.
            if (objectManager.TryGetId(obj, out var serverId) && serverId != id)
                idRemapCollector[id] = serverId;
            return;
        }

        // Joining client: adopt the server's id for a live-created attachment instead of this owner-derived id,
        // so the object is registered once under the id the server actually uses (no register-wrong-then-rekey).
        if (idRemapOverride != null && idRemapOverride.TryGetValue(id, out var overrideId))
            id = overrideId;

        if (objectManager.TryGetId(obj, out _))
            return;

        EnsureObjectManagerCounter(id, obj);

        objectManager.AddExisting(id, obj);
    }

    private void EnsureObjectManagerCounter(string id, T obj)
    {
        // IDs may look like:
        //   Type_description_123
        //
        // The description itself may contain underscores, so only inspect
        // the text after the final underscore.
        var lastUnderscoreIndex = id.LastIndexOf('_');

        // No underscore, or underscore is the final character:
        //   "Hero"
        //   "Hero_MainHero_"
        //
        // In either case, there is no numeric suffix to parse.
        if (lastUnderscoreIndex < 0 || lastUnderscoreIndex == id.Length - 1)
            return;

        // Extract the possible numeric suffix.
        var numberText = id.Substring(lastUnderscoreIndex + 1);

        // Only update the counter when the suffix is a valid integer.
        // Non-generated IDs like "Hero_MainHero_primary" are ignored.
        if (!int.TryParse(numberText, out var uniqueId))
            return;

        // Ensure the next generated ID for this object's type is greater than
        // the ID we just registered.
        //
        // For example, if this object is registered as "..._42", then the next
        // generated ID should be at least 43.
        objectManager.EnsureNextUniqueIdAbove(obj, uniqueId);
    }
}
