using Common;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;

namespace E2E.Tests.Util;

/// <summary>
/// Stages harness-created kingdoms: fills the lists a constructor-built <see cref="Kingdom"/> leaves null, lists it
/// with the campaign, and puts clans and their fiefs in it, so vanilla kingdom code can run against it.
/// </summary>
internal static class KingdomTestSetup
{
    public static void EnsureKingdomRegistered(IEnumerable<EnvironmentInstance> instances, string kingdomId)
    {
        foreach (var instance in instances)
        {
            EnsureKingdomRegistered(instance, kingdomId);
        }
    }

    public static void EnsureKingdomRegistered(EnvironmentInstance instance, string kingdomId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));

            using (new AllowedThread())
            {
                kingdom._activePolicies ??= new MBList<PolicyObject>();
                kingdom._armies ??= new MBList<Army>();
                kingdom._clans ??= new MBList<Clan>();
                kingdom._unresolvedDecisions ??= new MBList<KingdomDecision>();
                kingdom._factionsAtWarWith ??= new MBList<IFaction>();
                kingdom._alliedKingdoms ??= new MBList<Kingdom>();

                if (!Campaign.Current.CampaignObjectManager.Kingdoms.Contains(kingdom))
                {
                    Campaign.Current.CampaignObjectManager.AddKingdom(kingdom);
                }
            }
        });
    }

    /// <summary>Puts the clan in the kingdom's membership directly, on the calling instance.</summary>
    public static void PlaceClanInKingdom(Clan clan, Kingdom kingdom)
    {
        using (new AllowedThread())
        {
            clan._kingdom = kingdom;
            kingdom._rulingClan ??= clan;
            kingdom._clans ??= new MBList<Clan>();
            if (!kingdom._clans.Contains(clan))
            {
                kingdom._clans.Add(clan);
            }
        }
    }

    /// <summary>Creates a kingdom on every machine holding the given parties' clans. Its culture is set on the server only,
    /// where vanilla's starts read it to pick gear, troops and fiefs.</summary>
    public static (string KingdomId, string CultureId) CreateKingdom(E2ETestEnvironment environment, params string[] partyIds)
    {
        BannerManager.Initialize();
        var instances = environment.Clients.Prepend(environment.Server).ToArray();
        var kingdomId = environment.CreateRegisteredObject<Kingdom>();
        var cultureId = environment.CreateRegisteredObject<CultureObject>();
        EnsureKingdomRegistered(instances, kingdomId);
        foreach (var instance in instances)
        {
            instance.Call(() =>
            {
                foreach (var partyId in partyIds)
                {
                    PlaceClanInKingdom(
                        instance.GetRegisteredObject<MobileParty>(partyId).ActualClan,
                        instance.GetRegisteredObject<Kingdom>(kingdomId));
                }
            });
        }
        environment.Server.Call(() => environment.Server.GetRegisteredObject<Kingdom>(kingdomId).Culture =
            environment.Server.GetRegisteredObject<CultureObject>(cultureId));
        return (kingdomId, cultureId);
    }

    /// <summary>
    /// Puts the parties' clans in one new kingdom and marks the parties active, the two things the game's check for
    /// joining a battle reads. Runs inside Server.Call and lets the live setters replicate. Use <see cref="CreateKingdom"/>
    /// when the test needs the kingdom's id or culture.
    /// </summary>
    public static Kingdom PutInNewKingdomAndActivate(params MobileParty[] parties)
    {
        Assert.True(ModInformation.IsServer);
        var kingdom = Kingdom.CreateKingdom(Guid.NewGuid().ToString());
        foreach (var party in parties)
        {
            party.ActualClan.Kingdom = kingdom;
            party.IsActive = true;
        }
        return kingdom;
    }

    /// <summary>Creates a town or castle of the culture on every machine, owned by the party's clan.</summary>
    public static (string SettlementId, string TownId) CreateFief(E2ETestEnvironment environment, string ownerPartyId, string cultureId,
        bool isCastle = false)
    {
        var settlementId = environment.CreateRegisteredObject<Settlement>();
        var townId = environment.CreateRegisteredObject<Town>();
        foreach (var instance in environment.Clients.Prepend(environment.Server))
        {
            instance.Call(() =>
            {
                using var scope = new AllowedThread();
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                var town = instance.GetRegisteredObject<Town>(townId);
                town._isCastle = isCastle;
                settlement.SetSettlementComponent(town);
                settlement.Culture = instance.GetRegisteredObject<CultureObject>(cultureId);
                town.OwnerClan = instance.GetRegisteredObject<MobileParty>(ownerPartyId).ActualClan;
                town.IsOwnerUnassigned = false;
                (isCastle ? Campaign.Current._castles : Campaign.Current._towns).Add(town);
            });
        }
        return (settlementId, townId);
    }
}
