using Autofac;
using Common;
using Common.Logging;
using Common.LogicStates;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Session;
using Common.Network.Session.Messages;
using Coop.Core.Client;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Discord;
using Coop.Core.Client.Services.Session;
using Coop.Core.Common;
using Coop.Core.Common.Configuration;
using Coop.Core.Common.Services.Connection.Messages;
using Coop.Core.Common.Session;
using Coop.Core.Common.Session.Messages;
using Coop.Core.Server;
using Coop.Core.Server.Services.Shutdown;
using GameInterface;
using GameInterface.AutoSync;
using GameInterface.Localization;
using GameInterface.Services.Addons;
using GameInterface.Services.UI;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.GameState;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.UI.Interfaces;
using GameInterface.Services.UI.Messages;
using Serilog;
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.ScreenSystem;

namespace Coop.Core
{
    public class CoopartiveMultiplayerExperience : IDisposable
    {
        private static readonly ILogger Logger = LogManager.GetLogger<CoopartiveMultiplayerExperience>();

        private IMessageBroker messageBroker;
        private IContainer container;
        private readonly IContainer presenceContainer;
        private readonly IDiscordPresenceClient presenceClient;
        private readonly SteamOrDirectJoinEndpointPreparer joinEndpointPreparer = new SteamOrDirectJoinEndpointPreparer();
        private readonly ServerProcessManager serverProcessManager;
        private readonly Action<string> setCrashPhase;
        private readonly string coopLogFilePath;
        private readonly ISavedServerStop savedServerStop;
        // Shared by every session, since loaded addons and their patches stay for the whole process.
        private readonly CoopAddonHost addonHost = new CoopAddonHost();
        // Set when startup decided this process must not host (a War Sails mismatch); every host attempt shows it instead.
        private readonly object containerGate = new object();
        private readonly bool standaloneServerProcess;
        private volatile bool coopStarting;
        private volatile bool hostedSession;
        private volatile bool clientConnectedOnce;
        private readonly SessionPasswordInquiry passwordInquiry =
            new SessionPasswordInquiry(data => InformationManager.ShowTextInquiry(data), InformationManager.HideInquiry);
        private int coopStartGeneration;
        // Bumped when a new host attempt starts, so a prior attempt's deferred exit handling drops out.
        private volatile int hostSessionGeneration;

        // A spawned server has to load the whole campaign save before it binds its port.
        public static readonly TimeSpan HostedServerStartTimeout = TimeSpan.FromMinutes(5);

        private static TextObject HostClientStartFailedNotice =>
            new TextObject("{=str_coop_session_host_client_start_failed}" +
                "Could not start the co-op client; the standalone server remains open until you close it");

        // Keep this signature for already-compiled callers. The dedicated host uses the overload below.
        public CoopartiveMultiplayerExperience(
            bool standaloneServerProcess = false,
            Action<string> setCrashPhase = null,
            string coopLogFilePath = null)
            : this(savedServerStop: null, standaloneServerProcess, setCrashPhase, coopLogFilePath)
        {
        }

        public CoopartiveMultiplayerExperience(
            ISavedServerStop savedServerStop,
            bool standaloneServerProcess = false,
            Action<string> setCrashPhase = null,
            string coopLogFilePath = null)
        {
            // TODO use DI maybe?
            messageBroker = MessageBroker.Instance;
            serverProcessManager = new ServerProcessManager(messageBroker);
            this.standaloneServerProcess = standaloneServerProcess;
            this.setCrashPhase = setCrashPhase ?? (_ => { });
            this.coopLogFilePath = coopLogFilePath;
            this.savedServerStop = savedServerStop;

            if (!standaloneServerProcess)
            {
                var builder = new ContainerBuilder();
                builder.RegisterModule<DiscordPresenceModule>();
                presenceContainer = builder.Build();
                presenceClient = presenceContainer.Resolve<IDiscordPresenceClient>();
                presenceClient.SetMainMenu();
            }

            messageBroker.Subscribe<AttemptJoin>(Handle);
            messageBroker.Subscribe<AttemptHost>(Handle);
            messageBroker.Subscribe<HostSaveGame>(Handle);
            messageBroker.Subscribe<EndCoopMode>(Handle);
            messageBroker.Subscribe<SessionJoinInfoResolved>(Handle);
            messageBroker.Subscribe<SessionJoinFailed>(Handle);
            messageBroker.Subscribe<HostedServerExited>(Handle);
            messageBroker.Subscribe<NetworkConnected>(Handle);
        }

