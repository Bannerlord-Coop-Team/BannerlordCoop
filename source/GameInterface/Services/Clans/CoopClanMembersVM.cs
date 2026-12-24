using Coop.Api.Messaging;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Workshops;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Clans;

public class CoopClanMembersVM : ClanMembersVM
{
    private readonly IClanMemberGrouping grouping;
    private readonly IClanLeaveRules leaveRules;
    private readonly IPlayerDivorceRules divorceRules;
    private readonly IMessageBroker messageBroker;

    [DataSourceProperty]
    public bool CanLeaveClan => leaveRules?.CanLeave(Hero.MainHero) == true;

    [DataSourceProperty]
    public bool CanManagePlayer => Hero.MainHero != null && Hero.MainHero.Clan?.Leader == Hero.MainHero &&
        CurrentSelectedMember?.GetHero() is Hero hero && hero != Hero.MainHero &&
        hero.Clan == Hero.MainHero.Clan && hero.IsPlayerHero();

    // The clan leader divorces through Manage Player, so this is only for the spouse who doesn't lead.
    [DataSourceProperty]
    public bool CanDivorceSpouse => Hero.MainHero?.Clan?.Leader != Hero.MainHero &&
        divorceRules?.CanDivorce(Hero.MainHero, CurrentSelectedMember?.GetHero()) == true;

    [DataSourceProperty]
    public string LeaveClanText => GameTexts.FindText("str_coop_clan_leave").ToString();

    [DataSourceProperty]
    public string ManagePlayerText => GameTexts.FindText("str_coop_clan_manage_player").ToString();

    [DataSourceProperty]
    public string DivorceSpouseText => GameTexts.FindText("str_coop_clan_divorce").ToString();

    [DataSourceProperty]
    public MBBindingList<ClanLordItemVM> Players { get; } = new();

    [DataSourceProperty]
    public MBBindingList<ClanLordItemVM> OtherFamilies { get; } = new();

    [DataSourceProperty]
    public bool HasPlayers => Players.Count > 0;

    [DataSourceProperty]
    public bool HasOtherFamilies => OtherFamilies.Count > 0;

    [DataSourceProperty]
    public string PlayersText => GetGroupText("str_coop_clan_players", Players.Count);

    [DataSourceProperty]
    public string OtherFamiliesText => GetGroupText("str_coop_clan_other_families", OtherFamilies.Count);

    public CoopClanMembersVM(Action onRefresh, Action<Hero> showHeroOnMap, IClanMemberGrouping grouping,
        IClanLeaveRules leaveRules, IPlayerDivorceRules divorceRules, IMessageBroker messageBroker)
        : base(onRefresh, showHeroOnMap)
    {
        this.grouping = grouping;
        this.leaveRules = leaveRules;
        this.divorceRules = divorceRules;
        this.messageBroker = messageBroker;
        SortController._listsToControl.Insert(0, Players);
        SortController._listsToControl.Insert(2, OtherFamilies);
        RegroupMembers();
    }

    public void ExecuteLeaveClan()
    {
        if (!CanLeaveClan) return;

        if (leaveRules.AreExpectingChild(Hero.MainHero, Hero.MainHero.Clan.Leader))
        {
            InformationManager.ShowInquiry(new InquiryData(LeaveClanText,
                GameTexts.FindText("str_coop_clan_leave_expecting_child").ToString(),
                true, false, GameTexts.FindText("str_ok").ToString(), null, null, null));
            return;
        }

        messageBroker.Publish(this, new ClanMemberLeaveRequested(Hero.MainHero, Hero.MainHero));
    }

