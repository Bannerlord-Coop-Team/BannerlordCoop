"""Build a historical co-op revision for Battle(revision=...) without switching branches."""
import argparse
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

from native.build import OUTPUT, REPO, ROOT, managed_files


def prepare(revision):
    sha = subprocess.check_output(
        ["git", "rev-parse", "--verify", "--end-of-options", revision + "^{commit}"],
        cwd=REPO, text=True).strip()
    cache = ROOT / "build/revisions"
    cache.mkdir(parents=True, exist_ok=True)
    destination = cache / sha[:8]
    if destination.exists():
        if (destination / "revision.txt").read_text().strip() != sha:
            raise ValueError(f"Different revision already prepared in {destination}")
        managed_files(destination)
        return sha

    # A short temporary checkout avoids long MSBuild paths in linked worktrees.
    with TemporaryDirectory() as temp, TemporaryDirectory(dir=cache) as staging:
        archive = Path(temp) / "source.tar"
        subprocess.run(["git", "archive", "-o", archive, sha, "source", "deploy", "Deploy.targets",
                        "tools/BattleBenchmark", "AGENTS.md", "doc/CodeStyle.md"], cwd=REPO, check=True)
        subprocess.run(["tar", "-xf", archive], cwd=temp, check=True)
        subprocess.run(["dotnet", "build", "source/E2E.Tests/E2E.Tests.csproj", "-c", "Release",
                        "-p:ModName="], cwd=temp, check=True)
        bundle = Path(staging) / "bundle"
        bundle.mkdir()
        for name, source in managed_files(Path(temp) / OUTPUT).items():
            shutil.copy2(source, bundle / name)
        (bundle / "revision.txt").write_text(sha)
        bundle.rename(destination)
    return sha


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("revision", help="Locally available commit, tag or branch")
    print(prepare(parser.parse_args().revision))
