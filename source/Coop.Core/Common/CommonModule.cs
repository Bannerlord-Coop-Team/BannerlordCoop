using Autofac;
using Common;
using Common.Logging;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using Common.Voice;
using Coop.Core.Common.Configuration;
using Coop.Core.Common.Network;
using GameInterface.Services.Entity;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Coop.Core.Common;

/// <summary>
/// Module dependencies shared between the client and server
/// </summary>
public abstract class CommonModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<ReceivePathDiagnostics>().As<IReceivePathDiagnostics>().InstancePerDependency();
        builder.RegisterType<VoiceTransitWindow>().As<IVoiceTransitWindow>().InstancePerDependency();
        builder.RegisterType<VoicePolicy>().As<IVoicePolicy>().InstancePerDependency();
        builder.RegisterType<VoiceClock>().As<IVoiceClock>().InstancePerDependency();
        builder.RegisterType<VoiceJitterBuffer>().As<IVoiceJitterBuffer>().InstancePerDependency();
        builder.RegisterType<VoiceRoutingState>().As<IVoiceRoutingState>().InstancePerDependency();
        builder.RegisterType<TaleWorldsModuleInfoProvider>().As<IModuleInfoProvider>().SingleInstance();
        builder.RegisterType<TaleWorldsModuleNameProvider>().As<IModuleNameProvider>().SingleInstance();
        builder.RegisterInstance(new CoopLogFile(null)).As<ICoopLogFile>().SingleInstance();

        #region Serialization
        builder.RegisterType<SerializableTypeMapper>().As<ISerializableTypeMapper>().SingleInstance();
        builder.RegisterType<ProtoBufSerializer>().As<ICommonSerializer>().SingleInstance();
        #endregion

        #region Network
        builder.RegisterType<NetworkConfig>().As<INetworkConfig>().SingleInstance();
        builder.RegisterType<PeerTerminator>().As<IPeerTerminator>().InstancePerDependency();
        builder.RegisterType<DisconnectReasonFormat>().As<IDisconnectReasonFormat>().InstancePerDependency();
        builder.RegisterGeneric(typeof(ReliableMessageBatcher<>))
            .As(typeof(IReliableMessageBatcher<>))
            .InstancePerDependency();
        #endregion

        #region Communication
        builder.RegisterType<PacketManager>().As<IPacketManager>().SingleInstance();
        builder.RegisterType<MessagePacketHandler>().AsSelf().As<IMessagePacketHandler>().SingleInstance().AutoActivate();
        builder.RegisterType<AggregateMessagePacketHandler>().AsSelf().SingleInstance().AutoActivate();
        builder.RegisterInstance(MessageBroker.Instance).As<IMessageBroker>().SingleInstance().ExternallyOwned();
        #endregion

        builder.RegisterType<ControllerIdProvider>().As<IControllerIdProvider>().SingleInstance();
        builder.Register(_ => new CancellationTokenSource()).SingleInstance();
        builder.RegisterType<ModuleValidator>().As<IModuleValidator>().SingleInstance();

        builder.RegisterType<CoopFinalizer>().As<ICoopFinalizer>().SingleInstance();
        builder.RegisterType<PatchFailureReport>().As<IPatchFailureReport>().InstancePerDependency();

        base.Load(builder);
    }

    /// <summary>
    /// Registers all types that inherit <typeparamref name="TInterface"/> in the same namespace as <typeparamref name="TModule"/>
    /// </summary>
    /// <typeparam name="TModule">Module or class to grab namespace from and use as a prefix for finding types</typeparam>
    /// <typeparam name="TInterface">Type to collect if inherited from</typeparam>
    /// <param name="builder"><see cref="ContainerBuilder"/> for registering types</param>
    /// <param name="autoInstantiate">Flag to auto instantiate type when container is built</param>
    /// <param name="excludedTypes">Types to leave unregistered, such as naval handlers while NavalDLC co-op is off</param>
    protected void RegisterAllTypesWithInterface<TModule, TInterface>(
        ContainerBuilder builder, bool autoInstantiate = false, IEnumerable<Type> excludedTypes = null)
    {
        var excluded = new HashSet<Type>(excludedTypes ?? Enumerable.Empty<Type>());

        // Namespace is needed to separate client and server handlers being registered with DI
        foreach (var handlerType in InterfaceCollector.GetInterfaces<TInterface>(typeof(TModule).Namespace))
        {
            if (excluded.Contains(handlerType)) continue;

            var handlerBuilder = builder.RegisterType(handlerType).AsSelf().SingleInstance();

            if (autoInstantiate)
            {
                handlerBuilder.AutoActivate();
            }
        }
    }
}
