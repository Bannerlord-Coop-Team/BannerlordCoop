"""Exercise evidence collection after a failed test."""
from io import BytesIO
from pathlib import Path
from subprocess import CompletedProcess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from containers.runner import launch
from native.mission import Run


class CollectionTests(unittest.TestCase):
    def test_log_failure_preserves_original_error_and_surviving_evidence(self):
        copied = []
        removed = False

        def compose(command, **options):
            nonlocal removed
            if "ps" in command:
                return CompletedProcess(command, 0, stdout=command[-1])
            if "logs" in command:
                if command[-1] == "host":
                    raise OSError("host log unavailable")
                options["stdout"].write(b"client startup")
            if "cp" in command:
                copied.append(command[-2])
            if "down" in command:
                removed = True

        with TemporaryDirectory() as root, patch("containers.runner.subprocess.run", compose):
            run = Run("partial", Path(root), ("host", "client1"), "scene", 1)
            for role in run.peers:
                run.evidence(role).mkdir(parents=True)
            host_log = run.evidence("host") / "engine.log"
            with patch("containers.runner.subprocess.Popen") as attach:
                attach.side_effect = [unittest.mock.Mock(stdout=BytesIO(b"original transcript")) for _ in run.peers]
                with self.assertRaisesRegex(TimeoutError, "command timeout") as caught:
                    with launch(run, "image-id"):
                        raise TimeoutError("command timeout")
            self.assertIn("host log unavailable", " ".join(caught.exception.__notes__))
            self.assertEqual(b"original transcript", host_log.read_bytes())
            self.assertEqual(b"client startup", (run.evidence("client1") / "engine.log").read_bytes())
            self.assertCountEqual(["host:/results/.", "client1:/results/."], copied)
            self.assertTrue(removed)
