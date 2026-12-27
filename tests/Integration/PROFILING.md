# Profiling CoopPlay

Run the same four-player session before and after a change.

```powershell
dotnet run -c Release --project tests/Integration/Runner -- --four --profile
```

The runner starts four isolated game copies on loopback. It uses campaign seed
`610260618` unless you set `COOP_TEST_SEED`. On the map and again in the first
mission, it lets the game settle for 80 host ticks, then measures 480 ticks
(about 12 seconds). Three players turn drones while the fourth watches.

Compare P0 (host) and P1–P3 (guests) separately. Each method reports the
call count, total elapsed time and 95th percentile per call. Timings include
nested calls, so adding the rows would count some work twice. For example,
`Plugin.Update` includes `Session.Tick`, which includes writing the world.

Repeat runs with the same hooks and compare the ranges. Collection counts
cover the whole game process. Sent bytes include all of that player's
connections. These headless results measure local simulation and networking.
Use a rendered game for frame rate and separate computers for live latency.

## Network changes in 0.17.11

On Windows, we used DuskersAPI 2.1.0 and the same profiling probe in four
`--no-steam --fast --four --profile` runs. The host totals cover all three
connections. Each sample lasted 480 ticks with seed `610260618`. We tested
the networking changes as 0.17.9 before combining them with the 0.17.10
workshop and command fixes.

| Measurement | 0.17.8 run 1 | 0.17.9 run 1 | 0.17.9 run 2 | 0.17.8 run 2 |
| --- | ---: | ---: | ---: | ---: |
| Map host bytes per tick | 1,262.6 | 628.4 | 628.4 | 1,262.7 |
| Map host `Session.SetSnapshot` calls | 4 | 1 | 1 | 4 |
| Map LAN reads per guest with data | 960 | 471–476 | 471–472 | 960 |
| Mission LAN reads per guest with data | 960 | 460–466 | 462 | 960 |
| Mission host bytes per tick | 1,369.6 | 1,450.4 | 1,436.5 | 1,468.3 |
| Map host ticks per second | 35.9 | 28.9 | 36.7 | 39.4 |
| Mission host ticks per second | 36.7 | 32.5 | 32.9 | 39.6 |

Idle map traffic fell 50.2% per host tick. No player resynced. Both
0.17.9 runs had lower mission tick rates in this group. The runs measure
bytes and reads per tick, and cannot establish a latency or frame rate gain.

We repeated the test without `--fast` to target 60 FPS in the test copies.
Each result below is for the host, with 0.17.8 followed by 0.17.9.

| Players | Map bytes per tick | Map Hz | Mission Hz |
| ---: | ---: | ---: | ---: |
| 2 | 406.9 → 195.5 | 38.9 → 29.7 | 38.4 → 30.1 |
| 4 | 1,262.6 → 628.4 | 36.0 → 32.3 | 30.7 → 32.6 |

Map traffic fell in both comparisons. Treat tick rates as observations on
one machine running all game copies. Mission bandwidth showed no consistent
improvement.

To check the reader separately, we ran both implementations in the same
Unity process with a temporary loopback harness. Over eight alternating
trials, median time per packet including the local send went from 35.4 to
29.5 microseconds for 82-byte inputs, from 30.0 to 29.6 for 480-byte frames
and from 27.8 to 28.5 for pairs of 1,100-byte frames.

The host still compares campaign and checkpoint bytes every three seconds
on a stable map. Once every guest has confirmed that checkpoint, up to three
identical refreshes can be skipped. Edits, pending full updates, travel and
boarding bypass this optimization. Guests keep their separate drift checks.

The receiver can read a header and its payload together, and keep any
following packets for the same connection. The LAN counts above exclude
empty polls. The dispatch limit stays at 16 packets per peer per update.
Mission traffic varies with world state and changes in frame length.
Protocol 29, the 40 Hz host schedule and the guest input rates are unchanged.

### Offline EOS allocation check

From the CoopPlay root, pass the directory containing a published
`CoopPlayEOS` folder. The helper echoes test packets locally without logging in.

```powershell
dotnet run -c Release --project tests/NetworkTests.csproj -- --eos-benchmark obj/local-install/0.17.11/stage
```

After 640 warmup packets the benchmark sends two sets of 8,192 packets in
batches of 32, checking each reply. With both versions of the helper, the
.NET 10 calling thread allocated 3,383,296 bytes per set using the 0.17.8
transport and zero measured bytes with 0.17.9. This excludes the worker
thread, helper process, Unity and live EOS traffic.

## Protocol 29 comparison

We compared CoopPlay 0.17.7 with DuskersAPI 2.0.2 against CoopPlay 0.17.8
with DuskersAPI 2.1.0 on Windows. Each run used `--no-steam --fast --four
--profile`, seed `610260618`, and a mission with six rooms and nine doors.
Times are totals over 480 ticks. Guest ranges cover all three guests.

