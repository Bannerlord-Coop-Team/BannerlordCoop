using System;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Towns;

/// <summary>Shared AutoSync target for prosperity changes in patched callers.</summary>
internal static class TownProsperity
{
    // Native callers can inline the setter. AutoSync instruments this field write explicitly.
    public static void SetProsperity(Town town, float value) => town._prosperity = Math.Max(0f, value);
}
