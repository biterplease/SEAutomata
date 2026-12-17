# Pathfinding benchmark

Every change to the pathfinder (src/Automata/Pathfinding) is benchmarked and compared with the last run here.
Run: `dotnet run -c Release --project tests/Automata.Benchmarks -- --label "what changed"` (appends a section; exit code 1 when a scenario got more than 10% (and 0.05 ms) slower, or its answer changed; changed work counts are shown).

Scenarios: `tests/Automata.Simulation/Scenarios.cs`, each planned on a fresh planner and scene (nothing cached), queued searches run inline and timed as `search ms`. Times are medians over the runs; `total` = main thread + search. `alloc KB`: allocated while planning (the scene build excluded). Compare runs from the same machine only.

In-game numbers (PERF build): the RouteStats CSVs in `%APPDATA%\SpaceEngineers\Storage\Automata_Automata`.

## 2026-12-17 11:02 `biter/refactor@e1d7797` - baseline: pathfinder in core

30 runs per scenario, Microsoft Windows 10.0.26300, 24 logical CPUs.

| scenario | result | total ms | total p95 | main ms | search ms | alloc KB | checks | rays | blocks | waypoints | length m | vs last |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| open-space | Direct | 0.003 | 0.005 | 0.003 | 0.000 | 56 | 8 | 0 | 0 | 0 | 120.0 | new |
| wall | Detour | 0.057 | 0.072 | 0.057 | 0.000 | 48 | 131 | 0 | 87 | 3 | 141.1 | new |
| rotated-wall | Detour | 0.354 | 0.375 | 0.354 | 0.000 | 48 | 150 | 0 | 1585 | 3 | 146.4 | new |
| hangar-in | Direct | 0.005 | 0.007 | 0.005 | 0.000 | 48 | 5 | 0 | 0 | 0 | 60.0 | new |
| hangar-round | Detour | 37.870 | 41.458 | 0.471 | 37.389 | 2975 | 295 | 0 | 1655 | 9 | 112.6 | new |
| enclosed | Blocked | 50.432 | 50.699 | 0.404 | 50.026 | 3088 | 256 | 0 | 1356 | 0 | 60.0 | new |
| asteroid | Detour | 0.309 | 0.345 | 0.309 | 0.000 | 56 | 106 | 119 | 0 | 11 | 284.5 | new |
| asteroid-field | Detour | 0.295 | 0.356 | 0.295 | 0.000 | 64 | 155 | 68 | 0 | 17 | 675.9 | new |
| station-clutter | Detour | 8.158 | 8.396 | 0.340 | 7.809 | 1784 | 365 | 0 | 410 | 1 | 324.7 | new |

Machine not idle (OBS, a dedicated server, Steam, VS Code running; CPU ~11%). `enclosed` is bound by the 50 ms search budget (gives up as designed); `hangar-round` uses ~38 of its 50 ms.

## 2026-12-17 11:11 `biter/refactor@f4b5520` - baseline (rerun)

30 runs per scenario, Microsoft Windows 10.0.26300, 24 logical CPUs.

| scenario | result | total ms | total p95 | main ms | search ms | alloc KB | checks | rays | blocks | waypoints | length m | vs last |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| open-space | Direct | 0.003 | 0.003 | 0.003 | 0.000 | 56 | 8 | 0 | 0 | 0 | 120.0 | +7% |
| wall | Detour | 0.056 | 0.061 | 0.056 | 0.000 | 48 | 131 | 0 | 87 | 3 | 141.1 | -2% |
| rotated-wall | Detour | 0.342 | 0.349 | 0.342 | 0.000 | 48 | 150 | 0 | 1585 | 3 | 146.4 | -4% |
| hangar-in | Direct | 0.004 | 0.006 | 0.004 | 0.000 | 48 | 5 | 0 | 0 | 0 | 60.0 | -16% |
| hangar-round | Detour | 35.738 | 36.154 | 0.454 | 35.251 | 2975 | 295 | 0 | 1655 | 9 | 112.6 | -6% |
| enclosed | Blocked | 50.412 | 50.441 | 0.388 | 50.023 | 3582 | 256 | 0 | 1356 | 0 | 60.0 | 0% |
| asteroid | Detour | 0.160 | 0.178 | 0.160 | 0.000 | 56 | 106 | 119 | 0 | 11 | 284.5 | -48% |
| asteroid-field | Detour | 0.187 | 0.195 | 0.187 | 0.000 | 64 | 155 | 68 | 0 | 17 | 675.9 | -37% |
| station-clutter | Detour | 5.111 | 5.462 | 0.219 | 4.887 | 1784 | 365 | 0 | 410 | 1 | 324.7 | -37% |

Quieter machine (dedicated server and VS Code only; CPU ~8%): this is the reference baseline, the 11:02 run was slowed by load. No code change since 11:02, so the differences are machine noise. `enclosed` allocations vary with how much it gets done in its 50 ms budget.
