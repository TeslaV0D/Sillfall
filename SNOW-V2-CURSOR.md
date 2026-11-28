# Schnee v2 – Implementierungsanleitung für Cursor

> Auftrag: Den Schnee **mindestens so reaktiv wie die Blätter** machen, in mehreren Punkten besser: Flocken bekommen
> Trägheit und reagieren auf Cursor, Wind-Böen und bewegte Fenster; Haufen lassen sich verwehen und aufwirbeln;
> Einschläge stauben. Dabei **keine** Budgetverletzung (PLAN.md §4: sim < 1,0 ms p95, GPU-Frame < 2,5 ms p95,
> **0 B Allokation im Frame-Loop**).
>
> Lies vorher `CLAUDE.md`, `docs/adr/0007-snow.md`, `docs/adr/0009-leaves.md`,
> `src/Sillfall.Core/Effects/Snow/SnowEffect.cs`, `SnowField.cs` und `src/Sillfall.Core/Effects/Leaves/LeafEffect.cs`
> komplett. Alle Regeln aus `CLAUDE.md` gelten weiter. Diese Anleitung ist auf Deutsch, aber **Code, Bezeichner,
> Kommentare, ADR und Checklisten schreibst du auf Englisch** (Projektkonvention).

---

## 0. Rahmen und harte Regeln

- Branch: `feat/snow-v2`, abgezweigt von `main`. Ein PR am Ende.
- **Keine Texturen, keine neuen Assets** (kein `ASSETS.md`-Eintrag nötig). Flocken bleiben `SpriteShape.Flake`.
- **Privacy:** Der Cursor wird nur als Position/Geschwindigkeit aus `SimulationContext` gelesen (kommt schon aus
  `OverlayHost` per `GetCursorPos`). Kein Hook, kein Desktop-Sampling.
- `Sillfall.Core` bleibt Windows-frei. `Simulate`/`Emit` allokieren nicht: nur feste SoA-Arrays, `Span`/`stackalloc`
  mit `[SkipLocalsInit]`, kein LINQ, keine Closures, kein `new` im Loop. Ausnahme bleibt wie heute: ein
  `SnowField` beim ersten Mal pro Fläche.
- `Sprite` bleibt **48 Byte**. Es ist **kein** Shader-Umbau nötig. Wenn du glaubst, du brauchst einen, sprich
  vorher mit dem Maintainer.
- **Keine neue Einstellung** in `AppSettings`/UI. Alle neuen Werte sind `private const` mit XML-Kommentar
  (Einheit!), genau wie bei den Blättern (`GustThreshold` usw.). Damit entfallen `.resw`-Texte und
  Narrator-Namen.
- **Massenbilanz bleibt heilig** (ADR-0007 §3): Volumen auf dem Feld + abgeschüttet + geschmolzen + verweht =
  hinzugefügt. Alles, was Schnee „aufwirbelt“, trägt sein Volumen mit sich (siehe 3.4).
- `Simulation_IsDeterministic` muss grün bleiben: Zufall nur aus `_random`, nie aus `Random.Shared`/Uhrzeit.
- Jede Phase = eigener Commit. Danach Core-Tests grün.
- Optische Unsicherheit nicht raten: in die Checkliste (Regel 6). Alle Zahlenwerte unten sind **Startwerte**,
  nicht gemessen. Sie werden im Sandbox/FrameDump nachjustiert und im ADR als Schätzung markiert.

### 0.1 Remote-Session (Linux)

Gilt wie in `RAIN-V2-CURSOR.md` Abschnitt 0.1. Kurz: lokal nur
```bash
dotnet build Sillfall.CrossPlatform.slnf
dotnet test --project tests/Sillfall.Core.Tests
dotnet format Sillfall.CrossPlatform.slnf --verify-no-changes
```
Render-Tests, Smoke-Test und Sandbox gibt es nur in der CI/auf Windows. Diese Aufgabe ist fast komplett **Core**
(Simulation), deshalb lässt sie sich remote gut testen. Optik schaust du dir über das CI-Artefakt `previews`
(FrameDump) an.

---

## 1. Ist-Zustand: warum Schnee heute weniger „lebt“ als Laub

