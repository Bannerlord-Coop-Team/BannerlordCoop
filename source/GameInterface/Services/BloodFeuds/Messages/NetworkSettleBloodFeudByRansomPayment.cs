using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkSettleBloodFeudByRansomPayment : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanId;

    // The price the player agreed to, which the server's counts can have moved past
    [ProtoMember(2)]
    public readonly int BloodMoney;

    public NetworkSettleBloodFeudByRansomPayment(string clanId, int bloodMoney)
    {
        ClanId = clanId;
        BloodMoney = bloodMoney;
    }
}
