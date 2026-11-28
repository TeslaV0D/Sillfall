# M15 – Snow play: snow guests, snow sculptures, snow mode

Implementation brief for the coding agent (Cursor). Approved by the maintainer on 2026-11-28.
Read this file completely before you write code. Then read `CLAUDE.md`, `PLAN.md` §4.2 and §6,
`docs/adr/0007-snow.md` (with all amendments) and `docs/adr/0014-visitors.md`.

If anything here contradicts the code or a working rule in `CLAUDE.md`, **stop and ask** (working rule 6).
Do not guess real Windows behaviour; add it to the manual checklist instead.

---

## 0. What the maintainer approved

1. **Snow guests.** When a lot of snow lies (on the taskbar and/or on windows), a guest may appear by chance.
   It steals snow or builds something out of it (snowman, igloo, snow castle, snow Santa, snow copy of a visitor).
2. **Snow sculptures** stay after the guest has left, ride along with their window, melt, break when the window
   is shaken or closed.
3. **Snow mode.** A hotkey switches the mouse into "snow play": roll snowballs out of the piles, stack them,
   throw them, crumble them. It turns itself off after **60 seconds without input**.

Maintainer decisions (binding):

| Question | Decision |
|---|---|
| How to enter snow mode | **Global hotkey toggle** (Ctrl+Alt+S) plus tray entry. Off after 60 s without mouse input. |
| Nordwin (snow Santa) | **December only** (local date, 1–31 Dec). |
| Where Frostl steals | **Everywhere**: taskbar (floor fields) and window top edges. |

---

## 1. Ground rules for this milestone

- **One milestone = one branch = one PR.** Branch name suggestion: `m15-snow-play`. Commit in the phases of §12.
- **Core stays Windows-free.** All simulation, physics, hit testing, the snow-mode state machine and the idle timer
  live in `Sillfall.Core`. Platform only routes window messages and hotkeys. `ArchitectureTests` must stay green.
- **No allocations in `Simulate` / `Emit`.** Fixed-capacity struct-of-arrays, `[SkipLocalsInit]`, `Span`,
  `stackalloc` for small tables. Add the new systems to the allocation tests (`tests/Sillfall.Core.Tests/Allocations.cs`).
- **Mass conservation is sacred** (ADR-0007 §3). Every pixel² of snow that guests or the user move must be in
  the books (§3.1). This is the most important test of the milestone.
- **Budgets (PLAN.md §4):** simulation < 1.0 ms p95 total, GPU frame < 2.5 ms p95. The new systems together
  should stay below **0.1 ms** simulation per step in the worst case of §11.
- **Units:** coordinates are **physical pixels**. Every constant below is in **device-independent pixels (DIP)**
  and must be multiplied with `context.PixelScale` (or `CursorScale` for cursor radii), like the existing code does.
  Volumes are px² (2D "area"), consistent with `SnowField`. Mark tuning values as **estimate** in XML docs, like ADR-0007.
- **Original art only** (CLAUDE.md rule 5). Every new SVG gets a row in `ASSETS.md`. Nordwin and the snow Santa are
  generic folklore figures and must not resemble any brand mascot or third-party character.
- **Visible strings** only via `Texts.Get` / `Texts.Format`, with both `.resw` locales (EN, DE). Every new control
  needs `AutomationProperties.Name` (use the `Ui` helpers).
- **Tests:** xUnit v3 + AwesomeAssertions, names `Method_State_Expectation`.
- **Privacy:** nothing new goes over the network. No global mouse hooks (`SetWindowsHookEx`), no screen capture.

---

## 2. Architecture overview

```
SnowEffect (exists)            SnowBodySystem (new, Core)           VisitorSystem (exists, extended)
 ├─ SnowField per surface  ◄──► ├─ loose snowballs (rigid discs)  ◄─► ├─ VisitorTask: Steal / Build…
 ├─ clumps, powder              ├─ sculptures (stacks, igloo, …)     ├─ carries a ball / a sack
 └─ ISnowWorld (new API)        ├─ props (carrot, hat, sack)         └─ sinks into snow, footprints
                                └─ SnowLedger (mass books)
SnowPlayController (new, Core): snow-mode state machine, idle timer, input → bodies
OverlayHost (Platform): hotkey Ctrl+Alt+S, Esc while active, one capture window per monitor
Render: balls as sprites, sculpture decor and guests as SVG via VisitorPainter
```

### 2.1 New types (suggested names; keep them if you have no strong reason)

