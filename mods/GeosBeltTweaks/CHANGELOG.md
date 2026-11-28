# @repo/dsp-mod-geosbelttweaks

## 0.8.0

### Minor Changes

- 987fb2d: feat: aim ground belts at their build height on raised terrain
  
  Set `AimBeltsAtBuildHeight = false` to restore the game's default mouse aiming.

### Patch Changes

- da3d90a: fix: correct the README and setting descriptions for the base building pause and the keys that have no on/off setting
- 6ac2d9a: fix: point DSP mod sync, documentation, and Thunderstore source links to uuid-rocks/geos-dsp-mods
  
  The public sync waits for pull request checks and merges the verified commit.
- 2d23781: test: click belts onto raised terrain in game to check aiming at belt height
  
  `scenarios/BeltBuildHeight.cs` runs in the DSP for Mac probe. It places belts with controlled clicks, then fails if aiming at belt height moves a belt end away from the pointer or stops a placed end from snapping.

## 0.7.1

### Patch Changes

- 576873e: chore: name the mod GeosBeltTweaks in the README title and plugin name, and match the description to the README
- 426e5cb: fix: restore free-angle mode when loading a save

## 0.7.0

### Minor Changes

- bc90ccd: feat: toggle building by Battlefield Analysis Bases while the belt tool is open with the numpad 2 key
  
  Only bases on the current planet pause, and they resume building when the belt tool closes.

### Patch Changes

- 08674a5: chore: shorten the tweak descriptions in the README and config

## 0.6.0

### Minor Changes

- 1e2cb6e: feat: remember half-grid snapping, slope from start, and free-angle mode in each save

### Patch Changes

- 98307a6: fix: shorten the flat first belt segment to half a cell in half-grid mode when the game rejects a sloped start
- ba44812: fix: keep the flat first belt segment where the game rejects a sloped start

## 0.5.1

### Patch Changes

- 9019c49: fix: revert toggling sloping from the start while holding Shift, which broke Shift+scroll

## 0.5.0

### Minor Changes

- f109a61: feat: toggle sloping belts from their first segment with the numpad 1 key

### Patch Changes

- f5fad64: fix: toggle sloping from the start while holding Shift or other keys

## 0.4.0

### Minor Changes

- ce25f7d: feat: toggle half-grid belt snapping with the backquote key

## 0.3.1

### Patch Changes

- e36a6b1: chore: build against DysonSphereProgram.GameLibs 0.10.35.29088 from the repo feed

## 0.3.0

### Minor Changes

- ea30041: feat: chain upgrade belts across tier changes to a single tier
- ea30041: feat: remove the build range limit from chain belt upgrades

## 0.2.0

### Minor Changes

- 92956fb: feat: tilt belt preview caps to match the belt's slope and tilt
- fb0479d: feat: remember belt free-angle mode when reopening the belt tool
  
  Add a default-on RememberBeltFreeAngleMode setting that preserves free-angle mode between belt-building sessions.
- 6c2c5f7: feat: default new belt runs to the starting belt's height and tier
  
  Add independently configurable, default-on tweaks that select the starting belt's height and tier when extending a built or unbuilt belt. Preserve manual height and tier changes afterward and the current selection when starting on empty ground.
- 91d5616: feat: match starting splitter height when building belts
- 820d5a1: feat: toggle between surface and previous belt height with the reset-height hotkey
  
  Add a default-on ToggleBeltSurfaceHeight setting. Remember the height before resetting to the surface and restore it on the next press, preserving the vanilla tilt reset and clearing the remembered height when the belt tool closes.

### Patch Changes

- 5abebdc: chore: align Geo's Belt Tweaks scaffold with DSP modding practices
  
  - Pin build dependencies and the C# language version, and lock NuGet resolution.
  - Keep game and loader assemblies out of runtime outputs.
  - Retain Harmony ownership during startup and roll back patches on initialization failure.
  - Exclude generated build files from formatting checks.
  - Validate release archives automatically and replace the manual archive checklist with the validation command.
  - Document the reference baseline and runtime release checks without claiming in-game validation.
- 5b21ffb: chore: move Geo's Belt Tweaks into the geos-dsp-mods workspace
- 5cc9efe: fix: keep queued belt preview caps aligned with the belt's slope and tilt
- 7b5833d: docs: rewrite the Geo's Belt Tweaks README for Thunderstore
- 5b21ffb: chore: rebrand the mod as Geo's Belt Tweaks