| Fähigkeit | Blätter (`LeafEffect`) | Schnee heute (`SnowEffect`) |
|---|---|---|
| **Cursor** | `Gust()`: ab 600 px/s Schub im Radius 90, liegende Blätter heben ab | **nichts.** Weder `Cursor` noch `CursorVelocity` werden gelesen |
| **Trägheit** | Pro Blatt `_vx/_vy`, Drag 2,4/s zieht zum Wind. Wind-Böen schieben sanft | **Keine Geschwindigkeit gespeichert.** `vx = wind·f(z) + sway` wird jeden Schritt neu gesetzt. Böe = alle Flocken springen sofort gleichzeitig |
| **Wind-Y** | `wind.Y` wirkt auf `_vy` | ignoriert (`Wind.Current.Y` wird nie gelesen), kein Aufwind |
| **Räumliche Böen** | – | – (keine Böenfront, alles global synchron) |
| **Liegende Teilchen reagieren** | einzeln lösbar (`Detach`) | Haufen sind ein Höhenfeld: nur Fenster-Events (Shake, Ruck, Schließen, Resize) wirken. Cursor, Wind, Einschläge **nicht** |
| **Einschlag** | Blatt bleibt sichtbar liegen | Flocke verschwindet lautlos, Klumpen verschwinden lautlos (`RemoveClump`) |
| **Aufräumen** | max. 4 pro 100 px, ältestes rutscht ab | Höhenlimit 28 px, Überlauf als Klumpen |

Zusammengefasst: Schnee hat **kein Zustand pro Flocke, der sich stören lässt**. Das ist die Wurzel. Phase 1 behebt
sie, alles andere baut darauf auf.

Was bleibt (nicht anfassen): Okklusion (`WindowOcclusion`), Fenster-Events (`OnWindowEvent`, `OnMoved`,
`DetectStops`, `SlideOff`), `SnowField`-Höhenfeld inkl. Repose-Winkel, Schmelzen, Spawn-Rate-Formel, Budget-Konstanten
`MaxFlakes`/`MaxClumps`.

---

## 2. Phase 1 – Flocken mit Trägheit und Windfeld (Core, `SnowEffect.cs`)

Ziel: Flocken haben Geschwindigkeit. Alles Weitere (Cursor, Böen, Fensterwirbel) wirkt als Kraft darauf.

### 2.1 Neue SoA-Arrays

Neben `_flakeX/_flakeY/...` (alle Arrays in `RemoveFlake` mitkopieren, sonst Datenmüll nach Swap):

- `_flakeVx` – horizontale Geschwindigkeit in px/s (Fenster-/Cursor-Einflüsse leben darin weiter)
- `_flakeVyExtra` – vertikale Zusatzgeschwindigkeit in px/s (positiv = nach unten). Die Grundfallgeschwindigkeit
  `_flakeVy` bleibt wie heute die Zielfallgeschwindigkeit.
- `_flakeDrag` – Anpassungsrate an die Luft in 1/s, beim Spawn gewürfelt: kleine/leichte Flocken folgen schneller.
  `_flakeDrag[i] = FlakeDragBase * _random.NextFloat(0.7f, 1.4f)` mit `FlakeDragBase = 2.8f` (Zeitkonstante ≈ 0,35 s;
  Blätter: 2,4).

Beim Spawn `_flakeVx = windTarget` (kein Sprung am Anfang), `_flakeVyExtra = 0`.

### 2.2 Bewegung in `SimulateFlakes`

```csharp
// Target: the wind at this flake's depth and place, plus the sway (tumbling).
float target = (wind.X * (0.35f + (0.65f * z))) + sway + gustX;     // gustX: see 2.3
float targetUp = (wind.Y * (0.35f + (0.65f * z))) + gustLift;        // pixels per second, positive = down
float follow = MathF.Min(1f, _flakeDrag[i] * dt);
_flakeVx[i] += (target - _flakeVx[i]) * follow;
_flakeVyExtra[i] += (targetUp - _flakeVyExtra[i]) * follow;

float nextX = _flakeX[i] + (_flakeVx[i] * dt);
float nextY = _flakeY[i] + ((_flakeVy[i] + _flakeVyExtra[i]) * dt);
```

