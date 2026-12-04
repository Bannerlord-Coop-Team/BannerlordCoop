namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>A quest descriptor whose server troop return replaces vanilla's <c>IssueManager.TryToMakeTroopsReturn</c>.</summary>
public interface ITroopReturnDescriptor
{
    ITroopReturnStrategy TroopReturnStrategy { get; }
}
