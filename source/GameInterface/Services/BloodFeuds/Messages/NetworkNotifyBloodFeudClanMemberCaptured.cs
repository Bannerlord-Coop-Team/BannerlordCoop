using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudClanMemberCaptured : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanMemberId;

    [ProtoMember(2)]
    public readonly string FeudedClanId;

    public NetworkNotifyBloodFeudClanMemberCaptured(string clanMemberId, string feudedClanId)
    {
        ClanMemberId = clanMemberId;
        FeudedClanId = feudedClanId;
    }
}
