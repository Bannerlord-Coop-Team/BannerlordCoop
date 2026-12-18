"""Stage identical inputs for either backend and isolate the lifetime of shared build files."""
from contextlib import contextmanager, nullcontext
import json
import math
import re
from uuid import uuid4

from containers import engine, runner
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


@contextmanager
def launch(run, use_windows, revision, binaries):
    source, revision = select_source(revision, binaries)
    server = server_root()
    for role in run.peers:
        run.evidence(role).mkdir(parents=True)
    # Never hold staging while waiting for another Windows session to exit.
    runtime = build_lock(run.timeout, "windows") if use_windows else nullcontext(0)
    with runtime as runtime_wait:
        with build_lock(run.timeout) as wait:
            coop, digest = snapshot_binaries(source)
            spec = dict(runId=run.run_id, revision=revision, binariesSha256=digest,
                        peers=run.peers, scene=run.scene, windows=use_windows, timeout=run.timeout,
                        stagingWaitSeconds=wait, runtimeWaitSeconds=runtime_wait)
            (run.directory / "run.json").write_text(json.dumps(spec, indent=2))
            hook = build_hook(server)
            if use_windows:
                roots, private_hook = windows.prepare(run, server / ".stage-win/engine", coop, hook)
                session = windows.launch(run, roots, private_hook)
            else:
                session = runner.launch(run, engine.build(server, coop, run))
        with session as links:
            yield links