- Sway bleibt als Sollwert-Anteil (nicht mehr direkt als Geschwindigkeit): so schwingt die Flocke weicher.
  Wenn das Verhalten bei Windstille zu träge/„schwammig“ aussieht, `FlakeDragBase` hochsetzen.
- **Klammere** `_flakeVyExtra` auf `[-0.8·|Vy|, +1.2·|Vy|]`, damit eine Flocke nie rückwärts durch Fenster-Landungstests
  fliegt (TryFindLanding erwartet `nextY >= y`; bei `nextY < y` landet nichts, das ist ok, aber stelle sicher, dass
  der Aufruf dann übersprungen wird: `if (nextY > _flakeY[i] && z >= threshold && ...)`).
- Spawn-Margin (`margin` in `Spawn`) bleibt, ggf. wegen Böen um 10 % erhöhen.

### 2.3 Böenfronten statt globaler Böe (besser als bei den Blättern)

Heute ist der Wind ein einziger Skalar `Wind.Current.X`. Echte Böen sind **Fronten**, die über den Schirm ziehen.

- Pro Schritt eine Tabelle (Stack, `GustColumns = 48`):
  ```csharp
  [SkipLocalsInit] // on SimulateFlakes
  Span<float> gustX = stackalloc float[GustColumns];
  Span<float> gustLift = stackalloc float[GustColumns];
  float columnWidth = desktop.Width / (float)GustColumns;
  float travel = context.Wind.Current.X >= 0 ? -1f : 1f;
  for (int c = 0; c < GustColumns; c++)
  {
      float t = (c * 0.22f) + (travel * (float)context.Time * GustFrontSpeed);   // front moves with the wind
      float n = Noise1D.Fractal(t, 2, 41);                                       // check Noise1D's range (about -1..1)
      gustX[c] = n * GustStrength * MathF.Abs(wind.X) * _scale;                  // stronger wind, stronger fronts
      gustLift[c] = Noise1D.Fractal(t + 17f, 2, 43) * GustLiftStrength * _scale; // updraft/downdraft inside a front
  }
  ```
  Pro Flocke: `int c = Math.Clamp((int)((x - desktop.Left) / columnWidth), 0, GustColumns - 1)`. Das sind 96
  Noise-Aufrufe pro Schritt statt 8 000.
- Startwerte: `GustFrontSpeed = 0.35f` (Noise-Einheiten pro Sekunde), `GustStrength = 0.6f`,
  `GustLiftStrength = 25f` px/s. Bei `wind.X == 0` verschwindet die x-Böe, der Aufwind-Anteil bleibt als leichtes
  Wabern (`GustLiftStrength * 0.4f`), damit Windstille nicht „tot“ wirkt. Nahe Flocken (`z` hoch) bekommen mehr
  (`* (0.5f + 0.5f * z)`).
- Optional (Phase 1b): Spalten-Interpolation zwischen `c` und `c+1`, falls Kanten sichtbar sind (Streifen).

### 2.4 Tests Phase 1 (`SnowEffectTests.cs`)

Bestehende Tests bleiben grün. Prüfe vor allem `Wind_BlowsTheFlakesSideways`, `Flakes_SettleOnTheWindowAndTheFloor`,
`FrameLoop_DoesNotAllocateOnceWarm`, `SimulationStep_StaysWithinTheBudget`, `Simulation_IsDeterministic`.

Neu:
- `WindStep_FlakesFollowGraduallyNotInstantly` – Wind springt von 0 auf 200 px/s: mittleres `vx` nach 1 Schritt < 30 %
  des Ziels, nach 2 s > 85 %. (Dafür ggf. interner/öffentlicher Accessor `MeanFlakeVelocityX` wie `FlakeCount`.)
- `GustFronts_MoveAcrossTheScreen` – Mittelwert von `vx` in linker/rechter Bildhälfte unterscheidet sich zeitweise
  und die Korrelationsspitze wandert in Windrichtung (einfacher Test: Maximum der Spalten-`vx` bei t0 und t0+2 s liegt
  an verschiedenen Spalten).
