# Battle Lab

Use Battle Lab to reproduce movement, collision and damage issues across isolated headless missions. One Python test drives a battle host and its clients. Each runs the same native module. Python sends commands over standard streams. Gameplay travels over a separate UDP link using co-op messages and selected production handlers.

The host participates in this battle. The campaign server, deployment UI, matchmaking and full campaign lifecycle are outside the lab. Use rendered clients for UI acceptance.

## Pick the smallest test

Run these PowerShell commands from the BannerlordCoop root.

| Question | Test |
| --- | --- |
| Does the Python runner handle commands, cleanup and evidence correctly? | Runner tests need only Python 3.12+ |
| How does a known delay affect the rider position when a hit arrives? | [Managed timing cases](../../source/E2E.Tests/Services/Missions/BattleChargeTimingTests.cs) use a virtual clock and mocked engine |
| Does the real engine make contact, move an agent or apply damage? | Native missions require the private inputs below |

```powershell
Push-Location tools/BattleLab
python -m unittest discover -s tests -v
Pop-Location

dotnet test source/E2E.Tests/E2E.Tests.csproj -c Release -p:ModName= --filter FullyQualifiedName~BattleChargeTimingTests
```

## Run a native mission

1. Use Windows with Python 3.12+, a .NET SDK supporting `--artifacts-path`, .NET 6 runtime, and the repo's usual `BANNERLORD_DIR`. Docker Desktop must be running with Linux x64 containers and Compose for the default backend.
2. Log in to the private engine image (see [Get engine access](#get-engine-access)). Docker runs pull the digest pinned in `containers/engine-image.txt` and need no dedicated server checkout.
3. Windows runs, and Docker runs with `BATTLE_SERVER_ROOT` set, use a prepared `BannerlordCoop.DedicatedServer` checkout instead. Battle Lab looks for it beside **this checkout** unless `BATTLE_SERVER_ROOT` gives its absolute path. It needs `source/DedicatedServer.StartupHook` and `.stage-win/engine` with Native, SandBoxCore, schemas and the Windows campaign assembly. Docker also needs `Linux64_Shipping_Server`, `EULA.txt` and `LICENSE.txt`. Use matching game versions. A source checkout alone lacks these licensed inputs.
4. Build the current checkout after every co-op change. The managed test above also builds these inputs. No game deployment is needed.

```powershell
dotnet build source/E2E.Tests/E2E.Tests.csproj -c Release -p:ModName=
Set-Location tools/BattleLab
python -m unittest -v tests.battles.BattleChecks.test_delayed_hit
```

Run the remaining commands from this directory. The smoke test launches a rider and victim and checks that exactly one delayed charge lands. For a private Windows engine run, set `$env:BATTLE_WINDOWS = '1'` before running the smoke test and `Remove-Item Env:BATTLE_WINDOWS` afterward. Windows needs the staged Windows runtime and serializes sessions. The concurrent sessions test always uses Docker.

### Get engine access

`ghcr.io/bannerlord-coop-team/battle-lab-engine` is a private package because it holds TaleWorlds dedicated server files. People with a role on this repository can pull it. Supporters need a maintainer to grant them read access (see [Publish the engine image](#publish-the-engine-image)).

1. Create a [classic personal access token](https://github.com/settings/tokens/new?scopes=read:packages) with only `read:packages`. GHCR does not accept fine-grained tokens.
2. With the token in `$env:GHCR_TOKEN`, log in once. Docker Desktop keeps the credential.

```powershell
$env:GHCR_TOKEN | docker login ghcr.io -u YOUR_GITHUB_USERNAME --password-stdin
```

The first Docker run pulls the pinned digest and unpacks it under `build/engine`. `run.json` records it as `engine`. A `denied` error means the account lacks access or the token lacks `read:packages`. Keep the image and unpacked files to yourself, and don't push or share them.

### Publish the engine image

Maintainers republish after the dedicated server or game version changes. Log in with a token that has `write:packages`, then point `BATTLE_SERVER_ROOT` at a prepared dedicated checkout, here the default sibling:

```powershell
$env:BATTLE_SERVER_ROOT = (Resolve-Path ..\..\..\BannerlordCoop.DedicatedServer).Path
python publish.py ds-cc45078b
Remove-Item Env:BATTLE_SERVER_ROOT
```

- Name the tag after the dedicated checkout's short commit. The script builds the startup hook, copies the Docker inputs, pushes the tag and writes its digest to `containers/engine-image.txt`. Commit that file so everyone runs the same engine.
- Only `benchmark_battle_11` is included by default. Add `--scene <name>` once per extra scene that a test passes to `Battle(scene=...)`. A missing scene fails as a missing dedicated server input.
- In the [package settings](https://github.com/orgs/Bannerlord-Coop-Team/packages/container/battle-lab-engine/settings), keep visibility **Private** and keep **Inherit access from source repository** on for developers. Grant supporters **Read** through a team under **Manage access**. Removing someone stops future pulls, but they keep images they already pulled.

### Full native suite

```powershell
python prepare.py 33fef3a8
python -m unittest -v tests.battles tests.combat tests.sessions
```

Three controls in [battles.py](tests/battles.py) use a pre-fix commit. Preparation needs Git, tar and the commit in local history. It builds an archive in a temporary directory and caches the output under `build/revisions`. It leaves the working tree and live game alone. If a Release restore fails on a Scriban advisory, see [repository build guidance](../../AGENTS.md#environment-build--logs).

By default `Battle()` reads this checkout's `source/E2E.Tests/bin/Release/net6.0`. For comparisons, use `Battle(revision="33fef3a8")` after preparation or pass `binaries=` with another build's absolute output directory. A missing historical build fails instead of falling back to your local build.

## Write a scenario

Add a method to the closest scenario module or create a new module in `tests` and run it explicitly with `python -m unittest -v`. Reserve `test_*.py` for engine-free discovery. Keep setup, actor roles and pass criteria in the test.

```python
from battle import Battle

with Battle(clients=2) as battle:
    driver, witness = battle.clients
    battle.spawn(1, "imperial_recruit", driver, 573.026, 573.908)
    start = witness.inspect(1)["x"]
    driver.advance(1, speed=2, duration=3)
    driver.wait(3.2)
    assert witness.inspect(1)["x"] > start + 3
```

- `battle.peers` starts with `battle.host`. Spawn matching copies before moving. Use `defender=True` for an opponent. Send commands serially per session.
- `forward` uses native physics. `advance` scripts motion along +X. Either accepts multiple actor IDs for a shared start frame. Horses can coast after input ends.
- [Combat tests](tests/combat.py) show `melee`, `shoot` and `block` on owned foot agents. Guard coverage is local. Check attacker contacts and victim-owner damage separately with `snapshot()` and `battle.health(2)`.
- `driver.conditions(delay_ms=1500, cutoff=2.65)` delays reliable sends and stops unreliable sends 2.65 mission seconds after the first unreliable send. Clear with `driver.conditions()`. Use `capture` and `resend` to deliver an old pose.
- Input acceptance precedes its effect. Wait in mission seconds for contact and delayed delivery. Context exit finishes and checks every peer. Use `battle.finish()` for final snapshots. Pending delayed messages fail the run.

## Diagnose a failure

Open the printed `battle.directory` under `results`. Check `run.json` for scene, peers, build digest, engine source and staging waits. The revision is null for local binaries. Match `commands.jsonl` to `timing.jsonl` by role and ID. Compare controller timestamps across peers, since mission clocks advance independently.

Inspect `peers/<role>/engine.log`, `trace.csv` and `result.json`. Compare received `samples` and `sequence` with accepted `targetX` to distinguish arrival from application. An interrupted run can leave partial evidence. Engine completion alone does not pass a scenario.

Keep generated builds, Docker images, logs and licensed assets local. Only commit the test source.
