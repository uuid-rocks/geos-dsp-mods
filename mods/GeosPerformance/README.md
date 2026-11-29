# GeosPerformance

Higher frame rates in large factories.

GeosPerformance stops the game from drawing belts and items on belts that are off screen or behind the planet, skips the work the game does for buildings you can't see, and moves other drawing work off the game's main thread. On a 50,000-building planet with 88,000 items on belts, that took the frame rate from 56–90 fps to 85–118 fps, depending on the view. [How GeosPerformance works](https://dsp.jhands.dev/mods/geosperformance/how-it-works/) shows how each cost was found and measured.

It works as soon as it's installed, and the game looks the same, except that items on belts more than about 120 m away cast no shadow. `DistantItemShadows` turns those shadows back on.

It also adds Render Scale, a slider in the video settings that renders the world at a lower resolution while the UI and its text stay sharp.

## Render scale

Find Render Scale (50–100%) under Video Resolution in the game's video settings, or set `RenderScale` in the config. Set Video Resolution to your monitor's resolution and lower Render Scale for more frames per second. Lowering Video Resolution instead blurs the UI too. At 67%, the busiest view on the same planet went from 56 to 95 fps on a 2560×1600 screen.

## Game settings worth changing

In the game's settings, open Gameplay and press Advanced next to the multithreading settings.

- Set **Thread frame waiting strategy** to **Event Waiting**. This gave about a third more fps on the same planet.
- If your Intel CPU has efficiency cores (12th generation or newer), press **Customized**, then set **Main thread binding strategy** to **Binds first P-core (Exclusively)** and **Worker thread binding strategy** to **Each thread binds each P-core in turn**. This keeps the game off the slower efficiency cores, and gave about 6% more fps.

Neither change slowed the factory simulation.

## Settings

Settings are in `BepInEx/config/com.geostyx.dsp.geosperformance.cfg` and apply immediately.

| Setting              | Default | Effect                                                                                                                     |
| -------------------- | ------- | -------------------------------------------------------------------------------------------------------------------------- |
| `CullCargo`          | `true`  | Draw only the items on belts that the camera can see.                                                                      |
| `CullBelts`          | `true`  | Draw only the belts that the camera can see.                                                                               |
| `DistantItemShadows` | `false` | Draw shadows of items on belts more than about 120 m away. Costs about 10 fps in a large factory.                          |
| `RenderScale`        | `1`     | Resolution the world renders at, as a fraction of the screen resolution, from 0.5 to 1. Also in the game's video settings. |

## Compatibility

A mod that changes how belts, items on belts or buildings are drawn may conflict, and so may a mod that changes where the main camera draws its image while Render Scale is below 100%. If belts or items stop showing, turn off `CullBelts` or `CullCargo`. If the world looks wrong with Render Scale below 100%, set it back to 100%.
