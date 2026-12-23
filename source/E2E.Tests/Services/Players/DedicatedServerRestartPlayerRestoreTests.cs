using Coop.Api.Messaging;
using Common.Util;
using Coop.Core.Server.Services.Save;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Registry.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MobileParties.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.SaveSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Players;

/// <summary>Verifies a restart preserves player registrations (#3396) and rejects shared heroes (#2400).</summary>
public class DedicatedServerRestartPlayerRestoreTests : IDisposable
{
    private const string ControllerId = "PlayerOne";
    private const string OtherControllerId = "PlayerTwo";
    private const string UserDirVariable = "BANNERLORD_USER_DIR";

    private readonly ITestOutputHelper output;
    private readonly string saveName = "e2e_ds_restart_" + Guid.NewGuid().ToString("N");
    private readonly string userDir = Path.Combine(Path.GetTempPath(), "coop-e2e-" + Guid.NewGuid().ToString("N"));
    private readonly string? previousUserDir = System.Environment.GetEnvironmentVariable(UserDirVariable);
    private E2ETestEnvironment? liveEnvironment;

    /// <summary>
    /// Points the session json at a throwaway user dir, the way container hosts redirect their save folder.
    /// BANNERLORD_USER_DIR also redirects ModConfig, so a mod-config.json is created in that dir too.
    /// </summary>
    public DedicatedServerRestartPlayerRestoreTests(ITestOutputHelper output)
    {
        this.output = output;
        System.Environment.SetEnvironmentVariable(UserDirVariable, userDir);
    }

    /// <summary>
    /// Shuts down whichever server lifetime is still running and removes the session json it wrote.
    /// </summary>
    public void Dispose()
    {
        try
        {
            liveEnvironment?.Dispose();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(UserDirVariable, previousUserDir);
            DeleteUserDir();
        }
    }

    /// <summary>
    /// Removes the temp user dir without letting a locked file mask an environment disposal failure.
    /// </summary>
    private void DeleteUserDir()
    {
        try
        {
            if (Directory.Exists(userDir))
                Directory.Delete(userDir, recursive: true);
        }
        catch (Exception e)
        {
            output.WriteLine($"Failed to delete temp user dir {userDir}: {e.Message}");
        }
    }

    /// <summary>
    /// Saves a player through the dedicated server's driver, restarts, and checks the returning client keeps its hero.
    /// </summary>
    [Fact]
    public void DedicatedServerRestart_ReturningPlayerResolvesToSavedHero()
    {
        var savedIds = RunFirstServerLifetime();

        var environment = StartServer();
        var server = environment.Server;

        RegisterRecreatedPlayerGraph(server, savedIds);
        RestoreSavedPlayers(server);

        server.Call(() =>
        {
            Assert.True(server.Resolve<IPlayerManager>().TryGetPlayer(ControllerId, out var restored),
                "The restarted server did not restore the saved player registration.");
            Assert.Equal(savedIds.HeroId, restored.HeroId);
            Assert.Equal(savedIds.MobilePartyId, restored.MobilePartyId);
        });

        var client = environment.Clients.First();
        var validated = environment.ConnectReturningClient(client, ControllerId);

        Assert.Equal(savedIds.HeroId, validated.Player.HeroId);
        Assert.True(server.Resolve<IPlayerManager>().TryGetPeer(ControllerId, out var peer));
        Assert.Same(client.NetPeer, peer);
    }

    /// <summary>
    /// Publishes GameLoaded before registration to reproduce server load ordering, then verifies vanilla removes an empty AI army party while the saved captive keeps its party.
    /// </summary>
    [Fact]
    public void DedicatedServerRestart_CaptiveArmyMember_LeavesArmyWithoutLosingItsParty()
    {
        var server = StartServer().Server;
        var (saved, party, aiParty) = CreateParkedCaptiveArmyMember(server);
        SavePlayerRows(server, saved);

        server.Call(() =>
        {
            // GameLoaded loads the session before the registry phase, which is the ordering used by a dedicated server restart.
            server.Resolve<IMessageBroker>().Publish(this, new GameLoaded(saveName, campaignId: null));

            Assert.False(server.Resolve<IPlayerManager>().TryGetPlayer(ControllerId, out _));
            Assert.Contains(party, MobileParty.All);
            Assert.Contains(aiParty, MobileParty.All);
            new DisbandPartyCampaignBehavior().OnGameLoadFinished();

            Assert.Contains(party, MobileParty.All);
            Assert.Null(party.Army);
            // Vanilla removes an empty non-player army member, so this confirms the campaign callback ran.
            Assert.DoesNotContain(aiParty, MobileParty.All);
        });
    }

