using Common.Messaging;
using ProtoBuf;
using TaleWorlds.CampaignSystem.Actions;

namespace GameInterface.Services.BloodFeuds.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudStateChanged : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanId;

    [ProtoMember(2)]
    public readonly bool HasBloodFeud;

    [ProtoMember(3)]
    public readonly ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail Detail;

    [ProtoMember(4)]
    public readonly int PenalizedClanCount;

    // Player clans settle a feud with each other in a trade, which vanilla's details have no text for
    [ProtoMember(5)]
    public readonly bool SettledByAgreement;

    public NetworkNotifyBloodFeudStateChanged(string clanId, bool hasBloodFeud, ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail detail, int penalizedClanCount, bool settledByAgreement)
    {
        ClanId = clanId;
        HasBloodFeud = hasBloodFeud;
        Detail = detail;
        PenalizedClanCount = penalizedClanCount;
        SettledByAgreement = settledByAgreement;
    }
}