| Type | Project / folder | Role |
|---|---|---|
| `ISnowWorld` | `Core/Effects/Snow/` | Narrow API that `SnowEffect` implements: read pile height, lift snow, add snow, spawn clumps, register footprints. |
| `SnowLedger` | `Core/Effects/Snow/` | Struct of volume counters (§3.1). Owned by `SnowEffect`, written by everyone. |
| `SnowBodySystem : IEffectSystem` | `Core/SnowPlay/` | Snowballs, sculptures and loose props. Physics in §4–§6. |
| `SculptureKind` | `Core/SnowPlay/` | `Snowman`, `MiniSnowman`, `Wall`, `Igloo`, `Castle`, `SnowSanta`, `Sleigh`, `Effigy`. |
| `SnowPlayController` | `Core/SnowPlay/` | Snow mode on/off, idle timer, pointer down/move/up → bodies. Pure state machine, time injected. |
| `SnowGuestPlanner` | `Core/Visitors/` | Decides when a snow guest comes and with which task. Date injected (December rule). |
| `VisitorTask` | `Core/Visitors/` | `None`, `Steal`, `BuildSnowman`, `BuildIgloo`, `BuildCastle`, `BuildSnowSanta`, `BuildSleigh`, `BuildEffigy`. |
| `SculpturePose` | `Core/Rendering/` | Data for the renderer (like `VisitorPose`): kind, anchor, radii, tilt, melt, decor flags. |

Engine order in `OverlayHost` (draw order follows Add order): `… _rain, _snow, _snowBodies, _leaves, _visitors`.
`SnowBodySystem` must simulate **after** `SnowEffect` and **before** `VisitorSystem`.

### 2.2 Coupling rules

- `VisitorSystem` and `SnowBodySystem` get the `ISnowWorld` through a property set once by the host
  (`visitors.SnowWorld = _snow;`). No static state, no events in the hot path.
- `SnowField` stays the only owner of pile heights. Nobody writes `_height` directly; extend `SnowField` with
  the few methods §3 needs and test them in `SnowFieldTests`.
- Field lookup by `SurfaceKey` (`SnowEffect.PileOf`, `FloorOf` exist). Dictionary lookups are fine in the step,
  but cache the `SnowField` reference per body/visitor and refresh it only in `OnSurfacesChanged`.

---

## 3. Snow world API and the books

### 3.1 Mass ledger (must hold at all times)

```
added  ==  Σ field.Volume + Σ field.LeftShed + Σ field.RightShed
         + melted + blownAway                     (exist)
         + falling (flakes that will land, clumps, volume powder)  (exist: FallingVolume, PowderVolume)
         + bodies (loose balls + sculptures + held ball)            (new)
         + sacks (snow in Frostl's sack, on him or dropped)         (new)
         + carriedAway (Frostl left with it)                        (new)
         + sculptureMelted (melted from bodies)                     (new, may be booked into melted)
```

- Add `SnowLedger` counters for what is new: `BodyVolume`, `SackVolume`, `CarriedAwayVolume`, `SculptureMeltedVolume`.
- Write `SnowLedgerTests` / extend `SnowEffectTests` with a **randomised soak**: 5 000 steps of random snowfall,
  rolling, stacking, throwing, Frostl stealing, window shake, window close, resize, melt. Tolerance 0.5 % of `added`.
  This test is the gate for the PR.

### 3.2 `ISnowWorld` (minimum)

```csharp
public interface ISnowWorld
{
    SnowField? FieldOf(SurfaceKey key);                       // existing piles, null if not horizontal / not exposed
    float SurfaceHeightAt(SurfaceKey key, float localX);      // DisplayHeight of the bin, 0 when no field
    float Take(SurfaceKey key, float localX, float radius, float maxDepth);   // lift snow in a range, returns px²
    void Deposit(SurfaceKey key, float localX, float volume, float spread);   // AddSpread over the range
    int SpawnClumps(Vector2 at, Vector2 velocity, float volume, long homeWindow); // into SnowEffect clumps, returns count
    void SetFootprint(SurfaceKey key, int bodyId, float localLeft, float localRight); // occupy bins (§3.3)
    void ClearFootprint(SurfaceKey key, int bodyId);
    ref SnowLedger Ledger { get; }
}
```

- `Take` is the same mechanism as `SnowField.Lift` over several bins (it must not mark the field bare).
- `SpawnClumps` reuses the existing clump code path (`EmitShedClumps` / `SlideOff` internals). When the clump
  pool is full, the remainder goes into `Deposit` on the nearest field below, never into thin air.

### 3.3 Footprints (snow under and around sculptures)

- `SnowField` gets a per-bin occupancy array (`byte` or `ushort`, 0 = free; allocated in `Resize`, never in the step).
- Occupied bins behave like a **wall** for `Relax`/`Settle`/`Creep`: snow next to a sculpture banks up against it
  instead of flowing under it.
- Deposits (flakes, clumps, powder) into an occupied bin go to a field-level `CapturedVolume` accumulator. Each step
  `SnowBodySystem` drains it into the sculpture's **cap** (§5.5). Mass stays booked.
- Occupied bins still melt. The sculpture's base follows the highest remaining height under its footprint
  (smoothed, τ = 0.3 s), so a sculpture sinks slowly when the snow under it melts.
- On `Resize` / `ResizeAnchored`: footprints move with their local X; if a footprint ends outside the new width,
  the sculpture falls off that end (§5.6).

---

## 4. Physics model: shared rules for all guests and figures

All bodies use semi-implicit Euler on the fixed engine step (`dt` from `SimulationEngine`).
Land with `context.SurfaceIndex.TryFindLanding(x, previousBottom, bottom, out hit)`, exactly like `VisitorSystem.Fly`
and the clumps do, so windows that move during the flight are handled for free.

### 4.1 Constants (DIP, all **estimates** to tune in the sandbox)