        public bool Running { get
            {
                if (container == null) return false;

                var logic = container.Resolve<ILogic>();

                return logic.RunningState;
            }
        }

        public void EndSession() => DestroyContainer();

        public void Dispose()
        {
            try
            {
                EndSession();
            }
            finally
            {
                presenceContainer?.Dispose();
            }
        }

        private void Handle(MessagePayload<AttemptJoin> obj)
        {
            var connectMessage = obj.What;

            AbandonAnyStartingSession();

            var directConfig = new NetworkConfig()
            {
                Address = connectMessage.Address.ToString(),
                Port = connectMessage.Port,
                Token = connectMessage.Password ?? string.Empty,
            };

            var advertisementConfig = new SessionAdvertisementConfig
            {
                EnableSteamInvites = connectMessage.EnableSteamInvites,
            };

            if (!StartAsClient(directConfig, advertisementConfig, JoinIntent.PlayerDirect))
            {
                InformationText.Show(ConnectionTexts.StartRefused);
            }
        }

        private void Handle(MessagePayload<AttemptHost> obj)
        {
            if (!GameStateQuery.IsAtMainMenu)
            {
                TextObject returnToMenu = new TextObject("{=str_coop_session_return_to_menu_to_host}Return to the main menu to host a co-op session");
                InformationText.Show(returnToMenu);
                return;
            }

            // A previous start is still applying patches; StartAsClient/StartAsServer would no-op,
            // so bail before spawning a server this instance can't wire itself to.
            if (coopStarting) return;

            var password = obj.What.Password ?? string.Empty;
            if (!ConnectionPassword.IsValid(password))
            {
                InformationText.Show(CoopMenuTexts.PasswordTooLong(ConnectionPassword.MaxLength));
                return;
            }

            var visibility = obj.What.Visibility;
            if (!Enum.IsDefined(typeof(ServerVisibility), visibility))
            {
                TextObject invalidVisibility = new TextObject("{=str_coop_session_invalid_visibility}Choose a valid server visibility setting");
                InformationText.Show(invalidVisibility);
                return;
            }

            AbandonAnyStartingSession();

            // Already launched this process with /server and its anonymous
            // Steam game-server session owns the fixed Steam ports. Host here so the existing
            // server container advertises the lobby instead of spawning a second server that
            // competes for those ports.
            if (standaloneServerProcess)
            {
                Logger.Information("Standalone server process hosting save '{SaveName}' in-process",
                    obj.What.SaveName);
                StartAsServer(obj.What.SaveName, password, visibility);
                return;
            }

            // Off Steam, keep the in-process dedicated-server behavior: this instance becomes
            // the server, and the player launches a second instance to join it.
            if (!SessionDiscovery.SteamAvailable)
            {
                StartAsServer(obj.What.SaveName, password, visibility);
                return;
            }

            if (serverProcessManager.IsRunning)
            {
                var serverStillRunning = new TextObject("{=str_coop_session_hosted_server_still_running}" +
                    "A hosted co-op server is still running; close its standalone server window before hosting again");
                InformationText.Show(serverStillRunning);
                return;
            }

            // Mark the session active before spawning, so an instantly-crashing child's exit event
            // is recognised by Handle(HostedServerExited) instead of dropped on !hostedSession.
            hostedSession = true;
            clientConnectedOnce = false;

            try
            {
                serverProcessManager.Start(obj.What.SaveName, password, visibility);
            }
            catch (Exception ex)
            {
                hostedSession = false;
                Logger.Error(ex, "Failed to spawn the co-op server process");
                TextObject startFailed = new TextObject("{=str_coop_session_server_process_start_failed}Could not start the co-op server process");
                InformationText.Show(startFailed);
                return;
            }

            var configuration = new NetworkConfig()
            {
                Address = "127.0.0.1",
                Token = password,
            };

            var advertisementConfig = new SessionAdvertisementConfig
            {
                // The spawned server owns the Steam listener and public lobby. This loopback
                // client must not create a second lobby and user-flavor tunnel.
                EnableSteamInvites = false,
                Visibility = visibility,
            };

            try
            {
                if (!StartAsClient(configuration, advertisementConfig, JoinIntent.HostLoopback))
                {
                    hostedSession = false;
                    InformationText.Show(HostClientStartFailedNotice);
                    return;
                }

                var startTimedOut = new TextObject("{=str_coop_session_hosted_server_start_timeout}" +
                    "The co-op server did not finish starting. Check that the save loads in singleplayer. The standalone server remains open until you close it.");
                container.Resolve<SteamJoinWatchdog>().Arm(configuration.Address, configuration.Port,
                    timeout: HostedServerStartTimeout,
                    timeoutText: startTimedOut);

                var startingServer = new TextObject("{=str_coop_session_starting_server}" +
                    "Starting the co-op server; you will join it automatically once it is up");
                InformationText.Show(startingServer);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Hosted co-op session failed to start");
                hostedSession = false;
                DestroyContainer();
                InformationText.Show(HostClientStartFailedNotice);
            }
        }

        // A deliberate new session supersedes the client-side state for any half-started attempt.
        // Its standalone server remains independent and must be closed by the user.
        private void AbandonAnyStartingSession()
        {
            hostSessionGeneration++;
            hostedSession = false;
            clientConnectedOnce = false;
        }

        private void Handle(MessagePayload<HostedServerExited> obj)
        {
            if (!hostedSession) return;

            // Once connected, a dead server surfaces as a normal disconnect and that
            // path already returns the player to the main menu with a message.
            if (clientConnectedOnce) return;

            // The exit is for this host attempt; a newer attempt bumps the generation so its
            // just-built session isn't torn down by a stale exit that fires a frame later.
            var generation = hostSessionGeneration;

            GameThread.RunSafe(() =>
            {
                if (hostSessionGeneration != generation) return;
                if (!hostedSession || clientConnectedOnce || container == null) return;

                var serverClosed = new TextObject("{=str_coop_session_server_closed_before_start}The co-op server closed before the session could start");
                messageBroker.Publish(this, new SendPopupMessage(serverClosed));
                messageBroker.Publish(this, new EndCoopMode());
            }, context: "HostedServerExited");
        }

        private void Handle(MessagePayload<NetworkConnected> obj)
        {
            clientConnectedOnce = true;
            setCrashPhase("connected");
        }

        private void Handle(MessagePayload<SessionJoinInfoResolved> obj)
        {
            var joinInfo = obj.What.JoinInfo;
            if (!CanStartJoin()) return;

            if (joinInfo.PasswordRequired)
            {
                var prompt = new TextObject("{=str_coop_session_password_required}This server requires a password.");
                passwordInquiry.Show(JoinIntent.PlayerSteam, prompt,
                    join: password =>
                    {
                        joinInfo.Password = password;
                        StartResolvedJoin(joinInfo);
                    },
                    // Leave the lobby, otherwise the next Join click can reuse a stale membership.
                    cancel: () => messageBroker.Publish(this, new SessionJoinAbandoned()));
                return;
            }

            StartResolvedJoin(joinInfo);
        }

