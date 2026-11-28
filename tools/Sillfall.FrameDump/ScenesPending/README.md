# M15 FrameDump scenes (pending WARP goldens)

These scenes are ready but not under `Scenes/` yet: `GoldenImageTests` loads every
`Scenes/*.json` and fails when the matching `tests/Sillfall.Render.Tests/Goldens/` PNG
is missing. WARP goldens must be captured on Windows.

## Promote

1. On Windows CI (or a Windows machine), copy a scene here into `../Scenes/`.
2. Run `GoldenImageTests`; review `previews/golden-actual-*.png`.
3. Commit the accepted frames as `tests/Sillfall.Render.Tests/Goldens/<scene>-<nn>.png`.
4. Move the scene JSON into `../Scenes/` in the same commit.

Scenes: `snowman`, `frostl-stealing`, `igloo`, `snow-santa`, `effigy`, `snow-mode-frame`.