| Constant | Value | Notes |
|---|---|---|
| `RigidGravity` | 1400 DIP/s² | Same as `VisitorSystem.Gravity`. Balls, sculpture parts, sacks, props, visitors. |
| Loose snow gravity | 900 DIP/s² | Existing `SnowEffect.Gravity` for clumps/powder. Unchanged. |
| `BallAirDrag` | 0.3 /s | Linear drag on thrown balls. |
| `BallRestitution` | 0.15 | Vertical bounce factor on landing. |
| `RollingResistance` | 0.08 · g | Deceleration of rolling balls on flat ground. |
| `BallBreakSpeed` | 900 DIP/s | Impact speed (normal component) above which a ball bursts. Packed balls (rolled ≥ 1 s) × 1.5. |
| `MinBallRadius` | 4 DIP | Below: the ball turns into a clump. |
| `MaxBallRadius` | 34 DIP | Rolling stops growing here. |
| `MaxThrowSpeed` | 2500 DIP/s | Cap for the user's flick. |
| `PickupDepth` | 0.6 · r | How deep a rolling ball bites into the pile. |
| `Stickiness` | 0.85 | Share of the bitten snow that sticks; the rest is pushed to the bins beside (Deposit). |
| `StackEmbed` | 0.15 · r_upper | Upper ball sits this much into the lower one. |
| `StackMaxRatio` | 1.05 | Upper radius / lower radius above which the stack is unstable and the upper ball rolls off. |
| `StaticFrictionG` | 2.5 | Like `SnowEffect.StaticFriction`: a sculpture slides when window accel. > 2.5 g. |
| `SculptureMeltShare` | 0.35 | Sculptures melt at 35 % of the field melt rate (compact snow). |

Mass of a body: `m = ρ · A` with `A = π r²` (2D). Use ρ = 1 for snow; visitors have `m = 4 · ρ · (0.5·height)²`
(they are denser than snow). Only ratios matter.

### 4.2 Snowball (rigid disc)

State per ball (SoA): `x, y, vx, vy, r, angle, omega, packed, surface, localX, onSurface, supportBodyId, homeWindow`.

- **On a surface:** the ball's bottom rests on `segment.Position - SurfaceHeightAt(localX)`. It rides along with the
  window through `localX` (like visitors).
- **Rolling on a pile slope:** slope θ from the two neighbouring bins. Tangential acceleration
  `a = (5/7) · g · sin θ` (rolling solid sphere) minus rolling resistance. `omega = vx / r`, `angle += omega · dt`
  (for the texture spots on the sprite).
- **Pickup while rolling** (user drag or a guest pushing it): per step, the ball sweeps `|dx|` across the pile.
  Taken volume `dV = Take(key, localX, r, PickupDepth)` limited to `2 · r · |dx| · PickupDepth`.
  `A += Stickiness · dV`, the rest goes back with `Deposit` beside the track. `r = sqrt(A / π)`.
  Visual check: the pile behind the ball must show a groove.
- **Wind:** on flat surfaces, above `|wind.X| = 110 DIP/s` (spindrift threshold), apply
  `a_wind = k · wind.X · r / A` with k tuned so a 6 DIP ball creeps and a 30 DIP ball does not move. Small balls roll
  more than big ones (area vs mass).
- **Leaving the end of an edge:** the ball becomes airborne with its current velocity (ballistic).
- **Airborne:** `vy += g·dt`, linear drag, then landing test with the **bottom** of the ball.
- **Landing:** if the normal impact speed is above `BallBreakSpeed`, the ball **bursts**: 70 % of its volume becomes clumps
  (`SpawnClumps`), 30 % `Deposit` at the hit (a splat). Otherwise it bounces: `vy = -BallRestitution · vy`,
  `vx *= 0.7`, then rolls. Squash on landing as visual only (`Squash` like visitors).
- **Hitting another ball in flight:** circle vs circle. Elastic impulse along the normal with restitution 0.1;
  if the relative speed is above `BallBreakSpeed`, the smaller ball bursts.
- **Hitting a visitor:** ball circle vs `VisitorInfo.Bounds`. Momentum to the visitor:
  `Δv_visitor = (m_ball / (m_ball + m_visitor)) · (1 + 0.1) · v_ball`. If `|Δv| > 120 DIP/s` the visitor is launched
  (`Airborne`), else it flinches (short squash + `Offended` expression for 1.5 s). The ball always bursts (splat).
  Special reactions in §7.

### 4.3 Stacks (snowman physics)

- A ball released (or placed by a guest) with its centre within `0.5 · r_lower` horizontally of a lower ball, and above it,
  **snaps** onto it: `y_upper = y_lower - r_lower - r_upper + StackEmbed`.
- If `r_upper > StackMaxRatio · r_lower`, the stack is unstable: the upper ball rolls off to the side it is
  offset towards (initial `vx = ±60 DIP/s`) and falls.
- A stack is one rigid body for window motion: centre of mass `y_cm = Σ m_i y_i / Σ m_i`, half base width
  `b = r_bottom · 0.6` (flattened contact).
