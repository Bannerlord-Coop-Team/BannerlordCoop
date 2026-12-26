"""Session identity, command exchange and process lifetime shared by both launchers."""
from contextlib import contextmanager
from dataclasses import dataclass
import json
from pathlib import Path
import queue
import threading
import time


@dataclass(frozen=True)
class Run:
    run_id: str
    directory: Path
    peers: tuple[str, ...]
    scene: str
    timeout: float

    def environment(self, role):
        return dict(COOP_DISABLE_SEQ="1", BATTLE_RUN_ID=self.run_id, BATTLE_PEERS=json.dumps(self.peers),
                    BATTLE_ROLE=role, BATTLE_SCENE=self.scene)

    def evidence(self, role):
        return self.directory / "peers" / role

    def check(self, role):
        folder = self.evidence(role)
        result = json.loads((folder / "result.json").read_text(encoding="utf-8-sig"))
        if result.get("runId") != self.run_id or result.get("role") != role:
            raise RuntimeError(f"Wrong result identity at {folder}")
        if result.get("completed") is not True or result.get("error"):
            raise RuntimeError(f"{role} failed: {result.get('error')} ({folder})")


class Channel:
    def __init__(self, run, role, process):
        self.run = run
        self.role = role
        self.process = process
        self.replies = queue.Queue()
        self.serial = 0
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        try:
            with (self.run.evidence(self.role) / "engine.log").open("wb") as log:
                for line in self.process.stdout:
                    if line.startswith(b"BATTLE "):
                        self.replies.put((time.perf_counter_ns(), line[7:]))
                    log.write(line)
        finally:
            self.replies.put(None)

    def send(self, op, **args):
        self.serial += 1
        request = dict(id=self.serial, op=op, **args)
        line = json.dumps(request, allow_nan=False)
        with (self.run.directory / "commands.jsonl").open("a", encoding="utf-8") as stream:
            self.sent_ns = time.perf_counter_ns()
            print(json.dumps(dict(role=self.role, sentNs=self.sent_ns, **request)), file=stream)
        self.process.stdin.write((line + "\n").encode())
        self.process.stdin.flush()

    def receive(self, deadline):
        try:
            data = self.replies.get(timeout=max(0, deadline - time.monotonic()))
        except queue.Empty:
            raise TimeoutError(f"Timed out waiting for {self.role} ({self.run.directory})") from None
        if data is None:
            raise RuntimeError(f"{self.role} disconnected ({self.run.evidence(self.role)})")
        received_ns, payload = data
        reply = json.loads(payload)
        if (reply.get("runId"), reply.get("role"), reply.get("id")) != (self.run.run_id, self.role, self.serial):
            raise RuntimeError(f"Unexpected reply from {self.role}: {reply}")
        timing = {key: reply[key] for key in ("role", "id", "startedFrame", "startedTime", "frame", "time")}
        with (self.run.directory / "timing.jsonl").open("a", encoding="utf-8") as stream:
            print(json.dumps(dict(timing, sentNs=self.sent_ns, receivedNs=received_ns)), file=stream)
        if reply.get("error") is not None:
            raise RuntimeError(f"{self.role} command {self.serial}: {reply['error']}")
        return reply["data"]

    def close(self):
        if self.process.poll() is None:
            self.process.kill()
        self.process.wait(timeout=5)
        self.reader.join(timeout=5)
        self.process.stdin.close()
        self.process.stdout.close()


@contextmanager
def cleanup():
    """Try every cleanup action and keep a test failure as the primary exception."""
    errors = []

    def attempt(action, *args, **kwargs):
        try:
            action(*args, **kwargs)
        except Exception as error:
            errors.append(error)

    try:
        yield attempt
    except BaseException as cause:
        for error in errors:
            cause.add_note(f"Cleanup failed: {error}")
        raise
    if errors:
        raise ExceptionGroup("Cleanup failed", errors)


@contextmanager
def channels(run):
    links = {}
    with cleanup() as attempt:
        try:
            yield links
            deadline = time.monotonic() + run.timeout
            for role, link in links.items():
                code = link.process.wait(timeout=max(0, deadline - time.monotonic()))
                if code:
                    raise RuntimeError(f"{role} exited {code} ({run.evidence(role)})")
        finally:
            for link in links.values():
                attempt(link.close)
