# Geo's DSP Mods

Source for Geo's Dyson Sphere Program mods, released under the [MIT license](LICENSE). Install them from [Thunderstore](https://thunderstore.io/c/dyson-sphere-program/p/Geostyx/).

- [CameraMemory](mods/CameraMemory/README.md): Saves your camera angle and zoom with each save and restores them when you load it
- [FactoryUndo](mods/FactoryUndo/README.md): Undo and redo for building, dismantling, and upgrading
- [GeosBeltTweaks](mods/GeosBeltTweaks/README.md): Adds half-grid snapping, sloped belt starts, height and tier matching, and whole-belt chain upgrades
- [GeosPerformance](mods/GeosPerformance/README.md): Higher frame rates in large factories
- [GeosUITweaks](mods/GeosUITweaks/README.md): Small changes to the game's interface
- [QuickSave](mods/QuickSave/README.md): Quicksave and quickload hotkeys

This repository is a read-only copy of a private one, updated automatically, so pull requests can't be merged here. Issues are welcome.

## Build

With the .NET 10 SDK:

```sh
dotnet build mods/QuickSave/QuickSave.csproj -c Release
```

`DysonSphereProgram.GameLibs` comes from a private NuGet feed, so a build needs `NUGET_GITHUB_TOKEN` set to a token that can read it.
