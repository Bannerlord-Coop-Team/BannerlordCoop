# Battle benchmark (#4483)

A repeatable in-game measurement for battle performance changes. Every battle performance PR reports before and after
numbers from it, and a change whose target metric stays within run-to-run noise gets closed instead of merged.

## Measuring a window

Run on every process that should report, normally the dedicated server and both clients, right after the battle is
staged:

```text
coop.debug.benchmark.start field-A-01 120 C:\bench\run01 field
```

Arguments: a run id (letters, digits, dots, dashes, underscores), the window in seconds (1 to 900), an optional absolute
output folder (default `CoopBenchmark` next to the game executable) and an optional label. The process creates
`<folder>/<run id>` when the window starts, so a folder it can't write fails the start command, and writes
`<folder>/<run id>/<role>-<controller id>-<pid>.json` when the window ends. The role is `server`, `battle-host` or
`client`. Use a new run id for each run: a report left in the run folder by an earlier process makes `compare` stop
with "more than one report".

Reports carry platform user ids: the controller id in the file name, in `Process.ControllerId` and in the route
names. Redact them before posting a report publicly.

- `coop.debug.benchmark.status` reports whether a window is recording and the last report path.
- `coop.debug.benchmark.stop` ends the window early and writes the report.
- `coop.debug.benchmark.camera [height] [distance]` (client) fixes the mission camera beside the battle: level with
  the midpoint between the two sides' average positions, 80 m to the side and 50 m up by default, looking at the
  midpoint. Run it after the charge order so render cost is comparable between runs. `coop.debug.benchmark.camera off`
  gives the normal camera back.

These commands are in every build, Release included. The scenario staging below uses DEBUG-only fixture commands.

