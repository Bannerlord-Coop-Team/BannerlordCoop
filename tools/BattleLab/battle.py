"""Control a disposable native battle from Python."""
from contextlib import contextmanager
import time

from native.launch import launch, new_run


class Peer:
    def __init__(self, channel):
        self._channel = channel
        self.role = channel.role

    def _call(self, op, **args):
        self._channel.send(op, **args)
        return self._channel.receive(time.monotonic() + self._channel.run.timeout)

    def melee(self, actor, target, *, hold=0.8):
        return self._call("melee", actor=actor, target=target, duration=hold)

    def shoot(self, actor, target, *, hold=2.2):
        return self._call("shoot", actor=actor, target=target, duration=hold)

    def block(self, actor, *, duration=1):
        return self._call("block", actor=actor, duration=duration)

    def inspect(self, actor):
        return self._call("inspect", actor=actor)

    def snapshot(self):
        return self._call("snapshot")

    def capture(self, actor):
        return self._call("capture", actor=actor)

    def resend(self):
        return self._call("resend")

    def conditions(self, *, delay_ms=0, cutoff=0):
        return self._call("conditions", delay=delay_ms, cutoff=cutoff)

    def advance(self, actor, *, speed, duration, hz=10):
        """Script a straight path along +X. Pass a list of actor IDs to start together."""
        return self._call("drive", actor=actor, speed=speed, duration=duration, hz=hz)

    def forward(self, actor, *, duration, hz=10):
        """Hold native forward input on one actor or a list of actors starting together."""
        return self._call("drive", actor=actor, duration=duration, hz=hz)

    def wait(self, seconds):
        return self._call("wait", seconds=seconds)

    def suppress_charge_for_diagnosis(self):
        return self._call("suppressCharge")


class Battle:
    def __init__(self, clients=1, *, scene="benchmark_battle_11", revision=None, binaries=None,
                 windows=False, timeout=65):
        self.run = new_run(clients, scene, timeout, windows)
        self.directory = self.run.directory
        self._context = self._session(windows, revision, binaries)
        self._final = None

    def __enter__(self):
        return self._context.__enter__()

    def __exit__(self, *error):
        return self._context.__exit__(*error)

    @contextmanager
    def _session(self, windows, revision, binaries):
        with launch(self.run, windows, revision, binaries) as links:
            self._links = links
            self._all("ready")
            self.peers = tuple(Peer(link) for link in links.values())
            self.host, self.clients = self.peers[0], self.peers[1:]
            yield self
            self.finish()
        for role in self.run.peers:
            self.run.check(role)

    def _all(self, op, **args):
        deadline = time.monotonic() + self.run.timeout
        for link in self._links.values():
            link.send(op, **args)
        return {role: link.receive(deadline) for role, link in self._links.items()}

    def spawn(self, actor, troop, owner, x, y, *, defender=False, replica_target_frame=None):
        if owner not in self.peers and not (owner is None and not self.clients):
            raise ValueError("Expected a participant in this session")
        if replica_target_frame is not None and (type(replica_target_frame) is not int or replica_target_frame not in (0, 1)):
            raise ValueError("Use 0 for the spawn frame or 1 for the next tick")
        self._all("spawn", actor=actor, troop=troop, owner=owner.role if owner else "absent",
                  x=x, y=y, defender=defender, replicaTargetFrame=replica_target_frame)

    def snapshots(self):
        """Request every peer's state before waiting for any replies."""
        return self._all("snapshot")

    def health(self, actor):
        """Read health from the actor's authority, including after finish()."""
        if self._final is None:
            states = self._all("inspect", actor=actor)
        else:
            states = {role: peer["actors"][str(actor)] for role, peer in self._final.items()}
        owners = {state["owner"] for state in states.values()}
        if len(owners) != 1 or not owners.issubset(states):
            raise RuntimeError(f"No agreed authority in this session for actor {actor}: {owners}")
        return states[owners.pop()]["health"]

    def finish(self):
        if self._final is None:
            self._final = self._all("finish")
        return self._final