- `NoWind_FlakesStillDrift_ButStayCentered` – bei Windstille Mittel-`vx` ≈ 0 (|·| < 5 px/s), aber `vx`-Varianz > 0.
- `NearFlakes_NeverMoveUpwardPastTheirLanding` – Flocken landen weiterhin auf Fenstern auch bei starkem Aufwind.

---

## 3. Phase 2 – Cursor-Wirbelschleppe und Aufwirbeln (Core)

Ziel: Besser als `LeafEffect.Gust`: kein harter Schwellwert, Strömungsbild mit Nachlauf statt nur Schub.

### 3.1 Weicher Einfluss statt Schalter

```csharp
public const float CursorReach = 120f;          // px at 100 %, larger than leaves: flakes are light
private const float CursorMinSpeed = 120f;      // px/s at 100 %: below this the cursor does nothing at all
private const float CursorFullSpeed = 1200f;    // px/s at 100 %: at this speed the effect is at full strength
private const float CursorCoupling = 0.55f;     // share of the cursor velocity a flake takes over at full strength
private const float CursorSwirl = 0.35f;        // sideways wake component (vortex), share of the cursor speed
float speed = context.CursorVelocity.Length();
float power = Smoothstep(CursorMinSpeed * _scale, CursorFullSpeed * _scale, speed);   // 0..1, no cliff
if (power <= 0f) return;
```

Teleport-Sprünge (> 20 000 px/s) filtert `CursorMotion` schon, nichts doppelt machen.

### 3.2 Kraft pro Flocke

Nur Flocken mit `|dx| < radius && |dy| < radius` prüfen (Bounding-Box vor `Sqrt`; bei 8 000 Flocken ist das der
Schlüssel zum Budget). Dann:

```csharp
float distance = MathF.Sqrt(distSq);
float falloff = 1f - (distance / radius);
falloff *= falloff;                                     // soft core, long gentle tail
float depth = 0.35f + (0.65f * z);                      // the cursor lives in the near plane: far flakes barely care
float w = power * falloff * depth;
Vector2 dir = offset / MathF.Max(distance, 1e-3f);
Vector2 swirl = new(-dir.Y, dir.X);                     // perpendicular to the radial direction
float side = MathF.Sign(Vector2.Dot(swirl, velocity));  // swirl turns the way the cursor passes: a real wake
Vector2 targetV = (velocity * CursorCoupling) + (swirl * side * speed * CursorSwirl) + (dir * speed * 0.15f);
float k = MathF.Min(1f, w * CursorGain * dt);           // CursorGain = 14 /s: reaches the target in about 70 ms at w = 1
_flakeVx[i] += (targetV.X - _flakeVx[i]) * k;
_flakeVyExtra[i] += (targetV.Y - _flakeVyExtra[i]) * k;
_flakeSpin[i] += MathF.CopySign(3f * w, side);          // flakes whirl a bit
```

Weil Phase 1 Trägheit eingebaut hat, bleibt die Wirbelschleppe **nach** dem Cursor 0,3–0,6 s sichtbar und läuft
sanft aus. Das ist der Hauptunterschied zu den Blättern (die kriegen nur einen Stoß).

Dieselbe Funktion für **Klumpen** (kleiner Faktor `0.4f`) und **Pulver** (3.3), damit alles mit der Maus
zusammenhängend reagiert.

Rechenaufwand: Schleife nur ausführen, wenn `power > 0`. Sonst 0 Kosten.

### 3.3 Aufwirbeln liegender Haufen („Pulverpool“)

Neuer fester Pool für Pulverpartikel (analog `_clump*`):

```
public const int MaxPowder = 3_000;
_powderX, _powderY, _powderVx, _powderVy   float[]
_powderVolume                              float[]   // square pixels, carried snow (may be 0 for pure decoration)
_powderLife                                float[]   // seconds left
_powderSize                                float[]   // radius at 100 %
_powderHome                                long[]    // window it was blown off, for WindowOcclusion like the clumps
```

Mit `SpawnPowder(...)`, `RemovePowder(i)` (alle Arrays swappen), `PowderCount`, `PowderVolume`
(Summe im Flug, wie `FallingVolume`).