When no window is recording the instrumentation does nothing measurable: the timed call sites in
`CoopMissionController` and the traffic counters on the mission and campaign connections only read a flag (the
per-type counters also take the message's type), and `GameThread.Update` only checks its `FrameObserver` for null.
The first window turns on .NET's per-process allocation counting (`AppDomain.MonitoringIsEnabled`), which can't be
turned off again, so it stays on until the game exits; both sides of an A/B run with it on.

## What a report holds

| Section | Contents |
| --- | --- |
| `Frames` | Frame count, FPS, average, p50, p95, p99 and max frame time, measured between `GameThread` drains (one per application tick). |
| `Sections` | Calls, total ms, ms per second, average and max per call for `MovementSend` (`AgentMovementHandler.PollMovement`), `MovementApply` (the interpolator tick that moves received puppets every frame), `ActionPoll` (`AgentActionHandler.PollActionsAfterNativeTick`) and `GameThreadDrain`. Per-packet `ApplyMovement` runs inside the drain. |
| `Garbage` | Gen0, gen1 and gen2 collections, allocated bytes and bytes per second over the window. |
| `Cpu` | Process CPU seconds and percent of one core. |
| `Memory` | Working set at start and end, peak working set since the process started, private and managed heap at the end. |
| `Traffic`, `Routes` | Mission traffic, left out on the server, which is never a mission peer. Per peer and in total, sent and received: movement datagrams and bytes, reliable messages (one per message: sent before batching, received as each one comes out of a batch) and bytes, reliable packets (what went to LiteNetLib: a batch or a reliable packet) and bytes, each also per second. Sent traffic also has `ReliableDatagrams` (an estimate from packet size of what LiteNetLib puts on the wire, without resends: one per packet up to its single-packet size, 1,020 B at the 1,024 B MTU neither connection raises, otherwise `ceil(bytes / (size - 6))` fragments), `OversizedReliablePackets` (packets that fragmented), and reliable bytes per second split into `Direct` (mission peer) and `Relayed` (the serialized relay packet on the campaign connection). Received reliable packets arrive reassembled, so they have no datagram count. Received traffic covers the direct mission connection only: the server forwards relayed payloads on the campaign connection, where they can't be told apart from campaign traffic, so relayed traffic shows in the sender's `Relayed*` counts. |
| `ReceivedMessages` | Every message received, by type, and the total per second. On the dedicated server this is the battle traffic it receives. |
| `MessageTraffic` | Every message and packet sent and received, on the campaign connection and the mission peers together: per type and in total, the count, bytes, count and bytes per second, and bytes per message. Bytes are the serialized message or packet handed to the connection or taken off it, before LiteNetLib's headers, once per peer. Movement counts as `MovementPacket` or `MountMovementPacket` on both sides, with the LZ4 envelope's bytes when compression won. A message inside an aggregate counts its own bytes and the aggregate's framing counts under `AggregateMessagePacket`. A message relayed through the server counts under its own type and again inside `RelayPacket`, and the server counts each payload it forwards as a sent `RelayPacket`. On the dedicated server this is all of its traffic. |
| `MissionStart`, `MissionEnd` | In mission, battle host, active agents, agents this process owns, scene. |
| `Process`, `Window` | Role, controller id, build configuration, version (with commit), runtime, window start, end and length. |

## Recording animation evidence (Debug)

Create `C:\bench\run01` before recording. Get up to eight network IDs from the fixture reply or the lookup
below. Replace the example IDs with the same comma-separated IDs on both clients.

On the owner, run the lookup if needed and start the trace.

```text
coop.debug.movement.controller_agents testclient
coop.debug.battle.animation_trace start C:\bench\run01\owner.json 07787bc3-6b23-4f44-9f5f-0e6938178e0f,36692dd7-ce35-468b-b0f7-4c039578d4ce
```

On the observer, start the trace.

```text
coop.debug.battle.animation_trace start C:\bench\run01\observer.json 07787bc3-6b23-4f44-9f5f-0e6938178e0f,36692dd7-ce35-468b-b0f7-4c039578d4ce
```

After the scenario, run `coop.debug.battle.animation_trace stop` on both clients.

| Field | Contents |
| --- | --- |
| `startUtc`, `durationMilliseconds` | UTC start of the capture and its length. Each `samples`, `reactions` and `sentActions` row has a `milliseconds` offset from `startUtc`. |
| `samples` | Post-native action names and progress for both channels, plus crouch, walk, speed, position and health. |
| `reactions` | Native collision and removal callbacks involving the selected agents. |
| `sentActions` | Selected agents' transmitted bytes per channel, guard state, equipment revision and sequence. |
| `sentActionPackets`, `sentActionPacketBytes` | Number of action packets serialized by this process and their total payload bytes. |
| `locomotionChannelCounts`, `locomotionChannelBytes` | Per-channel snapshot counts and serialized field bytes for named on-foot locomotion. These totals exclude packet framing and empty actions. |
| `truncated` | A trace reached its row limit. Discard the trace when this is true. |
| `packetReadError` | The byte reader rejected a packet. Discard the trace when this field is set. |

Align the two traces by adding each row's `milliseconds` to its file's `startUtc`. A sampled hit or stagger can
appear in `samples` even if the peer misses the native hit callback. Use `MessageTraffic` from a benchmark window
over the same exercise for message counts and rates, including movement and received packets.

## Comparing runs

`tools/BattleBenchmark` reads run sets: a folder with one subfolder per run, each holding that run's reports.

```text
dotnet run --project tools/BattleBenchmark -- compare <baseline-runs> <candidate-runs> [--all] [--filter <regex>] [--out compare.md]
dotnet run --project tools/BattleBenchmark -- summary <runs> [--all] [--filter <regex>]
```

`compare` prints one Markdown table per process role: each metric's baseline and candidate mean ± standard deviation
[min, max], the delta and the delta in percent. The verdict is `separated` only when every candidate run lies above,
or every one below, every baseline run; otherwise the change is `within noise`. With fewer than 3 runs on either side
it says `too few runs`. Without `--all` it shows the headline metrics only; `--filter` narrows every table, the
per-type one included. After those tables, "Bytes per message type"
has one table per process role and direction: each type's bytes per second (mean ± spread, delta, verdict), messages
per second and bytes per message, largest change first. That is where a bandwidth change shows: the bytes per message
of the type it touches, times its rate. `summary` prints one set's mean and spread, for posting baseline numbers.

What the field scenario can show, from an A/A run (six runs of one development build, 2026-11-07):

- The clients' frame rate is capped at 30 on the bench, so the median frame is 33.3 ms in every run and
  `FramesPerSecond` and `P50Ms` don't move. Compare `P95Ms` and `P99Ms`, CPU, the sections and allocations instead.
- Run to run, frame P95 and P99 varied 1-4%, client CPU 2-4%, the hot-path sections 10-14% (client `GameThreadDrain`
  20%), and traffic and allocations 6-18%. A change has to move its metric further than that to come out `separated`.
- With 3 runs a side, any one metric comes out `separated` by chance one time in ten, so judge a change by the metric
  it targets, not by whichever rows happen to separate.

## Scenarios

Both use a dedicated server and two clients (`testclient` hosts the battle, `testclient2` joins), started from the same
save every run. The local runner that stages them, builds both sides and alternates A/B runs is documented with it
(`coop-live-orchestration/perf-bench/README.md` on the bench machine); any harness that can send console commands can
run the same steps.

Field battle, about 1,000 agents, on the bench save, where `looters_1` is the looter party testclient attacks
(`coop.debug.mobileparty.list` lists the parties in another save):

```text
server:  coop.debug.set_time_mode Pause force-live-test
server:  coop.debug.map_event.bandit_attack_fixture_prepare testclient looters_1
server:  coop.debug.mobile_party.large_battle_roster_begin looters_1 testclient 450 imperial_legionary imperial_legionary
server:  coop.debug.map_event.late_join_mode_fixture testclient testclient2
server:  coop.debug.map_event.late_join_mode_join, then late_join_mode_enter once testclient is in the mission
clients: coop.debug.map_event.late_join_mode_begin_field_battle
clients: coop.debug.map_event.late_join_mode_disable_dying
clients: coop.debug.battle.charge_owned_formations
clients: coop.debug.benchmark.camera
all:     coop.debug.benchmark.start field-A-01 120 C:\bench\run01 field   (10 s after the charge)
```

The host owns the looters' and its own troops, about 95% of the agents, like the #3252 runs. Dying is turned off on
both clients after the battle starts, because vanilla `DeploymentMissionController` turns it back on when deployment
finishes. Each client applies the blows to the agents it owns, so both need it. With it, the active count stayed at
1,015 from start to end in all 12 windows of the 2026-11-07 runs; without it, half the agents had died or fled by the
end of a 120 s window. `MissionStart` and `MissionEnd` in the report show whether the load held: a window whose active
agents fell by more than 10% didn't measure a steady battle.

Siege of Danustica (`town_ES1`, garrison id from `coop.debug.town.info Danustica`): the garrison gets 450
`imperial_archer` and testclient 450 `imperial_recruit` through `large_battle_roster_begin <garrison id> testclient 450
imperial_archer imperial_recruit`; `coop.debug.siege.start town_ES1 <lord party id>` starts an AI siege, `join_players
town_ES1 2 declare-missing-wars` adds both players to the attackers, `prepare_ladders_only town_ES1` and `assault
town_ES1` start the assault, and each client runs `join_active_assault town_ES1` and `coop.debug.map_event.start_attack_mission`.

## Release and DEBUG

The live-test bench builds `DebugAutoConnect`, which compiles the mod's projects as `Debug`. Release numbers move the
same way for these reasons:

- `Common`, `GameInterface`, `Missions` and `Coop.Core` build with `Optimize=false` in Release too, so the battle code
  is the same IL and gets the same unoptimized JIT in both configurations. Only `Coop` (the module entry point) is
  optimized in Release.
- What differs is the `#if DEBUG` code and the log level. On the measured paths the DEBUG code is diagnostics that are
  off unless a debug command turns them on: `MissionActionDiagnostics` (`performanceEnabled` and `currentPoll` checks),
  the synthetic receive pressure in `AgentMovementHandler`, and `SiegeInteractionDebugBehavior` with its observation
  patches, which add a lookup per arrow shot and per siege-engine use in sieges. These are fixed costs that don't
  depend on the change being measured, so they shift both sides of an A/B by the same amount.
- DEBUG logs at Debug level: 33-45 `DBG` lines per second on each client in the field battle.

Measured on 2026-11-07 with 3 runs a side. DEBUG on was this branch. DEBUG off was the same code with Release's log
level and the DEBUG battle diagnostics compiled out. Every client and battle-host metric moved by less than the A/A
run-to-run standard deviation. The biggest moves were the battle host's `ActionPoll`, +5.0 ms/s (+7.7%, about half an
A/A deviation, where the `MissionActionDiagnostics` checks run), and the client's frame P95, +0.4 ms. CPU rose 1.6% on
the battle host. So DEBUG overhead is inside the noise and doesn't hide or add a difference bigger than the noise.

## Memory

A dedicated server and two DEBUG clients in a 1,015-agent field battle (the host owning about 962), sampled every 5 s:

| | Working set | Private |
| --- | --- | --- |
| battle host client | 4.4 GB | 7.2 GB |
| other client | 4.3 GB | 7.0 GB |
| dedicated server | 1.1 GB | 1.4 GB |

Together they took about 16 GB of available memory, so start a run with at least 20 GB available.
