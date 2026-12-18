"""Run a disposable Compose project and attach to private standard streams."""
from contextlib import contextmanager
import json
import os
import subprocess

from native.mission import Channel, channels, cleanup


def project(run, image):
    services = {}
    for role in run.peers:
        env = run.environment(role)
        env.update(BATTLE_HOST=run.peers[0], BATTLE_PORT="17411")
        services[role] = {
            "image": image, "pull_policy": "never", "stdin_open": True,
            "cap_drop": ["ALL"], "security_opt": ["no-new-privileges:true"],
            "environment": {key: value.replace("$", "$$") for key, value in env.items()},
        }
        if role != run.peers[0]:
            services[role]["depends_on"] = [run.peers[0]]
    return {"services": services, "networks": {"default": {"internal": True}}}


@contextmanager
def launch(run, image):
    path = run.directory / "compose.json"
    path.write_text(json.dumps(project(run, image), indent=2))
    command = ["docker", "compose", "--progress", "quiet", "-p", "battle-" + run.run_id, "-f", path]

    def invoke(*args, **options):
        return subprocess.run([*command, *args], env=dict(os.environ, COMPOSE_DISABLE_ENV_FILE="1"),
                              stdin=subprocess.DEVNULL, timeout=30, **options)

    def collect_log(role):
        folder = run.evidence(role)
        # Attach may miss startup. Keep its transcript until Compose returns a full log.
        pending = folder / "compose.log"
        with pending.open("wb") as stream:
            invoke("logs", "--no-color", "--no-log-prefix", role,
                   stdout=stream, stderr=subprocess.STDOUT, check=True)
        if pending.stat().st_size or not (folder / "engine.log").exists():
            pending.replace(folder / "engine.log")
        else:
            pending.unlink()

    with cleanup() as attempt:
        try:
            with (run.directory / "compose.log").open("wb") as stream:
                invoke("up", "-d", stdout=stream, stderr=subprocess.STDOUT, check=True)
            with channels(run) as links:
                for role in run.peers:
                    container = invoke("ps", "-q", "-a", role, capture_output=True, text=True, check=True).stdout.strip()
                    process = subprocess.Popen(["docker", "attach", "--sig-proxy=false", container],
                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
                    links[role] = Channel(run, role, process)
                yield links
            state = invoke("ps", "-a", "--format", "{{.Service}} {{.State}} {{.ExitCode}}",
                           stdout=subprocess.PIPE, text=True, check=True)
            for role in run.peers:
                if f"{role} exited 0" not in state.stdout.splitlines():
                    raise RuntimeError(f"Unexpected container status: {state.stdout}")
        finally:
            for role in run.peers:
                attempt(collect_log, role)
                attempt(invoke, "cp", f"{role}:/results/.", str(run.evidence(role)), check=True)
            attempt(invoke, "down", "-t", "2", "--volumes", check=True)
