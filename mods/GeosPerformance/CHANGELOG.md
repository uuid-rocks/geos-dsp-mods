# @repo/dsp-mod-geosperformance

## 0.2.0

### Minor Changes

- 35d6472: feat: add Render Scale, which renders the world below the screen resolution while the UI stays sharp
  
  Lowering Video Resolution to gain frames per second blurs the UI, because the monitor stretches the whole image. Render Scale keeps the window at the screen resolution and renders the main camera into a smaller texture, which is stretched to the screen before the UI camera draws. The texture is the camera's target only from its pre-cull until the next camera that draws to the screen, so mouse picking and other screen-space math in game code still see the screen. The game's screenshots and save thumbnails, which render the main camera into their own textures, are left alone.
  
  The setting is a slider under Video Resolution in the game's video settings, applied with Apply, reset with Cancel or Restore Page Settings, and also stored as `RenderScale` in the config. At 100% the image matches the game's own rendering.
  
  With 4x MSAA on a 2560×1600 screen, the busiest views ran at 86 fps at a 1920×1280 Video Resolution, 56 fps at 2560×1600, and 95 fps at 2560×1600 with Render Scale at 67%. Drawing the UI camera at 2560×1600 instead of 1920×1280 costs about 0.45 ms of GPU time.
  
  `bench/` gains `MODES` and `ROUNDS` for comparing any number of setups, commands that drive the settings window and set plugin settings, an idle inhibitor so the display turning off no longer stalls a run, and restores the shared `options.xml` after each session.

### Patch Changes

- bba32a0: chore: move misplaced comments and docstrings onto the lines they explain
- 2fe3fbc: docs: describe Render Scale conflicts in plain terms in the README and say how to recover from one
- a03188e: docs: recommend the game's Event Waiting thread frame waiting strategy in the README
  
  With the default Mixed Waiting, each of the game's 23 worker threads spins for up to 6,000 `SpinWait(32)` rounds after every frame barrier before it sleeps, and used 40–50% of a core on LEGION. The main thread shares those cores, so its non-simulation work took 20–200% longer while the simulation ran than while it was frozen. Event Waiting raised live frame rates on the 50,000-building save from 67 to 91 fps (zoomed-out RTS) and 76 to 104 fps (flying), with ticks still at 60 per second and the tick itself no slower.
  
  `bench/` gains `barrier` to set the game's waiting strategy and `optthreads` to open the Advanced multithreading panel.
- ee3c350: docs: link the README to the How GeosPerformance works page
- 192b560: docs: recommend binding the game's threads to P-cores on Intel hybrid CPUs in the README
  
  With Event Waiting on, changing the worker count anywhere from 6 to 23 moved frame rates by less than 2 fps. The game's Auto binding lets every thread run on any of the i7-13700HX's 24 logical processors, efficiency cores included. Binding the main thread exclusively to the first P-core and each worker to a P-core raised frame rates from 96 to 102 fps (zoomed-out RTS) and 108 to 115 fps (flying) on the 50,000-building save, with ticks still at 60 per second. `taskset` showed that Proton applies the binding.
  
  `bench/` gains `affinity` to set the game's thread binding.
  
  The README now covers only what a player needs to choose and use each feature: the list of main-thread optimizations, the hardware behind each measurement, the explanation of why each game setting helps, and the note about text that floats in the world moved out of it.
- d20c1ec: docs: lead the README with player benefits instead of game internals

## 0.1.0

### Minor Changes

- e6f0ee0: feat: cull buildings on worker threads and draw shadow casters only in the cascades they reach
  
  In live play the main thread, not the GPU, limited the frame rate once belts and items were culled.
  
  - Buildings: the game culls them with a compute shader and then submits every LOD batch in the camera, depth and shadow passes even when it is empty. GeosPerformance runs the same test on worker threads, matched instance for instance against the disassembled kernel, and skips empty batches. The job starts in Update, because the game draws buildings in LateUpdate before the camera moves for the frame.
  - Shadows: each caster's shadow is tested against Unity's cascade spheres, read back from the previous frame. Instances are ordered by the nearest cascade they reach, and light command buffers copy each cascade's instance count into the draw's arguments before the cascade and restore it afterwards. Unity still draws the casters, so bias and depth match. Batches whose shadows reach no cascade skip the shadow passes.
  - Mouse picking: a bounding-sphere test runs before each box raycast. The game tests every collider in the physics blocks under the cursor each tick, about 7,000 in this factory.
  - Animation and sign pools are uploaded up to their cursors and only after a tick, instead of in full every frame.
  - Belts are culled with cached bounding spheres. Belt, item and building culling run as separate worker jobs with one wake, and waiting for them never sleeps, since Sleep(1) can stall for over a millisecond under Wine.
  
  `bench/` gains a fly path, GPU and main-thread frame timing, the game's own profiler totals, method timers, per-pass GPU timing and a check that compares the culled building lists against the game's shader.
- 18a106a: feat: add GeosPerformance, which draws only the belts and items on belts that the camera can see
  
  The game draws every belt and every item on a belt across the planet in the camera pass and in all four shadow cascades. GeosPerformance culls them on worker threads against the camera view and the planet's horizon, keeps the ones whose sun shadows fall into view, and draws items more than about 120 m away (past the third shadow cascade) without shadows.
  
  Culling starts in Update, after the frame's simulation ticks, using the previous frame's camera widened by 1.5× its last turn and move. If the camera moves past that before rendering, the frame is culled again against the current camera.
  
  `bench/` holds GeosPerfBench, a plugin and scripts that load a save copy in a separate r2modman profile, drive the camera along fixed paths, and record frame times.
