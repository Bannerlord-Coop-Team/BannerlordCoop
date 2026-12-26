"""Native combat regressions. Run with python -m unittest tests.combat -v."""
import csv
import os
import unittest

from battle import Battle


class CombatChecks(unittest.TestCase):
    def start(self):
        battle = Battle(windows=os.environ.get("BATTLE_WINDOWS") == "1")
        print(self.id(), battle.directory, flush=True)
        return battle

    def test_native_contacts_block_and_routed_damage(self):
        with self.start() as battle:
            host, client = battle.peers
            battle.spawn(1, "imperial_recruit", host, 573, 573)
            battle.spawn(2, "imperial_legionary", client, 574.25, 573, defender=True)
            # Short range keeps native bow spread inside the armored target.
            battle.spawn(3, "imperial_palatine_guard", host, 573, 580)
            battle.spawn(4, "imperial_legionary", client, 574.5, 580, defender=True)
            battle.spawn(5, "imperial_legionary", host, 573, 586)
            battle.spawn(6, "imperial_recruit", host, 573, 592)
            battle.spawn(7, "imperial_legionary", host, 574.25, 592, defender=True)
            host.wait(0.4)

            # The defender must be in the attacker's simulation to test the native block.
            host.block(7, duration=2.6)
            host.melee(6, 7)
            host.melee(1, 2)
            host.shoot(3, 4)
            host.block(5, duration=1.3)
            host.forward(5, duration=1.2)
            host.wait(3.8)
            final = battle.finish()

        source, owner = final[host.role], final[client.role]
        self.assertEqual([3], [shot["source"] for shot in source["shots"]])
        self.assertCountEqual(
            [(6, 7, "melee", "Blocked"), (1, 2, "melee", "StrikeAgent"), (3, 4, "missile", "StrikeAgent")],
            [(c["source"], c["target"], c["kind"], c["result"]) for c in source["contacts"]])
        self.assertEqual(100, source["actors"]["7"]["health"])
        self.assertEqual([], source["hits"])
        self.assertCountEqual([(1, 2), (3, 4)], [(h["source"], h["target"]) for h in owner["hits"]])
        for hit in owner["hits"]:
            self.assertEqual(host.role, hit["replay"])
            self.assertGreater(hit["damage"], 0)
            self.assertEqual(100 - hit["damage"], owner["actors"][str(hit["target"])]["health"])

        with (battle.run.evidence(host.role) / "trace.csv").open() as trace:
            rows = list(csv.DictReader(trace))
        guard = [row for row in rows if row["actor"] == "5"]
        self.assertEqual(["0", "1", "2"], [row["frames_since_spawn"] for row in guard[:3]])
        self.assertTrue(any(row["intent"] == "block" and row["type1"].startswith("Defend")
                            and float(row["x"]) > 574 and float(row["progress1"]) > 0 for row in guard))
        self.assertTrue(any(row["actor"] == "3" and row["type1"] == "ReleaseRanged" for row in rows))
        self.assertTrue(any(row["actor"] == "1" and row["type1"] == "ReleaseMelee" for row in rows))

    def test_recruit_cannot_shoot_without_a_ranged_weapon(self):
        with self.assertRaisesRegex(RuntimeError, "No suitable weapon or ammunition for shoot"):
            with self.start() as battle:
                battle.spawn(1, "imperial_recruit", battle.host, 573, 573)
                battle.spawn(2, "imperial_recruit", battle.clients[0], 576, 573, defender=True)
                battle.host.shoot(1, 2)
