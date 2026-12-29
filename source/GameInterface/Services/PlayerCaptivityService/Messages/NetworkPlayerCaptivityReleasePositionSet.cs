using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.PlayerCaptivityService.Messages;

[ProtoContract]
internal readonly struct NetworkPlayerCaptivityReleasePositionSet : IEvent
{
    [ProtoMember(1)]
    public readonly string PlayerPartyId;

    [ProtoMember(2)]
    public readonly CampaignVec2 ReleasePosition;

    /// <summary>Clear this hero's captor on every client when the server had already lost the reference.</summary>
    [ProtoMember(3)]
    public readonly string PrisonerWithoutCaptorId;

    public NetworkPlayerCaptivityReleasePositionSet(string playerPartyId, CampaignVec2 releasePosition, string prisonerWithoutCaptorId = null)
    {
        PlayerPartyId = playerPartyId;
        ReleasePosition = releasePosition;
        PrisonerWithoutCaptorId = prisonerWithoutCaptorId;
    }
}
