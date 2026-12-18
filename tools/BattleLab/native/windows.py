import os
from pathlib import Path
import socket
import subprocess
from contextlib import contextmanager

from .build import ROOT, build_module, install_module, mirror
from .mission import Channel, channels

RUNTIME = ROOT / "build/native"
PLATFORM = "Win64_Shipping_Server"


def stage(engine, role, scene):
    root = RUNTIME / role
    scene_file = engine / "Modules/Native/SceneObj" / scene / "scene.xscene"
    if not scene_file.is_file():
        raise SystemExit(f"Missing scene {scene_file}")
    for name in ("bin", "dotnet", "Parameters", "XmlSchemas", "Modules/SandBoxCore", "Modules/Native"):
        source = engine / name
        files = {}
        for directory, children, names in source.walk():
            if directory.name == "SceneObj":
                children[:] = [scene] if name == "Modules/Native" else []
            for filename in names:
                path = directory / filename
                files[path.relative_to(source)] = path
        mirror(root / name, files)
    return root


def start_process(root, index, env):
    data = root / "data"
    data.mkdir(exist_ok=True)
    command = [root / "dotnet/dotnet.exe", "TaleWorlds.Starter.DotNetCore.dll",
               "_MODULES_*Native*SandBoxCore*BattleLab*_MODULES_",
               "/dedicatedcustomserver", str(17410 + index), "EU", "0"]
    return subprocess.Popen(command, cwd=root / "bin" / PLATFORM,
        env=dict(env, BANNERLORD_USER_DIR=str(data), TEMP=str(data), TMP=str(data)),
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, stdin=subprocess.PIPE,
        creationflags=subprocess.CREATE_NO_WINDOW)


def prepare(run, engine, coop, hook):
    roots = {role: stage(engine, role, run.scene) for role in run.peers}
    build_module(roots[run.peers[0]] / "bin" / PLATFORM, coop, run.directory / "build.log")
    mirror(RUNTIME / "hook", {Path(p.name): p for p in hook.parent.glob("*") if p.is_file()}, refresh=True)
    for root in roots.values():
        install_module(root / "Modules/BattleLab", PLATFORM)
        mirror(root / "Modules/Coop/bin" / PLATFORM,
               {Path(p.name): p for p in coop.glob("*.dll")}, refresh=True)
    return roots, RUNTIME / "hook" / hook.name


@contextmanager
def launch(run, roots, hook):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    with channels(run) as links:
        for index, (role, root) in enumerate(roots.items()):
            env = dict(os.environ, **run.environment(role), DOTNET_STARTUP_HOOKS=str(hook),
                       BATTLE_RESULTS=str(run.evidence(role)), BATTLE_PORT=str(port))
            env.pop("BATTLE_HOST", None)
            links[role] = Channel(run, role, start_process(root, index, env))
        yield links
