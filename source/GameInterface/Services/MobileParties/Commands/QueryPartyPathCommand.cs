#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Utils.Commands;
using Helpers;
using System;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace GameInterface.Services.MobileParties.Commands;

/// <summary>Compares a fresh point order path with the party's cached path without issuing an order.</summary>
internal sealed class QueryPartyPathCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public QueryPartyPathCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.mobileparty";
    public string Name => "query_path";
    public string Description =>
        "Compares a fresh path on the party's current terrain (land or sea) with its cached path, position and move target without moving it.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("startX", "Start X on the campaign map."),
        new ExpectedArgs("startY", "Start Y on the campaign map."),
        new ExpectedArgs("targetX", "Target X on the campaign map."),
        new ExpectedArgs("targetY", "Target Y on the campaign map."),
        new ExpectedArgs("partyId", "Party name or id for navigation settings."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!CommandHelpers.TryParseFiniteFloat(args[0], out var startX) ||
            !CommandHelpers.TryParseFiniteFloat(args[1], out var startY) ||
            !CommandHelpers.TryParseFiniteFloat(args[2], out var targetX) ||
            !CommandHelpers.TryParseFiniteFloat(args[3], out var targetY))
            return new CoopCommandResult(false, "Expected four finite map coordinates.", "invalid_arguments");

        if (!resolver.TryResolveMobileParty(args[4], out var party, out var error))
            return new CoopCommandResult(false, error, "command_failed");

        bool onLand = !party.IsCurrentlyAtSea;
        string terrain = onLand ? "on land" : "at sea";
        var start = new CampaignVec2(new Vec2(startX, startY), onLand);
        if (!start.IsValid())
            return new CoopCommandResult(false, $"Invalid start point for a party {terrain}.", "command_failed");

        var target = new CampaignVec2(new Vec2(targetX, targetY), onLand);
        if (!NavigationHelper.IsPositionValidForNavigationType(target, party.NavigationCapability))
            return new CoopCommandResult(false, $"Target is not navigable for this party {terrain}.", "command_failed");

        // DoAIMove selects the navigation type here. Ignore the cache decision so repeated queries always reach the scene.
        party.IsComputePathCacheDirty(target, party.ForceAiNoPathMode, out var navigation);
        if (party.StaysOnWater(target))
            navigation = MobileParty.NavigationType.Naval;

        // Mirror MobileParty.ComputePath without overwriting the party's route. Recheck the radius, multiplier
        // and cost order on game updates. Vanilla passes sea to land first despite the scene parameter names.
        const float LandAgentRadius = 0.3f;
        const float ExtraCostMultiplier = 2f;
        var model = Campaign.Current.Models.PartyNavigationModel;
        var scene = Campaign.Current.MapSceneWrapper;
        float radius = onLand ? LandAgentRadius : model.GetEmbarkDisembarkThresholdDistance();
        int[] excluded = model.GetInvalidTerrainTypesForNavigationType(navigation);
        int seaToLand = party.GetRegionSwitchCostFromSeaToLand();
        int landToSea = party.GetRegionSwitchCostFromLandToSea();
        var path = new NavigationPath();
        bool found = scene.GetPathBetweenAIFaces(start.Face, target.Face, start.ToVec2(), target.ToVec2(),
            radius, path, excluded, ExtraCostMultiplier, seaToLand, landToSea);

        var output = new StringBuilder();
        output.Append(FormattableString.Invariant(
            $"start=({startX:R},{startY:R}) startFace={start.Face.FaceIndex} target=({targetX:R},{targetY:R}) targetFace={target.Face.FaceIndex}"));
        output.Append(FormattableString.Invariant(
            $" mesh={scene.GetSceneNavigationMeshCrc()} navigation={navigation} radius={radius:R} excluded=[{string.Join(",", excluded)}]"));
        output.Append(FormattableString.Invariant($" costs=({seaToLand},{landToSea}) found={found} corners="));
        AppendCorners(output, path);
        output.Append(FormattableString.Invariant($" distance={PathLength(path, start.ToVec2()):R} active={party._pathMode}"));
        output.Append(FormattableString.Invariant(
            $" cachedTarget=({party._pathLastPosition.X:R},{party._pathLastPosition.Y:R}) begin={party.PathBegin} cachedCorners="));
        AppendCorners(output, party.Path);
        output.Append(FormattableString.Invariant(
            $" ticks={CampaignTime.Now.NumTicks} position=({party.Position.X:R},{party.Position.Y:R})"));
        output.Append(FormattableString.Invariant($" moveTarget=({party.MoveTargetPoint.X:R},{party.MoveTargetPoint.Y:R})"));
        return new CoopCommandResult(true, output.ToString());
    }

    private static void AppendCorners(StringBuilder output, NavigationPath path)
    {
        for (int i = 0; i < path.Size; i++)
        {
            Vec2 point = path[i];
            output.Append(FormattableString.Invariant($"({point.x:R},{point.y:R})"));
        }
    }

    private static float PathLength(NavigationPath path, Vec2 start)
    {
        float distance = 0f;
        Vec2 previous = start;
        for (int i = 0; i < path.Size; i++)
        {
            Vec2 point = path[i];
            distance += (point - previous).Length;
            previous = point;
        }
        return distance;
    }
}
#endif