- **Window acceleration** `a_x` (finite difference of the anchor position over the last two steps, smoothed τ = 50 ms):
  - `|a_x| > StaticFrictionG · g`: the whole stack slides opposite to `a_x` along the edge (kinetic friction 1.2 g, like snow).
  - **Tipping:** `|a_x| > g · b / h_cm` (`h_cm` = height of the centre of mass above the base): the stack tips over.
    It breaks into its balls; each ball gets the window velocity plus `±(0.5…1)·|a_x|·0.05 s` and becomes airborne.
    Tall, narrow stacks tip earlier than flat ones. This is the main "real physics" moment; test it.
  - Snow v2 jerk threshold (2500 DIP/s velocity change) also breaks a stack.
- **Window shaken** (`WindowEventKind.Shaken`): every body on that window breaks apart and is tossed like the snow
  (`VisitorSystem.OnWindowEvent` uses ±220 / −280…−420 DIP/s; use the same).
- **Window disappeared / minimised:** every body on it breaks into clumps (`SpawnClumps`); props fall separately.

### 4.4 Props (carrot, coal, twigs, hat, sack)

- Rigid point bodies with `RigidGravity`, landing via `TryFindLanding`, one bounce (restitution 0.3), then
  lie for 6 s and fade out over 0.5 s. No volume (decor only), except the **sack** (§7.1).
- Max 24 props; oldest is faded out early when full.

### 4.5 Visitors on and in snow (all guests, also the existing eight)

- **Standing height:** feet at `segment.Position - h(x) · (1 - SinkShare)`, with `h(x)` the pile height under the feet.
  `SinkShare` per profile: Pip 0.6, Nim 0.5, Tuck 0.3, Bristle 0.45, Sol 0.4, Drift 0.2, Sprout 0.5, Lumen 0 (hovers),
  Frostl 0.35, Bröckel 0.55, Nordwin 0.4 (**estimates**). Smooth with τ = 0.1 s so they do not jitter over bins.
- **Walking in deep snow:** speed `× (1 - 0.5 · clamp(h / (0.5 · height), 0, 1))`; step frequency unchanged, so it looks
  like trudging.
- **Footprints:** every step (when `Step` crosses an integer) compress the bin under the leading foot: take 15 % of its height
  and `Deposit` it to the two neighbour bins (volume preserved). Max one footprint per visitor per 0.2 s.
- **Jump reach with load:** `JumpReach · (1 - 0.4 · load)` and `JumpClimb · (1 - 0.4 · load)`, with `load` 0…1
  (sack fill or carried ball relative to its maximum).
- **Riding a moving window:** if the anchor acceleration exceeds the snow jerk threshold, the visitor hops off
  (launched with the window's velocity · 0.5) instead of being teleported along. Builders drop what they carry.
- **Carried things** (ball, block, sack) are kinematic children: position = visitor feet + offset × facing.
  When the visitor is launched, held by the user, or leaves, the child detaches with the visitor's velocity and becomes
  a normal body with physics.

---

## 5. Sculptures

### 5.1 Common data

`SculptureId, Kind, SurfaceKey, LocalX, BaseY (smoothed), Volume (body), Cap (captured snow), Parts (radii or profile),
Tilt, MeltProgress, Decor flags, BuiltByUser (bool), Integrity (0…1)`.
Capacity: **6 sculptures** in total (user + guests). When full, guests with build tasks are not planned (§7.5)
and the user's oldest *loose* ball crumbles when a new one is started.

### 5.2 Kinds and shapes

| Kind | Built by | Shape | Volume needed (DIP², estimate) |
|---|---|---|---|
| `Snowman` | Tuck, user (3-stack) | 3 discs, radius ratio 1 : 0.75 : 0.55 | ≥ 3 200 |
| `MiniSnowman` | user (2-stack) | 2 discs | ≥ 1 200 |
| `Wall` | user (≥ 2 balls side by side, touching) | rounded rectangle from the merged balls | sum of balls |
| `Igloo` | Bröckel | half-disc dome, door cut-out (door area not booked) | ≥ 4 500 |
| `Castle` | Bröckel | base block + 2 towers with crenellations | ≥ 5 000 |
| `SnowSanta` | Nordwin (December) | body ball, head ball, beard cone, hat (decor) | ≥ 4 000 |
| `Sleigh` | Nordwin (December) | low runner shape with curled front | ≥ 3 000 |
| `Effigy` | any builder (easter egg, 5 %) | snow-material copy of a visitor SVG | ≥ 2 500 |

Shape from volume: each part's area share is fixed per kind, `r_i = sqrt(A_i / π)` for discs, scale factor for profiles.
When volume shrinks (melt), every part shrinks proportionally; the shape never pops.

### 5.3 Recognition of user stacks

After every placement, scan the stack the ball landed on (≤ 4 balls):
- 3 balls, each strictly smaller than the one below (ratio 0.5…1.0) → `Snowman`: decor pops in (coal eyes, carrot, twig
  arms), sound "pling", album event `FirstSnowman` / `Builder`.
- 2 balls → `MiniSnowman` (eyes + carrot only).
- 4 balls → stays a stack ("tower"), no decor; the user can take the top ball off.
- Balls side by side on the same surface whose discs overlap by ≥ 10 % → merge into a `Wall` after 0.5 s of rest.

Taking the top ball off a snowman reverts it to a stack (decor falls as props).

### 5.4 Building by guests (step-by-step, not instant)

Builders follow a plan of **tasks**, each with physics:
1. Choose a site: a horizontal surface with `width ≥ footprint + 2 · height` and `Σ volume within ±2.5 · footprint ≥ needed`.
   Prefer the floor for igloo/castle, windows for snowman. If none fits, the task falls back to `None` (normal visit).
2. **Roll** a ball (snowman): the guest walks behind a ball and pushes it at walk speed; pickup physics of §4.2.
   Turn around at the end of the snowy stretch. Stop when `r` reaches the target radius.
3. **Lift and place**: walk to the site, hop (short `Airborne` arc as in `TryJump`) and place the ball on the stack.
   The ball is a kinematic child during the carry. Stack rules of §4.3 apply, so a wrong placement can fail and roll off.
4. **Blocks** (igloo, castle): take snow in blocks of 220 DIP² via `Take`, carry, add to the profile from the bottom up.
   Visual: the dome grows ring by ring.
5. **Decorate**: decor appears one after another (0.3 s apart).
6. Admire (1.5 s happy hop), then leave as usual.

If the snow runs out, the window disappears, or the guest is picked up, the partial sculpture **stays** as it is
(incomplete parts are just smaller discs or a lower dome). The guest shrugs (`Calm` expression, 1 s) and leaves.

### 5.5 Cap, melting, weather

- **Cap:** snow captured on the footprint (§3.3) is shown as a white layer on the top part, up to 6 DIP thick, then the
  overflow is deposited beside the sculpture (it slides off).
- **Melting:** `volume *= exp(-rate · SculptureMeltShare · dt)` plus a linear part, using the same `rate`/`linear` as
  `SnowEffect.SimulateFields` (rain speeds it up the same way; `Frozen` stops it).
  Melted volume → `Ledger.SculptureMeltedVolume`.
- **Melt look:** below 60 % of the built volume the sculpture leans (tilt grows slowly to ±8°, random side per sculpture);
  below 35 % the carrot and hat fall off as props; below 15 % it collapses into a pile (`Deposit` on its surface).
- Visual sign-off needed for the look (checklist).

### 5.6 Falling off

If a sculpture's footprint is no longer on a visible part of its surface (window resized, covered by another window,
the visible segment ends), it tips towards the open side and falls as separate parts (balls with physics, decor as props).

