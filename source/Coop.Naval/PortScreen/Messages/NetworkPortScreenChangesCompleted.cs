using Common.Messaging;
using ProtoBuf;

namespace Coop.Naval.PortScreen.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkPortScreenChangesCompleted : ICommand {}