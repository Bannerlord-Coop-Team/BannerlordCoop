"""Pull the pinned private engine image and unpack it as a dedicated checkout subset."""
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from native.build import ROOT

REPOSITORY = "ghcr.io/bannerlord-coop-team/battle-lab-engine"
PIN = ROOT / "containers/engine-image.txt"
HOOK = Path("hook/DedicatedServer.StartupHook.dll")


def extract():
    """Return the unpacked root of the pinned image and its reference, unpacking once per digest."""
    reference = PIN.read_text().strip()
    cache = ROOT / "build/engine"
    root = cache / reference.rsplit(":", 1)[-1][:12]
    if root.is_dir():
        return root, reference
    if subprocess.run(["docker", "image", "inspect", reference], capture_output=True).returncode:
        pulled = subprocess.run(["docker", "pull", "--quiet", reference], capture_output=True, text=True)
        if pulled.returncode:
            raise SystemExit(f"Could not pull {reference}: {pulled.stderr.strip()}\n"
                             "See 'Get engine access' in tools/BattleLab/USAGE.md.")
    cache.mkdir(parents=True, exist_ok=True)
    # Unpack beside the cache so an interrupted copy never looks complete.
    with TemporaryDirectory(dir=cache) as staging:
        unpacked = Path(staging) / "engine"
        # The image has no runtime, so the command only satisfies docker create.
        container = subprocess.check_output(["docker", "create", reference, "none"], text=True).strip()
        try:
            subprocess.run(["docker", "cp", f"{container}:/engine", unpacked], check=True,
                           stdout=subprocess.DEVNULL)
        finally:
            subprocess.run(["docker", "rm", container], stdout=subprocess.DEVNULL)
        unpacked.rename(root)
    return root, reference
