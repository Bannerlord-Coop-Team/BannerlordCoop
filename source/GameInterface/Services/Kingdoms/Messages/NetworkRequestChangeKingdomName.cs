using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Kingdoms.Messages;

/// <summary>
/// Requests that the server rename a kingdom
/// The server must validate the originating peer's ability.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRequestChangeKingdomName : ICommand
{
    [ProtoMember(1)]
    public string KingdomId { get; }
    
    [ProtoMember(2)]
    public string Name { get; }

    public NetworkRequestChangeKingdomName(string kingdomId, string name)
    {
        KingdomId = kingdomId;
        Name = name;
    }
}