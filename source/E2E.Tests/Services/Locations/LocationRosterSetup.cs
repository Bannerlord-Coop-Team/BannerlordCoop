using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.Locations;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;

namespace E2E.Tests.Services.Locations;

/// <summary>Sets up server roster additions for both campaign and mission tests.</summary>
internal static class LocationRosterSetup
{
    /// <summary>Clients need the body property range that network creation omits to build roster entries.</summary>
    internal static string CreateSyncedCharacter(this E2ETestEnvironment environment)
    {
        var characterId = environment.CreateRegisteredObject<CharacterObject>();

        foreach (var client in environment.Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));

                using (new AllowedThread())
                {
                    character.BodyPropertyRange = new MBBodyProperty();
                }
            });
        }

        return characterId;
    }

    /// <summary>Adds through the patched server method so clients receive the broadcast.</summary>
    internal static void AddCharacterToLocation(this E2ETestEnvironment environment, string locationId, string characterId)
    {
        var server = environment.Server;

        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<Location>(locationId, out var location));
            Assert.True(server.ObjectManager.TryGetObject<CharacterObject>(characterId, out var character));

            location.AddCharacter(CreateEntry(character));
        });
    }

    internal static LocationCharacter CreateEntry(CharacterObject character) =>
        LocationCharacterFactory.Create(
            character,
            originParty: null,
            specialItem: null,
            spawnTag: "sp_notable",
            actionSetCode: null,
            behaviorsMethodName: null,
            characterRelation: (int)LocationCharacter.CharacterRelations.Neutral,
            fixedLocation: false,
            useCivilianEquipment: true);

    /// <summary>Builds a client hero character, since synced heroes are not linked to theirs on clients.</summary>
    internal static CharacterObject CreateClientHeroCharacter()
    {
        using (new AllowedThread())
        {
            var heroCharacter = GameObjectCreator.CreateInitializedObject<CharacterObject>();
            // Building the roster entry derives a face seed from the character's StringId.
            heroCharacter.StringId = "client_hero";
            var culture = heroCharacter.Culture;
            culture.DefaultBattleEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
            culture.DefaultStealthEquipmentRoster = GameObjectCreator.CreateInitializedObject<MBEquipmentRoster>();
            culture.DefaultStealthEquipmentRoster.AllEquipments[0]._itemSlots[0].Item =
                GameObjectCreator.CreateInitializedObject<ItemObject>();
            var hero = HeroCreator.CreateSpecialHero(heroCharacter);
            // CreateSpecialHero gives the hero a copy of its template, so link both ways as a campaign hero is.
            hero._characterObject = heroCharacter;
            heroCharacter.HeroObject = hero;
            return heroCharacter;
        }
    }
}
