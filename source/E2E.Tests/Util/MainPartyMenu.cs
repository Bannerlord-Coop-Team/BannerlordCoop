using Common.Util;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace E2E.Tests.Util;

/// <summary>Opens a main party menu for tests of the client menu refreshes.</summary>
internal static class MainPartyMenu
{
    /// <summary>Call inside an instance's Call. Makes the party the main party and opens a menu bound to the handler.</summary>
    internal static void Open(MobileParty party, IMenuContextHandler handler)
    {
        Campaign.Current.MainParty = party;

        var states = Game.Current.GameStateManager;
        var map = states.CreateState<MapState>();
        states._gameStates.Add(map);
        map._menuContext = Game.Current.ObjectManager.CreateObject<MenuContext>();
        map._menuContext.GameMenu = ObjectHelper.SkipConstructor<GameMenu>();
        map._menuContext.Handler = handler;
    }
}