**Aufwirbeln durch den Cursor** (`BrushPiles(context, power)`):

- Für jedes horizontale Segment mit Feld, dessen `Position` (Oberkante) in `[cursor.Y - reach, cursor.Y + 0.5 reach]`
  liegt **und** `cursor.X` in `[Start - reach, End + reach]`: betroffene Bins = die im Radius (Index über `BinAt`).
- Pro Bin `take = height * BrushRate * power * falloff * dt` (`BrushRate = 3.5f` 1/s), nie mehr als
  `height - 0.4 px`: eine dünne Decke bleibt zurück (sieht natürlicher aus als blanker Streifen).
- Das genommene Volumen (`take * BinWidth`) verlässt das Feld **sofort** (über eine neue `SnowField.Lift(bin, height)`
  mit Buchführung, siehe 3.5) und wird in 1–3 Pulverpartikel gepackt, Startgeschwindigkeit =
  `velocity * 0.5 + up * (60..140 px/s)` plus Zufall, `life = 0.8–1.6 s`, `size` ~0,9–1,6 px.
- Obergrenze **pro Schritt**: `MaxPowderPerStep = 24`, damit wildes Mausschütteln nicht den Pool leert. Reicht
  der Pool nicht, bleibt der Schnee im Feld (kein Verlust, wie in `SlideOff`).
- `field.Relax` läuft danach wie gewohnt, ein entstandener Graben glättet sich selbst – das ist gewollt.

**Pulverflug** (`SimulatePowder`): Schwerkraft schwach (`0.25 * Gravity`), hoher Luftwiderstand
(`Drag 4/s` Richtung Wind), Cursorkraft wie in 3.2, `life -= dt`.
- Trifft das Teilchen `TryFindLanding` → `field.Add(local, volume)`, Teilchen weg (Volumen kehrt zurück).
- Läuft `life` ab: Volumen **geht verloren**. Verbuche es in `public float BlownAwayVolume` (Test!). Damit bleibt
  die Bilanz nachweisbar. Optional: Restvolumen als kleiner Klumpen weiterfallen lassen (`SpawnClump`), wenn Platz ist.
  Das ist schöner als Verschwinden; Test dafür anpassen.
- Pulver wird nicht gezeichnet, wenn ein fremdes Fenster darüber liegt (`WindowOcclusion.HidesFalling(..., home)`).

**Emit**: `SpriteShape.Flake`, `Variant = 0` (weicher Blob), Radius `size * _scale`, Alpha
`MathF.Min(1f, 0.9f * brightness) * Math.Clamp(life / 0.4f, 0f, 1f)` (Ausblenden), Farbe wie Flocken. Das sind
höchstens `MaxPowder` zusätzliche Sprites, nur wenn welche existieren.

### 3.4 Einschläge stauben („Landing Puff“)

- Landet ein **Klumpen**: `n = Math.Clamp((int)(volume / (4 * _scale * _scale)), 0, 6)` Pulverpartikel
  (`volume = 0`, reine Dekoration!), Richtung fächerförmig nach oben/seitlich, `life = 0.35–0.7 s`.
  So hat Abschütteln/Schließen Wucht, ohne Massenbilanz zu berühren.
- Landet eine **nahe, große** Flocke (`z > 0.85`): mit Wahrscheinlichkeit `0.04` ein winziges Pulver (Dekoration).
  Zu viel davon sieht nach Rauschen aus (vgl. Regen-Befund D5). Wenn es im FrameDump nach Rauschband aussieht,
  weglassen.
- Dekorations-Pulver zählt nicht in `PowderVolume`, trägt 0 Volumen.

### 3.5 `SnowField`-Erweiterungen (nur Buchführung)

- `public float Lift(int bin, float height)` – nimmt höchstens `height` aus dem Bin, gibt das **Volumen**
  (`taken * BinWidth`) zurück. Setzt nichts auf Negativ. Wird nur für Cursor/Wind-Abtrag benutzt.
- Keine Änderung an `Add`, `Relax`, `Melt`, `Shed`, `Resize`. `IsBare` bleibt korrekt (Lift macht ein Feld nicht
  bare).
