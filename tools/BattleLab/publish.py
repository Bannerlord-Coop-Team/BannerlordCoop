"""Publish a dedicated checkout's Docker inputs as the private engine image and pin it."""
import argparse
import json
from pathlib import Path
import subprocess

from containers import engine, image
from native.build import ROOT, build_hook, mirror, server_root


def publish(tag, scenes):
    """Build, push and pin the engine image, returning its digest reference."""
    server = server_root()
    files = {source: server / source for source in engine.select(server, scenes)}
    files[image.HOOK] = build_hook(server)
    context = ROOT / "build/engine-image"
    mirror(context / "engine", files)
    name = f"{image.REPOSITORY}:{tag}"
    subprocess.run(["docker", "build", "--file", ROOT / "containers/Engine.Dockerfile",
                    "--tag", name, context], check=True)
    subprocess.run(["docker", "push", name], check=True)
    digests = json.loads(subprocess.check_output(
        ["docker", "image", "inspect", "--format", "{{json .RepoDigests}}", name], text=True))
    reference = next(d for d in digests if d.startswith(image.REPOSITORY + "@"))
    image.PIN.write_text(reference + "\n")
    return reference


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag", help="Version tag, such as v1.5.7-ds-cc45078b")
    parser.add_argument("--scene", action="append", default=["benchmark_battle_11"],
                        help="Another native scene to include besides the default; repeatable")
    arguments = parser.parse_args()
    print(publish(arguments.tag, arguments.scene))
