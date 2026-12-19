"""Stage identical inputs for either backend and isolate the lifetime of shared build files."""
from contextlib import contextmanager, nullcontext
import json
import math
import os
import re
from uuid import uuid4

from containers import engine, image, runner
from . import windows
from .build import ROOT, build_hook, build_lock, select_source, server_root, snapshot_binaries
from .mission import Run


def new_run(clients, scene, timeout, use_windows):
    if type(clients) is not int or clients < 0 or not use_windows and clients == 0:
        raise ValueError("Use a positive client count or Windows for solo testing")
    if not re.fullmatch(r"[A-Za-z0-9_-]+", scene) or not math.isfinite(timeout) or timeout <= 0:
        raise ValueError("Expected a scene name and positive finite timeout")
    run_id = uuid4().hex
    roster = ("host", *(f"client{i + 1}" for i in range(clients)))
    return Run(run_id, ROOT / "results" / run_id, roster, scene, timeout)


def engine_inputs(use_windows):
    """Use a dedicated checkout when one is set or Windows needs it, else the pinned engine image."""
    if use_windows or "BATTLE_SERVER_ROOT" in os.environ:
        server = server_root()
        return server, build_hook(server), str(server)
    server, reference = image.extract()
    return server, server / image.HOOK, reference


@contextmanager
def launch(run, use_windows, revision, binaries):
    source, revision = select_source(revision, binaries)
    for role in run.peers:
        run.evidence(role).mkdir(parents=True)
    # Never hold staging while waiting for another Windows session to exit.
    runtime = build_lock(run.timeout, "windows") if use_windows else nullcontext(0)
    with runtime as runtime_wait:
        with build_lock(run.timeout) as wait:
            coop, digest = snapshot_binaries(source)
            server, hook, engine_source = engine_inputs(use_windows)
            spec = dict(runId=run.run_id, revision=revision, binariesSha256=digest, engine=engine_source,
                        peers=run.peers, scene=run.scene, windows=use_windows, timeout=run.timeout,
                        stagingWaitSeconds=wait, runtimeWaitSeconds=runtime_wait)
            (run.directory / "run.json").write_text(json.dumps(spec, indent=2))
            if use_windows:
                roots, private_hook = windows.prepare(run, server / ".stage-win/engine", coop, hook)
                session = windows.launch(run, roots, private_hook)
            else:
                session = runner.launch(run, engine.build(server, hook, coop, run))
        with session as links:
            yield links
