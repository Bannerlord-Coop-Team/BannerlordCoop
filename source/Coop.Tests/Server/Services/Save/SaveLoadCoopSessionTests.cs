using Autofac;
using Common.Logging;
using Coop.Core.Server.Services.Save;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Services.Alleys;
using GameInterface.Services.Caravans;
using GameInterface.Services.Heroes;
using GameInterface.Services.Heroes.Data;
using GameInterface.Services.Incidents;
using GameInterface.Services.Inventory;
using GameInterface.Services.NavalDLC;
using System.Collections.Generic;
using GameInterface.Services.Inventory.TradeSkills;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MobileParties;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Smithing;
using GameInterface.Services.Workshops;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Server.Services.Save
{
    public class SaveLoadCoopSessionTests
    {
        private const string SAVE_PATH = "./";

        private readonly ITestOutputHelper output;
        private readonly ServerTestComponent serverComponent;
        private readonly IContainer container;

        public SaveLoadCoopSessionTests(ITestOutputHelper output)
        {
            this.output = output;

            serverComponent = new ServerTestComponent(output);

            container = serverComponent.Container; ;
        }

        [Fact]
        public void SaveSession()
        {
            // Setup
            var saveManager = container.Resolve<ICoopSaveManager>();

            var players = new Player[]
            {
                new Player("MyPlayer1", "MyHero1","MyParty1", "MyClan1", "MyCharacter1"),
                new Player("MyPlayer2", "MyHero2","MyParty2", "MyClan2", "MyCharacter2"),
            };

            var interactionsPlayerData = new InteractionsPlayerData(new(), new(), new(), new(), new(), new(), new(), new(), new(), new(), new(), new(), new());
            interactionsPlayerData.PlayerAlreadySneakedSettlements[players[0].HeroId] = new() { "settlement1Id", "settlement2Id" };
            interactionsPlayerData.PlayerAlreadySneakedSettlements[players[1].HeroId] = new() { "settlement2Id", "settlement3Id" };
            interactionsPlayerData.PlayerOrderedDrinkThisDayInSettlement[players[0].HeroId] = "settlement1Id";
            interactionsPlayerData.PlayerOrderedDrinkThisDayInSettlement[players[1].HeroId] = "settlement2Id";
            interactionsPlayerData.PlayerHasBoughtTunToParty[players[0].HeroId] = true;
            interactionsPlayerData.PlayerHasBoughtTunToParty[players[1].HeroId] = false;
            interactionsPlayerData.PlayerHasMetRansomBroker[players[0].HeroId] = false;
            interactionsPlayerData.PlayerHasMetRansomBroker[players[1].HeroId] = true;
            interactionsPlayerData.PlayerHasMetHermit[players[0].HeroId] = true;
            interactionsPlayerData.PlayerHasMetHermit[players[1].HeroId] = false;

            var tradePlayerData = new TradePlayerData(new(), new(), new(), new(), new());
            tradePlayerData.PlayerSettlementBribePaid[players[0].HeroId] = new() { ["settlement1Id"] = 0, ["settlement2Id"] = 1000 };
            tradePlayerData.PlayerSettlementBribePaid[players[1].HeroId] = new() { ["settlement2Id"] = 3200, ["settlement3Id"] = 123 };

            ICoopSession sessionData = new CoopSession(
                "SaveManagerTest",
                players,
                new CraftingPlayerData(new(), new(), new()),
                new WorkshopPlayerData(new()),
                new CaravansPlayerData(new(), new()),
                new AlleyPlayerData(new()),
                interactionsPlayerData,
                tradePlayerData,
                new InventoryPlayerData(new(), new()),
                new HeroMeetingData(new()),
                new AgingPlayerData(new()),
                new NavalPlayerData(new(), new(), new(), new()));

            string saveFile = sessionData.UniqueGameId;

            string savePath = saveManager.DefaultPath + saveFile;

            if (File.Exists(savePath + ".json"))
            {
                // Ensure file does not exist before testing
                File.Delete(savePath + ".json");
            }

            Assert.False(File.Exists(savePath));

            // Execution
            saveManager.SaveCoopSession(saveFile, sessionData);

            // Verification
            Assert.True(File.Exists(savePath + saveManager.FileType));
        }

        [Fact]
        public void SaveLoadSession()
        {
            // Setup
            var saveManager = container.Resolve<ICoopSaveManager>();

            var players = new Player[]
            {
                new Player("MyPlayer1", "MyHero1","MyParty1", "MyClan1", "MyCharacter1"),
                new Player("MyPlayer2", "MyHero2","MyParty2", "MyClan2", "MyCharacter2"),
            };

            var interactionsPlayerData = new InteractionsPlayerData(new(), new(), new(), new(), new(), new(), new(), new(), new(), new(), new(), new(), new());
            interactionsPlayerData.PlayerAlreadySneakedSettlements[players[0].HeroId] = new() { "settlement1Id", "settlement2Id" };
            interactionsPlayerData.PlayerAlreadySneakedSettlements[players[1].HeroId] = new() { "settlement2Id", "settlement3Id" };
            interactionsPlayerData.PlayerOrderedDrinkThisDayInSettlement[players[0].HeroId] = "settlement1Id";
            interactionsPlayerData.PlayerOrderedDrinkThisDayInSettlement[players[1].HeroId] = "settlement2Id";
            interactionsPlayerData.PlayerHasBoughtTunToParty[players[0].HeroId] = true;
            interactionsPlayerData.PlayerHasBoughtTunToParty[players[1].HeroId] = false;
            interactionsPlayerData.PlayerHasMetRansomBroker[players[0].HeroId] = false;
            interactionsPlayerData.PlayerHasMetRansomBroker[players[1].HeroId] = true;
            interactionsPlayerData.PlayerHasMetHermit[players[0].HeroId] = true;
            interactionsPlayerData.PlayerHasMetHermit[players[1].HeroId] = false;

            var tradePlayerData = new TradePlayerData(new(), new(), new(), new(), new());
            tradePlayerData.PlayerSettlementBribePaid[players[0].HeroId] = new() { ["settlement1Id"] = 0, ["settlement2Id"] = 1000 };
            tradePlayerData.PlayerSettlementBribePaid[players[1].HeroId] = new() { ["settlement2Id"] = 3200, ["settlement3Id"] = 123 };

            var meetingTimes = new Dictionary<string, Dictionary<string, long>>
            {
                ["MyHero1"] = new Dictionary<string, long>
                {
                    ["lord_6_1"] = 1351,
                },
            };

            var navalPlayerData = new NavalPlayerData(new(), new(), new(), new());
            navalPlayerData.PlayerUnlockedFigureHeads["MyHero1"] = new() { "figurehead_1", "figurehead_2" };
            navalPlayerData.PlayerLastFigureheadLootTimes["MyHero1"] = 2702;
            navalPlayerData.MooredShipOwnerClans["town_ES1"] = new() { "player_clan_1", string.Empty, "player_clan_2" };
            navalPlayerData.PlayerFerryDepartures["MyHero1"] = "village_ES1_1";

            // A pending marriage offer, and a finished one that still has its cooldown
            var agingPlayerData = new AgingPlayerData(new());
            agingPlayerData.PlayerMarriageOffers[players[0].HeroId] = new MarriageOfferData("lord_1_1", "lord_2_1", 4200);
            agingPlayerData.PlayerMarriageOffers[players[1].HeroId] = new MarriageOfferData(null, null, 3100);

            ICoopSession sessionData = new CoopSession(
                "SaveManagerTest",
                players,
                new CraftingPlayerData(new(), new(), new()),
                new WorkshopPlayerData(new()),
                new CaravansPlayerData(new(), new()),
                new AlleyPlayerData(new()),
                interactionsPlayerData,
                tradePlayerData,
                new InventoryPlayerData(new(), new()),
                new HeroMeetingData(meetingTimes),
                agingPlayerData,
                navalPlayerData,
                campaignId: "Campaign_RoundTrip");

            string saveFile = SAVE_PATH + sessionData.UniqueGameId;

            // Execution
            saveManager.SaveCoopSession(saveFile, sessionData);

            ICoopSession savedSession = saveManager.LoadCoopSession(saveFile);

            // Verification
            // CoopSession/Player are plain data classes without value equality, so the round-tripped
            // session is compared field-by-field rather than via whole-object Assert.Equal.
            Assert.NotNull(savedSession);
            Assert.Equal(sessionData.UniqueGameId, savedSession.UniqueGameId);
            Assert.Equal("Campaign_RoundTrip", savedSession.CampaignId);
            Assert.Equal(sessionData.Players.Length, savedSession.Players.Length);
            for (int i = 0; i < sessionData.Players.Length; i++)
            {
                Assert.Equal(sessionData.Players[i].ControllerId, savedSession.Players[i].ControllerId);
                Assert.Equal(sessionData.Players[i].HeroId, savedSession.Players[i].HeroId);
                Assert.Equal(sessionData.Players[i].MobilePartyId, savedSession.Players[i].MobilePartyId);
                Assert.Equal(sessionData.Players[i].ClanId, savedSession.Players[i].ClanId);

                var playerHeroId = sessionData.Players[i].HeroId;

                Assert.Equal(sessionData.InteractionsPlayerData.PlayerAlreadySneakedSettlements[playerHeroId], savedSession.InteractionsPlayerData.PlayerAlreadySneakedSettlements[playerHeroId]);
                Assert.Equal(sessionData.InteractionsPlayerData.PlayerOrderedDrinkThisDayInSettlement[playerHeroId], savedSession.InteractionsPlayerData.PlayerOrderedDrinkThisDayInSettlement[playerHeroId]);
                Assert.Equal(sessionData.InteractionsPlayerData.PlayerHasBoughtTunToParty[playerHeroId], savedSession.InteractionsPlayerData.PlayerHasBoughtTunToParty[playerHeroId]);
                Assert.Equal(sessionData.InteractionsPlayerData.PlayerHasMetRansomBroker[playerHeroId], savedSession.InteractionsPlayerData.PlayerHasMetRansomBroker[playerHeroId]);
                Assert.Equal(sessionData.InteractionsPlayerData.PlayerHasMetHermit[playerHeroId], savedSession.InteractionsPlayerData.PlayerHasMetHermit[playerHeroId]);

                Assert.Equal(sessionData.TradePlayerData.PlayerSettlementBribePaid[playerHeroId], savedSession.TradePlayerData.PlayerSettlementBribePaid[playerHeroId]);

                var marriageOffer = sessionData.AgingPlayerData.PlayerMarriageOffers[playerHeroId];
                var savedMarriageOffer = savedSession.AgingPlayerData.PlayerMarriageOffers[playerHeroId];
                Assert.Equal(marriageOffer.CurrentOfferedPlayerClanHeroId, savedMarriageOffer.CurrentOfferedPlayerClanHeroId);
                Assert.Equal(marriageOffer.CurrentOfferedOtherClanHeroId, savedMarriageOffer.CurrentOfferedOtherClanHeroId);
                Assert.Equal(marriageOffer.LastMarriageOfferTimeNumTicks, savedMarriageOffer.LastMarriageOfferTimeNumTicks);
            }
            Assert.Equal(1351, savedSession.HeroMeetingData.PlayerLastMeetingTimes["MyHero1"]["lord_6_1"]);
            Assert.Equal(new[] { "figurehead_1", "figurehead_2" }, savedSession.NavalPlayerData.PlayerUnlockedFigureHeads["MyHero1"]);
            Assert.Equal(2702, savedSession.NavalPlayerData.PlayerLastFigureheadLootTimes["MyHero1"]);
            Assert.Equal(new[] { "player_clan_1", string.Empty, "player_clan_2" }, savedSession.NavalPlayerData.MooredShipOwnerClans["town_ES1"]);
            Assert.Equal("village_ES1_1", savedSession.NavalPlayerData.PlayerFerryDepartures["MyHero1"]);
        }

        // A fleet stranded with no anchor caches NaN positions, which JSON has no number for
        [Fact]
        public void SaveLoadSession_KeepsNavalSentTroopsAndCachedFleets()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            var session = NewSession(NewSaveName(), new Player("MyPlayer1", "MyHero1", "MyParty1", "MyClan1", "MyCharacter1"));
            var navalPlayerData = session.NavalPlayerData;
            navalPlayerData.PlayerSentTroops["MyHero1"] = new()
            {
                new SentTroopsData(new() { new SentTroopData("imperial_recruit", 12, 3, 450) }, 99999L, "Sea Wolf", "Garrison Run"),
            };
            var cachedShip = new CachedShipData(
                "ship_hull_1",
                "Sea Wolf",
                40f,
                30f,
                "figurehead_1",
                "sail_pattern_1",
                7,
                new() { ["slot1"] = "piece_1" },
                new() { "piece_1", "piece_2" });
            navalPlayerData.PlayerCachedFleets["MyHero1"] = new PlayerCachedFleetData(new() { cachedShip }, float.NaN, float.NaN, false, 31f, 41f, true);

            string saveFile = SAVE_PATH + session.UniqueGameId;
            try
            {
                saveManager.SaveCoopSession(saveFile, session);
                var savedNavalData = saveManager.LoadCoopSession(saveFile).NavalPlayerData;

                var sentTroops = Assert.Single(savedNavalData.PlayerSentTroops["MyHero1"]);
                Assert.Equal(99999L, sentTroops.ReturnTimeTicks);
                Assert.Equal("Sea Wolf", sentTroops.ShipName);
                Assert.Equal("Garrison Run", sentTroops.PartyName);
                var troop = Assert.Single(sentTroops.Troops);
                Assert.Equal(("imperial_recruit", 12, 3, 450), (troop.CharacterId, troop.Number, troop.WoundedNumber, troop.Xp));

                var fleet = savedNavalData.PlayerCachedFleets["MyHero1"];
                Assert.True(float.IsNaN(fleet.AnchorX));
                Assert.True(float.IsNaN(fleet.AnchorY));
                Assert.Equal((31f, 41f, true), (fleet.DisembarkX, fleet.DisembarkY, fleet.DisembarkIsOnLand));
                var ship = Assert.Single(fleet.Ships);
                Assert.Equal(("ship_hull_1", "Sea Wolf", 40f, 30f), (ship.HullId, ship.Name, ship.HitPoints, ship.SailHitPoints));
                Assert.Equal(("figurehead_1", "sail_pattern_1", 7), (ship.FigureheadId, ship.CustomSailPatternId, ship.RandomValue));
                Assert.Equal("piece_1", ship.SlotPieceIds["slot1"]);
                Assert.Equal(new[] { "piece_1", "piece_2" }, ship.UnlockedPieceIds);
            }
            finally
            {
                File.Delete(saveFile + saveManager.FileType);
            }
        }

        [Fact]
        public void SaveLoadSession_PreservesIncidentsPlayerData()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            var empty = CoopSession.Empty;

            var incidentsPlayerData = new IncidentsPlayerData(new(), new(), new(), new(), new());
            incidentsPlayerData.PlayerIncidentsOnCooldown["MyHero1"] = new() { ["Incident_incident_arrow_proofing"] = 1351L };
            incidentsPlayerData.PlayerLastGlobalIncidentCooldown["MyHero1"] = 2462L;
            incidentsPlayerData.PlayerActiveIncidentSeed["MyHero1"] = 9_876_543_210_123L;
            incidentsPlayerData.PlayerCanInvokeSettlementEvent["MyHero1"] = true;
            incidentsPlayerData.PlayerPendingIncident["MyHero1"] = "Incident_incident_trade_proposal";

            ICoopSession sessionData = new CoopSession(
                NewSaveName(),
                new[] { new Player("MyPlayer1", "MyHero1", "MyParty1", "MyClan1", "MyCharacter1") },
                empty.CraftingPlayerData,
                empty.WorkshopPlayerData,
                empty.CaravansPlayerData,
                empty.AlleyPlayerData,
                empty.InteractionsPlayerData,
                empty.TradePlayerData,
                empty.InventoryPlayerData,
                empty.HeroMeetingData,
                empty.AgingPlayerData,
                empty.NavalPlayerData,
                incidentsPlayerData: incidentsPlayerData);

            string saveFile = SAVE_PATH + sessionData.UniqueGameId;
            saveManager.SaveCoopSession(saveFile, sessionData);

            var loaded = saveManager.LoadCoopSession(saveFile).IncidentsPlayerData;

            Assert.Equal(1351L, loaded.PlayerIncidentsOnCooldown["MyHero1"]["Incident_incident_arrow_proofing"]);
            Assert.Equal(2462L, loaded.PlayerLastGlobalIncidentCooldown["MyHero1"]);
            Assert.Equal(9_876_543_210_123L, loaded.PlayerActiveIncidentSeed["MyHero1"]);
            Assert.True(loaded.PlayerCanInvokeSettlementEvent["MyHero1"]);
            Assert.Equal("Incident_incident_trade_proposal", loaded.PlayerPendingIncident["MyHero1"]);
        }

        [Fact]
        public void LoadSession_WithoutIncidentsPlayerData_DefaultsToEmpty()
        {
            // Saves made before incidents were synced have no IncidentsPlayerData
            var saveManager = container.Resolve<ICoopSaveManager>();
            ICoopSession sessionData = NewSession(NewSaveName());

            string saveFile = SAVE_PATH + sessionData.UniqueGameId;
            saveManager.SaveCoopSession(saveFile, sessionData);

            var loaded = saveManager.LoadCoopSession(saveFile);

            Assert.NotNull(loaded.IncidentsPlayerData);
            Assert.Empty(loaded.IncidentsPlayerData.PlayerPendingIncident);
        }

        [Fact]
        public void LoadSession_OfAnOlderOrNewerVersion_StillLoads()
        {
            // An older version writes no PracticeBattleData, and a newer one can write a member this version doesn't know.
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                saveManager.SaveCoopSession(saveName, NewSession(saveName));
                string path = saveManager.DefaultPath + saveName + saveManager.FileType;
                var file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                Assert.True(file.Remove("PracticeBattleData"));
                file["MemberOfANewerVersion"] = new JsonObject { ["Party_1"] = 5 };
                File.WriteAllText(path, file.ToJsonString());

                var loaded = saveManager.LoadCoopSession(saveName);

                Assert.Equal(saveName, loaded.UniqueGameId);
                Assert.Empty(loaded.PracticeBattleData.PartyHealth);
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        // Written into a file as half a character, which is valid JSON but throws when it is read.
        private const string BrokenEscape = "BROKENESCAPE";

        [Fact]
        public void LoadSession_WithDamagedPracticeHealth_KeepsThePlayersAndTheGoodRows()
        {
            string saveName = NewSaveName();
            var session = NewSession(saveName, new Player("MyPlayer1", "MyHero1", "MyParty1", "MyClan1", "MyCharacter1"));
            session.PracticeBattleData.PartyHealth["Party_1"] = new PartyHealthData("Battle_1", 123, new() { ["Hero_1"] = 80 }, new() { ["Troop_1"] = 2 });
            session.PracticeBattleData.PartyHealth[saveName + "_notime"] = new PartyHealthData("Battle_1", 123, new(), new());
            session.PracticeBattleData.PartyHealth[saveName + "_nobattle"] = new PartyHealthData("Battle_1", 123, new(), new());
            session.PracticeBattleData.PartyHealth[saveName + "_brokenbattle"] = new PartyHealthData(BrokenEscape, 123, new(), new());
            session.PracticeBattleData.PartyHealth[BrokenEscape + saveName + "_brokenparty"] = new PartyHealthData("Battle_1", 123, new(), new());

            var (loaded, logs) = LoadDamagedSession(saveName, session, file =>
            {
                var records = file["PracticeBattleData"]!["PartyHealth"]!;
                records["Party_1"] = BetweenBrokenNames(records["Party_1"]!);
                records["Party_1"]!["HeroHitPoints"]![saveName + "_null"] = null;
                records["Party_1"]!["HeroHitPoints"]![BrokenEscape + saveName + "_brokenhero"] = 1;
                records["Party_1"]!["WoundedTroops"]![saveName + "_text"] = "three";
                records["Party_1"]!["WoundedTroops"]![saveName + "_negative"] = -1;
                records["Party_1"]!["WoundedTroops"]![BrokenEscape + saveName + "_brokentroop"] = 1;
                records[saveName + "_empty"] = null;
                records[saveName + "_notime"]!["RecordedAtTicks"] = null;
                records[saveName + "_nobattle"]!["BattleId"] = null;
            });

            Assert.Equal("MyPlayer1", Assert.Single(loaded!.Players).ControllerId);
            var (partyId, health) = Assert.Single(loaded.PracticeBattleData.PartyHealth);
            Assert.Equal("Party_1", partyId);
            Assert.Equal("Battle_1", health.BattleId);
            Assert.Equal(123, health.RecordedAtTicks);
            Assert.Equal(new Dictionary<string, int> { ["Hero_1"] = 80 }, health.HeroHitPoints);
            Assert.Equal(new Dictionary<string, int> { ["Troop_1"] = 2 }, health.WoundedTroops);
            foreach (var damaged in new[] { "_null", "_text", "_negative", "_empty", "_notime", "_nobattle",
                "_brokenbattle", "_brokenparty", "_brokenhero", "_brokentroop" })
                Assert.Single(logs, log => log.Contains(saveName + damaged));
        }

        [Fact]
        public void LoadSession_WithBrokenNamesBesideThePracticeHealth_KeepsThePlayersAndTheHealth()
        {
            string saveName = NewSaveName();
            var session = NewSession(saveName, new Player("MyPlayer1", "MyHero1", "MyParty1", "MyClan1", "MyCharacter1"));
            session.PracticeBattleData.PartyHealth["Party_1"] = new PartyHealthData("Battle_1", 123, new() { ["Hero_1"] = 80 }, new());

            var (loaded, _) = LoadDamagedSession(saveName, session,
                file => file["PracticeBattleData"] = BetweenBrokenNames(file["PracticeBattleData"]!));

            Assert.Equal("MyPlayer1", Assert.Single(loaded!.Players).ControllerId);
            Assert.Equal(80, Assert.Single(loaded.PracticeBattleData.PartyHealth).Value.HeroHitPoints["Hero_1"]);
        }

        // The object with a broken name before and after its own. They are long, because a shorter name is never compared.
        private static JsonNode BetweenBrokenNames(JsonNode row)
        {
            const string Name = BrokenEscape + "LongerThanEveryNameThatIsLookedUp";
            return JsonNode.Parse($"{{\"{Name}1\":1,{row.ToJsonString()[1..^1]},\"{Name}2\":1}}")!;
        }

        // Saves the session, damages its file and loads it. The logs are the lines that name one of the test's own rows.
        private (ICoopSession? Loaded, string[] Logs) LoadDamagedSession(string saveName, ICoopSession session, Action<JsonNode> damage)
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            try
            {
                saveManager.SaveCoopSession(saveName, session);
                string path = saveManager.DefaultPath + saveName + saveManager.FileType;
                var file = JsonNode.Parse(File.ReadAllText(path))!;
                damage(file);
                File.WriteAllText(path, file.ToJsonString().Replace(BrokenEscape, "\\uD800"));

                ICoopSession? loaded = null;
                var logs = CaptureLogs(saveName + "_", () => loaded = saveManager.LoadCoopSession(saveName));
                return (loaded, logs);
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_NoFile()
        {
            // Setup
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveFile = SAVE_PATH + "IDontExist.json";

            // Execution
            ICoopSession savedSession = saveManager.LoadCoopSession(saveFile);

            // Verification
            Assert.Null(savedSession);
        }

        [Fact]
        public void LoadSession_NoFile_LogsNothing()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            ICoopSession? session = null;
            var logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));

            Assert.Null(session);
            Assert.Empty(logs);
        }

        [Fact]
        public void LoadSession_TruncatedFile_LogsErrorAndWritesNoFile()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                byte[] truncated = Encoding.UTF8.GetBytes("{\"UniqueGameId\": \"" + saveName + "\", \"Players\": [");
                string path = WriteSessionFile(saveManager, saveName, truncated);

                ICoopSession? session = null;
                var logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));

                Assert.Null(session);
                Assert.Contains(logs, log => log.Contains("could not be read") && log.Contains("JsonException"));
                Assert.Single(Directory.GetFiles(saveManager.DefaultPath, saveName + "*"));
                Assert.Equal(truncated, File.ReadAllBytes(path));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_EmptyFile_LogsError()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                WriteSessionFile(saveManager, saveName, Array.Empty<byte>());

                ICoopSession? session = null;
                var logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));

                Assert.Null(session);
                Assert.Contains(logs, log => log.Contains("could not be read"));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_JsonNull_LogsError()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                WriteSessionFile(saveManager, saveName, Encoding.UTF8.GetBytes("null"));

                ICoopSession? session = null;
                var logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));

                Assert.Null(session);
                Assert.Contains(logs, log => log.Contains("contains only null"));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_OldSchemaWithoutPlayers_WarnsAndReturnsSession()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                // Shape written by mod builds that stored ControlledEntityMap instead of Players
                WriteSessionFile(saveManager, saveName, Encoding.UTF8.GetBytes("{\"UniqueGameId\": \"" + saveName + "\", \"ControlledEntityMap\": {}}"));

                ICoopSession? session = null;
                var logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));

                Assert.NotNull(session);
                Assert.Null(session.Players);
                Assert.Contains(logs, log => log.Contains("has no Players list"));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_EmptyPlayersArray_LogsLoadedLine()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                saveManager.SaveCoopSession(saveName, NewSession(saveName));

                ICoopSession? session = null;
                var logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));

                Assert.NotNull(session);
                Assert.Empty(session.Players);
                Assert.Contains(logs, log => log.Contains("0 saved player registrations"));
                Assert.DoesNotContain(logs, log => log.Contains("has no Players list"));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_FileLockedByAnotherHandle_LogsErrorWithoutThrowing()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                string path = WriteSessionFile(saveManager, saveName, Encoding.UTF8.GetBytes("{\"Players\": []}"));

                ICoopSession? session = null;
                string[] logs;
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    logs = CaptureLogs(saveName, () => session = saveManager.LoadCoopSession(saveName));
                }

                Assert.Null(session);
                Assert.Contains(logs, log => log.Contains("could not be read") && log.Contains("IOException"));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        [Fact]
        public void LoadSession_ValidFile_LogsLoadedLineWithPlayerCount()
        {
            var saveManager = container.Resolve<ICoopSaveManager>();
            string saveName = NewSaveName();

            try
            {
                var session = NewSession(saveName,
                    new Player("MyPlayer1", "MyHero1", "MyParty1", "MyClan1", "MyCharacter1"),
                    null,
                    new Player("MyPlayer2", "MyHero2", "MyParty2", "MyClan2", "MyCharacter2"));
                saveManager.SaveCoopSession(saveName, session);

                ICoopSession? loaded = null;
                var logs = CaptureLogs(saveName, () => loaded = saveManager.LoadCoopSession(saveName));

                Assert.NotNull(loaded);
                Assert.Contains(logs, log => log.Contains("loaded from") && log.Contains("2 saved player registrations"));
            }
            finally
            {
                DeleteSessionFiles(saveManager, saveName);
            }
        }

        private static string NewSaveName() => "SessionLoadTest_" + Guid.NewGuid().ToString("N");

        private static ICoopSession NewSession(string saveName, params Player?[] players)
        {
            var empty = CoopSession.Empty;
            return new CoopSession(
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
                empty.NavalPlayerData);
        }

        private static string WriteSessionFile(ICoopSaveManager saveManager, string saveName, byte[] contents)
        {
            Directory.CreateDirectory(saveManager.DefaultPath);
            string path = saveManager.DefaultPath + saveName + saveManager.FileType;
            File.WriteAllBytes(path, contents);
            return path;
        }

        // Other test classes log in parallel, so only lines naming this test's file are kept
        private static string[] CaptureLogs(string marker, Action action)
        {
            var messages = new ConcurrentQueue<string>();
            Action<string> callback = message =>
            {
                if (message.Contains(marker)) messages.Enqueue(message);
            };

            OutputSinkManager.AddLogCallback(callback);
            try
            {
                action();
            }
            finally
            {
                OutputSinkManager.RemoveLogCallback(callback);
            }

            return messages.ToArray();
        }

        private static void DeleteSessionFiles(ICoopSaveManager saveManager, string saveName)
        {
            if (Directory.Exists(saveManager.DefaultPath) == false) return;

            foreach (var file in Directory.GetFiles(saveManager.DefaultPath, saveName + "*"))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
        }
    }
}