---

## 6. Snow mode (user play)

### 6.1 State machine (`SnowPlayController`, Core)

States: `Off`, `On`, `Dragging` (holding a ball), `Leaving` (fade of the frost frame, 0.3 s).

| Event | From | To / action |
|---|---|---|
| Hotkey Ctrl+Alt+S or tray "Snow mode" | `Off` | `On` if snow is enabled and the overlay is not paused; else stay `Off` and report why (notification). |
| Hotkey Ctrl+Alt+S, tray, Esc | `On`/`Dragging` | `Leaving` → `Off`. A held ball is released with zero velocity (falls). |
| **60 s without pointer input** (move, button, wheel) | `On` | `Off`. While `Dragging` the timer does not run. |
| Pause by `RuntimePolicy` (full screen, lock, RDP, reduced motion if it pauses), monitor change, snow switched off, app exit | any | `Off` immediately. |
| `WM_CAPTURECHANGED` / `WM_CANCELMODE` while dragging | `Dragging` | `On`, ball released. |

Time is injected (`double now`). The 60 s timeout is a constant `SnowModeIdleTimeout = 60 s` (maintainer decision).
Test it with a fake clock: exactly 60 s → off, 59.9 s → still on, input at 59 s restarts the timer.

### 6.2 Input mapping (all hit testing in Core)

`SnowPlayController.HitTest(Vector2 p)` returns `Ball(id)`, `Sculpture(id, partIndex)`, `Pile(surface, localX)` or `Nothing`.
A pile is hit when `p` is within the pile top + 8 DIP and `h(x) ≥ 3 DIP`.

| Input | Target | Effect |
|---|---|---|
| Left down | pile | Create a seed ball, r = 5 DIP, volume taken from the pile under the cursor (`Take`). → `Dragging`. |
| Left down | ball / top part of a sculpture | Pick it up (a snowman loses its top → stack). → `Dragging`. |
| Move while dragging, ball bottom within the pile (cursor ≤ r + 24 DIP above the pile top) | — | **Roll**: ball x follows the cursor with a critically damped spring (ω = 18 /s), y sits on the pile, pickup physics (§4.2). |
| Move while dragging, cursor higher | — | **Carry**: the ball follows the cursor with the spring, no pickup. |
| Left up, smoothed cursor speed < 300 DIP/s | — | **Place**: ball released at rest; falls, lands, stacks (§4.3). |
| Left up, speed ≥ 300 DIP/s | — | **Throw**: velocity = smoothed cursor velocity (τ = 70 ms, same as the brush), capped at `MaxThrowSpeed`. |
| Right click | ball / sculpture | **Crumble**: 60 % clumps, 40 % `Deposit` at its base. Decor falls as props. |
| Left down | nothing | No effect; the frost frame pulses once (hint). |

