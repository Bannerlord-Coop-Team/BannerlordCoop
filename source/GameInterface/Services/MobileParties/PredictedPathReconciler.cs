using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Extensions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace GameInterface.Services.MobileParties;

/// <summary>Joins the server's route for the latest point order without moving the owner's party.</summary>
internal interface IPredictedPathReconciler
{
    void Reconcile(MobileParty party, PartyBehaviorUpdateData echo);
}

/// <inheritdoc cref="IPredictedPathReconciler"/>
internal sealed class PredictedPathReconciler : IPredictedPathReconciler
{
    public void Reconcile(MobileParty party, PartyBehaviorUpdateData echo)
    {
        // The party may have passed its first turn by the time the reply arrives.
        var target = party.MoveTargetPoint;
        if (echo.MoveTargetPoint != target || echo.DesiredAiNavigationType != party.DesiredAiNavigationType ||
            !party._pathMode || party.PathBegin != 0 || party._pathLastPosition != target || party.IsFleeing())
            return;

        // Only join a route that starts within one agent radius on the same land face.
        var start = echo.PartyPosition;
        var current = party.Position;
        if (!start.IsOnLand || !current.IsOnLand || !target.IsOnLand || start.Distance(current) > MobilePartyExtensions.LandAgentRadius ||
            !start.Face.IsValid() || start.Face.FaceIndex != current.Face.FaceIndex)
            return;

        var route = party.QueryPath(start, target, party._lastComputedPathNavigationType);
        if (!route.Found || route.Path.Size == 0)
            return;

        // Steer straight to the first corner only if it is still ahead and reachable from here.
        var first = route.Path[0];
        var here = current.ToVec2();
        var scene = Campaign.Current.MapSceneWrapper;
        if (!IsFirstCornerAhead(start.ToVec2(), here, first, party.Path[0]) ||
            !scene.IsLineToPointClear(current.Face, here, first, route.Radius))
            return;

        // The radius check has no terrain exclusions. Use the same mesh tolerance as Army.GetRelativePositionForParty.
        var reachable = scene.GetLastPointOnNavigationMeshFromPositionToDestination(current.Face, here, first, route.Excluded);
        if ((reachable - first).LengthSquared > 2.25E-06f)
            return;

        party.Path = route.Path;
        party.NextTargetPosition = new CampaignVec2(first, isOnLand: true);
        party.NextLongTermPathPoint = party.NextTargetPosition;
    }

    internal static bool IsFirstCornerAhead(Vec2 serverStart, Vec2 current, Vec2 serverCorner, Vec2 predictedCorner)
    {
        var toCorner = serverCorner - current;
        return toCorner.DotProduct(serverCorner - serverStart) > 0f &&
            toCorner.DotProduct(predictedCorner - current) > 0f;
    }
}
