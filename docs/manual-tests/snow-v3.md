# Manual checklist – snow v3

Hardware check after the snow v3 changes (placement, varied piles, smooth motion). Core tests and format must be
green; FrameDump candidates come from the CI `previews` artifact — do not commit goldens without sign-off.

## Placement

- [ ] Two windows docked one above the other; focus a third: no snow in the seam. Docking onto an existing pile
      squeezes snow out over the ends.
- [ ] Two side-by-side windows with the same top: snow lies continuously; nothing falls into the gap.
- [ ] Small window beside a taller one: snow banks up against the wall.
- [ ] Portrait + landscape monitors: floor snow stays in screen corners; the join between floors looks right.
- [ ] Maximized window: still no snow on its top edge.

## Piles

- [ ] Let it snow hard for several minutes: piles and floor have different peaks, no flat plateaus, no jagged
      thin-layer spikes.
- [ ] Narrow vs wide windows look different (narrower holds less).

## Cursor

- [ ] Slow sweep through a pile: bow wave ahead, rounded trench.
- [ ] Fast flick: soft plume with chunks, powder, and a brief dust cloud — no pulsing, no pop-in.
- [ ] Poking downward sprays to both sides.

## Window motion

- [ ] Slow drag: snow rides along.
- [ ] Hard start / stop: snow slides and trickles off, not all at once.
- [ ] Yank the window down: snow lifts and can land back when it stops.
- [ ] Resize from the right: snow stays put; overflow drops past the new edge.
- [ ] Snap / Win+Arrow with a size change (maximize, restore): snow is left behind as clumps at the old place.
- [ ] Drag a browser by a tab (it jumps to the pointer first): the snow goes along and slides or falls off in sight, it never vanishes.

## Performance

- [ ] 100 % intensity, many windows, wild brushing: note Task Manager CPU/GPU before and after vs 0.1.4.

## Goldens (maintainer)

- [x] Download CI `previews` for this PR.
- [x] Review `snow-docked`, `snow-side-by-side`, `snow-drifts`, `snow-drag`, and updated `snow-brushed` / other
      `snow-*` candidates (accepted from run 46167789550 into `tests/Sillfall.Render.Tests/Goldens/`).
- [x] Only then copy approved images into `tests/Sillfall.Render.Tests/Goldens/` and push.