- The cursor brush of `SnowEffect` (`BrushPiles`) is **paused** while snow mode is on, otherwise rolling would erase the pile.
  The flake wake stays.
- User ball limit: 12 loose balls. Starting a 13th crumbles the oldest loose one.
- Visitor hit windows are hidden while snow mode is on (the snow-mode window gets all clicks). Visitors can still be hit
  by thrown balls.

### 6.3 Platform (OverlayHost)

- **Hotkey:** register Ctrl+Alt+S with `MOD_CONTROL | MOD_ALT | MOD_NOREPEAT` on the control window, next to the
  existing Ctrl+Alt+V (`OverlayHost.Visitors.cs`, new id `SnowModeHotkeyId = 2`). If the registration fails, the settings
  page says so (same pattern as the collect shortcut).
- **Esc:** while snow mode is on, register `VK_ESCAPE` without modifiers as a temporary hotkey; unregister on every exit
  path. If it fails, the other exits still work. Document in the ADR that Esc is taken globally only while snow mode is on.
- **Capture windows:** one per monitor while snow mode is on, covering the monitor bounds. Same recipe as visitor hit
  windows (ADR-0014 §6): layered with alpha 1/255, `WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, overlay
  class prefix so window tracking ignores them, never activated. `SetCapture` on left down, release on up.
  Messages: `WM_LBUTTONDOWN/UP`, `WM_RBUTTONUP`, `WM_MOUSEMOVE`, `WM_MOUSEWHEEL` (wheel only resets the idle timer),
  `WM_CAPTURECHANGED`, `WM_SETCURSOR` (hand over snow/balls, arrow elsewhere).
- **No global hooks, no `GetWindowText`.** `PrivacyInvariantTests` must stay green.
- **Feedback:** a subtle frost frame along the monitor edges (sprites, 12 DIP, alpha 0.35) while snow mode is on.
  On enter, one quiet notification "Snow mode on – Esc or Ctrl+Alt+S to stop, ends after 1 minute of rest"
  (respects Do Not Disturb, Narrator reads it). Update the tray tooltip.
- **Real-Windows risks** for the checklist: capture windows vs. the taskbar and Start, multi-monitor with mixed DPI,
  touch and pen, a full-screen app starting while snow mode is on, Esc while another app wants it.

---

## 7. Snow guests

### 7.1 Frostl – the snow thief (new, common)

Small winter goblin with a big sack. **Steals everywhere**: floor fields (taskbar) and window top edges.

- **Target:** the field with the largest `Volume` within reach (jumps between windows with `TryJump`, reduced by load,
  §4.5). Re-evaluate every 4 s.
- **Scoop cycle 0.8 s:** stand at the pile edge, `Take` up to 70 DIP² from the bins in front (radius 8 DIP), the volume
  flies as 2–3 decoration powder puffs in an arc into the sack and is booked into `Ledger.SackVolume` at once.
  The pile must visibly sink and the sack must visibly grow (`scale = 0.6 + 0.6 · sqrt(fill)`).
- **Sack capacity** 4 000 DIP². Walk speed `v0 / (1 + 1.5 · fill)`.
- **Leaves** when full or the visit time ends: the sack's volume goes to `Ledger.CarriedAwayVolume`.
- **Caught:** picked up by the user (interactive mode) → the sack drops as a rigid body with Frostl's velocity; on landing
  it bursts: 50 % `SpawnClumps`, 50 % `Deposit` at the hit point (`SackVolume → field/clumps`). Dropped into the box:
  collected, the sack stays where it was dropped.
- **Hit by a thrown ball:** drops half the sack (as above) and runs away (`Sulking`).
- **Window shaken / closed** under him: he falls; 30 % of the sack spills.

### 7.2 Tuck – snowman builder (exists, gets a task)

Normal visits stay as they are. A snow-guest visit gives Tuck `VisitorTask.BuildSnowman` (§5.4).
Special: when the user hits Tuck with a ball, he **throws one back** after 0.6 s: a small ball (r = 6 DIP, taken from the
nearest pile, booked) on a ballistic arc aimed at the cursor position at throw time (solve like `TryJump`: flight time
`0.45 + distance / (3 · reach)`). Max one return throw per 3 s. If there is no snow within reach, he just sulks.

### 7.3 Bröckel – igloo and castle builder (new, uncommon)

Bear with a bobble hat. `BuildIgloo` (70 %) or `BuildCastle` (30 %), block by block (§5.4). Needs a wide surface (≥ 280 DIP).
Heavy: `SinkShare` 0.55, slow (0.7 × standard walk speed), short jumps (`JumpReach × 0.7`).

### 7.4 Nordwin – snow Santa builder (new, rare, December only)

Old man with a long beard, lantern and red cap. Only when the **local date is in December** (inject `DateOnly today`
into `SnowGuestPlanner`; never read the clock inside Core logic directly, so tests stay deterministic).
Builds `SnowSanta` (75 %) or `Sleigh` (25 %). Red decor is drawn with berry red (`#C0392B`-ish, choose your own),
not as a brand red.

### 7.5 Planning (`SnowGuestPlanner`)

