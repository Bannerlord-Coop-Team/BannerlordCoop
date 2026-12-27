using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.Tests.Utils;
using Common.Util;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Connections.States;
using Coop.Core.Server.Services.Time.Handlers;
using E2E.Tests.Environment.Extensions;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface;
using GameInterface.AutoSync;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.Players;
using GameInterface.Tests.Bootstrap;
using GameInterface.Utils;
using HarmonyLib;
using Moq;
using Newtonsoft.Json;
using System.Net;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Environment;

/// <summary>
/// Testing environment for End to End testing
/// </summary>
public class E2ETestEnvironment : IDisposable
{
    public IEnumerable<EnvironmentInstance> Clients => IntegrationEnvironment.Clients;
    public EnvironmentInstance Server => IntegrationEnvironment.Server;

    private TestEnvironment IntegrationEnvironment { get; }
    
    private Action<string> TestOutputCallback { get; }


    private Dictionary<Type, List<string>> StringIdListMappings = new();

    private readonly SemaphoreSlim disposeSemiphore = new(1, 1);
    private bool disposed = false;

    public E2ETestEnvironment(ITestOutputHelper output, int numClients = 2,
        Action<Autofac.ContainerBuilder>? configureDependencies = null)
    {
        TestOutputCallback = (logMessage) => output.WriteLine(logMessage);

        // Setup logging for tests
        OutputSinkManager.AddLogCallback(TestOutputCallback);

        GameThread.Instance.MarkGameThread();

        // An action a previous environment queued but never pumped would otherwise execute inside
        // this environment's first pump, against a torn-down container and the wrong game statics.
        GameThread.Instance.DiscardQueuedActions();

        GameBootStrap.Initialize();

        // Process-wide interaction state must not leak between E2E test environments.
        PlayerPartyInteractionDialogState.Clear();
        ResetBattleModeState();

        IntegrationEnvironment = new TestEnvironment(output, numClients, registerGameInterface: true, configureDependencies);

        StopCampaignTimeHeartbeat();
        LeaveClientsLoadingAfterAStart();

        SetupMainHero();

        Server.Resolve<TestMessageBroker>().SetStaticInstance();
        Server.Resolve<IGameInterface>().PatchAll();
        Server.Resolve<IAutoSyncPatchCollector>().PatchAll();

        SetupAutoSync();

        Server.Call(() =>
        {
            foreach (var settlement in Campaign.Current.CampaignObjectManager.Settlements)
            {
                Server.ObjectManager.AddExisting(settlement.StringId, settlement);
            }
        });
    }

    /// <summary>
    /// Stops the server's authoritative campaign-time heartbeat for the lifetime of this environment.
    /// </summary>
    private void StopCampaignTimeHeartbeat()
        => Server.Resolve<CampaignTimeSyncHandler>().Dispose();

    /// <summary>
    /// A test client can't open a native mission, so it would answer every battle start with "opened none". Without the
    /// handler it stands for a player who is still loading. A test of the handler creates its own.
    /// </summary>
    private void LeaveClientsLoadingAfterAStart()
    {
        foreach (var client in Clients)
            client.Resolve<BattleMissionOpenHandler>().Dispose();
    }

    /// <summary>
    /// Battle-mode gating lives in process-wide statics keyed by object-manager ids, and every
    /// fresh environment re-mints the same ids (MapEvent_Created_1, ...). A claim leaked by a test
    /// that never finalized its battle would silently gate joins, updates, and surrender for an
    /// unrelated later test class that happens to reuse the id.
    /// </summary>
    private static void ResetBattleModeState()
    {
        ServerBattleModeArbiter.Reset();
        BattleModeRegistry.End();
        BattleConclusionGate.IsInCoopBattleMission = false;
        BattleSpawnGate.EndBattle();
        BattleSimulationReplay.Reset();
    }

    /// <summary>Gives the battle's mission start this scene, because the server can't build one from the headless
    /// campaign.</summary>
    public void SeedMissionScene(string mapEventId, MissionInitializerRecord initializer) =>
        ((BattleMissionStartBuilder)Server.Resolve<IBattleMissionStartBuilder>())
            .GetOrCreateMissionInitializerSnapshot(mapEventId, () => initializer);

