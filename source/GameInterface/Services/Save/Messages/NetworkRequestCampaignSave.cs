using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Save.Messages;

/// <summary>Asks the server to save the current campaign to its own slot.</summary>
[ProtoContract]
public readonly struct NetworkRequestCampaignSave : ICommand
{
}