        private void StartResolvedJoin(SessionJoinInfo joinInfo)
        {
            if (!CanStartJoin()) return;

            var prepared = joinEndpointPreparer.PrepareAsync(joinInfo).GetAwaiter().GetResult();

            // A failed tunnel setup falls back to the advertised address, which a
            // tunnel-only lobby doesn't have; an empty address would resolve to this machine.
            if (!prepared.HasAddress)
            {
                var noAddress = new TextObject("{=str_coop_session_steam_connection_no_address}" +
                    "Could not set up the Steam connection to the host, and the host has not shared a public address to fall back to");
                InformationText.Show(noAddress);
                return;
            }

            var configuration = new NetworkConfig()
            {
                Address = prepared.Address,
                Port = prepared.Port,
                IsTunneled = prepared.Tunneled,
                Token = joinInfo.Password ?? string.Empty,
            };

            try
            {
                // A refusal leaves the process-wide tunnel and lobby to the start still in flight.
                if (!StartAsClient(configuration, intent: JoinIntent.PlayerSteam))
                {
                    InformationText.Show(ConnectionTexts.StartRefused);
                    return;
                }

                container.Resolve<SteamJoinWatchdog>().Arm(prepared.Address, prepared.Port, prepared.Tunneled);
            }
            catch (Exception ex)
            {
                // Tear down the half-built container, otherwise it blocks every later Steam join.
                Logger.Error(ex, "Steam-initiated join to {Address}:{Port} failed to start", prepared.Address, prepared.Port);
                DestroyContainer();
                // This failure exit publishes no session message, so the tunnel is closed here.
                joinEndpointPreparer.TearDownActiveTunnel();
                TextObject connectFailed = new TextObject("{=str_coop_session_advertised_address_failed}Could not connect to the advertised address '{ADDRESS}:{PORT}'")
                    .SetTextVariable("ADDRESS", LiteralText.From(prepared.Address))
                    .SetTextVariable("PORT", prepared.Port.ToString());
                InformationText.Show(connectFailed);
            }
        }

        private bool CanStartJoin()
        {
            // Steam callbacks can fire at any moment, so every prompt and callback rechecks state.
            if (container != null)
            {
                TextObject alreadyInSession = new TextObject("{=str_coop_session_already_in_session}" +
                    "Already in a co-op session; leave it before joining another");
                InformationText.Show(alreadyInSession);
                return false;
            }

            if (!GameStateQuery.IsAtMainMenu)
            {
                TextObject returnToMenu = new TextObject("{=str_coop_session_return_to_menu_to_join}Return to the main menu to join a co-op session");
                InformationText.Show(returnToMenu);
                return false;
            }

            return true;
        }

        private void Handle(MessagePayload<SessionJoinFailed> obj)
        {
            Logger.Warning("Session join failed: {Reason} {HostModVersion}", obj.What.Reason, obj.What.HostModVersion);
            var notice = SessionJoinFailureTexts.For(obj.What);
            InformationText.Show(notice);
        }

        private void Handle(MessagePayload<HostSaveGame> obj)
        {
            StartAsServer(obj.What.SaveName, ManagedServerConfig.Password, ManagedServerConfig.Visibility);
        }

        private void Handle(MessagePayload<EndCoopMode> payload)
        {
            var prompt = payload.What.PasswordPrompt;
            int generation = Volatile.Read(ref coopStartGeneration);

            // Network callbacks can publish this event from the poller. Teardown on the game thread
            // lets the poll callback return before the container waits for that poller to stop.
            GameThread.RunSafe(() =>
            {
                Func<string, AttemptJoin> retry = null;
                lock (containerGate)
                {
                    // A second queued end must not dismiss the prompt or tear down its retry.
                    if (container == null || generation != coopStartGeneration) return;

                    setCrashPhase("ending-session");
                    if (prompt != null) retry = CaptureDirectJoin(container);
                    DestroyContainerCore();
                }

                // Ending the client session never owns the standalone server's lifetime. This includes
                // startup failures and watchdog timeouts; only the user closing that process stops it.
                hostedSession = false;
                clientConnectedOnce = false;

                messageBroker.Publish(this, new CoopModeEnded());

                if (retry != null) PromptForDirectPassword(prompt, retry);
            }, context: nameof(EndCoopMode));
        }

