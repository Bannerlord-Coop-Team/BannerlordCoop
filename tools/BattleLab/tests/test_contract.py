"""Exercise public session behavior and transport boundaries without Docker or the game."""
from contextlib import contextmanager
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import time
import unittest
from unittest.mock import patch

from battle import Battle
from containers.runner import project
from native.build import select_source
from native.mission import Channel, Run


class ContractTests(unittest.TestCase):
    def test_prepared_control_never_replaces_local_build_or_a_different_revision(self):
        with TemporaryDirectory() as temp, patch("native.build.ROOT", Path(temp)):
            prefix = "33fef3a8"
            cached = Path(temp) / "build/revisions" / prefix
            cached.mkdir(parents=True)
            sha = prefix + "a" * 32
            (cached / "revision.txt").write_text(sha)
            self.assertEqual((cached, sha), select_source(prefix, None))
            checkout = Path(__file__).resolve().parents[3]
            self.assertEqual((checkout / "source/E2E.Tests/bin/Release/net6.0", None),
                             select_source(None, None))
            with self.assertRaisesRegex(ValueError, "prepare.py"):
                select_source(prefix + "b" * 32, None)

    def test_compose_inherits_roster_without_case_configuration_or_host_access(self):
        run = Battle(clients=2).run
        config = project(run, "image-id")
        self.assertTrue(config["networks"]["default"]["internal"])
        self.assertEqual(("host", "client1", "client2"), tuple(config["services"]))
        for role, service in config["services"].items():
            self.assertNotIn("volumes", service)
            self.assertNotIn("ports", service)
            self.assertTrue(service["stdin_open"])
            self.assertEqual("image-id", service["image"])
            env = service["environment"]
            self.assertEqual(role, env["BATTLE_ROLE"])
            self.assertEqual(run.peers, tuple(json.loads(env["BATTLE_PEERS"])))
            self.assertEqual("host", env["BATTLE_HOST"])
            self.assertNotIn("BATTLE_SETTINGS", env)

    def test_disconnected_or_unrelated_reply_never_completes_command(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        run = Run("run", Path(tmp.name), ("host",), "scene", 1)
        with patch("native.mission.threading.Thread"):
            channel = Channel(run, "host", None)
        channel.sent_ns = time.perf_counter_ns()
        reply = dict(runId=run.run_id, role="host", id=0, data=5, startedFrame=1, startedTime=0.1, frame=2, time=0.2)
        for change in ({"role": "client1"}, {"id": 1}, {"runId": "stale"}, {"error": "failed"}):
            channel.replies.put((time.perf_counter_ns(), json.dumps(reply | change)))
            with self.assertRaises(RuntimeError):
                channel.receive(time.monotonic())
        with self.assertRaises(TimeoutError):
            channel.receive(time.monotonic())
        channel.replies.put(None)
        with self.assertRaisesRegex(RuntimeError, "disconnected"):
            channel.receive(time.monotonic())

    def test_group_commands_send_to_every_peer_before_waiting(self):
        battle = Battle(clients=2)
        sent = []

        class Link:
            def __init__(self, role):
                self.role = role

            def send(self, op, **args):
                sent.append((op, self.role))

            def receive(self, deadline):
                if len(sent) % 3:
                    raise AssertionError("A peer is still waiting for a command")

        @contextmanager
        def launch(run, *args):
            yield {role: Link(role) for role in run.peers}

        with patch("battle.launch", launch), patch.object(Run, "check") as check:
            with battle:
                battle.snapshots()
                battle.finish()
            self.assertEqual(3, check.call_count)
        self.assertEqual([(op, role) for op in ("ready", "snapshot", "finish") for role in battle.run.peers], sent)

    def test_result_belongs_to_this_run_and_is_complete(self):
        with TemporaryDirectory() as folder:
            run = Run("run", Path(folder), ("host",), "scene", 1)
            evidence = run.evidence("host")
            evidence.mkdir(parents=True)
            (evidence / "engine.log").write_text("SANDBOX_COMPLETE")
            with self.assertRaises(FileNotFoundError):
                run.check("host")
            valid = dict(runId="run", role="host", completed=True, error=None)
            for changes in ({"runId": "stale"}, {"role": "b"}, {"completed": False}, {"completed": "true"}):
                (evidence / "result.json").write_text(json.dumps(valid | changes))
                with self.assertRaises(RuntimeError):
                    run.check("host")
