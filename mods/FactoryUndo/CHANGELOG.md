# @repo/dsp-mod-factoryundo

## 0.1.1

### Patch Changes

- bba32a0: chore: move misplaced comments and docstrings onto the lines they explain

## 0.1.0

### Minor Changes

- a05a62e: feat: add FactoryUndo, which undoes and redoes building, dismantling, upgrading, and pasting settings
  
  Undoing a belt segment while still placing belts moves the belt tool back to where that segment started, and redo moves it forward again.

### Patch Changes

- 6ac2d9a: fix: point DSP mod sync, documentation, and Thunderstore source links to uuid-rocks/geos-dsp-mods
  
  The public sync waits for pull request checks and merges the verified commit.