- **Snow load check** every 30 s (wall clock, like `VisitorScheduler`, not per frame):
  - Floor: ≥ 50 % of the bins of one monitor's floor field have `h ≥ 15 DIP`, **or**
  - Window: one window top field with width ≥ 300 DIP and `Volume ≥ width · 12 DIP`.
- **Chance per check:** `0.15 × factor` with factor Rarely 0.4, Sometimes 1, Often 2. `Never` = no snow guests.
- **Cooldown** 4 min after a snow guest left. Snow guests count towards `VisitorSystem.Capacity` and
  `VisitorScheduler.MaxAtOnce`.
- **Who** (weights; renormalise over the ones allowed):

  | Task | Guest | Weight | Allowed when |
  |---|---|---|---|
  | Steal | Frostl | 0.45 | always |
  | BuildSnowman | Tuck | 0.35 | sculptures < capacity, snowman site exists |
  | BuildIgloo / BuildCastle | Bröckel | 0.15 | sculptures < capacity, wide site exists |
  | BuildSnowSanta / BuildSleigh | Nordwin | 0.20 | December, sculptures < capacity |

  Any build task becomes `BuildEffigy` with 5 % chance (snow copy of a random visitor the user has already collected; if the
  album is empty, of Tuck).
- The normal `VisitorScheduler` must not pick Frostl, Bröckel or Nordwin for normal visits: they only come as snow guests.
- Settings: new toggle **"Snow guests"** on the Visitors page (default on; disabled when visitors are `Never`).

### 7.6 Catalog and album

- Append to `VisitorKind` **at the end** (the album stores the enum as a number): `Frostl = 8`, `Brockel = 9`,
  `Nordwin = 10`. Display names via `Texts` (DE "Bröckel", EN "Brockel").
- Profiles: Frostl Common (Snow), Brockel Uncommon (Snow), Nordwin Rare (Snow). Points follow the existing rules.
- **Do not break `Achievement.FullHouse`:** it currently uses `Enum.GetValues<VisitorKind>()`. Change it to the original
  eight (`VisitorCatalog.Classic`), otherwise it would need a December-only guest. Add a test for that.
- New achievements (append to the enum): `WinterCrew` (all three snow guests collected), `FirstSnowman` (user built one),
  `MasterBuilder` (5 user sculptures), `Bullseye` (hit a visitor with a ball), `CaughtRedHanded` (Frostl collected with
  a sack ≥ 50 % full). Both locales, album UI, share card unchanged.

---

## 8. Rendering

- **Balls and sculpture bodies:** sprites in `SnowBodySystem.Emit`. A disc in snow colour with a light-blue shadow crescent
  at the lower right and 2–3 tiny darker spots rotated with `angle` (so rolling is visible). Prefer existing `SpriteShape.Disc`
  + premultiplied colours. If a new shader shape is needed (`SnowBall`), add it to `SpriteShape`, the HLSL, and a WARP test.
- **Igloo / castle / wall / sleigh profiles:** columns of rectangle sprites like the snow piles (ADR-0007 §7), with block
  lines for the igloo. No new pipeline.
- **Decor and guests:** SVG through `VisitorPainter` (Direct2D SVG renderer, ADR-0014 §5). New files under
  `src/Sillfall.Render/Visitors/`: `frostl.svg`, `brockel.svg`, `nordwin.svg`, `sack.svg`, `carrot.svg`, `coal.svg`,
  `twig.svg`, `santa-hat.svg`, `santa-beard.svg`. Named parts (`eyes`, `foot-left`, `foot-right`) as for the others.
  Each gets an `ASSETS.md` row (MIT, Sillfall project).
- **Effigy:** the visitor SVG drawn with a snow colour matrix (white/light blue, no outlines in colour). No new asset.
- **Occlusion:** follow the rule of ADR-0006 amendment F-05: bodies are only drawn over their home window; thrown balls in
  flight are drawn over everything (like clumps shed from a window are visible in front of it).
- **RenderFrame:** add `SculpturePose` / decor entries the way `VisitorPose` works; no graphics calls in Core.
- `FrameDump` scenes in `tools/Sillfall.FrameDump/Scenes/`: `snowman.json`, `frostl-stealing.json`, `igloo.json`,
  `snow-santa.json`, `effigy.json`, `snow-mode-frame.json`. Add goldens where the other effects have them.

## 9. Audio

Procedural via `VisitorSynth` (no samples): `scoop` (soft noise burst), `splat`, `pling` (snowman done), `sack-drop`,
`crumble`, plus arrive/collect/sulk for the three new guests. Through `VisitorSoundPlayer`, Visitors volume.

## 10. Settings, tray, accessibility

- `AppSettings` (only model; `AppController` only writer): `VisitorConfig.SnowGuests` (bool, default true),
  `SnowPlayConfig { HotkeyEnabled = true }`. Clamp/validate in the existing normalisation.
- Settings UI: toggle "Snow guests" on the Visitors page; section "Snow mode" with the hotkey toggle, a line that explains
  "Ctrl+Alt+S, ends after 1 minute of rest", and the hotkey-taken message.
