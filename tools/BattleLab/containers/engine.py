"""Stage only the Linux runtime, core modules and requested native scene."""
import json
import subprocess
from pathlib import Path

from native.build import ROOT, mirror, build_module, install_module


PLATFORM = "Linux64_Shipping_Server"
ASSETS = Path(".stage-win/engine")


def select(server: Path, scenes) -> dict[Path, Path]:
    """Map each dedicated checkout input of a Docker run, by checkout path, to its engine path."""
    linux = Path(PLATFORM)
    native = ASSETS / "Modules/Native"
    # The Linux depot does not include the platform-independent campaign assembly.
    campaign = ASSETS / "bin/Win64_Shipping_Server/TaleWorlds.CampaignSystem.dll"
    for path in (linux / "TaleWorlds.Starter.DotNetCore.Linux.dll", linux / "libGame.so",
                 campaign, native / "SubModule.xml", ASSETS / "Modules/SandBoxCore/SubModule.xml",
                 ASSETS / "XmlSchemas", Path("EULA.txt"), Path("LICENSE.txt"),
                 *(native / "SceneObj" / scene / "scene.xscene" for scene in scenes)):
        if not (server / path).exists():
            raise FileNotFoundError(f"Missing dedicated server input: {server / path}")

    inputs = {
        campaign: Path("bin") / PLATFORM / campaign.name,
        Path("EULA.txt"): Path("EULA.md"),
        Path("LICENSE.txt"): Path("LICENSE.txt"),
    }
    # No watchdog, web panel frontend, or desktop runtime is needed for a headless mission.
    for pattern in ("*.dll", "*.so", "*.runtimeconfig.json"):
        for path in (server / linux).glob(pattern):
            inputs[linux / path.name] = Path("bin") / PLATFORM / path.name

    for folder in ("Parameters", "XmlSchemas", "Modules/SandBoxCore", "Modules/Native"):
        for directory, children, names in (server / ASSETS / folder).walk():
            if directory == server / native / "SceneObj":
                children[:] = [scene for scene in children if scene in scenes]
            for name in names:
                relative = (directory / name).relative_to(server)
                inputs[relative] = relative.relative_to(ASSETS)
    return inputs


def stage(server: Path, destination: Path, scene: str, coop: Path) -> None:
    """Mirror the dedicated inputs and the build's framework assemblies into the private build context."""
    files = {target: server / source for source, target in select(server, [scene]).items()}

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


def build(server, hook, coop, run):
    """Build the local run image from the dedicated inputs, startup hook and co-op build."""
    context = ROOT / "build/container"
    stage(server, context / "engine", run.scene, coop)
    mirror(context / "hook", {Path(hook.name): hook}, refresh=True)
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
