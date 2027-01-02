using System;
using System.Collections.Generic;

namespace Missions.Tournaments;

/// <summary>Tracks changes of NPC ownership within the current tournament match.</summary>
internal sealed class TournamentHostTransferLedger
{
    private readonly List<(Guid AgentId, long Revision, string PreviousHost)> transfers = new();

    public void Record(Guid agentId, long revision, string previousHost) =>
        transfers.Add((agentId, revision, previousHost));

    public string GetOwnerAt(Guid agentId, long revision, string currentOwner)
    {
        // The first transfer strictly after the hit names the owner at the hit's revision.
        foreach (var transfer in transfers)
        {
            if (transfer.AgentId == agentId && transfer.Revision > revision)
                return transfer.PreviousHost;
        }

        return currentOwner;
    }

    public void Clear() => transfers.Clear();
}
