"""Build and stage private native test artifacts."""
from contextlib import contextmanager
import errno
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
REPO = ROOT.parents[1]
OUTPUT = Path("source/E2E.Tests/bin/Release/net6.0")


def server_root():
    configured = os.environ.get("BATTLE_SERVER_ROOT")
    server = Path(configured).resolve() if configured else REPO.parent / "BannerlordCoop.DedicatedServer"
    if not (server / "source/DedicatedServer.StartupHook/DedicatedServer.StartupHook.csproj").is_file():
        raise FileNotFoundError(f"Set BATTLE_SERVER_ROOT to your dedicated server checkout. Checked {server}")
    return server


def build_hook(server):
    """Build the dedicated checkout's startup hook and return its assembly."""
    output = ROOT / "build/hook"
    # Use the dedicated launcher's resolver before the engine enumerates mission types.
    hook = server / "source/DedicatedServer.StartupHook/DedicatedServer.StartupHook.csproj"
    subprocess.run(["dotnet", "build", hook, "-c", "Release", "-p:Shipping=true", "--nologo",
                    "--artifacts-path", ROOT / "build/startup-hook", "-o", output], check=True)
    return output / "DedicatedServer.StartupHook.dll"


def select_source(revision, binaries):
    if binaries is not None:
        if revision is not None:
            raise ValueError("Supply either a revision or local binaries")
        return Path(binaries).resolve(), None
    if revision is None:
        return REPO / OUTPUT, None
    if not re.fullmatch(r"[a-f0-9]{8}(?:[a-f0-9]{32})?", revision):
        raise ValueError("Supply an 8 or 40 digit commit ID")
    snapshot = ROOT / "build/revisions" / revision[:8]
    stamp = snapshot / "revision.txt"
    sha = stamp.read_text().strip() if stamp.is_file() else ""
    if not re.fullmatch(r"[a-f0-9]{40}", sha) or not sha.startswith(revision):
        raise ValueError(f"Run python prepare.py {revision} from tools/BattleLab first")
    return snapshot, sha


def snapshot_binaries(source):
    """Build and run from one copy, even if the developer subsequently rebuilds."""
    dest = ROOT / "build/container/coop"
    files = managed_files(source)
    # Compare managed inputs by content, including deterministic builds with preserved timestamps.
    mirror(dest, files, refresh=True)
    digest = hashlib.sha256()
    for relative in sorted(files):
        digest.update(relative.name.encode() + b"\0")
        digest.update(hashlib.sha256((dest / relative).read_bytes()).digest())
    return dest, digest.hexdigest()


def managed_files(source):
    for name in ("Common.dll", "GameInterface.dll", "Missions.dll", "E2E.Tests.deps.json"):
        if not (source / name).is_file():
            raise FileNotFoundError(f"Missing {name} in {source}. Build E2E.Tests in Release with -p:ModName=.")
    files = {Path(p.name): p for p in source.glob("*.dll")}
    files[Path("E2E.Tests.deps.json")] = source / "E2E.Tests.deps.json"
    return files


@contextmanager
def build_lock(timeout, name="runner"):
    # The OS releases the lock when the handle closes, including on process exit.
    directory = ROOT / "build"
    directory.mkdir(exist_ok=True)
    start = time.monotonic()
    path = directory / f"{name}.lock"
    with path.open("a+b") as lock:
        while True:
            try:
                if os.name == "nt":
                    import msvcrt
                    msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
                else:
                    import fcntl
                    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                break
            except OSError as error:
                if error.errno not in (errno.EACCES, errno.EAGAIN):
                    raise
                remaining = timeout - (time.monotonic() - start)
                if remaining <= 0:
                    raise TimeoutError(f"Waited {timeout}s for sandbox lock {path}") from error
                time.sleep(min(0.1, remaining))
        yield time.monotonic() - start


def build_module(server_bin, coop, log):
    command = ["dotnet", "build", HERE / "BattleLab.csproj", "-c", "Release", "--nologo",
               f"-p:ServerBin={server_bin}",
               f"-p:CoopBin={coop}"]
    with log.open("w") as stream:
        result = subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT)
    if result.returncode:
        print("\n".join(line for line in log.read_text(errors="replace").splitlines()
                        if "error" in line.lower())[-2400:])
        raise SystemExit(f"Build failed. See {log}")


def install_module(module, platform):
    dest = module / "bin" / platform
    dest.mkdir(exist_ok=True, parents=True)
    shutil.copy2(HERE / "SubModule.xml", module)
    shutil.copy2(HERE / "bin/Release/net6.0/BattleLab.dll", dest)


def mirror(destination, files, refresh=False):
    """Refresh one sandbox-owned cache, including removed scenes and binaries."""
    if not destination.resolve().is_relative_to(ROOT / "build") or not files:
        raise ValueError(f"Invalid stage or empty input for {destination}")
    # Keep unchanged large asset packages in place. Removed inputs and old scenes
    # must not survive a switch of engine or case.
    for directory, _, names in destination.walk(top_down=False):
        for name in names:
            path = directory / name
            if path.relative_to(destination) not in files:
                path.unlink()
        if directory != destination and not any(directory.iterdir()):
            directory.rmdir()
    for relative, source in files.items():
        target = destination / relative
        if refresh and target.exists() and source.read_bytes() == target.read_bytes():
            continue
        if not refresh and target.exists():
            current, original = target.stat(), source.stat()
            if current.st_size == original.st_size and current.st_mtime_ns == original.st_mtime_ns:
                continue
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
