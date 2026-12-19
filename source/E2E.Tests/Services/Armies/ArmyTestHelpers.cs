using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Services.Armies
{
    internal static class ArmyTestHelpers
    {
        /// <summary>Makes the party the instance's <see cref="MobileParty.MainParty"/>. Runs in the
        /// instance's static scope, where <c>Campaign.Current</c> resolves to that instance.</summary>
        internal static void SetMainParty(EnvironmentInstance instance, string partyId)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Campaign.Current.MainParty = party;
                Assert.Same(party, MobileParty.MainParty);
            });
        }

        /// <summary>
        /// Invokes a patched consequence through reflection on a constructor-skipped behavior, so the
        /// Harmony prefix fires as it does live. Every parameter is passed as null.
        /// </summary>
        internal static void InvokeMethod(Type classType, string methodName)
        {
            var method = AccessTools.Method(classType, methodName);
            Assert.NotNull(method);

            var behavior = ObjectHelper.SkipConstructor(classType);
            var args = new object[method.GetParameters().Length];
            method.Invoke(behavior, args);
        }

        /// <summary>Asserts the party is no longer in the army or attached to its leader on this instance.</summary>
        internal static void AssertOutOfArmy(EnvironmentInstance instance, string partyId, string armyId)
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(instance.ObjectManager.TryGetObject<Army>(armyId, out var army));
            Assert.NotNull(army);
            Assert.Null(party.Army);
            Assert.DoesNotContain(party, army._parties);
            Assert.Null(party.AttachedTo);
        }

        internal static (string armyId, string leaderPartyId) SetupArmyWithMember(E2ETestEnvironment env)
        {
            var leaderPartyId = env.CreateRegisteredObject<MobileParty>();
            string? armyId = null;

            env.Server.Call(() =>
            {
                var leader = env.Server.GetRegisteredObject<MobileParty>(leaderPartyId);
                var army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leader, Army.ArmyTypes.Besieger);
                Assert.True(env.Server.ObjectManager.TryGetId(army, out armyId));
            });

            foreach (var instance in env.Clients.Append(env.Server))
            {
                instance.Call(() =>
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
                    Assert.True(instance.ObjectManager.TryGetObject<Army>(armyId, out var army));
                    Assert.Same(leaderParty, army.LeaderParty);
                });
            }

            return (armyId!, leaderPartyId);
        }

        /// <summary>Puts the party in the army, attached to its leader, on the server (sync carries it to clients).</summary>
        internal static void PutPartyInArmy(E2ETestEnvironment env, string partyId, string armyId)
        {
            env.Server.Call(() =>
            {
                Assert.True(env.Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.True(env.Server.ObjectManager.TryGetObject<Army>(armyId, out var army));
                party.Army = army;
                party.AttachedTo = army.LeaderParty;
            });
        }

        internal static void ClearMessages(E2ETestEnvironment env)
        {
            foreach (var instance in env.Clients.Append(env.Server))
            {
                instance.InternalMessages.Clear();
                instance.NetworkSentMessages.Clear();
            }
        }
    }
}