| Measurement | Baseline 1 | Baseline 2 | Optimized 1 | Optimized 2 |
| --- | ---: | ---: | ---: | ---: |
| Map host `GameSync.CaptureFleet` (ms) | 102.55 | 86.73 | 48.12 | 64.39 |
| Mission host `WorldFrame.Write` (ms) | 393.45 | 394.33 | 246.67 | 247.60 |
| Mission host `Plugin.Update` (ms) | 943.12 | 859.38 | 666.17 | 671.67 |
| Mission guest `Plugin.Update` (ms) | 761.47–769.60 | 624.20–665.90 | 520.58–567.27 | 592.04–641.17 |
| Mission host bytes per tick | 1580.6 | 1492.8 | 1407.0 | 1549.0 |
| Mission host collections | 1 | 1 | 0 | 0 |

The host spent 37% less time writing mission frames and 41% less time
capturing map fleet state on average. Compare the whole frame because
`CaptureTo` includes encoding and the old `Capture` timer excluded `ToBytes`.
The host sustained 39.5–40.1 Hz across both stages. No player resynced.
Mission traffic varied between runs, with no clear bandwidth improvement.

To isolate slot lookups, run the following from the CoopPlay root.

```powershell
dotnet run -c Release -p:TieredCompilation=false --project tests/NetworkTests.csproj -- --benchmark
```

Each sweep looks up every slot in a stable array of 6, 32, 256 or 512
objects. Indexed sweeps include the refresh check. On .NET 10, scanning was
faster at six slots and indexing was faster at the larger sizes. Use the
game profile above to measure the combined changes on Unity's Mono runtime.

## Protocol 27 comparison

The baseline was CoopPlay 0.17.0 (`111a4f1`). Both optimized runs used the same
seed, four isolated copies, `--no-steam --profile --four --fast`, and the same
480-tick windows. Byte counts measure CoopPlay packets on loopback. Host counts
include all three connections. Guest ranges cover all three guests.

| Measurement | Baseline | Optimized 1 | Optimized 2 |
| --- | ---: | ---: | ---: |
| Map host bytes per tick | 2,009.3 | 464.3 | 464.2 |
| Map guest bytes per tick | 133.1 | 44.3–44.5 | 44.3–44.5 |
| Mission host bytes per tick | 2,381.2 | 1,381.1 | 1,428.9 |
| Map host Plugin.Update total (ms) | 173.89 | 174.77 | 173.52 |
| Map guest Plugin.Update total (ms) | 134.16–135.62 | 94.39–98.60 | 97.89–102.28 |
| Mission host Plugin.Update total (ms) | 341.30 | 323.18 | 317.86 |
| Mission guest Plugin.Update total (ms) | 270.39–274.44 | 259.73–264.32 | 259.82–280.85 |
| Mission host Protocol.WriteRevision total (ms) | 9.58 | 4.15 | 4.03 |

The host sustained 40.1 Hz on the map and 40.0 Hz in the mission with zero
resyncs in all three samples. Idle maps previously resent their manifest and
roster every tick. Guests now reuse the decoded map while continuing to apply
local transitions and checkpoints. Map and boarding traffic from guests runs
at 20 Hz with immediate sends for edits. Mission input stayed at 60 Hz.
Mission updates encode changed byte ranges once for peers with the same
previous frame. Host map time and guest mission time showed no consistent
improvement. The samples do not measure rendered FPS or live EOS latency.

## First four-player comparison

The baseline used `dfe041d` with the same timing hooks as the two optimized
runs. The starting ship had five rooms and five doors. Times are host totals
over 480 ticks, except for the row marked p95.

| Measurement | Baseline | Run 1 | Run 2 |
| --- | ---: | ---: | ---: |
| Map · Plugin.Update | 117.59 ms | 122.72 ms | 112.19 ms |
| Mission · Plugin.Update | 283.10 ms | 256.50 ms | 259.28 ms |
| Mission · Plugin.Update p95 per call | 0.644 ms | 0.617 ms | 0.623 ms |
| Mission · WorldFrame.Write | 149.98 ms | 143.17 ms | 141.94 ms |
| Mission · RoomFrame.Write | 30.84 ms | 8.32 ms | 8.52 ms |
| Mission · DoorFrame.Write | 10.27 ms | 24.29 ms | 6.55 ms |

The host sustained about 40 Hz with zero resyncs throughout. Mission update
time fell in both repeats. Map and door totals varied enough that these
samples don't establish a speedup for either. Checkpoint capture took
48–50 ms per mission sample, so the tests kept the full recovery data and
the existing checkpoint schedule.
