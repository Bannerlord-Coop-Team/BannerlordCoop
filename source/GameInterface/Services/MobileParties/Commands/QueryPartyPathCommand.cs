#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Utils.Commands;
using Helpers;
using System.Globalization;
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
    public string Description => "Find a path between two points on the party's current terrain (land or sea) without moving it.";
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
        if (!TryCoordinate(args[0], out var startX) || !TryCoordinate(args[1], out var startY) ||
            !TryCoordinate(args[2], out var targetX) || !TryCoordinate(args[3], out var targetY))
            return new CoopCommandResult(false, "Expected four finite map coordinates.", "invalid_arguments");

        if (!resolver.TryResolveMobileParty(args[4], out var party, out var error))
            return new CoopCommandResult(false, error, "command_failed");

        var start = new CampaignVec2(new Vec2(startX, startY), !party.IsCurrentlyAtSea);
        var target = new CampaignVec2(new Vec2(targetX, targetY), !party.IsCurrentlyAtSea);
        if (!start.IsValid() || !NavigationHelper.IsPositionValidForNavigationType(target, party.NavigationCapability))
            return new CoopCommandResult(false, "Both points must be navigable on the party's terrain.", "command_failed");

        // DoAIMove selects the navigation type here. Ignore the cache decision so repeated queries always reach the scene.
        party.IsComputePathCacheDirty(target, party.ForceAiNoPathMode, out var navigation);
        if (party.IsCurrentlyAtSea && (party.IsMainParty || party.IsPlayerParty()) &&
            NavigationHelper.IsPositionValidForNavigationType(target, MobileParty.NavigationType.Naval))
            navigation = MobileParty.NavigationType.Naval;

        var model = Campaign.Current.Models.PartyNavigationModel;
        var scene = Campaign.Current.MapSceneWrapper;
        float radius = party.IsCurrentlyAtSea ? model.GetEmbarkDisembarkThresholdDistance() : 0.3f;
        int[] excluded = model.GetInvalidTerrainTypesForNavigationType(navigation);
        int seaToLand = party.GetRegionSwitchCostFromSeaToLand();
        int landToSea = party.GetRegionSwitchCostFromLandToSea();
        var path = new NavigationPath();
        // MobileParty.ComputePath passes the two costs in this order, despite the scene parameter names.
        bool found = scene.GetPathBetweenAIFaces(start.Face, target.Face, start.ToVec2(), target.ToVec2(),
            radius, path, excluded, 2f, seaToLand, landToSea);

        var output = new StringBuilder();
        output.AppendFormat(CultureInfo.InvariantCulture,
            "start=({0:R},{1:R}) startFace={2} target=({3:R},{4:R}) targetFace={5} mesh={6} navigation={7} radius={8:R} excluded=[{9}] costs=({10},{11}) found={12}",
            startX, startY, start.Face.FaceIndex, targetX, targetY, target.Face.FaceIndex, scene.GetSceneNavigationMeshCrc(),
            navigation, radius, string.Join(",", excluded), seaToLand, landToSea, found);
        output.Append(" corners=");
        float distance = AppendCorners(output, path, start.ToVec2());
        output.AppendFormat(CultureInfo.InvariantCulture,
            " distance={0:R} active={1} cachedTarget=({2:R},{3:R}) begin={4} cachedCorners=",
            distance, party._pathMode, party._pathLastPosition.X, party._pathLastPosition.Y, party.PathBegin);
        AppendCorners(output, party.Path, party.Position.ToVec2());
        output.AppendFormat(CultureInfo.InvariantCulture, " ticks={0} position=({1:R},{2:R}) moveTarget=({3:R},{4:R})",
            CampaignTime.Now.NumTicks, party.Position.X, party.Position.Y, party.MoveTargetPoint.X, party.MoveTargetPoint.Y);
        return new CoopCommandResult(true, output.ToString());
    }

    private static bool TryCoordinate(string value, out float coordinate) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out coordinate) &&
        !float.IsNaN(coordinate) && !float.IsInfinity(coordinate);

    private static float AppendCorners(StringBuilder output, NavigationPath path, Vec2 previous)
    {
        float distance = 0f;
        for (int i = 0; i < path.Size; i++)
        {
            Vec2 point = path[i];
            distance += (point - previous).Length;
            output.AppendFormat(CultureInfo.InvariantCulture, "({0:R},{1:R})", point.x, point.y);
            previous = point;
        }
        return distance;
    }
}
#endif
