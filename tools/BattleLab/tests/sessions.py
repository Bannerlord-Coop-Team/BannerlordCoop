"""Run with python -m unittest tests.sessions -v (requires Docker)."""
from concurrent.futures import ThreadPoolExecutor
import csv
import json
import unittest

from battle import Battle


class SessionTests(unittest.TestCase):
    def test_simultaneous_sessions_keep_their_own_mission_timing(self):
        def exercise(offset):
            with Battle() as battle:
                print(battle.directory, flush=True)
                battle.spawn(1, "imperial_recruit", battle.host, 573.026, 573.908,
                             replica_target_frame=offset)
                battle.host.wait(0.25)
                self.assertEqual(set(battle.snapshots()), {"host", "client1"})
            return battle.directory

        with ThreadPoolExecutor(max_workers=2) as pool:
            folders = list(pool.map(exercise, (0, 1)))
        self.assertNotEqual(*folders)
        for offset, folder in enumerate(folders):
            requests = [json.loads(row) for row in (folder / "commands.jsonl").read_text().splitlines()]
            replies = [json.loads(row) for row in (folder / "timing.jsonl").read_text().splitlines()]
            self.assertEqual(len(requests), len(replies))
            intervals = {(cmd["role"], cmd["op"]): reply for cmd, reply in zip(requests, replies)}
            wait = intervals["host", "wait"]
            self.assertLessEqual(intervals["client1", "spawn"]["receivedNs"], wait["sentNs"])
            self.assertLessEqual(wait["receivedNs"], intervals["client1", "snapshot"]["sentNs"])
            for command, reply in zip(requests, replies):
                for key in ("id", "role", "sentNs"):
                    self.assertEqual(command[key], reply[key])
                self.assertGreater(reply["receivedNs"], command["sentNs"])
                if command["op"] == "wait":
                    self.assertGreater(reply["frame"], reply["startedFrame"])
                    self.assertGreaterEqual(reply["time"] - reply["startedTime"], 0.249)
                if command["op"] == "spawn" and command["role"] == "client1":
                    with (folder / "peers/client1/trace.csv").open() as stream:
                        trace = csv.DictReader(stream)
                        spawn = next(trace)
                        self.assertEqual(int(spawn["frame"]), reply["startedFrame"])
                        self.assertEqual(int(spawn["frames_since_spawn"]), 0)
                        first = spawn if spawn["lock_state"] != "None" else next(trace)
                        self.assertNotEqual(first["lock_state"], "None")
                    self.assertEqual(int(first["frame"]), reply["startedFrame"] + offset)
