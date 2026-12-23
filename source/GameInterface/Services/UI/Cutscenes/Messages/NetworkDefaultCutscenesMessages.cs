using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.CampaignSystem.Actions;

namespace GameInterface.Services.UI.Cutscenes.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkInitiateCutscenePlayerCharacterDied : ICommand
{
    [ProtoMember(1)]
    public readonly string VictimId;

    [ProtoMember(2)]
    public readonly string KillerId;

    [ProtoMember(3)]
    public readonly KillCharacterAction.KillCharacterActionDetail Detail;

    public NetworkInitiateCutscenePlayerCharacterDied(
        string victimId,
        string killerId,
        KillCharacterAction.KillCharacterActionDetail detail)
    {
        VictimId = victimId;
        KillerId = killerId;
        Detail = detail;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkInitiateCutsceneHeroComesOfAge : ICommand
{
    [ProtoMember(1)]
    public readonly string HeroId;

    public NetworkInitiateCutsceneHeroComesOfAge(string heroId) : this()
    {
        HeroId = heroId;
    }
}