    /// <summary>Creates a registered captive party whose saved row has a stale party id, plus an empty AI member.</summary>
    private static (Player Saved, MobileParty Party, MobileParty EmptyAiMember) CreateParkedCaptiveArmyMember(
        EnvironmentInstance server)
    {
        Player saved = null;
        MobileParty party = null;
        MobileParty emptyAiMember = null;
        server.Call(() =>
        {
            var kingdom = Kingdom.CreateKingdom("army_kingdom");
            var leader = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var captor = GameObjectCreator.CreateInitializedObject<MobileParty>();
            party = GameObjectCreator.CreateInitializedObject<MobileParty>();
            emptyAiMember = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var hero = party.LordPartyComponent.Owner;
            Assert.True(server.ObjectManager.TryGetId(hero, out var heroId));
            Assert.True(server.ObjectManager.TryGetId(hero.Clan, out var clanId));
            Assert.True(server.ObjectManager.TryGetId(hero.CharacterObject, out var characterObjectId));
            saved = new Player(ControllerId, heroId, "MobileParty_Stale", clanId, characterObjectId);

            using (new AllowedThread())
            {
                party.Army = new Army(kingdom, leader, Army.ArmyTypes.Patrolling);
                party.AttachedTo = leader;
                hero.ChangeState(Hero.CharacterStates.Prisoner);
                hero.PartyBelongedToAsPrisoner = captor.Party;
                hero.PartyBelongedTo = null;
                party.ChangePartyLeader(null);
                party.MemberRoster.Clear();
                party.IsActive = false;
                emptyAiMember.Army = party.Army;
                emptyAiMember.RemovePartyLeader();
                emptyAiMember.MemberRoster.Clear();
            }
        });
        return (saved, party, emptyAiMember);
    }

    /// <summary>
    /// A session json naming one hero under two controllers restores neither, since it can't say which one owns it.
    /// </summary>
    [Fact]
    public void DedicatedServerRestart_HeroClaimedByTwoControllers_RestoresNeither()
    {
        var environment = StartServer();
        var server = environment.Server;
        var claim = new Player(ControllerId, "Hero_Claimed", "Party_Claimed", "Clan_Claimed", "Character_Claimed");
        var secondClaim = new Player(OtherControllerId, claim.HeroId, claim.MobilePartyId, claim.ClanId, claim.CharacterObjectId);
        SavePlayerRows(server, claim, secondClaim);

        RegisterRecreatedPlayerGraph(server, claim);
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<MobileParty>(claim.MobilePartyId, out var party));
            var broker = server.Resolve<IMessageBroker>();
            broker.Publish(this, new GameLoaded(saveName, campaignId: null));
            broker.Publish(this, new AllGameObjectsRegistered());

