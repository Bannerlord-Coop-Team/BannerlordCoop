"""Real headless regressions. Run with python -m unittest tests.battles -v."""
from pathlib import Path
import csv
import json
import os
import sys
import unittest

if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from battle import Battle

ORIGINAL = "33fef3a8"
X, Y = 573.026, 573.908
HZ = 10


class BattleChecks(unittest.TestCase):
    def start(self, **options):
        battle = Battle(windows=os.environ.get("BATTLE_WINDOWS") == "1", **options)
        print(self.id(), battle.directory, flush=True)
        return battle

    def test_native_infantry_and_scripted_actor_move_together(self):
        with self.start(clients=2) as battle:
            driver, observer = battle.clients
            for actor in (1, 2, 3):
                battle.spawn(actor, "imperial_recruit", driver, X, Y + 4 * (actor - 1))
            driver.forward([1, 2], duration=4, hz=10)
            driver.advance(3, speed=2, duration=4, hz=4)
            driver.wait(5)
            final = battle.finish()
        for peer in (battle.host, observer):
            actors = final[peer.role]["actors"]
            self.assertGreater(actors["1"]["samples"], 2 * actors["3"]["samples"] - 2)
            # A target expires after movement stops. Check overlap on an actual
            # receiver frame, independent of when Python gets scheduled.
            moving = {}
            with (battle.run.evidence(peer.role) / "trace.csv").open() as stream:
                for row in csv.DictReader(stream):
                    if float(row["x"]) > X + 2 and float(row["accepted_x"] or 0) > X + 2:
                        moving.setdefault(row["frame"], set()).add(row["actor"])
            self.assertIn({"1", "2", "3"}, moving.values(), peer.role)
        for state in final.values():
            for actor in ("1", "2"):
                self.assertGreater(state["actors"][actor]["x"], X + 8)
            self.assertAlmostEqual(state["actors"]["3"]["x"], X + 8, delta=1)

    def test_infantry_rejects_old_sample_on_direct_and_relay_paths(self):
        with self.start(clients=2) as battle:
            driver, observer = battle.clients
            witnesses = (battle.host, observer)
            battle.spawn(1, "imperial_recruit", driver, X, Y)
            self.assertFalse(driver.inspect(1)["mounted"])
            initial = driver.capture(1)
            driver.advance(1, speed=2, duration=3, hz=HZ)
            driver.wait(3.2)
            before = [peer.inspect(1)["targetX"] for peer in witnesses]
            driver.resend()
            driver.wait(0.2)
            for peer, target in zip(witnesses, before):
                state = peer.snapshot()
                self.assertGreater(state["samples"], 1)
                self.assertEqual(initial, state["sequence"])
                self.assertEqual(initial, state["actors"]["1"]["sequence"])
                self.assertGreaterEqual(target, X + 3)
                self.assertAlmostEqual(target, state["actors"]["1"]["targetX"], delta=0.01)
            for state in battle.finish().values():
                self.assertGreaterEqual(state["actors"]["1"]["x"], X + 3)

    def charge(self, *, delay=0, cutoff=0, lateral=0.5, diagnostic=False, **options):
        with self.start(**options) as battle:
            driver = battle.host
            owner = battle.clients[0] if battle.clients else None
            if diagnostic:
                owner.suppress_charge_for_diagnosis()
            battle.spawn(1, "imperial_elite_cataphract", driver, X, Y)
            battle.spawn(2, "imperial_recruit", owner, X + 24, Y + lateral, defender=True)
            health = {}
            for peer in battle.peers:
                target = peer.inspect(2)
                self.assertFalse(target["mounted"])
                health[peer.role] = target["health"]
            if owner:
                driver.conditions(delay_ms=delay, cutoff=cutoff)
            driver.forward(1, duration=6, hz=HZ)
            if cutoff:
                driver.wait(cutoff - 0.3)
                for peer in battle.clients:
                    rider = peer.inspect(1)
                    self.assertGreater(min(rider["targetX"], rider["x"]), X + 1)
                driver.wait(6 - cutoff + 0.3)
            else:
                driver.wait(6)
            final = battle.finish()
        if owner:
            self.assertEqual(final[owner.role]["actors"]["2"]["health"], battle.health(2))
        for peer in battle.peers:
            state = final[peer.role]
            rider, target = state["actors"]["1"], state["actors"]["2"]
            self.assertTrue(rider["mounted"])
            with (battle.run.evidence(peer.role) / "trace.csv").open() as stream:
                last = [row for row in csv.DictReader(stream) if row["actor"] == "1"][-1]
            with (battle.directory / "timing.jsonl").open() as stream:
                finish = [reply for reply in map(json.loads, stream) if reply["role"] == peer.role][-1]
            self.assertEqual(finish["frame"], int(last["frame"]))
            self.assertAlmostEqual(state["time"], float(last["seconds"]), delta=0.001)
            self.assertAlmostEqual(rider["x"], float(last["x"]), delta=0.001)
            if peer == driver or not cutoff:
                self.assertGreater(rider["x"], X + 24)
            if peer != driver:
                self.assertGreater(state["samples"], 0)
                if not cutoff:
                    self.assertLess(state["age"], 3 / HZ)
            self.assertEqual(health[peer.role] - target["health"], sum(hit["damage"] for hit in state["hits"]))
            if peer != owner:
                self.assertEqual([], state["hits"])
                self.assertEqual(0, state["received"])
            if peer != driver:
                self.assertEqual(0, state["routed"])
        return final

    def check_charge(self, final, *, local=0, distant=False, stale=False):
        self.assertEqual(1, final["host"]["routed"])
        owner = final["client1"]
        self.assertEqual(1, owner["received"])
        for hit in owner["hits"]:
            self.assertEqual((1, 2, True), (hit["source"], hit["target"], hit["mount"]))
            self.assertIn(hit["replay"], (None, "", "host"))
        replays = [h for h in owner["hits"] if h["replay"] == "host"]
        self.assertEqual(1, len(replays))
        self.assertEqual(local, len(owner["hits"]) - 1, f"Expected {local} local hits")
        hit = replays[0]
        if distant:
            self.assertGreater(hit["distance"], 8)
        else:
            self.assertLess(hit["distance"], 4)
        if stale:
            self.assertGreaterEqual(hit["sourceMovementAge"], 1)
        else:
            self.assertLess(hit["sourceMovementAge"], 3 / HZ)

    def test_original_reproduces_two_hits_and_fails_single_hit_expectation(self):
        final = self.charge(revision=ORIGINAL, delay=1500)
        self.check_charge(final, local=1, distant=True)
        with self.assertRaisesRegex(AssertionError, "Expected 0 local hits"):
            self.check_charge(final, distant=True)

    def test_no_contact(self):
        final = self.charge(revision=ORIGINAL, lateral=4)
        self.assertEqual(0, final["host"]["routed"])
        self.assertEqual(0, final["client1"]["received"])
        self.assertEqual([], final["client1"]["hits"])

    def test_delayed_hit(self):
        self.check_charge(self.charge(delay=1500), distant=True)

    def test_short_delay(self):
        self.check_charge(self.charge(delay=150))

    def test_movement_gap(self):
        self.check_charge(self.charge(cutoff=2.65), distant=True, stale=True)

    def test_addressed_damage(self):
        self.check_charge(self.charge(clients=2, delay=150))

    def test_other_sender_cannot_refresh_attacker_pose_or_own_victim_health(self):
        with self.start(clients=2) as battle:
            driver, other = battle.clients
            battle.spawn(1, "imperial_elite_cataphract", driver, X, Y)
            battle.spawn(2, "imperial_recruit", battle.host, X + 24, Y + 0.5, defender=True)
            battle.spawn(3, "imperial_recruit", other, X, Y + 12)
            initial = battle.health(2)
            self.assertIsNone(battle.host.inspect(1)["movementAge"])
            driver.conditions(cutoff=2.65)
            other.advance(3, speed=2, duration=7)
            driver.forward(1, duration=7)
            driver.wait(4.8)
            interrupted = battle.snapshots()
            driver.conditions()
            driver.wait(2.8)
            health = battle.health(2)
            final = battle.finish()

        owner = final[battle.host.role]
        hit, = owner["hits"]
        self.assertEqual((1, 2, True, driver.role), (hit["source"], hit["target"], hit["mount"], hit["replay"]))
        self.assertGreaterEqual(hit["sourceMovementAge"], 1)
        self.assertLess(hit["peerMovementAge"], 3 / HZ)
        stalled = interrupted["host"]["actors"]
        self.assertEqual(hit["sourceSequence"], stalled["1"]["sequence"])
        self.assertGreater(stalled["3"]["samples"], stalled["1"]["samples"])
        self.assertGreater(interrupted[driver.role]["actors"]["1"]["x"] - stalled["1"]["x"], 8)
        self.assertGreater(owner["actors"]["1"]["sequence"], hit["sourceSequence"])
        for state in final.values():
            self.assertAlmostEqual(state["actors"]["1"]["x"], final[driver.role]["actors"]["1"]["x"], delta=3)
        self.assertGreater(hit["damage"], 0)
        self.assertEqual(initial - hit["damage"], health)
        self.assertEqual(health, battle.health(2))
        for client in battle.clients:
            replica = final[client.role]["actors"]["2"]
            self.assertEqual(battle.host.role, replica["owner"])
            self.assertEqual(initial, replica["health"])
            self.assertIsNone(replica["sequence"])

    def test_original_diagnostic_suppression(self):
        self.check_charge(self.charge(revision=ORIGINAL, delay=1500, diagnostic=True), distant=True)


if __name__ == "__main__":
    unittest.main(verbosity=2)
