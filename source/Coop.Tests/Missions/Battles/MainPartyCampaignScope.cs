using Common.Util;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Tests.Missions.Battles;

/// <summary>Installs a main party for tests in CampaignCurrentCollection and restores the previous campaign on disposal.</summary>
internal sealed class MainPartyCampaignScope : IDisposable
{
    private readonly Campaign previousCampaign;

    public MobileParty MainParty { get; }
    public PartyBase Party { get; }

    public MainPartyCampaignScope()
    {
        previousCampaign = Campaign.Current;
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        MainParty = ObjectHelper.SkipConstructor<MobileParty>();
        Party = ObjectHelper.SkipConstructor<PartyBase>();
        MainParty.Party = Party;
        Party.MobileParty = MainParty;
        campaign.MainParty = MainParty;
        Campaign.Current = campaign;
    }

    public void Dispose() => Campaign.Current = previousCampaign;
}
