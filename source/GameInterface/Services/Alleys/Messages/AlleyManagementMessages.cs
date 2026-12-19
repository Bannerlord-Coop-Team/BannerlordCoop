using Coop.Api.Messaging;
using GameInterface.Services.TroopRosters.Data;
using ProtoBuf;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Alleys.Messages;

// --- Local events: published on the requesting client from the menu/screen patches ---

/// <summary>
/// Player asked to abandon an owned alley. <see cref="FromClanScreen"/> mirrors vanilla
/// AbandonTheAlley(fromClanScreen): a clan-screen abandon forfeits the garrison, a menu/dialog
/// abandon returns the garrison troops to the owner's party.
/// </summary>
public readonly struct AbandonAlleyRequested : IEvent
{
    public readonly Alley Alley;
    public readonly bool FromClanScreen;
    public AbandonAlleyRequested(Alley alley, bool fromClanScreen)
    {
        Alley = alley;
        FromClanScreen = fromClanScreen;
    }
}

/// <summary>Player picked a new overseer for an owned alley.</summary>
public readonly struct ChangeAlleyOverseerRequested : IEvent
{
    public readonly Alley Alley;
    public readonly Hero NewOverseer;
    public ChangeAlleyOverseerRequested(Alley alley, Hero newOverseer)
    {
        Alley = alley;
        NewOverseer = newOverseer;
    }
}

/// <summary>Player edited the alley garrison in the manage-troops party screen.</summary>
public readonly struct SetAlleyGarrisonRequested : IEvent
{
    public readonly Alley Alley;
    public readonly TroopRoster NewGarrison;
    public SetAlleyGarrisonRequested(Alley alley, TroopRoster newGarrison)
    {
        Alley = alley;
        NewGarrison = newGarrison;
    }
}

/// <summary>The player accepted the troop offer from their alley overseer.</summary>
public readonly struct RecruitAlleyTroopsRequested : IEvent
{
    public readonly Alley Alley;
    public readonly TroopRoster Troops;
    public RecruitAlleyTroopsRequested(Alley alley, TroopRoster troops)
    {
        Alley = alley;
        Troops = troops;
    }
}

/// <summary>
/// Player won the alley fight and took over the alley. The alley is owned by the acquiring player
/// (<see cref="Owner"/>) and run by the chosen clan member (<see cref="Overseer"/>) - these are
/// distinct, matching vanilla (owner = Hero.MainHero, overseer = AssignedClanMember). The fight is
/// a local solo mission, so only this authoritative result is sent to the server.
/// </summary>
public readonly struct AlleyAcquiredRequested : IEvent
{
    public readonly Alley Alley;
    public readonly Hero Owner;
    public readonly Hero Overseer;
    public readonly TroopRoster Garrison;
    /// <summary>Who held the alley when the player started the fight, even if another take over reached this client during the fight or the troop screen.</summary>
    public readonly Hero PreviousOwner;
    public AlleyAcquiredRequested(Alley alley, Hero owner, Hero overseer, TroopRoster garrison, Hero previousOwner)
    {
        Alley = alley;
        Owner = owner;
        Overseer = overseer;
        Garrison = garrison;
        PreviousOwner = previousOwner;
    }
}

/// <summary>Player won the alley fight and chose to leave the alley empty instead of taking it over.</summary>
public readonly struct AlleyClearedRequested : IEvent
{
    public readonly Alley Alley;
    public readonly Hero Clearer;
    /// <summary>Who held the alley when the player started the fight, even if another gang took it since.</summary>
    public readonly Hero GangOwner;
    public AlleyClearedRequested(Alley alley, Hero clearer, Hero gangOwner)
    {
        Alley = alley;
        Clearer = clearer;
        GangOwner = gangOwner;
    }
}

// --- Networked client -> server requests ---

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestAcquireAlley : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly string OwnerId;
    [ProtoMember(3)]
    public readonly string OverseerId;
    [ProtoMember(4)]
    public readonly TroopRosterElementData[] Garrison;
    /// <summary>The owner the sender saw holding the alley before the take over, the beaten gang leader after a fight.</summary>
    [ProtoMember(5)]
    public readonly string PreviousOwnerId;
    public RequestAcquireAlley(string alleyId, string ownerId, string overseerId, TroopRosterElementData[] garrison, string previousOwnerId)
    {
        AlleyId = alleyId;
        OwnerId = ownerId;
        OverseerId = overseerId;
        Garrison = garrison;
        PreviousOwnerId = previousOwnerId;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestClearAlley : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly string ClearerId;
    /// <summary>The gang leader the client saw owning the alley when it chose to leave it empty.</summary>
    [ProtoMember(3)]
    public readonly string GangOwnerId;
    public RequestClearAlley(string alleyId, string clearerId, string gangOwnerId)
    {
        AlleyId = alleyId;
        ClearerId = clearerId;
        GangOwnerId = gangOwnerId;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestAbandonAlley : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly bool FromClanScreen;
    public RequestAbandonAlley(string alleyId, bool fromClanScreen)
    {
        AlleyId = alleyId;
        FromClanScreen = fromClanScreen;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestChangeAlleyOverseer : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly string NewOverseerId;
    public RequestChangeAlleyOverseer(string alleyId, string newOverseerId)
    {
        AlleyId = alleyId;
        NewOverseerId = newOverseerId;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestSetAlleyGarrison : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly TroopRosterElementData[] Garrison;
    public RequestSetAlleyGarrison(string alleyId, TroopRosterElementData[] garrison)
    {
        AlleyId = alleyId;
        Garrison = garrison;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestRecruitAlleyTroops : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly TroopRosterElementData[] Troops;
    public RequestRecruitAlleyTroops(string alleyId, TroopRosterElementData[] troops)
    {
        AlleyId = alleyId;
        Troops = troops;
    }
}

// --- Networked server -> clients broadcasts ---

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkAlleyManagementUpdated : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    [ProtoMember(2)]
    public readonly string OverseerId;
    [ProtoMember(3)]
    public readonly TroopRosterElementData[] Garrison;
    [ProtoMember(4)]
    public readonly long LastRecruitTimeTicks;
    public NetworkAlleyManagementUpdated(
        string alleyId,
        string overseerId,
        TroopRosterElementData[] garrison,
        long lastRecruitTimeTicks)
    {
        AlleyId = alleyId;
        OverseerId = overseerId;
        Garrison = garrison;
        LastRecruitTimeTicks = lastRecruitTimeTicks;
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkAlleyManagementRemoved : ICommand
{
    [ProtoMember(1)]
    public readonly string AlleyId;
    public NetworkAlleyManagementRemoved(string alleyId) { AlleyId = alleyId; }
}