- Tests in `SnowFieldTests.cs`: `Lift_RemovesAtMostWhatIsThere_AndReturnsVolume`,
  `Lift_ThenAdd_RestoresTheOriginalVolume`.

### 3.6 Tests Phase 2 (`SnowEffectTests.cs`)

Cursor setzen wie bei den Blättern über `engine.SetCursor(position, velocity)`.

- `Cursor_BelowMinSpeed_DoesNotTouchFlakes` – 80 px/s: kein einziger `vx` ändert sich gegenüber Referenzlauf.
- `Cursor_SweepingThroughFlakes_PushesThemAlongAndLeavesAWake` – Flocken im Radius haben `vx` mit Vorzeichen des
  Cursors, und **nach 0,3 s ohne Cursor** ist `vx` noch > 25 % des Spitzenwerts (Trägheit!), nach 2 s abgeklungen.
- `Cursor_Effect_GrowsSmoothlyWithSpeed` – drei Läufe mit 200 / 600 / 1200 px/s: mittlere Auslenkung streng monoton,
  kein Sprung (keine Stufe wie bei den Blättern).
- `Cursor_FarFlakes_ReactLessThanNearFlakes`.
- `Cursor_OutsideTheReach_AffectsNothing`.
- `Cursor_OverAPile_LiftsSnowIntoPowder_WithoutLosingAny` – Volumen Feld + `PowderVolume` + `BlownAwayVolume` +
  Klumpen im Flug = vorher (± 1e-3 relativ).
- `Cursor_OverAPile_LeavesAThinLayer` – Höhe nie < 0,4 px·scale, wo vorher Schnee lag, nach einmaligem Wischen.
- `Powder_LandingOnASurface_ReturnsItsVolume`.
- `Powder_ExpiredInTheAir_IsCountedAsBlownAway`.
- `Brushing_NeverExceedsThePowderBudgetPerStep`.
- `Cursor_SwipeAcrossManyPiles_StaysWithinThePowderPool` (kein Überlauf, kein Index-Fehler).
- `ClumpLanding_SpawnsDecorationPowder_ThatCarriesNoVolume` und `..._DoesNotChangeTheVolumeBookkeeping`.
- `FrameLoop_WithCursorSweeps_DoesNotAllocate` – wie `FrameLoop_DoesNotAllocateOnceWarm`, aber mit Cursor-Zickzack.
- `SimulationStep_WithCursorSweeps_StaysWithinTheBudget` – Voll-Intensität (8 000 Flocken) + Cursor mitten drin.
  **Dieser Test entscheidet, ob die Bounding-Box-Vorprüfung wirklich greift.**

---

## 4. Phase 3 – Wind verweht den Haufen (Spindrift)

Ziel: Bei starkem Wind staubt der Schnee von den Kanten und von den Spitzen. Dadurch „lebt“ auch ein ruhiger Haufen,
und der Wind wird sichtbar, ohne dass man etwas tut. Das haben die Blätter nicht.

- Trigger: `windSpeed = |wind.X| / _scale`. Erst ab `SpindriftWindThreshold = 110f` px/s, volle Wirkung bei
  `260f`. Berechne `strength = Smoothstep(110, 260, windSpeed)`; bei 0 wird die ganze Methode übersprungen.
- Pro Feld und Schritt **höchstens eine** Zufallsziehung: mit Wahrscheinlichkeit
  `p = strength * SpindriftRate * dt * (field.Width / (100f * _scale))` (`SpindriftRate = 0,35` pro 100 px und
  Sekunde) wähle **einen** zufälligen Bin, nimm `Lift(bin, 0.35f..0.9f · _scale)` nur wenn `height[bin] > 1.5·scale`
  (nur die Oberfläche der höheren Teile, nie bis auf den Boden). Kein Bin-Scan über das Feld.
- Pulverpartikel: Geschwindigkeit `wind * (0.7..1.1) + up (20..70 px/s)`, `life 1.2–2.5 s`, Volumen = Lift-Volumen.
  Es fliegt mit dem Wind und landet auf der Lee-Seite oder fällt vom Fenster – genau das gewünschte Verwehen.