    public void ExecuteManagePlayer()
    {
        if (!CanManagePlayer) return;
        var actor = Hero.MainHero;
        var member = CurrentSelectedMember.GetHero();
        bool expectingChild = leaveRules.AreExpectingChild(member, actor);
        bool canRemove = leaveRules.CanRemove(actor, member) && !expectingChild;
        var removeHint = expectingChild ? "str_coop_clan_leave_expecting_child"
            : canRemove ? "str_coop_clan_remove_player_description" : "str_coop_clan_member_cannot_leave";
        var options = new List<InquiryElement>
        {
            new InquiryElement(PlayerAction.Remove, GameTexts.FindText("str_coop_clan_remove_player").ToString(), null,
                canRemove, GameTexts.FindText(removeHint).ToString())
        };
        if (divorceRules.CanDivorce(actor, member))
            options.Add(new InquiryElement(PlayerAction.Divorce, GameTexts.FindText("str_coop_clan_divorce").ToString(), null,
                true, GameTexts.FindText("str_coop_clan_divorce_description").SetTextVariable("HERO", member.Name).ToString()));

        if (ContainerProvider.TryResolve<IWorkshopStewardship>(out var stewardship))
        {
            bool hasRole = stewardship.HasRole(member);
            options.Add(new InquiryElement(hasRole ? PlayerAction.RevokeSteward : PlayerAction.GrantSteward,
                GameTexts.FindText(hasRole ? "str_coop_workshop_steward_revoke" : "str_coop_workshop_steward_grant").ToString(),
                null, true,
                GameTexts.FindText(hasRole ? "str_coop_workshop_steward_revoke_hint" : "str_coop_workshop_steward_grant_hint").ToString()));
            if (hasRole && actor.OwnedWorkshops.Count > 0)
                options.Add(new InquiryElement(PlayerAction.ManageWorkshops,
                    GameTexts.FindText("str_coop_workshop_steward_assign").ToString(), null, true,
                    GameTexts.FindText("str_coop_workshop_steward_assign_hint").ToString()));
        }

        MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
            GameTexts.FindText("str_coop_clan_manage_player_title").SetTextVariable("HERO", member.Name).ToString(),
            GameTexts.FindText("str_coop_clan_manage_player_description").ToString(),
            options, true, 1, 1, GameTexts.FindText("str_coop_clan_manage_player_confirm").ToString(),
            GameTexts.FindText("str_cancel").ToString(),
            selected =>
            {
                switch (selected.FirstOrDefault()?.Identifier)
                {
                    case PlayerAction.Divorce:
                        if (divorceRules.CanDivorce(actor, member))
                            messageBroker.Publish(this, new PlayerDivorceRequested(actor, member));
                        break;
                    case PlayerAction.Remove:
                        if (leaveRules.CanRemove(actor, member) && !leaveRules.AreExpectingChild(member, actor))
                            messageBroker.Publish(this, new ClanMemberLeaveRequested(actor, member));
                        break;
                    case PlayerAction.GrantSteward:
                        stewardship.RequestRole(member, grant: true);
                        break;
                    case PlayerAction.RevokeSteward:
                        stewardship.RequestRole(member, grant: false);
                        break;
                    case PlayerAction.ManageWorkshops:
                        ShowWorkshopAssignments(actor, member, stewardship);
                        break;
                }
            }, null));
    }

    private static void ShowWorkshopAssignments(Hero leader, Hero member, IWorkshopStewardship stewardship)
    {
        if (leader.Clan?.Leader != leader || member.Clan != leader.Clan || !stewardship.HasRole(member)) return;

        var options = new List<InquiryElement>();
        foreach (var workshop in leader.OwnedWorkshops)
        {
            if (workshop.Owner != leader) continue;
            bool assigned = stewardship.IsAssigned(member, workshop);
            var label = assigned
                ? GameTexts.FindText("str_coop_workshop_steward_assigned_workshop")
                    .SetTextVariable("WORKSHOP", workshop.Name).SetTextVariable("TOWN", workshop.Settlement.Name).ToString()
                : $"{workshop.Name} ({workshop.Settlement.Name})";
            options.Add(new InquiryElement((workshop, !assigned), label, null, true, string.Empty));
        }

        if (options.Count == 0) return;
        MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
            GameTexts.FindText("str_coop_workshop_steward_assign").ToString(),
            GameTexts.FindText("str_coop_workshop_steward_assign_hint").ToString(),
            options, true, 1, 1, GameTexts.FindText("str_coop_clan_manage_player_confirm").ToString(),
            GameTexts.FindText("str_cancel").ToString(),
            selected =>
            {
                if (selected.FirstOrDefault()?.Identifier is ValueTuple<Workshop, bool> selection)
                    stewardship.RequestAssignment(member, selection.Item1, selection.Item2);
            }, null));
    }

    public void ExecuteDivorceSpouse()
    {
        if (!CanDivorceSpouse) return;
        var actor = Hero.MainHero;
        var spouse = CurrentSelectedMember.GetHero();
        InformationManager.ShowInquiry(new InquiryData(
            GameTexts.FindText("str_coop_divorce_confirm_title").SetTextVariable("SPOUSE", spouse.Name).ToString(),
            GameTexts.FindText("str_coop_clan_divorce_confirm_description")
                .SetTextVariable("CLAN_NAME", actor.Clan?.Name)
                .SetTextVariable("SPOUSE", spouse.Name).ToString(),
            true, true, GameTexts.FindText("str_coop_divorce_confirm").ToString(),
            GameTexts.FindText("str_cancel").ToString(),
            () =>
            {
                if (divorceRules.CanDivorce(actor, spouse))
                    messageBroker.Publish(this, new PlayerDivorceRequested(actor, spouse));
            }, null));
    }

    public void RefreshPlayerActions()
    {
        OnPropertyChanged(nameof(CanLeaveClan));
        OnPropertyChanged(nameof(CanManagePlayer));
        OnPropertyChanged(nameof(CanDivorceSpouse));
        OnPropertyChanged(nameof(LeaveClanText));
        OnPropertyChanged(nameof(ManagePlayerText));
    }

    public void RegroupMembers()
    {
        // Vanilla also refreshes from its constructor, before the grouping service is assigned.
        if (grouping == null) return;

        Players.Clear();
        OtherFamilies.Clear();
        var viewer = Hero.MainHero;
        if (Family.Count(member => grouping.GetGroup(member.GetHero(), viewer) == ClanMemberGroup.Players) <= 1)
        {
            RefreshGroupProperties();
            return;
        }

        foreach (var member in Family.ToArray())
        {
            var group = grouping.GetGroup(member.GetHero(), viewer);
            if (group == ClanMemberGroup.Family) continue;

            Family.Remove(member);
            if (group == ClanMemberGroup.Players)
            {
                if (member.GetHero() == viewer)
                    Players.Insert(0, member);
                else
                    Players.Add(member);
            }
            else
                OtherFamilies.Add(member);
        }

        RefreshGroupProperties();
    }

    public bool SelectAdditionalMember(Hero hero)
    {
        var member = Players.Concat(OtherFamilies).FirstOrDefault(item => item.GetHero() == hero);
        if (member == null) return false;

        OnMemberSelection(member);
        return true;
    }

    public override void RefreshValues()
    {
        base.RefreshValues();
        if (grouping == null) return;
        Players.ApplyActionOnAllItems(member => member.RefreshValues());
        OtherFamilies.ApplyActionOnAllItems(member => member.RefreshValues());
        RefreshGroupProperties();
    }

    public override void OnFinalize()
    {
        base.OnFinalize();
        Players.ApplyActionOnAllItems(member => member.OnFinalize());
        OtherFamilies.ApplyActionOnAllItems(member => member.OnFinalize());
    }

    private void RefreshGroupProperties()
    {
        RefreshPlayerActions();
        FamilyText = GetGroupText("str_family_group", Family.Count);
        OnPropertyChanged(nameof(PlayersText));
        OnPropertyChanged(nameof(OtherFamiliesText));
        OnPropertyChanged(nameof(HasPlayers));
        OnPropertyChanged(nameof(HasOtherFamilies));
    }

    private string GetGroupText(string groupTextId, int count)
    {
        return GameTexts.FindText("str_RANK_with_NUM_between_parenthesis")
            .SetTextVariable("RANK", GameTexts.FindText(groupTextId))
            .SetTextVariable("NUMBER", count).ToString();
    }

    private enum PlayerAction
    {
        Remove,
        Divorce,
        GrantSteward,
        RevokeSteward,
        ManageWorkshops
    }
}
