"""Stage only the Linux runtime, core modules and requested native scene."""
import json
import subprocess
from pathlib import Path

from native.build import ROOT, mirror, build_module, install_module


PLATFORM = "Linux64_Shipping_Server"


def stage(server: Path, destination: Path, scene: str, coop: Path) -> None:
    """Mirror the dedicated checkout's inputs into the sandbox's private build context."""
    linux = server / PLATFORM
    assets = server / ".stage-win/engine"
    native = assets / "Modules/Native"
    scene_dir = native / "SceneObj" / scene
    # The Linux depot does not include the platform-independent campaign assembly.
    campaign = assets / "bin/Win64_Shipping_Server/TaleWorlds.CampaignSystem.dll"
    for path in (linux / "TaleWorlds.Starter.DotNetCore.Linux.dll", linux / "libGame.so",
                 campaign, native / "SubModule.xml", scene_dir / "scene.xscene",
                 assets / "Modules/SandBoxCore/SubModule.xml", assets / "XmlSchemas"):
        if not path.exists():
            raise FileNotFoundError(f"Missing dedicated server input: {path}")

    files = {
        Path("bin") / PLATFORM / campaign.name: campaign,
        Path("EULA.md"): server / "EULA.txt",
        Path("LICENSE.txt"): server / "LICENSE.txt",
    }
    # No watchdog, web panel frontend, or desktop runtime is needed for a headless mission.
    for pattern in ("*.dll", "*.so", "*.runtimeconfig.json"):
        for path in linux.glob(pattern):
            files[Path("bin") / PLATFORM / path.name] = path

    # The .NET host otherwise prefers its .NET 6 framework assemblies, including
    # an Immutable too old for protobuf-net. Use the selected build's SDK metadata.
    deps = json.loads((coop / "E2E.Tests.deps.json").read_text(encoding="utf-8-sig"))
    framework = deps["runtimeTarget"]["name"]
    assemblies = {}
    for package in deps["targets"][framework].values():
        for asset, metadata in package.get("runtime", {}).items():
            name = Path(asset).name
            if name.startswith(("System.", "Microsoft.Bcl.")) and name.endswith(".dll"):
                files[Path("bin") / PLATFORM / name] = coop / name
                assemblies[name] = metadata

    for folder in ("Parameters", "XmlSchemas", "Modules/SandBoxCore", "Modules/Native"):
        for directory, children, names in (assets / folder).walk():
            if directory == native / "SceneObj":
                children[:] = [scene]
            for name in names:
                path = directory / name
                files[path.relative_to(assets)] = path

    mirror(destination, files)

    # As in the dedicated launcher, the starter manifest must list the entire
    # engine bin except the web panel's private Roslyn copy.
    engine = destination / "bin" / PLATFORM
    for dll in sorted(engine.glob("*.dll")):
        if not dll.name.startswith("Microsoft.CodeAnalysis"):
            assemblies.setdefault(dll.name, {})
    starter = "TaleWorlds.Starter.DotNetCore.Linux"
    project = starter + "/1.0.0"
    manifest = {"runtimeTarget": deps["runtimeTarget"], "targets": {framework: {project: {"runtime": assemblies}}},
                "libraries": {project: {"type": "project", "serviceable": False, "sha512": ""}}}
    (engine / (starter + ".deps.json")).write_text(json.dumps(manifest))


def build(server, coop, run):
    context = ROOT / "build/container"
    stage(server, context / "engine", run.scene, coop)
    build_module(context / "engine/bin" / PLATFORM, coop, run.directory / "build.log")
    install_module(context / "module", PLATFORM)
    image_id = run.directory / "image.id"
    command = ["docker", "build", "--file", ROOT / "containers/Dockerfile",
               "--tag", "battle-lab:local", "--iidfile", image_id, context]
    log = run.directory / "docker-build.log"
    with log.open("wb") as stream:
        status = subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT)
    if status.returncode:
        raise SystemExit(f"Image build failed. See {log}")
    return image_id.read_text().strip()
