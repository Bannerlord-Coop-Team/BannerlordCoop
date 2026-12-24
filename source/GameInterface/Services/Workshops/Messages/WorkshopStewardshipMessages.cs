using Coop.Api.Messaging;
using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Services.Workshops.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct RequestWorkshopStewardRole : ICommand
{
    [ProtoMember(1)] public readonly string MemberId;
    [ProtoMember(2)] public readonly bool Grant;

    public RequestWorkshopStewardRole(string memberId, bool grant)
    {
        MemberId = memberId;
        Grant = grant;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct RequestWorkshopStewardAssignment : ICommand
{
    [ProtoMember(1)] public readonly string MemberId;
    [ProtoMember(2)] public readonly string WorkshopId;
    [ProtoMember(3)] public readonly bool Assign;

    public RequestWorkshopStewardAssignment(string memberId, string workshopId, bool assign)
    {
        MemberId = memberId;
        WorkshopId = workshopId;
        Assign = assign;
    }
}

[ProtoContract(SkipConstructor = true)]
internal sealed class WorkshopStewardAssignment
{
    [ProtoMember(1)] public readonly string OwnerId;
    [ProtoMember(2)] public readonly string MemberId;

    public WorkshopStewardAssignment(string ownerId, string memberId)
    {
        OwnerId = ownerId;
        MemberId = memberId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal sealed class NetworkWorkshopStewardshipSnapshot : ICommand
{
    [ProtoMember(1)] public readonly Dictionary<string, string> StewardClans;
    [ProtoMember(2)] public readonly Dictionary<string, WorkshopStewardAssignment> Assignments;

    public NetworkWorkshopStewardshipSnapshot(Dictionary<string, string> stewardClans,
        Dictionary<string, WorkshopStewardAssignment> assignments)
    {
        StewardClans = stewardClans;
        Assignments = assignments;
    }
}