- Windwechsel: bei Windrichtung nach rechts nur Bins aus der **linken** Feldhälfte zu 70 % wählen (Windseite
  erodiert stärker), sonst gleich. Billig: Zufallsbin in `[0, N)` und bei Fehlpassung einmal gespiegelt.
- Wenn `RainIntensity > 0` oder `melting`: **kein** Spindrift (nasser Schnee weht nicht).
- Frost: gefrorener Altschnee (`Frozen`) weht weniger: `strength *= 0.5f`.

### Tests Phase 3
- `Spindrift_BelowWindThreshold_DoesNothing`.
- `Spindrift_StrongWind_CarriesSnowDownwindAndConservesVolume` (Feld + Pulver + verweht = vorher).
- `Spindrift_NeverTakesTheLastLayer`.
- `Spindrift_NotWhileRaining`.
- `Spindrift_IsDeterministic` (zwei Läufe, gleicher Seed, gleiches Ergebnis).
- Budget-Test aus Phase 2 mit Wind 300 px/s und vollem Haufen auf 10 Fenstern.

---

## 5. Phase 4 – Fenster als Störkörper (optional, nur wenn Zeit)

Ein schnell bewegtes Fenster verdrängt Luft. Heute bekommt es nur seinen eigenen Schnee „geschüttelt“.

- In `OnMoved`: Fensterbewegung (`windowEvent.Velocity`, `windowEvent.Bounds`) als **temporäre Kraftquelle** merken
  (kleine feste Tabelle `MaxWakes = 8`: Rechteck, Geschwindigkeit, `ttl = 0,35 s`).
- In `SimulateFlakes`: nur Flocken in Rechteck + `WakeMargin = 40 px` bekommen `(velocity * 0.4 - v) * k` wie in 3.2.
- Wirkung: Beim Ziehen eines Fensters durch den Schneefall werden Flocken vor/neben der Kante mitgerissen.
- Nur umsetzen, wenn Phase 1–3 sauber sind und der Budgettest Luft lässt. Sonst streichen und als Idee in den ADR.

---

## 6. Performance-Regeln und Bilanz

| Posten | Heute | Ziel |
|---|---|---|
| Sim pro Flocke/Schritt | ~15 Flops | + 3 Mul-Add, + 1 Tabellen-Lookup, **0** transzendente Funktionen |
| Noise-Aufrufe pro Schritt | 0 | 96 (Böenfront) |
| Cursor-Schleife | – | nur bei `power > 0`; Box-Test vor `Sqrt` |
| Zusätzliche Sprites | – | ≤ `MaxPowder` (nur wenn aktiv); Flocken/Klumpen/Haufen unverändert |
| Neuer RAM | – | ~ `MaxFlakes·12 B` + `MaxPowder·44 B` ≈ 0,3 MB |
| Allokation im Loop | 0 | 0 |

Regeln:
- `Sqrt` nur für Flocken innerhalb der Cursor-Box, `Exp`/`Log` nur beim Spawn.
- `stackalloc` nur mit kleinen konstanten Größen (48 Floats) und `[SkipLocalsInit]`.
- Pulver-Pool wird nicht aufgeräumt/umsortiert, nur Swap-Remove (wie Flocken).
- Wenn der Budgettest knapp wird: zuerst `GustColumns` runter, dann Cursor nur jeden zweiten Schritt auswerten
  (Impuls verdoppeln), erst zuletzt Flockenzahl anfassen.
- Messen: `SimulationStep_StaysWithinTheBudget` + neue Varianten; Zahlen (Sim-Zeit, Sprite-Anzahl) in die PR-Beschreibung.

---

## 7. Phase 5 – FrameDump, Doku, Abnahme

1. Neue FrameDump-Szene `tools/Sillfall.FrameDump/Scenes/snow-gusty.json` (Wind ~200 px/s, hohe Böigkeit, zwei Fenster
   mit Haufen), damit Böenfronten und Spindrift ein Bild haben. Falls FrameDump Cursor-Parameter kennt, zusätzlich
   `snow-brushed.json` mit Cursor-Wisch über einem Haufen. Wenn nicht: nicht erweitern, in die Checkliste.
