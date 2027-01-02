using Autofac;
using Common.Audit;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Services.Alleys.Handlers;
using GameInterface.Services.Chat;
using GameInterface.Services.Locations.Conversations;
#if DEBUG
using GameInterface.Services.Tournaments.Handlers;
#endif
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace GameInterface.Services;

internal class ServiceModule : Module
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServiceModule>();

    private const string NAMESPACE = "GameInterface";

    protected override void Load(ContainerBuilder builder)
    {
        foreach (var type in GetHandlers().Where(t => GameInterfaceModule.ShouldRegister(t)))
        {
            if (type == typeof(LocationConversationTracker))
            {
                builder.RegisterType<LocationConversationTracker>()
                    .AsSelf()
                    .As<ILocationConversationTracker>()
                    .SingleInstance()
                    .AutoActivate();
                continue;
            }

            if (type == typeof(AlleyHandler))
            {
                builder.RegisterType<AlleyHandler>()
                    .AsSelf()
                    .As<IAlleyAttacks>()
                    .SingleInstance()
                    .AutoActivate();
                continue;
            }

#if DEBUG
            if (type == typeof(TournamentSessionHandler))
            {
                builder.RegisterType<TournamentSessionHandler>()
                    .AsSelf()
                    .As<ITournamentMatchSimulation>()
                    .SingleInstance()
                    .AutoActivate();
                continue;
            }
#endif

            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        foreach (var type in GetAuditors())
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        foreach (var type in GetGameAbstractions().Where(t => GameInterfaceModule.ShouldRegister(t)))
        {
#if DEBUG
            if (type == typeof(ChatService))
            {
                builder.RegisterType<ChatService>()
                    .As<IChatService>()
                    .As<IChatSyntheticTest>()
                    .SingleInstance();
                continue;
            }
#endif

            var interfaceToRegister = type.GetInterfaces().SingleOrDefault(
                i => typeof(IGameAbstraction).IsAssignableFrom(i) &&
                i != typeof(IGameAbstraction));

            if(interfaceToRegister != null)
            {
                Logger.Verbose("Registering {type} GameInterface Service", type.Name);

                builder.RegisterType(type).As(interfaceToRegister).SingleInstance();
            }
            else
            {
                throw new InvalidOperationException($"{type} must have inherit " +
                    $"from an interface that inherits from {nameof(IGameAbstraction)}");
            }
        }

        base.Load(builder);
    }

    // Namespace is needed to separate client and server handlers being registered with DI
    private IEnumerable<Type> GetHandlers()
    {
        var handlers = InterfaceCollector.GetInterfaces<IHandler>(NAMESPACE);

        // When dynamic sync generates its code at runtime, the generated handlers are created by
        // AutoSyncPatcher.BindHandlers and must NOT also be activated by the container: the
        // "AutoSync" namespace scan covers every loaded assembly, so any container built after
        // the runtime assembly exists (a second test environment, or rejoining coop in the same
        // process) would construct a second handler per type and every synced message would be
        // applied twice. Only when running from the compiled export (generation disabled) is the
        // container the sole owner of the generated handlers.
        if (AutoSync.AutoSyncConfiguration.Enabled)
            return handlers;

        return handlers.Concat(InterfaceCollector.GetInterfaces<IHandler>("AutoSync"));
    }

    // Namespace is needed to separate client and server handlers being registered with DI
    private IEnumerable<Type> GetGameAbstractions() => InterfaceCollector.GetInterfaces<IGameAbstraction>(NAMESPACE);

    // Namespace is needed to separate client and server handlers being registered with DI
    private IEnumerable<Type> GetAuditors() =>
        InterfaceCollector.GetInterfaces<IAuditor>(NAMESPACE);

    
}
