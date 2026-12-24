using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Actions;

/// <summary>
/// ExecutionCampaignBehavior charges the execution trait penalty only to Hero.MainHero.
/// The server's KillCharacterAction replacement applies it to the executing player instead, once per blood feud.
/// </summary>
public class KillCharacterActionExecutionTests : MapEventTestBase
{
    public KillCharacterActionExecutionTests(ITestOutputHelper output) : base(output)
    {
        AddServerExecutionCampaignBehavior();
    }

    [Theory]
    [InlineData(false)]
    // Executing the clan's last lord runs DestroyClanAction, which unregisters the clan before OnHeroKilled
    [InlineData(true)]
    public void PlayerExecutingTwoLordsOfAClan_GetsTheTraitPenaltyOnlyForTheExecutionThatStartsTheFeud(bool secondExecutionDestroysTheClan)
    {
        var (killerId, _) = CreatePlayerHeroParty("Executioner");
        var victimId = TestEnvironment.CreateRegisteredObject<Hero>();
        var secondVictimId = TestEnvironment.CreateRegisteredObject<Hero>();
        var victimLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();
        var victimClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var killerClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            var killer = Server.GetRegisteredObject<Hero>(killerId);
            var victim = Server.GetRegisteredObject<Hero>(victimId);
            var secondVictim = Server.GetRegisteredObject<Hero>(secondVictimId);
            var victimClan = Server.GetRegisteredObject<Clan>(victimClanId);
            var honorId = RegisterTrait(DefaultTraits.Honor);
            var mercyId = RegisterTrait(DefaultTraits.Mercy);
            var serverStore = new PropertyOwner<PropertyObject>();
            Campaign.Current.PlayerTraitDeveloper = serverStore;

            using (new AllowedThread())
            {
                var killerClan = Server.GetRegisteredObject<Clan>(killerClanId);
                victimClan.InitMembers();
                killerClan.InitMembers();
                victim.Clan = victimClan;
                secondVictim.Clan = victimClan;
                victimClan.SetLeader(secondExecutionDestroysTheClan ? secondVictim : Server.GetRegisteredObject<Hero>(victimLeaderId));
                killer.Clan = killerClan;
                killerClan.SetLeader(killer);
                // An honorable victim makes vanilla charge both honor and mercy.
                victim.SetTraitLevel(DefaultTraits.Honor, 1);
                secondVictim.SetTraitLevel(DefaultTraits.Honor, 1);
            }

            KillCharacterAction.ApplyInternal(victim, killer, KillCharacterAction.KillCharacterActionDetail.Executed, false, true);

            Assert.False(victim.IsAlive);
            var session = Server.Resolve<ICoopSessionProvider>().CoopSession;
            Assert.True(session.PlayerTraitData.PlayerTraitXp.TryGetValue(killerId, out var killerXp));
            killerXp.TryGetValue(honorId, out var honor);
            killerXp.TryGetValue(mercyId, out var mercy);
            Assert.True(honor < 0);
            Assert.True(mercy < 0);
            Assert.Equal(0, serverStore.GetPropertyValue(DefaultTraits.Honor));
            Assert.Equal(0, serverStore.GetPropertyValue(DefaultTraits.Mercy));
            Assert.True(session.BloodFeudPlayerData.PlayerClanBloodFeuds[killerClanId][victimClanId].HasBloodFeud);

            KillCharacterAction.ApplyInternal(secondVictim, killer, KillCharacterAction.KillCharacterActionDetail.Executed, false, true);

            Assert.False(secondVictim.IsAlive);
            Assert.Equal(secondExecutionDestroysTheClan, victimClan.IsEliminated);
            var killerXpAfter = session.PlayerTraitData.PlayerTraitXp[killerId];
            Assert.Equal((honor, mercy), (killerXpAfter[honorId], killerXpAfter[mercyId]));
        }, WithoutObituary);
    }

    // A rebel clan that loses its last town executes its imprisoned heroes, but a player party's prisoner is only removed (Lost), as vanilla does for the main party (#4894).
    [Theory]
    [InlineData(true, KillCharacterAction.KillCharacterActionDetail.Lost)]
    [InlineData(false, KillCharacterAction.KillCharacterActionDetail.Executed)]
    [InlineData(false, KillCharacterAction.KillCharacterActionDetail.None)]
    public void RebelClanWithoutTowns_ExecutesOnlyRebelsHeldByAiParties(bool heldByPlayer, KillCharacterAction.KillCharacterActionDetail expectedDeath)
    {
        var captorPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var rebelId = TestEnvironment.CreateRegisteredObject<Hero>();
        var rebelClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        string captorId = null;
        Server.Call(() =>
        {
            var captorParty = Server.GetRegisteredObject<MobileParty>(captorPartyId);
            Assert.True(Server.ObjectManager.TryGetId(captorParty.LeaderHero, out captorId));
        });
        if (heldByPlayer) RegisterAsPlayerParty("RebelCaptor", captorId, captorPartyId);

        Server.Call(() =>
        {
            var captorParty = Server.GetRegisteredObject<MobileParty>(captorPartyId);
            var rebel = Server.GetRegisteredObject<Hero>(rebelId);
            var rebelClan = Server.GetRegisteredObject<Clan>(rebelClanId);
            // The server's own main party, which no player leads
            Campaign.Current.MainParty = GameObjectCreator.CreateInitializedObject<MobileParty>();

            using (new AllowedThread())
            {
                rebelClan.InitMembers();
                rebelClan.IsRebelClan = true;
                rebelClan.SetLeader(rebel);
            }
            TakePrisonerAction.Apply(captorParty.Party, rebel);

            var previousOptions = ModConfigProvider.ModOptions;
            ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { EnableHeroExecutions = expectedDeath != KillCharacterAction.KillCharacterActionDetail.None });
            try
            {
                new RebellionsCampaignBehavior().DailyTickClan(rebelClan);
            }
            finally
            {
                ModConfigProvider.ModOptions = previousOptions;
            }

            Assert.Equal(expectedDeath == KillCharacterAction.KillCharacterActionDetail.None, rebel.IsAlive);
            Assert.Equal(expectedDeath, rebel.DeathMark);
        }, WithoutObituary);
    }

    // The obituary needs the encyclopedia, which the E2E campaign does not load.
    private IReadOnlyList<MethodBase> WithoutObituary => MapEventDisabledMethods
        .Append(AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)))
        .ToList();

    private string RegisterTrait(TraitObject trait)
    {
        if (Server.ObjectManager.TryGetId(trait, out var existingId)) return existingId;

        var id = "execution_" + trait.StringId;
        var handle = Server.Resolve<TestNetworkRouter>().GetOrCreateFixtureHandle(id);
        Assert.True(Server.ObjectManager.AddExisting(id, trait, handle));
        return id;
    }
}