        internal static Func<string, AttemptJoin> CaptureDirectJoin(IContainer session)
        {
            // Copy only the destination and invite setting. The config holds the rejected password.
            var config = session.Resolve<INetworkConfig>();
            var address = IPAddress.Parse(config.Address);
            int port = config.Port;
            bool enableSteamInvites = session.Resolve<SessionAdvertisementConfig>().EnableSteamInvites;
            return password => new AttemptJoin(address, port, password, enableSteamInvites);
        }

        private void PromptForDirectPassword(TextObject prompt, Func<string, AttemptJoin> retry)
        {
            // The failed session's token was cancelled by DestroyContainer.
            using (GameThread.ActivateCancellation(CancellationToken.None))
            {
                if (!CanStartJoin()) return;

                // The join screen is still open underneath. Cancel should return to the main menu.
                if (ScreenManager.TopScreen is CoopConnectionUI) ScreenManager.PopScreen();
                passwordInquiry.Show(JoinIntent.PlayerDirect, prompt, join: password =>
                {
                    if (!CanStartJoin()) return;
                    messageBroker.Publish(this, retry(password));
                });
            }
        }

        public int Priority => 0;

        public void StartAsServer(string saveName = null) =>
            StartAsServer(saveName, null, ServerVisibility.Public);

        public void StartAsServer(string saveName, string password) =>
            StartAsServer(saveName, password, ServerVisibility.Public);

        public void StartAsServer(string saveName, string password, ServerVisibility visibility)
        {
            lock (containerGate)
            {
                StartAsServerCore(saveName, password, visibility);
            }
        }

        private void StartAsServerCore(string saveName, string password, ServerVisibility visibility)
        {
            // A second Host or Join click while patches are still applying would tear down the in-flight start
            if (coopStarting) return;

            if (!ConnectionPassword.IsValid(password))
                throw new ArgumentOutOfRangeException(nameof(password),
                    $"The server password cannot exceed {ConnectionPassword.MaxLength} characters");
            if (!Enum.IsDefined(typeof(ServerVisibility), visibility))
                throw new ArgumentOutOfRangeException(nameof(visibility));
            if (!ManagedServerConfig.IsValidPort(ManagedServerConfig.Port))
                throw new ArgumentOutOfRangeException(nameof(ManagedServerConfig.Port),
                    "The server port must be between 1 and 65535");

            DestroyContainer();
            setCrashPhase("starting-server");
            presenceClient?.ClearPresence();

            ModInformation.IsServer = true;

            ContainerBuilder builder = new ContainerBuilder();
            builder.RegisterModule(new ServerModule(savedServerStop));
            builder.RegisterModule<GameInterfaceModule>();
            builder.RegisterModule<NavalAssemblyModule>();
            builder.RegisterModule(new AddonAssemblyModule(addonHost));
            builder.RegisterInstance(new CoopLogFile(coopLogFilePath)).As<ICoopLogFile>().SingleInstance();
            builder.RegisterInstance(new NetworkConfig
            {
                Token = password ?? string.Empty,
                Port = ManagedServerConfig.Port,
            })
                .As<INetworkConfig>()
                .SingleInstance();
            builder.RegisterInstance(new SessionAdvertisementConfig { Visibility = visibility })
                .AsSelf()
                .SingleInstance();
            container = builder.Build();

            GameInterface.ContainerProvider.SetContainer(container);

            var gameInterface = container.Resolve<IGameInterface>();
            var loadingInterface = container.Resolve<ILoadingInterface>();

            // Headless server has no loading window to keep alive; patch synchronously
            if (!loadingInterface.IsLoadingScreenAvailable)
            {
                setCrashPhase("applying-patches");
                gameInterface.PatchAll();
                StartServerLogic(saveName);
                return;
            }

            loadingInterface.ShowLoadingScreen(
                ConnectionTexts.HostingTitle,
                ConnectionTexts.ApplyingPatches);

            PatchAllOffGameThread(gameInterface, loadingInterface, () =>
            {
                loadingInterface.SetLoadingMessage(
                    ConnectionTexts.HostingTitle,
                    new TextObject("{=str_coop_connection_loading_campaign_save}Loading campaign save..."));
                StartServerLogic(saveName);
            });
        }