            var playerManager = server.Resolve<IPlayerManager>();
            Assert.False(playerManager.TryGetPlayer(ControllerId, out _));
            Assert.False(playerManager.TryGetPlayer(OtherControllerId, out _));
        });
    }

    /// <summary>Refused saved rows protect a party only until registration finishes.</summary>
    [Fact]
    public void DedicatedServerRestart_RefusedSavedRow_StopsProtectingItsPartyOnceRegistrationEnds()
    {
        var environment = StartServer();
        var server = environment.Server;
        var claim = new Player(ControllerId, "Hero_Claimed", "Party_Claimed", "Clan_Claimed", "Character_Claimed");
        var secondClaim = new Player(OtherControllerId, claim.HeroId, claim.MobilePartyId, claim.ClanId, claim.CharacterObjectId);
        SavePlayerRows(server, claim, secondClaim);

        RegisterRecreatedPlayerGraph(server, claim);
        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<MobileParty>(claim.MobilePartyId, out var party));
            var broker = server.Resolve<IMessageBroker>();
            broker.Publish(this, new GameLoaded(saveName, campaignId: null));
            Assert.False(DisbandPartyActionPatches.PrefixStartDisband(party));

            broker.Publish(this, new AllGameObjectsRegistered());
            Assert.True(DisbandPartyActionPatches.PrefixStartDisband(party));
        });
    }

    /// <summary>Writes a session json holding only these player rows.</summary>
    private void SavePlayerRows(EnvironmentInstance server, params Player[] players)
    {
        var empty = CoopSession.Empty;
        server.Resolve<ICoopSaveManager>().SaveCoopSession(saveName, new CoopSession(
            saveName,
            players,
            empty.CraftingPlayerData,
            empty.WorkshopPlayerData,
            empty.CaravansPlayerData,
            empty.AlleyPlayerData,
            empty.InteractionsPlayerData,
            empty.TradePlayerData,
            empty.InventoryPlayerData,
            empty.HeroMeetingData,
            empty.AgingPlayerData,
            empty.NavalPlayerData));
    }

    /// <summary>
    /// Registers a player, saves through the dedicated server's driver, checks the sidecar, then shuts down.
    /// </summary>
    private Player RunFirstServerLifetime()
    {
        var environment = StartServer();
        var server = environment.Server;
        var player = CreateRegisteredPlayer(server);

        SaveLikeDedicatedServer(server);

        var saveManager = server.Resolve<ICoopSaveManager>();
        var sessionPath = saveManager.DefaultPath + saveName + saveManager.FileType;
        Assert.True(File.Exists(sessionPath), $"Saving with AsyncFileSaveDriver did not write the co-op session json {sessionPath}");
        Assert.Contains(saveManager.LoadCoopSession(saveName).Players, saved => saved.ControllerId == ControllerId);

        environment.Dispose();
        liveEnvironment = null;
        return player;
    }

    /// <summary>
    /// Builds a fresh server lifetime and tracks it so a failing assertion still tears it down.
    /// </summary>
    private E2ETestEnvironment StartServer()
    {
        liveEnvironment = new E2ETestEnvironment(output, numClients: 1);
        return liveEnvironment;
    }

    /// <summary>
    /// Creates a lord party with its owner hero, clan and character, and registers it as the player's.
    /// </summary>
    private static Player CreateRegisteredPlayer(EnvironmentInstance server)
    {
        Player? player = null;
        server.Call(() =>
        {
            var party = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var hero = party.LordPartyComponent.Owner;

            Assert.True(server.ObjectManager.TryGetId(hero, out var heroId));
            Assert.True(server.ObjectManager.TryGetId(party, out var partyId));
            Assert.True(server.ObjectManager.TryGetId(hero.Clan, out var clanId));
            Assert.True(server.ObjectManager.TryGetId(hero.CharacterObject, out var characterObjectId));

            player = new Player(ControllerId, heroId, partyId, clanId, characterObjectId);
            Assert.True(server.Resolve<IPlayerManager>().AddPlayer(player));
        });

        Assert.NotNull(player);
        return player!;
    }

    /// <summary>
    /// Calls the patched Game.Save with the dedicated server's AsyncFileSaveDriver, skipping native serialization.
    /// </summary>
    private void SaveLikeDedicatedServer(EnvironmentInstance server)
    {
        var disabledMethods = new MethodBase[] { AccessTools.Method(typeof(Game), nameof(Game.SaveAux)) };

        server.Call(() =>
        {
            Game.Current.Save(new MetaData(), saveName, new AsyncFileSaveDriver(), _ => { });
        }, disabledMethods);
    }

    /// <summary>
    /// Stands in for the save load: rebuilds the player graph and binds it to the ids the session json holds.
    /// </summary>
    private static void RegisterRecreatedPlayerGraph(EnvironmentInstance server, Player savedIds)
    {
        server.Call(() =>
        {
            MobileParty party;
            using (new AllowedThread())
            {
                party = GameObjectCreator.CreateInitializedObject<MobileParty>();
                party.LordPartyComponent.Owner.StringId = ObjectManager.Compact(savedIds.HeroId, typeof(Hero));
            }

            var hero = party.LordPartyComponent.Owner;
            Assert.True(server.ObjectManager.AddExisting(savedIds.HeroId, hero));
            Assert.True(server.ObjectManager.AddExisting(savedIds.MobilePartyId, party));
            Assert.True(server.ObjectManager.AddExisting(savedIds.ClanId, hero.Clan));
            Assert.True(server.ObjectManager.AddExisting(savedIds.CharacterObjectId, hero.CharacterObject));
        });
    }

    /// <summary>
    /// Publishes the load-completion messages the load patch and registry manager raise after a save loads.
    /// </summary>
    private void RestoreSavedPlayers(EnvironmentInstance server)
    {
        server.Call(() =>
        {
            var messageBroker = server.Resolve<IMessageBroker>();
            messageBroker.Publish(this, new GameLoaded(saveName, campaignId: null));
            messageBroker.Publish(this, new AllGameObjectsRegistered());
        });
    }
}
