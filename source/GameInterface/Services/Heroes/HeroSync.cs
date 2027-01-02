using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;

namespace GameInterface.Services.Heroes
{
    internal class HeroSync : IAutoSync
    {
        private IEnumerable<MethodInfo> ExternalMethods => new MethodInfo[]
        {
            AccessTools.Method(typeof(HeroDeveloper), nameof(HeroDeveloper.CheckLevel)),
            AccessTools.Method(typeof(HeroDeveloper), nameof(HeroDeveloper.ClearHeroLevel)),
            AccessTools.Method(typeof(MakePregnantAction), nameof(MakePregnantAction.ApplyInternal)),
            AccessTools.Method(typeof(PregnancyCampaignBehavior), nameof(PregnancyCampaignBehavior.CheckOffspringsToDeliver)),
            AccessTools.Method(typeof(HeroCreator), nameof(HeroCreator.CreateRelativeNotableHero)),
            AccessTools.Method(typeof(HeroCreator), nameof(HeroCreator.InitializeHeroFromSettings))
        };

        public HeroSync(AutoSyncRegistry autoSyncBuilder)
        {
            foreach (var method in ExternalMethods)
            {
                autoSyncBuilder.AddTargetMethod(typeof(Hero), method);
            }
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.StaticBodyProperties)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Weight)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Build)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.PassedTimeAtHomeSettlement)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.EncyclopediaText)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.IsFemale)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero._battleEquipment)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero._civilianEquipment)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero._stealthEquipment)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.CaptivityStartTime)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.PreferredUpgradeFormation)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.HeroState)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.IsMinorFactionHero)));
            // Party commands, set from the clan screen through UpdatePartyConfigurationOnSelection.
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.CanJoinArmy)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.CanRaid)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.CanDonateTroopsToGarrison)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.CanHaveFleet)));
            //autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Issue)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.CompanionOf)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Occupation)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.DeathMark)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.DeathMarkKillerHero)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.LastKnownClosestSettlement)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.HitPoints)));
            //autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.DeathDay))); // Set method doesn't seem to be used
            //autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.LastExaminedLogEntryID))); // Unique per player, the lord comment bookmark written from a dialogue condition
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Clan)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.SupporterOf)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.GovernorOf)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.PartyBelongedTo)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.PartyBelongedToAsPrisoner)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.StayingInSettlement)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.IsKnownToPlayer)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.BornSettlement)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Gold)), coalesce: true);
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.RandomValue)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.BannerItem)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Father)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Mother)));
            autoSyncBuilder.AddProperty(AccessTools.Property(typeof(Hero), nameof(Hero.Spouse)));
            // MBObjectBase.IsReady is process-local object-registration readiness, not campaign state.

            // TODO add all fields
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero.Culture)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero.HiddenInEncyclopedia)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._power)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._powerModifier)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._heroDeveloper)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._heroTraits)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._heroPerks)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._heroSkills)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._characterAttributes)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._deathDay))); // Despite having a property, directly set by SetDeathDay() method
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._defaultAge)));
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero._birthDay)));

            // _heroState is NOT registered here: native state transitions (KillCharacterAction.MakeDead,
            // captivity, ...) go through Hero.ChangeState, whose direct field store is already intercepted
            // and replicated by HeroFieldPatches.HeroStateTranspiler; registering the field here would be
            // inert (that transpiler consumes the store before this one sees it).
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hero), nameof(Hero.Level)));
        }
    }
}