        // LoadGame must follow PatchAll (the LoadPatches postfix publishes GameLoaded), so it runs here, after patching, not at the caller
        private void StartServerLogic(string saveName)
        {
            container.Resolve<ILogic>().Start();

            if (saveName != null)
            {
                setCrashPhase("loading-save");
                container.Resolve<IGameStateInterface>().LoadGame(saveName);
            }
            else
            {
                setCrashPhase("server-running");
            }
        }

        // The ~30s patch compile must stay off the game thread so the loading window keeps drawing, like the client patching on its network thread
        private void PatchAllOffGameThread(IGameInterface gameInterface, ILoadingInterface loadingInterface, Action continueStart)
        {
            int startGeneration = Interlocked.Increment(ref coopStartGeneration);
            coopStarting = true;
            setCrashPhase("applying-patches");
            CancellationToken sessionCancellation = container.Resolve<CancellationTokenSource>().Token;
            IPatchFailureReport patchFailureReport = container.Resolve<IPatchFailureReport>();

            Task.Factory.StartNew(() =>
            {
                using (GameThread.ActivateCancellation(sessionCancellation))
                {
                    if (CompleteCanceledStart(sessionCancellation, startGeneration)) return;

                    try
                    {
                        // Teardown must not dispose the scope while patching is still binding handlers.
                        lock (containerGate)
                        {
                            if (CompleteCanceledStart(sessionCancellation, startGeneration)) return;

                            gameInterface.PatchAll();
                        }
                    }
                    catch (Exception e)
                    {
                        Logger.Error(e, "Applying patches failed while starting coop. {LoadedCopies}", patchFailureReport.ListLoadedCopies(e));
                        CompleteCoopStart(startGeneration);
                        GameThread.RunSafe(loadingInterface.HideLoadingScreen);

                        // A teardown during patching owns its own message.
                        if (!sessionCancellation.IsCancellationRequested)
                        {
                            messageBroker.Publish(this, new SendPopupMessage(patchFailureReport.Describe(e)));
                        }
                        return;
                    }

                    if (CompleteCanceledStart(sessionCancellation, startGeneration)) return;

                    GameThread.RunSafe(() =>
                    {
                        lock (containerGate)
                        {
                            if (sessionCancellation.IsCancellationRequested ||
                                Volatile.Read(ref coopStartGeneration) != startGeneration)
                            {
                                CompleteCoopStart(startGeneration);
                                return;
                            }

                            try
                            {
                                continueStart();
                            }
                            catch
                            {
                                loadingInterface.HideLoadingScreen();
                                throw;
                            }
                            finally
                            {
                                CompleteCoopStart(startGeneration);
                            }
                        }
                    });
                }
            }, TaskCreationOptions.LongRunning);
        }

        private bool CompleteCanceledStart(CancellationToken cancellation, int startGeneration)
        {
            if (!cancellation.IsCancellationRequested) return false;

            CompleteCoopStart(startGeneration);
            return true;
        }

        private void CompleteCoopStart(int startGeneration)
        {
            lock (containerGate)
            {
                if (Volatile.Read(ref coopStartGeneration) == startGeneration)
                {
                    coopStarting = false;
                }
            }
        }

        /// <returns>
        /// <see langword="false"/> when the start was refused because another one is still in flight,
        /// so callers do not act on a container that belongs to that other attempt.
        /// </returns>
        public bool StartAsClient(
            INetworkConfig configuration = null,
            SessionAdvertisementConfig advertisementConfig = null,
            JoinIntent intent = JoinIntent.AutoConnect)
        {
            lock (containerGate)
            {
                return StartAsClientCore(configuration, advertisementConfig, intent);
            }
        }

