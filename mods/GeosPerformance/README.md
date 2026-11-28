# GeosPerformance

Higher frame rates in large factories.

The game draws every belt and every item on a belt across the whole planet, several times each frame, even the ones behind the planet or off screen. GeosPerformance draws only the ones the camera can see, plus the ones whose shadows it can see. It also skips the shadows of items on belts more than about 120 m away, which are a few pixels across.

It also takes work off the game's main thread without changing what you see:

- Buildings are culled on background threads, with the same rules the game uses, so batches with nothing in view are skipped instead of drawn empty.
- Belts, items and buildings are drawn only into the shadow cascades their shadows reach.
- The building under the mouse cursor is found without testing every collider nearby in full.
- Building animations are uploaded to the GPU only after the factory has updated them.

On a 50,000-building planet with 88,000 items on belts, the frame rate went from 56–90 fps to 87–118 fps while the game runs, depending on the view (RTX 4070 Laptop, i7-13700HX, 1920×1280).

## Render scale

Render Scale, under Video Resolution in the game's video settings, renders the world at a fraction of the screen resolution while the UI and its text stay at the screen resolution. Set Video Resolution to your monitor's resolution and lower Render Scale for more frames per second. Lowering Video Resolution instead blurs the UI too, because the monitor stretches the whole image.

On the same planet with 4x MSAA, the busiest views ran at 86 fps at a Video Resolution of 1920×1280, 56 fps at 2560×1600, and 95 fps at 2560×1600 with Render Scale at 67% (RTX 4070 Laptop on a 2560×1600 screen).

Text that floats in the world, such as the tooltip over a vein, renders with the world.

## Game setting worth changing

In the game's settings, open Gameplay, press Advanced next to the multithreading settings, and set **Thread frame waiting strategy** to **Event Waiting**. With the default Mixed Waiting, the game's worker threads keep spinning after each simulation tick, which slows the main thread that draws the frame. On the 50,000-building planet, Event Waiting raised the frame rate from 67 to 91 fps in a zoomed-out view and from 76 to 104 fps while flying, with the simulation still at 60 ticks per second.

## Settings

Settings are in `BepInEx/config/com.geostyx.dsp.geosperformance.cfg` and apply immediately.

| Setting              | Default | Effect                                                                                                                     |
| -------------------- | ------- | -------------------------------------------------------------------------------------------------------------------------- |
| `CullCargo`          | `true`  | Draw only the items on belts that the camera can see.                                                                      |
| `CullBelts`          | `true`  | Draw only the belts that the camera can see.                                                                               |
| `DistantItemShadows` | `false` | Draw shadows of items on belts more than about 120 m away. Costs about 10 fps in a large factory.                          |
| `RenderScale`        | `1`     | Resolution the world renders at, as a fraction of the screen resolution, from 0.5 to 1. Also in the game's video settings. |

## Compatibility

A mod that changes how belts, items on belts or buildings are drawn may conflict, and so may a mod that renders the main camera into its own texture while Render Scale is below 100%. If belts or items stop showing, turn off `CullBelts` or `CullCargo`.