- Tray: "Snow mode" (checkable) and **"Build a snowman"** (keyboard / Narrator path: builds a snowman on the largest pile
  with the same physics, instantly placed; disabled with a reason when there is not enough snow).
- `AccessibilityCheck` in the smoke test must cover the new controls.
- Reduced motion: if `RuntimePolicy` pauses the overlay, snow mode is off and no snow guests come.

## 11. Tests (minimum)

Core (`tests/Sillfall.Core.Tests/`):
- `SnowPlay/SnowLedgerTests`: randomised soak of §3.1 (the gate).
- `SnowPlay/SnowBallPhysicsTests`: rolling grows `r` monotonically and conserves mass; slope acceleration ≈ 5/7·g·sinθ;
  burst above `BallBreakSpeed`, bounce below; wind moves small balls, not big ones; thrown ball lands where the ballistic
  formula says (±2 px).
- `SnowPlay/StackPhysicsTests`: snap rule; unstable ratio rolls off; tipping threshold `g·b/h_cm` (just below: stays, just
  above: tips); slide above 2.5 g; shake breaks; close turns all into clumps.
- `SnowPlay/SculptureTests`: recognition (3 decreasing → snowman, 2 → mini, side by side → wall); melt look thresholds;
  falls off when the footprint leaves the visible segment; cap overflow slides off.
- `SnowPlay/SnowPlayControllerTests`: 60 s idle timeout (fake clock), all exit paths, brush paused while on, held ball
  released on exit.
- `Effects/Snow/SnowFieldTests`: occupancy acts like a wall; captured volume booked; `Take` over a range.
- `Visitors/SnowGuestPlannerTests`: thresholds, chance factors, cooldown, Nordwin only in December (30 Nov no, 1 Dec yes,
  31 Dec yes, 1 Jan no), capacity blocks builders, normal scheduler never picks snow guests.
- `Visitors/VisitorSystemTests`: sink depth, trudging speed, footprints conserve volume, jump reach with load, Frostl
  steal/caught/leave books, Tuck return throw rate limit.
- `Visitors/VisitorAlbumTests`: `FullHouse` still means the eight classics; new achievements.
- `Allocations`: 0 B for `SnowBodySystem.Simulate/Emit` and the extended `VisitorSystem` with 6 sculptures, 12 balls,
  3 guests, 24 props.
- Budget test (if one exists for snow): worst case above < 0.1 ms extra per step on CI hardware (log, do not flake).
- `ArchitectureTests`, `PrivacyInvariantTests`, `AssetRegistryTests`, `LocalizationTests` green.

Windows: `Render.Tests` WARP test if a new sprite shape is added; smoke test toggles snow mode on and off via the hotkey
and checks that no capture window survives the exit (like finding F-19 for hit windows).

Sandbox (`tools/Sillfall.Sandbox`): keys to fill snow, spawn each snow guest with each task, toggle snow mode, and
switch the fake date to December.

## 12. Order of work (commits inside the one PR)

1. `SnowLedger`, `ISnowWorld`, `SnowField` extensions (Take over range, occupancy, captured volume) + tests.
2. `SnowBodySystem` balls + props physics + tests (no UI yet, drive it from tests and the sandbox).
3. Stacks, sculptures, recognition, melting, window-motion physics + tests.
4. `VisitorSystem` snow behaviour for everyone (sink, trudge, footprints, hop-off on jerk) + tests.
5. Snow guests: catalog, planner, Frostl, Tuck task, Bröckel, Nordwin, effigy + tests.
6. `SnowPlayController` + Platform capture windows, hotkeys, Esc, frost frame + smoke test.
7. Rendering (sprites, SVGs, `SculpturePose`), audio, FrameDump scenes.
8. Settings, tray, `.resw` EN/DE, album UI, accessibility.
9. Docs (§13). Run the full check list of `CLAUDE.md` "Build and test" before opening the PR.

## 13. Docs to write or update

- `docs/adr/0020-snow-play.md`: decisions of this brief (coupling via `ISnowWorld`, ledger, rigid vs loose gravity,
  tipping model, footprints as walls, capture windows + temporary Esc hotkey, December rule, `FullHouse` change).
- `PLAN.md`: §6 add snow guests and snow mode; §11 add row **M15 Snow play** (size L, DoD: ledger soak green,
  snow mode without click-through regression, checklist M15).
- `CLAUDE.md`: status line and a short "Snow play (ADR-0020)" paragraph with the new types.
- `ASSETS.md`: rows for every new SVG.
- `docs/manual-tests/M15.md`: checklist with sign-off items:
  - feel: roll speed, ball growth, throw strength, tipping, melt look, guest frequency and thresholds;
  - Windows behaviour: capture windows on every monitor and DPI, taskbar/Start, full screen while on, Esc in other apps,
    touch/pen, Narrator reads the notification and tray entries, the hotkey is taken by another app;
  - December: Nordwin appears only in December (change the system date).
- `docs/store/listing.md` and README feature list: one line each (optional, ask the maintainer).

## 14. Out of scope for M15 (do not build)

Snowball fights between visitors, snow on vertical edges, saving sculptures across app restarts, multiplayer/sharing of
sculptures, custom cursor asset, snow mode on touch-only devices without a mouse (checklist only).
