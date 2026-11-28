# Manual checklist – snow v2.1

Cursor alignment, smaller wake, and real pile sweeping from ADR-0007 amendment 2026-11 (snow v2.1). Automated:
Core engine cursor prediction / scale tests, snow wake and brush mass-balance tests (including negative desktop
origin), 0 allocations and sim budget with brush sweeps. No new settings or assets. Goldens for `snow-brushed-*`
change; regenerate from CI `previews` after merge — do **not** commit candidates until visual sign-off.

FrameDump scene: `snow-brushed` (frozen fill, ~800 px/s sweep, captures before / mid / after / +3 s).

## Debug marker

```bash
# PowerShell
$env:SILLFALL_DEBUG_CURSOR = "1"
dotnet run --project src/Sillfall.App -p:WindowsPackageType=None
```

Diagnostic only (not in settings). Red crosshair = sampled `Cursor`, yellow disc = `CursorPredicted`, blue ring =
flake wake radius, green ring = brush radius. Rings are in desktop pixels and should track across monitor edges.

## Start

```bash
dotnet run --project src/Sillfall.App -p:WindowsPackageType=None
```

Test pattern off. Note Task Manager CPU/GPU before changing anything.

## 1. Marker vs system cursor (both monitors)

Maintainer layout: 2560×1440 landscape + 1080×1920 portrait, both at 100 % scaling. Record which is primary and
how they are arranged (negative desktop origin is expected).

- [ ] Marker on: at slow motion the red crosshair sits exactly under the system pointer on the **primary** monitor.
- [ ] Same on the **secondary** (portrait) monitor.
- [ ] Fast motion: residual lag to the system pointer is gone (or note the remaining px and the `CursorLatency`
      value used). Yellow predicted disc should lead the red crosshair.
- [ ] Crossing the monitor boundary: rings move continuously; centre does not jump relative to the crosshair.
- [ ] PR notes: primary/secondary arrangement, measured offset slow/fast per monitor.

## 2. Scale

- [ ] 100 %, 150 %, 200 %: wake and brush feel the same physical size.
- [ ] Second monitor with a different scale: same.

## 3. Falling snow

- [ ] Pointer through the curtain: flakes yield gently; nothing is blasted away.
- [ ] Disturbed region is about palm-sized (≈ 56 px wake at 100 %).

## 4. Sweeping a pile

- [ ] Pointer over a piled top edge: a strip is cleared; snow flies sideways; the strip **stays empty**.
- [ ] Cleared snow lands on the floor or another window, or leaves the screen — not back on the home window.
- [ ] No dust that dissolves in mid-air.
- [ ] A very short wipe across the title bar: some snow flies, the rest stays.
- [ ] Stationary or very slow pointer: nothing happens.

## 5. Window motion (regressions)

- [ ] Drag and shake a piled window: clumps still shed and re-pile as before.

## 6. Performance

- [ ] Intensity 100 % with wild mouse wiping: CPU/GPU in Task Manager vs before v2.1.
- [ ] Smoke / soak: no managed allocations in the warm frame loop.

## 7. Goldens (after visual review)

- [x] Accept or reject each `golden-actual-snow-brushed-*.png` / `snow-gusty-*.png` from the CI `previews` artifact
      (accepted from run 46157412796 into `tests/Sillfall.Render.Tests/Goldens/`).
- [x] Only then copy approved images into `tests/Sillfall.Render.Tests/Goldens/` and push.
