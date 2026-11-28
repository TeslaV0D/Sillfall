# ADR-0020: Snow play

- Status: accepted
- Date: 2026-11-28
- Milestone: M15

## Context

M15 adds snow guests, snow sculptures, and a snow-mode hotkey so the user can roll, stack, throw and crumble snow.
Snow already has a height-field per surface (`SnowField`, ADR-0007). Visitors already walk on those surfaces
(ADR-0014). The new work has to keep mass conservation, stay allocation-free in the frame loop, and never install
global mouse hooks.

## Decisions

### 1. Coupling through `ISnowWorld`

`SnowEffect` implements `ISnowWorld`. `VisitorSystem` and `SnowBodySystem` receive it once from the host. Nobody
writes `_height` on a `SnowField` except through `Take` / `Deposit` / `Lift` / `AddSpread`. No static state, no
events on the hot path.

### 2. Mass ledger

`SnowLedger` on `SnowEffect` books every pixel² that guests or the user move:

`added == fields + shed + melted + blownAway + falling + bodies + sacks + carriedAway + sculptureMelted`

The randomised soak in `SnowLedgerTests` (tolerance 0.5 % of `added`) is the PR gate.

### 3. Rigid vs loose gravity

Loose snow (flakes, clumps, powder) keeps `SnowEffect.Gravity` (900 DIP/s²). Balls, sculpture parts, sacks, props
and visitors use `RigidGravity` (1400 DIP/s²), the same as `VisitorSystem.Gravity`.

### 4. Tipping model

A stack is one rigid body for window motion. Centre of mass `y_cm`, half base width `b = r_bottom · 0.6`.
It slides when `|a_x| > 2.5 g`, and tips when `|a_x| > g · b / h_cm`. A shake or a jerk of 2500 DIP/s also
breaks it. Tall, narrow stacks tip first.

### 5. Footprints as walls

Occupied bins are walls for `Relax` / `Settle` / `Creep`. Deposits into them go to `CapturedVolume`;
`SnowBodySystem` drains that into the sculpture cap. Occupied bins still melt; the sculpture base follows
the remaining height (τ = 0.3 s).

### 6. Capture windows and a temporary Esc hotkey

Snow mode uses one layered capture window per monitor (same recipe as visitor hit windows, ADR-0014 §6),
not `SetWindowsHookEx`. Ctrl+Alt+S is hotkey id 2 (`MOD_CONTROL | MOD_ALT | MOD_NOREPEAT`). While snow mode
is on, Esc is registered as a temporary hotkey without modifiers (id 3) and unregistered on every exit path.
Visitor hit windows are hidden while snow mode is interactive so the capture window gets the clicks.

### 7. December rule

Nordwin is planned only when the injected `DateOnly` is in December (1–31). Core never reads the clock itself.

### 8. `FullHouse` stays the original eight

`VisitorKind` appends `Frostl = 8`, `Brockel = 9`, `Nordwin = 10`. `Achievement.FullHouse` uses
`VisitorCatalog.Classic`, not `Enum.GetValues<VisitorKind>()`. Snow guests only come through
`SnowGuestPlanner`; the normal scheduler uses Classic.

### 9. Engine order

`snow → snowBodies → leaves → visitors`. `SnowBodySystem` simulates after `SnowEffect` and before
`VisitorSystem`. Draw order follows Add order.

## Consequences

- Snow mode pauses the snow cursor brush (`ISnowWorld.BrushPaused`) so rolling does not erase the pile.
- The frost frame is sprites (12 DIP, alpha 0.35), not a new pipeline.
- Nordwin and the snow Santa are generic folklore figures; they must not resemble a brand mascot.
- Visual feel and real Windows behaviour (taskbar/Start, mixed DPI, Esc while another app wants it) live
  in `docs/manual-tests/M15.md`.
