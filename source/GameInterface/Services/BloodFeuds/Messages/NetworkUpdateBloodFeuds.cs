using Coop.Api.Messaging;
using GameInterface.Services.BloodFeuds.Data;
using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Services.BloodFeuds.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkUpdateBloodFeuds : ICommand
{
    [ProtoMember(1)]
    public readonly Dictionary<string, BloodFeudData> Feuds;

    // Only sent when the player enters a clan, so a count change doesn't show the notices again
    [ProtoMember(2)]
    public readonly Dictionary<string, PendingSettlementExecution> PendingExecutions;

    public NetworkUpdateBloodFeuds(Dictionary<string, BloodFeudData> feuds, Dictionary<string, PendingSettlementExecution> pendingExecutions = null)
    {
        Feuds = feuds;
        PendingExecutions = pendingExecutions;
    }
}
