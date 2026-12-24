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
