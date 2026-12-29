using System;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEventSides;

/// <summary>Lets one scripted escort join a player after the AI reinforcement window closes.</summary>
internal interface IScriptedPartyJoinScope
{
    IDisposable Enter(PartyBase party);
    bool IsJoining(PartyBase party);
}

/// <inheritdoc cref="IScriptedPartyJoinScope"/>
internal sealed class ScriptedPartyJoinScope : IScriptedPartyJoinScope
{
    private PartyBase joining;

    public IDisposable Enter(PartyBase party)
    {
        var scope = new Scope(this, joining);
        joining = party;
        return scope;
    }

    public bool IsJoining(PartyBase party) => party == joining;

    private sealed class Scope : IDisposable
    {
        private readonly ScriptedPartyJoinScope owner;
        private readonly PartyBase previous;

        public Scope(ScriptedPartyJoinScope owner, PartyBase previous)
        {
            this.owner = owner;
            this.previous = previous;
        }

        public void Dispose() => owner.joining = previous;
    }
}
