# GeosPerfBench

A BepInEx plugin and scripts that measure GeosPerformance on LEGION. They load a copy of a save in a separate r2modman profile (`GeosPerfBench`, copied from `DSP2026` on first run), drive the camera along fixed paths, and write frame times. Saving is blocked, and the save copy lives in `~/.cache/tmp/geosperf/saves`, outside the game's save folder.

```sh
# Build GeosPerformance, copy a save once, then compare every feature on and off on every camera path.
dotnet build -c Release ../GeosPerformance.csproj
SAVE=5.NYCSphere.2026-11-27 ./run.sh ~/.cache/tmp/geosperf/runs/setup 'quit'
FREEZE=true UNCAPPED=true ./suite.sh ~/.cache/tmp/geosperf/runs/frozen
UNCAPPED=false ./suite.sh ~/.cache/tmp/geosperf/runs/vsync
```

The game runs fullscreen on the desktop, so it takes over the screen while a session runs.

- `FREEZE=true` stops the simulation, so the sun stays still and runs repeat to within 0.1 fps. Without it, the day/night cycle shifts frame rates by 10–15% within a few minutes; `suite.sh` alternates on and off runs so both see the same drift.
- `UNCAPPED=true` turns off VSync and the frame cap during runs to show headroom; `false` measures what the player sees.
- `ON` and `OFF` replace the commands that switch features on and off, for example to compare against only the culling: `OFF='static GeosPerformance.EntityCulling Enabled false;static GeosPerformance.ShadowCounts Enabled false'`. `PATHS` replaces the camera paths.
- Live runs (without `FREEZE`) are what the player sees. The game turns sun shadows off on the night side, so frame rates move with the time of day.

`run.sh OUT 'COMMANDS' [GeosPerformance.dll]` runs a single session. Commands, separated by `;`:

| Command                                                         | Effect                                                                                                                                                          |
| --------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `bench NAME SECONDS [PITCH DIST]`                               | 5 s warmup, then records frames. The path is the part of `NAME` before `-`: `rts`, `flick`, `planet`, `planetnear`, `fly`, `idle`.                              |
| `freeze true\|false`                                            | Stop or resume simulation ticks.                                                                                                                                |
| `rts YAW PITCH DIST`                                            | Set the RTS camera.                                                                                                                                             |
| `capture NAME`                                                  | Save a screenshot. With `freeze true` and `static UnityEngine.Time timeScale 0`, two captures of the same view match to within 1/255 apart from blinking signs. |
| `static TYPE FIELD VALUE`                                       | Set a static field or property, e.g. `static GeosPerformance.CargoCulling Enabled false`.                                                                       |
| `fm FIELD VALUE`, `gpui FIELD VALUE`                            | Set a field on the local `FactoryModel` or its `GPUInstancingManager`, e.g. `fm disableCargos true`.                                                            |
| `fx`, `msaa`, `shadow`, `res`, `minimap`                        | Change graphics for the session. `shadow 1` turns sun shadows off; the game's auto mode is 2.                                                                   |
| `rend NAME true\|false`, `comp NAME true\|false`, `camoff NAME` | Turn scene renderers by name prefix (`_` for spaces), main-camera components, or cameras on and off.                                                            |
| `uncap`                                                         | Turn off VSync and the frame cap outside a run, for `prof`.                                                                                                     |
| `prof NAME FRAMES [FILTER]`                                     | Average every Unity profiler counter whose name contains `FILTER` (use `Frame` for GPU frame time) into `NAME-prof.txt`.                                        |
| `deep true\|false`                                              | Add the game's own main-thread profiler, per scope, to each run's summary.                                                                                      |
| `time TYPE METHOD`                                              | Add the time per frame spent in a main-thread method to each run's summary.                                                                                     |
| `entities NAME`, `entsizes`                                     | Write what each building renderer drew last frame, or each model's mesh bounds and culling height.                                                              |
| `entsnap NAME`, `entcompare A B`                                | Read back every building batch's instance list, and compare two snapshots, e.g. with GeosPerformance's building culling off and on.                             |
| `entshadow N`                                                   | Set how many submeshes of every building batch cast shadows.                                                                                                    |
| `queues`, `cams`, `globals`, `threadinfo`, `threads N`          | Write material render queues, cameras, shadow cascade shader globals, or the game's thread settings; set its simulation thread count.                           |
| `status`, `wait SECONDS`, `quit`                                |                                                                                                                                                                 |

Each run writes `NAME-summary.txt` and `NAME-frames.csv`. The summary has fps, 1% low and percentiles; GPU, main-thread and render-thread frame times; main-thread time between Update, LateUpdate, each camera and the end of the frame; GeosPerformance culling statistics; and the game's CPU timings, which stop updating while frozen.