2. **Goldens:** Alle bestehenden `snow-*`-Goldens müssen gleich bleiben, solange keine Cursor-/Wind-Einwirkung
   stattfindet (Flocken bewegen sich nur subtil anders: durch die Trägheit ändern sich Positionen!). Es ist **erwartet**,
   dass Snow-Goldens sich ändern. Alte löschen, Kandidaten (`previews/golden-actual-*.png`) **nicht selbst committen**,
   im PR auflisten und Freigabe abwarten (Regel 6).
3. ADR-0007 um `## Amendment 2026-11: snow v2 (inertia, cursor wake, powder)` (Englisch) ergänzen:
   Flocken-Geschwindigkeit/Drag, Böenfronten, Cursor-Wirbelschleppe, Pulverpool mit Volumenbilanz (`BlownAwayVolume`),
   Spindrift, Budget-Bilanz, geschätzte Werte als Schätzung markieren.
4. In `docs/adr/0009-leaves.md` unter Consequences einen Satz ergänzen: Cursorkraft von Schnee analog, aber weich
   (kein Schwellwert). Nicht das Laub-Verhalten ändern.
5. Checkliste `docs/manual-tests/snow-v2.md` (Englisch), abzuhaken auf echter Hardware:
   - Maus langsam durch Schneefall: Flocken weichen sichtbar aus, Maus schnell: Wirbelschleppe mit Nachlauf
   - Maus über Haufen: Schnee stiebt auf, dünne Decke bleibt, Haufen glättet sich
   - Starker Wind: Böen ziehen sichtbar über den Schirm, Haufen verwehen leicht, nichts flackert
   - Windstille: Schnee bleibt lebendig (leichtes Wabern), nicht erstarrt
   - Klumpen fallen: kleiner Staub beim Aufprall, kein Rauschband
   - 100 % und 200 % Skalierung: gleiche Wirkung, gleicher Radius gefühlt
   - Dunkler und heller Hintergrund: Pulver sichtbar, nicht grell
   - Leistung: CPU/GPU-Last bei 100 % Intensität mit und ohne Mausbewegung (Task-Manager), Vorher/Nachher
   - Nach Schneeende: Haufen schmilzt, Pulver weg, Effekt geht in den Leerlauf (0 Frames)
6. Fortschritt in `docs/manual-tests/` eintragen wie bei den anderen Milestones.

---

## 8. Reihenfolge der Commits

1. `Snow: flake velocity and wind-following drag` (Phase 1: 2.1, 2.2)
2. `Snow: travelling gust fronts` (2.3) + Tests 2.4
3. `SnowField: Lift` + Tests (3.5)
4. `Snow: powder pool and landing puffs` (3.3 Pool, 3.4), ohne Cursor
5. `Snow: cursor wake and brushing` (3.1, 3.2, 3.3 Aufwirbeln) + Tests 3.6
6. `Snow: spindrift` (Phase 3) + Tests
7. (optional) `Snow: moving windows disturb the air` (Phase 4)
8. `Snow v2: scenes, ADR amendment, checklist` (+ Golden-Kandidaten nur auflisten)

Nach jedem Commit: Core-Tests, `dotnet format --verify-no-changes`; vor dem PR CI (Job `windows`) prüfen.

## 9. Definition of Done

- [ ] Alle Core- und Render-Tests grün, `dotnet format` sauber, Smoke-Test ohne Allokation.
- [ ] Budget-Tests (Sim < 1,0 ms p95 inkl. Cursor-Wisch und Starkwind) grün.
- [ ] Massenbilanz-Tests grün, inkl. Pulver/Spindrift (`BlownAwayVolume` verbucht).
- [ ] Keine Textur-Assets, keine neuen Einstellungen, Core ohne Windows-Referenzen (`ArchitectureTests`, `PrivacyInvariantTests`).
- [ ] `Simulation_IsDeterministic` weiter grün.
- [ ] Goldens vom Maintainer visuell abgenommen, Checkliste vorhanden, ADR-Amendment geschrieben.
- [ ] PR-Beschreibung mit Zahlen (Sim-Zeit, Sprites vorher/nachher) und FrameDump-Bildern.