        private bool StartAsClientCore(
            INetworkConfig configuration,
            SessionAdvertisementConfig advertisementConfig,
            JoinIntent intent)
        {
            // A second Host or Join click while patches are still applying would tear down the in-flight start
            if (coopStarting) return false;

            DestroyContainer();
            setCrashPhase("starting-client");

            ModInformation.IsServer = false;

            ContainerBuilder builder = new ContainerBuilder();
            builder.RegisterModule<ClientModule>();
            if (presenceClient != null)
            {
                // Session teardown must not close the application-owned Discord connection.
                builder.RegisterInstance(presenceClient).As<IDiscordPresenceClient>().ExternallyOwned();
            }
            builder.RegisterModule<GameInterfaceModule>();
            builder.RegisterModule<NavalAssemblyModule>();
            builder.RegisterModule(new AddonAssemblyModule(addonHost));
            builder.RegisterInstance(new CoopLogFile(coopLogFilePath)).As<ICoopLogFile>().SingleInstance();

            if (configuration != null)
            {
                builder.RegisterInstance(configuration).As<INetworkConfig>().SingleInstance();
            }

            if (advertisementConfig != null)
            {
                builder.RegisterInstance(advertisementConfig).AsSelf().SingleInstance();
            }

            var presentation = JoinAttemptPresentation.For(intent);
            builder.RegisterInstance(presentation).AsSelf().SingleInstance();

            container = builder.Build();

            GameInterface.ContainerProvider.SetContainer(container);

            // Client process does not own the export directory — only the server writes
            // debug export files. This prevents DebugAutoConnect races on that directory.
            AutoSyncConfiguration.ExportFiles = false;

#if DEBUG
            // For debugging faster, normally this is done after connection
            var gameInterface = container.Resolve<IGameInterface>();
            var loadingInterface = container.Resolve<ILoadingInterface>();

            if (loadingInterface.IsLoadingScreenAvailable)
            {
                // Marshalled: Steam callbacks arrive off the game thread.
                GameThread.RunSafe(
                    () => loadingInterface.ShowLoadingScreen(presentation.Title,
                        ConnectionTexts.ApplyingPatches),
                    context: "PrimeJoinAttemptLoadingScreen");

                PatchAllOffGameThread(gameInterface, loadingInterface, () =>
                {
                    setCrashPhase("connecting");
                    container.Resolve<ILogic>().Start();
                });
                return true;
            }

            setCrashPhase("applying-patches");
            gameInterface.PatchAll();
#endif

            var logic = container.Resolve<ILogic>();
            setCrashPhase("connecting");
            logic.Start();

            return true;
        }

        private void DestroyContainer()
        {
            lock (containerGate)
            {
                DestroyContainerCore();
            }
        }

        private void DestroyContainerCore()
        {
            Interlocked.Increment(ref coopStartGeneration);
            passwordInquiry.Invalidate();
            coopStarting = false;

            IContainer oldContainer = container;
            container = null;

            if (oldContainer == null)
            {
                GameInterface.ContainerProvider.Clear();
                setCrashPhase("idle");
                return;
            }

            try
            {
                oldContainer.Resolve<CancellationTokenSource>().Cancel();
                oldContainer.Resolve<INetwork>().Dispose();
                oldContainer.Resolve<IGameInterface>().UnpatchAll();
            }
            finally
            {
                // UnpatchAll is currently disabled (see GameInterface.UnpatchAll), so patched setters
                // must stop resolving against the scope before its handlers are disposed.
                GameInterface.ContainerProvider.Clear();
                try
                {
                    oldContainer.Dispose();
                }
                finally
                {
                    // Post-session resolves (console cheats, leftover patches) must fail gracefully.
                    GameInterface.ContainerProvider.Clear();
                    setCrashPhase("idle");
                    if (ModInformation.IsServer) presenceClient?.SetMainMenu();
                }
            }
        }
    }
}
