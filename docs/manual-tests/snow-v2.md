# Manual checklist – snow v2

Inertia, travelling gust fronts, soft cursor wake, brushable piles / powder, and spindrift from ADR-0007
amendment 2026-11 (snow v2). Automated: Core snow / snow-field tests (gradual wind follow, gust columns, cursor
wake and brushing mass balance, spindrift, decoration puffs, 0 allocations with cursor sweeps, sim budget with
cursor and strong wind). No new settings or assets. Goldens for existing `snow-*` scenes are expected to change
because flake inertia shifts positions even without cursor input — regenerate from CI `previews` after merge of
this work; do **not** commit candidates until visual sign-off.

New FrameDump scenes (Windows CI `previews` artifact): `snow-gusty`, `snow-brushed`.

## Start

```bash
dotnet run --project src/Sillfall.App -p:WindowsPackageType=None
```

Test pattern off. Compare against a build from before snow v2 when noting Task Manager numbers.

## 1. Cursor through falling snow

- [ ] Slow mouse through the curtain: flakes visibly give way.
- [ ] Fast mouse: a wake / swirl trails behind for a fraction of a second, then decays.
- [ ] Far (small) flakes react less than near ones.

## 2. Brushing piles

- [ ] Mouse over a piled top edge: snow lifts as powder; a thin layer remains (no bare stripe).
- [ ] The trench smooths via repose after the pass.
- [ ] Volume feels conserved (no sudden vanishing of whole piles).

## 3. Wind and calm

- [ ] Strong wind: gust fronts travel across the screen; piles spindrift lightly on the windward side.
- [ ] Calm air: flakes still drift / wobble slightly; not frozen in place.
- [ ] Nothing flickers or strobes when gustiness is high.

## 4. Clumps and idle

- [ ] Shake / close a piled window: clumps land with a small dust puff, not a noisy band.
- [ ] After snow ends: piles melt, powder gone, effect goes idle (0 overlay frames).

## 5. Scale and contrast

- [ ] 100 % and 200 % display scaling: reach and motion feel the same.
- [ ] Dark and light wallpapers: powder readable, not harsh white.

## 6. Performance (maintainer GPU)

- [ ] Intensity 100 % idle: note CPU/GPU in Task Manager vs pre-v2.
- [ ] Same with continuous mouse motion through the curtain and over piles.
- [ ] Smoke / soak: no managed allocations in the warm frame loop.

## 7. Goldens (after visual review)

- [x] Accept or reject each `golden-actual-snow-*.png` / `snow-gusty-*.png` / `snow-brushed-*.png` from the CI
      `previews` artifact. Accepted by the maintainer for release 0.1.3.
- [x] Only then copy approved images into `tests/Sillfall.Render.Tests/Goldens/` and push.