    /// <summary>
    /// Associates an already registered player with a connected E2E client peer.
    /// Use this when a test needs server behavior that depends on a live player,
    /// such as time-control unpause policies.
    /// </summary>
    public void ConnectRegisteredPlayer(EnvironmentInstance client, string controllerId)
    {
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer(controllerId, client.NetPeer);

            var connections = Server.Resolve<ConnectionCollection>();
            if (!connections.ConnectionStates.TryGetValue(client.NetPeer, out var connection))
            {
                Server.Resolve<IMessageBroker>().Publish(this, new PlayerConnected(client.NetPeer));
                Assert.True(connections.ConnectionStates.TryGetValue(client.NetPeer, out connection));
            }
            connection.SetState<CampaignState>();

            Assert.True(
                playerManager.TryGetCurrentConnectedPeer(controllerId, out var peer) && ReferenceEquals(peer, client.NetPeer),
                $"Player '{controllerId}' was not connected to the supplied client peer.");
        });
    }

    /// <summary>Runs a returning client's handshake through saved hero validation.
    /// <c>TransferSaveSnapshotTests</c> covers the save transfer that follows.</summary>
    public NetworkClientValidated ConnectReturningClient(EnvironmentInstance client, string controllerId)
    {
        var endPoint = (IPEndPoint)client.NetPeer;
        if (endPoint.Address == null)
        {
            endPoint.Address = IPAddress.Loopback;
            endPoint.Port = 4200;
        }

        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);

        // The join save transfer after resolution needs a real SaveHandler, which the harness campaign lacks.
        var disabledMethods = new MethodBase[]
        {
            AccessTools.Method(typeof(ResolveCharacterState), nameof(ResolveCharacterState.TransferSave)),
        };

        Server.NetworkSentImmediateMessages.Clear();
        Server.Call(() =>
        {
            Server.SimulateMessage(this, new PlayerConnected(client.NetPeer));
            Server.SimulateMessage(client.NetPeer, new NetworkClientValidate(controllerId));
        }, disabledMethods);

        var validated = Assert.Single(Server.NetworkSentImmediateMessages.GetMessages<NetworkClientValidated>());
        Assert.True(validated.HeroExists, "The returning player was sent to character creation.");
        Assert.IsType<ResolveCharacterState>(Server.Resolve<ConnectionCollection>().ConnectionStates[client.NetPeer].State);
        return validated;
    }

    public void Dispose()
    {
        disposeSemiphore.Wait();
        try
        {
            if (disposed) return;
            disposed = true;

            // Teardown disposes handlers whose Dispose bodies marshal via GameThread.RunSafe; make
            // this thread the game thread so that work runs inline here instead of queueing onto a
            // queue that would only be pumped inside a later test's environment.
            GameThread.Instance.MarkGameThread();

            var disposalFailures = new List<Exception>();
            void CaptureDisposal(Action dispose)
            {
                try
                {
                    dispose();
                }
                catch (Exception e)
                {
                    disposalFailures.Add(e);
                }
            }

            try
            {
                if (AutoSyncConfiguration.Enabled)
                {
                    CaptureDisposal(() => Server.Resolve<AutoSyncHandler>().Dispose());
                    foreach (var client in Clients)
                    {
                        CaptureDisposal(() => client.Resolve<AutoSyncHandler>().Dispose());
                    }
                }

                CaptureDisposal(Server.Dispose);

                foreach (var client in Clients)
                {
                    CaptureDisposal(client.Dispose);
                }
            }
            finally
            {
                try
                {
                    // Must run even when a disposal above throws: a live container left in ContainerProvider
                    // makes CallOriginalPolicy deny originals for every later environment-less test in the
                    // process (the shared Harmony patches stay applied), silently corrupting game-object
                    // construction there.
                    OutputSinkManager.RemoveLogCallback(TestOutputCallback);
                    ContainerProvider.Clear();
                }
                finally
                {
                    // Nothing queued by this environment may survive into the next one.
                    GameThread.Instance.DiscardQueuedActions();
                    // Text variables are process-wide too, and a leftover one can stop a later test's texts from rendering.
                    MBTextManager.ClearAll();
                    // Async tests can re-mark their continuation thread; keep it marked through fixture teardown.
                    GameThread.Instance.UnmarkGameThread();
                }
            }

            if (disposalFailures.Count == 1)
                throw disposalFailures[0];
            if (disposalFailures.Count > 1)
                throw new AggregateException(disposalFailures);
        }
        finally
        {
            disposeSemiphore.Release();
        }
    }
    private void SetupAutoSync()
    {
        if (!AutoSyncConfiguration.Enabled) return;

        var serverPatcher = Server.Resolve<AutoSyncPatcher>();

        // Required as Harmony patches are not rebound per test so we need to explicitly rebind only the handlers
        serverPatcher.BindHandlers(AutoSyncPatcher.Assembly);
        foreach (var client in Clients)
        {
            client.Resolve<AutoSyncPatcher>().BindHandlers(AutoSyncPatcher.Assembly);
        }
    }

    private void SetupMainHero()
    {
        // Setup main hero
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                var characterObject = GameObjectCreator.CreateInitializedObject<CharacterObject>();
                
                //StealthEquipment Temporary fix
                characterObject.Culture.DefaultBattleEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
                characterObject.Culture.DefaultStealthEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
                characterObject.Culture.DefaultStealthEquipmentRoster.AllEquipments[0]._itemSlots[0].Item = GameObjectCreator.CreateInitializedObject<ItemObject>();

                var mainHero = HeroCreator.CreateSpecialHero(characterObject);
                characterObject.HeroObject = mainHero;
                Game.Current.PlayerTroop = characterObject;
            }
        });


        foreach(var client in Clients)
        {
            client.Call(() =>
            {
                using (new AllowedThread())
                {
                    var characterObject = GameObjectCreator.CreateInitializedObject<CharacterObject>();

                    //StealthEquipment Temporary fix
                    characterObject.Culture.DefaultBattleEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
                    characterObject.Culture.DefaultStealthEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
                    characterObject.Culture.DefaultStealthEquipmentRoster.AllEquipments[0]._itemSlots[0].Item = GameObjectCreator.CreateInitializedObject<ItemObject>();


                    var mainHero = HeroCreator.CreateSpecialHero(characterObject);
                    characterObject.HeroObject = mainHero;
                    Game.Current.PlayerTroop = characterObject;
                }
            });
        }
    }

    private void AddToStringIdLists<T>(string instanceId) where T : class
    {
        if (StringIdListMappings.ContainsKey(typeof(T)))
            StringIdListMappings[typeof(T)].Add(instanceId);
        else
            StringIdListMappings.Add(typeof(T), new List<string> { instanceId });
    }

    /// <summary>
    /// Creates a new object of type <typeparamref name="T"/> that is registered on the server and all clients.
    /// </summary>
    /// <remarks>
    /// This uses the <see cref="GameObjectCreator"/> to generate objects.
    /// </remarks>
    /// <typeparam name="T">Type of object to create</typeparam>
    /// <param name="disabledMethods">Methods to disable while calling this method</param>
    /// <returns>New object of type <typeparamref name="T"/></returns>
    /// <exception cref="Exception">Failed to create object exception</exception>
    public string CreateRegisteredObject<T>(IEnumerable<MethodBase>? disabledMethods = null) where T : class
    {
        string? id = null;
        Server.Call(() =>
        {
            var obj = GameObjectCreator.CreateInitializedObject<T>();

            if (Server.ObjectManager.TryGetId(obj, out id) == false)
            {
                throw new Exception($"Server object manager failed to register new object {typeof(T).Name}");
            }
        }, disabledMethods);

        if (id == null)
        {
            throw new Exception($"Failed to create {typeof(T).Name} on Server");
        }

        AddToStringIdLists<T>(id);
        return id;
    }

    /// <summary>
    /// Registers the objects <typeparamref name="TRegistry"/> picks up after a save loads, on the server and every client.
    /// </summary>
    /// <remarks>
    /// A live game runs this for every registry after loading, but the test campaign doesn't, so game-defined objects such as
    /// the default <see cref="CharacterAttribute"/>s have no network id until a test registers them.
    /// </remarks>
    public void RegisterLoadedObjects<TRegistry, T>() where TRegistry : AutoRegistryBase<T> where T : class
    {
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() => instance.Resolve<TRegistry>().RegisterAllObjects());
        }
    }

    /// <summary>
    /// Gets the field changed intercept from the given <paramref name="field"/>
    /// </summary>
    /// <param name="field">Field to get intercept from</param>
    /// <returns>Field intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetIntercept(FieldInfo field)
    {
        if (GenericPatchHelpers.FieldInterceptCache.TryGetValue(field, out var intercept))
            return intercept;

        // Handle ReflectedType mismatch: e.g. Town.GarrisonPartyComponent registered under Fief.GarrisonPartyComponent
        if (field.DeclaringType != null && field.DeclaringType != field.ReflectedType)
        {
            var declaringField = field.DeclaringType.GetField(field.Name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (declaringField != null && GenericPatchHelpers.FieldInterceptCache.TryGetValue(declaringField, out intercept))
                return intercept;
        }

        Assert.Fail($"Failed to find intercept for {field.Name}");
        return null;
    }

    /// <summary>
    /// Gets the collection add intercept from the given <paramref name="member"/>
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Collection add intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetCollectionAddIntercept(MemberInfo member)
    {

        Assert.True(GenericPatchHelpers.CollectionAddInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the collection remove intercept from the given <paramref name="member"/>
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Collection remove intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetCollectionRemoveIntercept(MemberInfo member)
    {

        Assert.True(GenericPatchHelpers.CollectionRemoveInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the array change intercept from the given <paramref name="member"/>
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Array change intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetArrayChangeIntercept(MemberInfo member)
    {

        Assert.True(GenericPatchHelpers.ArrayChangeInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the dictionary add intercept from the given <paramref name="member"/>.
    /// Dictionary intercepts take (instance, dictionary, ...) argument order.
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Dictionary add intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetDictionaryAddIntercept(MemberInfo member)
    {
        Assert.True(GenericPatchHelpers.DictionaryAddInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the dictionary indexer set intercept from the given <paramref name="member"/>.
    /// Dictionary intercepts take (instance, dictionary, ...) argument order.
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Dictionary indexer set intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetDictionarySetItemIntercept(MemberInfo member)
    {
        Assert.True(GenericPatchHelpers.DictionarySetItemInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the dictionary remove intercept from the given <paramref name="member"/>.
    /// Dictionary intercepts take (instance, dictionary, ...) argument order.
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Dictionary remove intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetDictionaryRemoveIntercept(MemberInfo member)
    {
        Assert.True(GenericPatchHelpers.DictionaryRemoveInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the dictionary clear intercept from the given <paramref name="member"/>.
    /// Dictionary intercepts take (instance, dictionary) argument order.
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>Dictionary clear intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetDictionaryClearIntercept(MemberInfo member)
    {
        Assert.True(GenericPatchHelpers.DictionaryClearInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the PropertyOwner SetPropertyValue intercept from the given <paramref name="member"/>.
    /// PropertyOwner intercepts take (instance, owner, ...) argument order.
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>PropertyOwner set intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetPropertyOwnerSetIntercept(MemberInfo member)
    {
        Assert.True(GenericPatchHelpers.PropertyOwnerSetInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Gets the PropertyOwner ClearAllProperty intercept from the given <paramref name="member"/>.
    /// PropertyOwner intercepts take (instance, owner) argument order.
    /// </summary>
    /// <param name="member">Member to get intercept from</param>
    /// <returns>PropertyOwner clear intercept as <see cref="MethodInfo"/></returns>
    public MethodInfo GetPropertyOwnerClearIntercept(MemberInfo member)
    {
        Assert.True(GenericPatchHelpers.PropertyOwnerClearInterceptCache.TryGetValue(member, out var intercept));
        return intercept;
    }

    /// <summary>
    /// Drains the server's per-tick send coalescer the way <c>CoopServer.Update</c> does, delivering any
    /// coalesced sends (e.g. Hero.Gold) to clients. A no-op when nothing is buffered.
    /// </summary>
    public void FlushCoalescer()
    {
        Server.Call(() => Server.Resolve<ISendCoalescer>().Flush(Server.Resolve<INetwork>()));
    }

    /// <summary>
    /// Pumps the server, flushes its coalesced sends and pumps every client, twice, so a reply the server sends from a
    /// game-thread action reaches the clients too.
    /// </summary>
    public void PumpAndFlush()
    {
        for (int i = 0; i < 2; i++)
        {
            Server.PumpGameThread();
            FlushCoalescer();
            foreach (var client in Clients) client.PumpGameThread();
        }
    }

    /// <summary>
    /// Assert if the given field with a ValueType is properly synced between server and clients
    /// </summary>
    /// <typeparam name="TInstance">Type of instance that is tested</typeparam>
    /// <typeparam name="TField">Type of the field that is tested</typeparam>
    /// <param name="fieldName">Name of the field to be verified</param>
    /// <param name="value">Value to use for assertions has to be of type <typeparamref name="TField"/></param>
    /// <param name="instanceStringId">The specific stringId of the instance to be tested defaults to the first registered instance <typeparamref name="TInstance"/></param>
    public void AssertField<TInstance, TField>(string fieldName, TField value, string instanceStringId = null, TField? defaultValue = default(TField))
        where TInstance : class
    {
        bool isTextObject = typeof(TField) == typeof(TextObject);
        // Assert.True(typeof(TField).IsValueType || typeof(TField) == typeof(string) || isTextObject);
        var fieldInfo = AccessTools.Field(typeof(TInstance), fieldName);
        var intercept = GetIntercept(fieldInfo);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];
        Server.Call(() =>
        {
            var defaultVal = (defaultValue ?? fieldInfo.GetUnderlyingType().GetDefaultValue());
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            if (isTextObject && defaultVal is TextObject)
                Assert.Equal((defaultVal as TextObject)?.Value, (fieldInfo.GetValue(serverInstance) as TextObject)?.Value);
            else if ((typeof(TField).IsValueType || typeof(TField) == typeof(string)) && typeof(TField) != typeof(CampaignTime))
                Assert.True(fieldInfo.GetValue(serverInstance).Equals(defaultVal), $"Expected: {defaultVal} Actual: {fieldInfo.GetValue(serverInstance)}");
            else
                Assert.True(JsonConvert.SerializeObject(fieldInfo.GetValue(serverInstance)).Equals(JsonConvert.SerializeObject(defaultVal)), $"Expected: {JsonConvert.SerializeObject(defaultVal)} Actual: {JsonConvert.SerializeObject(fieldInfo.GetValue(serverInstance))}");
            intercept.Invoke(null, new object[] { serverInstance, value });
            Assert.True(value.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {value} Actual: {fieldInfo.GetValue(serverInstance)}");
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientValue = fieldInfo.GetValue(clientInstance);
            if (isTextObject && value is TextObject)
                Assert.True((value as TextObject).Equals(clientValue as TextObject), $"Expected: {value} Actual: {clientValue}");
            else if((typeof(TField).IsValueType || typeof(TField) == typeof(string)) && typeof(TField) != typeof(CampaignTime))
                Assert.True(value.Equals(clientValue), $"Expected: {value} Actual: {clientValue}");
            else
                Assert.True(JsonConvert.SerializeObject(value).Equals(JsonConvert.SerializeObject(clientValue)), $"Expected: {JsonConvert.SerializeObject(value)} Actual: {JsonConvert.SerializeObject(clientValue)}");
        }
    }

    /// <summary>
    /// Assert if the given field with a ReferenceType is properly synced between server and clients
    /// </summary>
    /// <typeparam name="TInstance">Type of instance that is tested</typeparam>
    /// <typeparam name="TField">Type of the field that is tested</typeparam>
    /// <param name="fieldName">Name of the field to be verified</param>
    /// <param name="value">Value to use for assertions has to be of type <typeparamref name="TField"/></param>
    /// <param name="instanceStringId">The specific stringId of the instance to be tested defaults to the first registered instance <typeparamref name="TField"/></param>
    /// <param name="referenceStringId">The specific stringId of the referenced object to be tested defaults to the first registered instance <typeparamref name="TInstance"/></param>
    public void AssertReferenceField<TInstance, TField>(string fieldName, string? instanceStringId = null, string? referenceStringId = null, TField? defaultValue = null)
        where TInstance : class
        where TField : class
    {
        var fieldInfo = AccessTools.Field(typeof(TInstance), fieldName);
        Assert.False(fieldInfo.GetUnderlyingType().IsValueType);
        var intercept = GetIntercept(fieldInfo);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];
        string referenceId = referenceStringId ?? StringIdListMappings[typeof(TField)][0];
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(referenceId, out var serverFieldInstance));
            Assert.Equal(defaultValue ?? fieldInfo.GetUnderlyingType().GetDefaultValue(), fieldInfo.GetValue(serverInstance));
            intercept.Invoke(null, new object[] { serverInstance, serverFieldInstance });
        Assert.True(serverFieldInstance.Equals(fieldInfo.GetValue(serverInstance)));// TODO: re add error, $"Expected: {serverFieldInstance} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.NotNull(serverFieldInstance);
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            Assert.True(client.ObjectManager.TryGetObject<TField>(referenceId, out var clientFieldInstance));
            Assert.True(clientFieldInstance.Equals(fieldInfo.GetValue(clientInstance)));// TODO: re add error, $"Expected: {clientFieldInstance} Actual: {fieldInfo.GetValue(clientInstance)}");
            Assert.NotNull(clientFieldInstance);
        }
    }

    public void AssertCollectionReferenceField<TInstance, TField>(string fieldName, string? instanceStringId = null)
        where TInstance : class
        where TField : class
    {
        var fieldInfo = AccessTools.Field(typeof(TInstance), fieldName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];

        string firstReferenceId = CreateRegisteredObject<TField>();
        string secondReferenceId = CreateRegisteredObject<TField>();

        var setIntercept = GetIntercept(fieldInfo);
        var addIntercept = GetCollectionAddIntercept(fieldInfo);
        var removeIntercept = GetCollectionRemoveIntercept(fieldInfo);

        Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out TField valueInstance));

        var initialValues = new List<TField>
        {
            valueInstance
        };

        var collection = (IEnumerable<TField>)Activator.CreateInstance(fieldInfo.FieldType, initialValues);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            setIntercept.Invoke(null, new object[] { serverInstance, collection });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (IEnumerable<TField>)fieldInfo.GetValue(clientInstance);
            
            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
        

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            addIntercept.Invoke(null, new object[] { fieldInfo.GetValue(serverInstance), serverValue, serverInstance });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(2, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (IEnumerable<TField>)fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out var serverValue));
            removeIntercept.Invoke(null, new object[] { fieldInfo.GetValue(serverInstance), serverValue, serverInstance });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (IEnumerable<TField>)fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
    }

    public void AssertCollectionReferenceProperty<TInstance, TField>(string propertyName, string? instanceStringId = null)
        where TInstance : class
        where TField : class
    {
        var propertyInfo = AccessTools.Property(typeof(TInstance), propertyName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];

        string firstReferenceId = CreateRegisteredObject<TField>();
        string secondReferenceId = CreateRegisteredObject<TField>();

        var addIntercept = GetCollectionAddIntercept(propertyInfo);
        var removeIntercept = GetCollectionRemoveIntercept(propertyInfo);

        Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out TField valueInstance));

        var initialValues = new List<TField>
        {
            valueInstance
        };

        var collection = (IEnumerable<TField>)Activator.CreateInstance(propertyInfo.PropertyType, initialValues);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            propertyInfo.SetValue(serverInstance, collection);

            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (IEnumerable<TField>)propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }


        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            addIntercept.Invoke(null, new object[] { propertyInfo.GetValue(serverInstance), serverValue, serverInstance });
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
            Assert.Equal(2, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (IEnumerable<TField>)propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out var serverValue));
            removeIntercept.Invoke(null, new object[] { propertyInfo.GetValue(serverInstance), serverValue, serverInstance });
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (IEnumerable<TField>)propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
    }

    public void AssertQueueReferenceField<TInstance, TField>(string fieldName, string? instanceStringId = null)
        where TInstance : class
        where TField : class
    {
        var fieldInfo = AccessTools.Field(typeof(TInstance), fieldName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];

        string firstReferenceId = CreateRegisteredObject<TField>();
        string secondReferenceId = CreateRegisteredObject<TField>();

        var setIntercept = GetIntercept(fieldInfo);
        var addIntercept = GetCollectionAddIntercept(fieldInfo);
        var removeIntercept = GetCollectionRemoveIntercept(fieldInfo);

        Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out TField valueInstance));

        var initialValues = new List<TField>
        {
            valueInstance
        };

        var collection = (Queue<TField>)Activator.CreateInstance(fieldInfo.FieldType, initialValues);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            setIntercept.Invoke(null, new object[] { serverInstance, collection });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (Queue<TField>)fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            addIntercept.Invoke(null, new object[] { fieldInfo.GetValue(serverInstance), serverValue, serverInstance });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(2, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (Queue<TField>)fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out var serverValue));
            removeIntercept.Invoke(null, new object[] { fieldInfo.GetValue(serverInstance), serverInstance });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (Queue<TField>)fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
    }


    public void AssertQueueReferenceProperty<TInstance, TField>(string propertyName, string? instanceStringId = null)
        where TInstance : class
        where TField : class
    {
        var propertyInfo = AccessTools.Property(typeof(TInstance), propertyName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];

        string firstReferenceId = CreateRegisteredObject<TField>();
        string secondReferenceId = CreateRegisteredObject<TField>();

        var addIntercept = GetCollectionAddIntercept(propertyInfo);
        var removeIntercept = GetCollectionRemoveIntercept(propertyInfo);

        Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out TField valueInstance));

        var initialValues = new List<TField>
        {
            valueInstance
        };

        var collection = (Queue<TField>)Activator.CreateInstance(propertyInfo.PropertyType, initialValues);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            propertyInfo.SetValue(serverInstance, collection);
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (Queue<TField>)propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            addIntercept.Invoke(null, new object[] { propertyInfo.GetValue(serverInstance), serverValue, serverInstance });
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
            Assert.Equal(2, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (Queue<TField>)propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out var serverValue));
            removeIntercept.Invoke(null, new object[] { propertyInfo.GetValue(serverInstance), serverInstance });
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (Queue<TField>)propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
    }

    public void AssertArrayReferenceField<TInstance, TField>(string fieldName, string? instanceStringId = null)
        where TInstance : class
        where TField : class
    {
        var fieldInfo = AccessTools.Field(typeof(TInstance), fieldName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];

        string firstReferenceId = CreateRegisteredObject<TField>();
        string secondReferenceId = CreateRegisteredObject<TField>();

        var setIntercept = GetIntercept(fieldInfo);
        var changeIntercept = GetArrayChangeIntercept(fieldInfo);

        Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out TField valueInstance));
        var collection = new TField[] { null, null, valueInstance, null, null }; 
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            setIntercept.Invoke(null, new object[] { serverInstance, collection });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(1, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (TField[])fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            changeIntercept.Invoke(null, new object[] { fieldInfo.GetValue(serverInstance), 1, serverValue, serverInstance });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(2, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (TField[])fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            changeIntercept.Invoke(null, new object[] { fieldInfo.GetValue(serverInstance), 2, null, serverInstance });
            Assert.True(collection.Equals(fieldInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {fieldInfo.GetValue(serverInstance)}");
            Assert.Equal(2, collection.Count());
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (TField[])fieldInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                Assert.Equal(serverReferenceId, clientReferenceId);
            }
        }
    }

    public void AssertArrayReferenceProperty<TInstance, TField>(string propertyName, string? instanceStringId = null)
        where TInstance : class
        where TField : class
    {
        var propertyInfo = AccessTools.Property(typeof(TInstance), propertyName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];

        string firstReferenceId = CreateRegisteredObject<TField>();
        string secondReferenceId = CreateRegisteredObject<TField>();
        var changeIntercept = GetArrayChangeIntercept(propertyInfo);

        Assert.True(Server.ObjectManager.TryGetObject<TField>(firstReferenceId, out TField valueInstance));
        var collection = new TField[] { null, null, valueInstance, null, null };
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            propertyInfo.SetValue(serverInstance, collection);
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (TField[])propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                if(collection.ElementAt(i) == null)
                {
                    Assert.Equal(collection.ElementAt(i), clientList.ElementAt(i));
                }
                else 
                { 
                    Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                    Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                    Assert.Equal(serverReferenceId, clientReferenceId);
                }
            }
        }
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            changeIntercept.Invoke(null, new object[] { propertyInfo.GetValue(serverInstance), 1, serverValue, serverInstance });
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (TField[])propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                if (collection.ElementAt(i) == null)
                {
                    Assert.Equal(collection.ElementAt(i), clientList.ElementAt(i));
                }
                else
                {
                    Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                    Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                    Assert.Equal(serverReferenceId, clientReferenceId);
                }
            }
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TField>(secondReferenceId, out var serverValue));
            changeIntercept.Invoke(null, new object[] { propertyInfo.GetValue(serverInstance), 2, null, serverInstance });
            Assert.True(collection.Equals(propertyInfo.GetValue(serverInstance)), $"Expected: {collection} Actual: {propertyInfo.GetValue(serverInstance)}");
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientList = (TField[])propertyInfo.GetValue(clientInstance);

            Assert.Equal(collection.Count(), clientList.Count());
            for (int i = 0; i < clientList.Count(); i++)
            {
                if (collection.ElementAt(i) == null)
                {
                    Assert.Equal(collection.ElementAt(i), clientList.ElementAt(i));
                }
                else
                {
                    Assert.True(Server.ObjectManager.TryGetId(collection.ElementAt(i), out string serverReferenceId));
                    Assert.True(client.ObjectManager.TryGetId(clientList.ElementAt(i), out string clientReferenceId));
                    Assert.Equal(serverReferenceId, clientReferenceId);
                }
            }
        }
    }

    /// <summary>
    /// Assert if the given property with a ValueType is properly synced between server and clients
    /// </summary>
    /// <typeparam name="TInstance">Type of instance that is tested</typeparam>
    /// <typeparam name="TProperty">Type of the property that is tested</typeparam>
    /// <param name="propertyName">Name of the property to be verified</param>
    /// <param name="serverValue">Value to use for assertions has to be of type <typeparamref name="TProperty"/></param>
    /// <param name="defaultValue">Defaultvalue of the property if its preinitialized by Taleworlds. Has to be of type <typeparamref name="TProperty"/></param>
    /// <param name="instanceStringId">The specific stringId of the instance to be tested defaults to the first registered instance <typeparamref name="TInstance"/></param>
    public void AssertProperty<TInstance, TProperty>(string propertyName, TProperty serverValue, TProperty? defaultValue = default, string? instanceStringId = null)
        where TInstance : class
    {
        bool isTextObject = typeof(TProperty) == typeof(TextObject);
        // Assert.True(typeof(TProperty).IsValueType || typeof(TProperty) == typeof(string) || typeof(TProperty) == typeof(TextObject));
        var propertyInfo = AccessTools.Property(typeof(TInstance), propertyName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];
        Server.Call(() =>
        {
            var defaultVal = (defaultValue ?? propertyInfo.GetUnderlyingType().GetDefaultValue());
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            var serverVal = propertyInfo.GetValue(serverInstance);
            if (serverVal == null)
            {
                Assert.Null(defaultVal);
            }
            else if (isTextObject && defaultVal is TextObject)
                Assert.Equal((defaultVal as TextObject)?.Value, (serverVal as TextObject)?.Value);
            else if ((typeof(TProperty).IsValueType || typeof(TProperty) == typeof(string)) && typeof(TProperty) != typeof(CampaignTime))
                Assert.True(serverVal.Equals(defaultVal), $"Expected: {defaultVal} Actual: {serverVal}");
            else
                Assert.True(JsonConvert.SerializeObject(serverVal).Equals(JsonConvert.SerializeObject(defaultVal)), $"Expected: {JsonConvert.SerializeObject(serverValue)} Actual: {JsonConvert.SerializeObject(defaultVal)}");
            propertyInfo.SetValue(serverInstance, serverValue);
        });

        // A coalesced member (e.g. Hero.Gold) buffers its send until the tick flush, so drain it before
        // reading client state. Inert for non-coalesced members: nothing is buffered.
        FlushCoalescer();

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            var clientValue = propertyInfo.GetValue(clientInstance);
            if (serverValue is TextObject serverTextObject && clientValue is TextObject clientTextObject)
                Assert.Equal(serverTextObject.Value, clientTextObject.Value);
            else if ((typeof(TProperty).IsValueType || typeof(TProperty) == typeof(string)) && typeof(TProperty) != typeof(CampaignTime))
                Assert.Equal(serverValue, clientValue);
            else
                Assert.Equal(JsonConvert.SerializeObject(serverValue), JsonConvert.SerializeObject(clientValue));
        }
    }



    /// <summary>
    /// Assert if the given property with a ReferenceType is properly synced between server and clients
    /// </summary>
    /// <typeparam name="TInstance">Type of instance that is tested</typeparam>
    /// <typeparam name="TProperty">Type of the field that is tested</typeparam>
    /// <param name="fieldName">Name of the field to be verified</param>
    /// <param name="value">Value to use for assertions has to be of type <typeparamref name="TProperty"/></param>
    /// <param name="instanceStringId">The specific stringId of the instance to be tested defaults to the first registered instance <typeparamref name="TInstance"/></param>
    /// <param name="referenceStringId">The specific stringId of the referenced object to be tested defaults to the first registered instance <typeparamref name="TProperty"/></param>
    public void AssertReferenceProperty<TInstance, TProperty>(string propertyName, string? instanceStringId = null, string? referenceStringId = null)
        where TInstance : class
        where TProperty : class
    {
        var propertyInfo = AccessTools.Property(typeof(TInstance), propertyName);
        string instanceId = instanceStringId ?? StringIdListMappings[typeof(TInstance)][0];
        string referenceId = referenceStringId ?? StringIdListMappings[typeof(TProperty)][0];

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
            Assert.True(Server.ObjectManager.TryGetObject<TProperty>(referenceId, out var serverPropertyInstance));
            // TODO: Fixup
            //Assert.Equal(propertyInfo.GetUnderlyingType().GetDefaultValue(), propertyInfo.GetValue(serverInstance));
            propertyInfo.SetValue(serverInstance, serverPropertyInstance);
            Assert.NotNull(serverInstance);
        });

        // Assert
        foreach (var client in Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
            Assert.True(client.ObjectManager.TryGetObject<TProperty>(referenceId, out var clientPropertyInstance));
            Assert.Same(clientPropertyInstance, propertyInfo.GetValue(clientInstance));
            Assert.NotNull(clientPropertyInstance);
        }
    }

    public AssertHelper<TInstance> CreateAssertHelper<TInstance>(string instanceId) where TInstance : class
    {
        return new AssertHelper<TInstance>(this, instanceId);
    }

    public class AssertHelper<TInstance> where TInstance : class
    {
        private readonly IEnumerable<EnvironmentInstance> Clients;
        private readonly EnvironmentInstance Server;
        private readonly E2ETestEnvironment testEnvironment;
        private readonly string instanceId;

        internal AssertHelper(E2ETestEnvironment testEnvironment, string instanceId)
        {
            Clients = testEnvironment.Clients;
            Server = testEnvironment.Server;
            this.testEnvironment = testEnvironment;
            this.instanceId = instanceId;
        }

        public void AssertProperty<TDeclaring, TValue>(string propertyName, TValue expectedValue)
        {
            var propertyInfo = AccessTools.Property(typeof(TDeclaring), propertyName);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));

                propertyInfo.SetValue(serverInstance, expectedValue);

                Assert.Equal(expectedValue, propertyInfo.GetValue(serverInstance));
            });

            // Assert
            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                Assert.Equal(expectedValue, propertyInfo.GetValue(clientInstance));
            }
        }

        public MethodInfo GetIntercept(FieldInfo fieldInfo)
        {
            if (GenericPatchHelpers.FieldInterceptCache.TryGetValue(fieldInfo, out var intercept))
                return intercept;

            Assert.Fail($"Failed to find intercept for {fieldInfo.Name}");
            return null;
        }

        public void AssertField<TDeclaring, TValue>(string fieldName, TValue expectedValue)
        {
            var fieldInfo = AccessTools.Field(typeof(TDeclaring), fieldName);
            var intercept = GetIntercept(fieldInfo);

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));

                intercept.Invoke(null, new object[] { serverInstance, expectedValue });

                Assert.Equal(expectedValue, fieldInfo.GetValue(serverInstance));
            });

            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                Assert.Equal(expectedValue, fieldInfo.GetValue(clientInstance));
            }
        }

        public void AssertReferenceField<TDeclaring, TReference>(string fieldName) where TReference : class
        {
            var expectedId = testEnvironment.CreateRegisteredObject<TReference>();

            var fieldInfo = AccessTools.Field(typeof(TDeclaring), fieldName);
            var intercept = GetIntercept(fieldInfo);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
                Assert.True(Server.ObjectManager.TryGetObject<TReference>(expectedId, out var serverValue));

                intercept.Invoke(null, new object[] { serverInstance, serverValue });

                Assert.Same(serverValue, fieldInfo.GetValue(serverInstance));
                Assert.NotNull(serverInstance);
            });

            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                Assert.True(client.ObjectManager.TryGetObject<TReference>(expectedId, out var clientReference));

                Assert.Same(clientReference, fieldInfo.GetValue(clientInstance));
                Assert.NotNull(clientReference);
            }
        }
        public void AssertPropertyOwnerField<TDeclaring, TItem>(string fieldName)
            where TItem : MBObjectBase
        {
            var expectedId = testEnvironment.CreateRegisteredObject<TItem>();
            var fieldInfo = AccessTools.Field(typeof(TDeclaring), fieldName);
            var setIntercept = testEnvironment.GetPropertyOwnerSetIntercept(fieldInfo);
            var clearIntercept = testEnvironment.GetPropertyOwnerClearIntercept(fieldInfo);
            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                var ownerBefore = (PropertyOwner<TItem>)fieldInfo.GetValue(clientInstance);
                Assert.NotNull(ownerBefore);
            }
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
                Assert.True(Server.ObjectManager.TryGetObject<TItem>(expectedId, out var serverTrait));

                var owner = (PropertyOwner<TItem>)fieldInfo.GetValue(serverInstance);
                Assert.NotNull(owner);
                setIntercept.Invoke(null, new object[] { serverInstance, owner, serverTrait, 1 });

                Assert.Equal(1, owner.GetPropertyValue(serverTrait));
            });

            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                Assert.True(client.ObjectManager.TryGetObject<TItem>(expectedId, out var clientTrait));

                var owner = (PropertyOwner<TItem>)fieldInfo.GetValue(clientInstance);
                Assert.NotNull(owner);
                Assert.Equal(1, owner.GetPropertyValue(clientTrait));
            }

            // Clear propagates through its own message pair and empties the owner in place
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
                Assert.True(Server.ObjectManager.TryGetObject<TItem>(expectedId, out var serverTrait));

                var owner = (PropertyOwner<TItem>)fieldInfo.GetValue(serverInstance);
                clearIntercept.Invoke(null, new object[] { serverInstance, owner });

                Assert.Equal(0, owner.GetPropertyValue(serverTrait));
            });

            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                Assert.True(client.ObjectManager.TryGetObject<TItem>(expectedId, out var clientTrait));

                var owner = (PropertyOwner<TItem>)fieldInfo.GetValue(clientInstance);
                Assert.Equal(0, owner.GetPropertyValue(clientTrait));
            }
        }

        public void AssertReferenceProperty<TDeclaring, TReference>(string propertyName) where TReference : class
        {
            var expectedId = testEnvironment.CreateRegisteredObject<TReference>();

            var propertyInfo = AccessTools.Property(typeof(TDeclaring), propertyName);

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<TInstance>(instanceId, out var serverInstance));
                Assert.True(Server.ObjectManager.TryGetObject<TReference>(expectedId, out var serverValue));

                propertyInfo.SetValue(serverInstance, serverValue);

                Assert.Same(serverValue, propertyInfo.GetValue(serverInstance));
                Assert.NotNull(serverInstance);
            });

            foreach (var client in Clients)
            {
                Assert.True(client.ObjectManager.TryGetObject<TInstance>(instanceId, out var clientInstance));
                Assert.True(client.ObjectManager.TryGetObject<TReference>(expectedId, out var clientReference));

                Assert.Same(clientReference, propertyInfo.GetValue(clientInstance));
                Assert.NotNull(clientReference);
            }
        }
    }
}
