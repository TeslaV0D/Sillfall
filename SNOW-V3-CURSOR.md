# Schnee v3 – Schön, weich, ortsbewusst (Anleitung für Cursor)

> Auftrag: Nach Release 0.1.4 (Schnee v2.1) reagiert der Schnee richtig auf die Maus, aber er sieht noch nicht gut
> genug aus. Der Maintainer hat auf echter Hardware vier Punkte gefunden. Alle vier sind zu lösen:
>
> 1. **Wegfliegen ist nicht weich genug.** Wenn die Maus Schnee wegschiebt, wirkt das ruckartig und gleichförmig.
>    Verhalten und Reaktion auf Maus, Fensterbewegungen usw. sollen „richtig schön“ werden.
> 2. **Schnee zwischen gruppierten Fenstern.** Zwei Fenster übereinander angedockt (Snap), Fokus auf einem dritten
>    Fenster: Auf der Oberkante des unteren Fensters liegt ein Schneestreifen, der in das obere Fenster hineinragt.
>    Allgemein: Verhalten bei unterschiedlichen Fensteranordnungen verbessern.
> 3. **Maximale Höhe überall gleich.** Bei voller Höhe entsteht ein flaches Plateau mit exakt gleicher Höhe (z. B. auf der
>    Taskleiste: eine flache Platte mit schrägen Enden). Das soll abwechslungsreich und natürlich werden.
> 4. Dünne Schneeschichten sehen **zackig** aus (einzelne 2-px-Spitzen nebeneinander, wie Gras).
>
> Lies vorher `CLAUDE.md`, `docs/adr/0007-snow.md` (inkl. Amendments v2 und v2.1), `docs/adr/0004-window-tracking-and-surfaces.md`
> (Window-Tracking), `src/Sillfall.Core/Effects/Snow/SnowEffect.cs`, `SnowField.cs`,
> `src/Sillfall.Core/Surfaces/SurfaceExtractor.cs`, `src/Sillfall.Core/Rendering/Sprite.cs` (Formen `WaterFilm`,
> `Flake`). Alle Regeln aus `CLAUDE.md` gelten weiter: 0 B Allokation im Frame-Loop, Core Windows-frei,
> Privacy-Invarianten, Goldens **nicht** selbst committen. Code, Bezeichner, Kommentare, ADR und Checklisten auf
> **Englisch**.

---

## 0. Rahmen

- Branch `feat/snow-v3` von `main`. Ein PR. Jede Phase ein Commit, danach Build, Core-Tests und
  `dotnet format --verify-no-changes` grün.
- Remote-Session (Linux): wie in `RAIN-V2-CURSOR.md` Abschnitt 0.1. Optik nur über das CI-Artefakt `previews`.
- **Kein neuer Shader.** Die vorhandene Form `SpriteShape.WaterFilm` (Trapez mit linker/rechter Höhe, harte Seiten,
  weiche Oberkante) reicht für glatte Haufen. Keine neuen Assets, keine neuen Einstellungen in `AppSettings`.
- Alle Zahlen sind **Startwerte**. Im ADR als Schätzung markieren. Feintuning über FrameDump-Bilder und die
  Hardware-Checkliste.
- Massenbilanz bleibt heilig: Jede neue Operation auf `SnowField` hält die Bücher (Feld + abgeworfen + geschmolzen +
  gehoben + übergeben = hinzugefügt). Bestehende Bilanz-Tests erweitern, nicht lockern.
- Budget: Sim < 1,0 ms p95 ist das Ziel aus PLAN.md, die Tests prüfen weiter die 4-ms-Grenze. Sprite-Zahl für
  Haufen darf nicht steigen (heute bis 3 pro Bin, Ziel 2).

---

## 1. Diagnose

### 1.1 Schnee zwischen gruppierten Fenstern (Screenshot des Maintainers)

Bild: Hochformatmonitor (1080 × 1920, 100 %), oben ein Fenster, darunter direkt angedockt ein zweites, Fokus auf einem
dritten. Auf der Oberkante des unteren Fensters liegt ein Schneestreifen, der etwa 10 bis 15 px in das obere Fenster
hineingezeichnet wird.

Ursache im Code (`SurfaceExtractor.AddTopEdge`):
- Eine Oberkante wird nur von **höheren** Fenstern in der Z-Reihenfolge verdeckt (`above = all[..index]`).
  Fokus auf einem dritten Fenster ändert die Z-Reihenfolge der beiden: Liegt das untere Fenster in Z **vor** dem
  oberen, zählt das obere gar nicht, die Kante gilt als frei, obwohl ein Fenster direkt darauf sitzt.
- Auch bei passender Z-Reihenfolge: Der Test `higher.Top <= row && higher.Bottom >= row` greift nur, wenn das obere
  Fenster die Kantenzeile oder die Zeile direkt darüber berührt. Ein Spalt von ein paar Pixeln (DWM-Rahmen, Snap)
  macht die Kante wieder frei, mit 1 bis 3 px Platz.
- Nahe Flocken, die über dem oberen Fenster fallen, werden nur **verdeckt gezeichnet** (`WindowOcclusion`), die
  Simulation läuft weiter. Sie fallen durch das obere Fenster und landen in der Fuge.
- `SnowField` kennt keine Decke: Der Haufen wächst bis 28 px und wird über das obere Fenster gemalt.

### 1.2 Flache Plateaus (Screenshot Taskleiste)

- `MaxPileHeight = 28 px` ist für jede Fläche und jeden Bin gleich. `SnowField.Add` füllt bis zur Grenze und verteilt den
  Rest auf Nachbarn bis 8 Bins weit (`SpillDistance`). Ergebnis: eine exakt flache Platte, die nur an den Enden mit
  45° abfällt (`Relax`).
- Der Böschungswinkel ist überall exakt gleich (`ReposeSlope = 1`), also sind auch die Flanken gerade Linien.

### 1.3 Zackige dünne Schichten

- Jede Flocke legt ihr ganzes Volumen (`VolumePerFlake · …` ≈ 1 bis 3 px²) in **einen** 2-px-Bin: ein Bin wird 0,5 bis
  1,5 px höher als der Nachbar. `Relax` glättet erst ab 2 px Unterschied (Böschung = Bin-Breite). Darunter bleibt
  jede Spitze stehen.
- `EmitPiles` zeichnet pro Bin ein Rechteck (plus Bruchzeile und Schatten): Treppen und Spitzen werden 1:1 sichtbar.

### 1.4 Wegfliegen nicht weich (`BrushPiles`, `SpawnBrushDebt`, `SimulatePowder`)

| # | Ursache | Folge |
|---|---|---|
| W1 | Alle Partikel eines Schritts starten an **einem** Punkt (`_brushDebtX/_brushDebtY` = letzter bearbeiteter Bin) | Stoßweise Ausbrüche an einer Stelle statt einer Fahne entlang des Wischwegs |
| W2 | Emission nur pro Simulationsschritt, alle Partikel mit Alter 0 | Bei 60/144 Hz Bildrate gegen 120 Hz Schritt pulsieren die Partikel in Wellen |
| W3 | Alle Volumenpartikel gleich groß (`PowderPieceVolume`), gleiche Physik (Drag 1,2, Schwerkraft 0,6 g) | Gleichförmig, „Konfetti“ |
| W4 | Startgeschwindigkeit = `0,7 · CursorVelocity` ohne Glättung plus kleine Streuung | Richtung zittert mit jedem Cursor-Abtastwert, Fahne wirkt unruhig |
| W5 | Partikel erscheinen sofort mit voller Größe und Deckkraft | Aufpoppen |
| W6 | Kein Luftverhalten: keine Turbulenz, kein Schweben, Landung auf **einem** Bin | Partikel fliegen wie Kiesel, Landung macht Spitzen |
| W7 | Der Haufen reagiert nur durch Abtrag (Graben mit steilen Wänden). Nichts wird geschoben | Kein „Schaufel“-Gefühl, harte Grabenkanten |

### 1.5 Fensterbewegung grob

- Ruck-Logik mit Schwellwert (`JerkThreshold = 2500 px/s`, `OnMoved`, `DetectStops`): unter der Schwelle passiert
  nichts, darüber fällt 40 bis 100 % des Schnees auf einmal als Klumpen ab. Es gibt keinen Übergang.
- `Resize` resampelt den Haufen auf die neue Breite: Beim Ziehen am rechten Rand wird der Schnee **gedehnt** statt
  liegen zu bleiben und über den Rand zu fallen.
- Vertikale Beschleunigung (Fenster schnell nach unten reißen) hat keine Wirkung.

---

## 2. Phase 1 – Fensteranordnung: Fugen, Decken, Wände, Nachbarn

Ziel: Schnee liegt nur dort, wo er physikalisch liegen kann, unabhängig von der Z-Reihenfolge.

### 2.1 Fugen ausschließen (`SurfaceExtractor`, gilt für alle Effekte)

- Neue Regel in `AddTopEdge`: Eine Oberkante ist dort **nicht** frei, wo **irgendein** Fenster (jede Z-Position, nicht
  nur höhere) mit seiner Unterkante in `[row - SeamGap, row]` liegt und sich horizontal überschneidet.
  `SeamGap = 6 px × ScaleFactor des Monitors` (aus `MonitorInfo.ScaleFactor`).
- Das gilt bewusst für alle Effekte (Regen, Laub, Gras auch): In einer Fuge darf nichts liegen. ADR-0004 bekommt ein
  kurzes Amendment.
- Tests in `SurfaceExtractorTests`:
  - `TopEdge_WindowSittingOnIt_IsNotExposed_WhateverTheZOrder` (beide Z-Reihenfolgen)
  - `TopEdge_WithSmallGapBelowAnotherWindow_IsNotExposed` (Spalt 3 px)
  - `TopEdge_WithLargeGapBelowAnotherWindow_IsExposed` (Spalt 60 px)
  - `TopEdge_SeamGap_ScalesWithMonitorDpi`
- Bestehende Goldens anderer Effekte prüfen. Ändern sie sich, im PR begründen.

### 2.2 Decke und Schutzdach pro Bin (`SnowField`, `SnowEffect`)

Neu in `SnowField`: zwei Arrays mit Bin-Länge (Allokation nur im Konstruktor und in `Resize`, wie `_height`):

- `Ceiling[b]`: Höchste geometrisch mögliche Höhe in px. Abstand zur Unterkante des nächsten Fensters (jede
  Z-Position) über diesem Bin, sonst Abstand zur Oberkante des Monitors. Minus `1 px × scale` Luft.
- `Exposure[b]` (0..1): Wie viel Himmel über dem Bin ist.
  - Kein Fenster über dem Bin: `1`.
  - Fenster mit Spalt `gap` darüber: `smoothstep(SeamGap, ShelterDepth, gap)` mit `ShelterDepth = 140 px × scale`,
    angehoben auf `1` in der Nähe der Enden des Überhangs (Schnee weht seitlich hinein): innerhalb von `1,5 · gap`
    vom Rand des Überhangs linear auf 1.
- Berechnung in `SnowEffect.OnSurfacesChanged` für jedes horizontale Feld. Nur Fenster, die sich horizontal
  überschneiden und deren Unterkante über der Fläche liegt, und nur für die Bins in ihrem x-Bereich. Allokationsfrei
  (Arrays der Felder überschreiben). Bei Fenster-Drags wird das pro Frame aufgerufen: Kosten im Budget-Test prüfen
  (20 Fenster, 20 Felder).
- Wirkung:
  - **Flocken:** Landet eine Flocke auf Bin `b`, wird sie nur mit Wahrscheinlichkeit `Exposure[b]` abgelegt (sonst
    entfernt, sie lag konzeptionell auf dem Fenster darüber). Flocken haben kein verbuchtes Volumen, das ist also
    bilanzneutral.
  - **Klumpen und Pulver** (mit Volumen) landen normal. Die Decke gilt trotzdem (nächster Punkt).
  - **Höhengrenze:** Die effektive Kapazität (Phase 3) ist `min(Capacity[b], Ceiling[b])`.
- **Zusammendrücken:** Sinkt `Ceiling` unter die Höhe (Fenster wird über den Haufen geschoben, Fenster andocken),
  wird der Überschuss in diesem Schritt herausgedrückt: zuerst zu Nachbarn mit Platz (über `Relax` mit Decke), was
  nirgends passt, als `LeftShed`/`RightShed` über die Enden. Dort fällt es als Klumpen herunter: Beim Andocken sieht
  man Schnee seitlich herausquellen. Das ist gewollt.
- Tests:
  - `Pile_UnderAnotherWindow_NeverExceedsTheGap` (Spalt 20 px: Höhe ≤ 19 px, auch beim Zuschütten)
  - `Pile_UnderAnOverhang_GetsLessSnowThanInTheOpen` (gleich lange Schneezeit: Volumen unter Dach < 40 % des Volumens im Freien)
  - `Pile_NearTheEndOfAnOverhang_GetsSnowBlownIn`
  - `DockingAWindowOntoAPile_SqueezesTheSnowOutOverTheEnds_WithoutLosingAny` (Bilanz)
  - `MovingAWindowDownOntoAPile_LowersItsCeilingSmoothly`

### 2.3 Wände und Nachbarn an den Enden

Heute fällt alles, was über ein Ende rutscht, als Klumpen herunter (`LeftShed`/`RightShed` → `SpawnClump`, Boden:
verschwindet). Neu, pro Ende des Feldes (beim Berechnen der Decke mit ermittelt, pro Ende ein `EndKind`):

- **Offen** (nichts daneben): wie heute, Klumpen fallen.
- **Wand**: Ein Fenster (jede Z-Position) steht mit seiner Seite höchstens `2 px × scale` neben dem Ende und ragt
  mindestens `8 px × scale` über die Fläche. Dann rutscht dort nichts ab: Der Böschungsrand an diesem Ende entfällt in
  `Relax`, Schnee lehnt sich an die Wand an (Verwehung). Kapazität an der Wand plus 20 % (Schneewehe in der Ecke).
- **Nachbar**: Eine andere horizontale Fläche liegt in derselben Zeile (± 2 px × scale) und beginnt höchstens
  `2 px × scale` neben dem Ende (zwei nebeneinander angedockte Fenster, gleiche Oberkante). Dann wird der Überlauf an
  den Nachbarn übergeben (`neighbor.Add(nahes Ende, volume)`), und `Relax` gleicht zusätzlich über die Grenze aus
  (die zwei Rand-Bins tauschen nach derselben `Settle`-Regel). Beide Felder wirken wie eine durchgehende Kante.
- **Boden am Monitorrand**: Monitorrand ohne Nachbarmonitor = **Wand** (Schnee sammelt sich in der Ecke, verschwindet
  nicht mehr). Nachbarmonitor mit Boden in gleicher Zeile = Nachbar. Nachbarmonitor mit tieferem Boden = offen (fällt
  als Klumpen hinüber).
- Tests: `SideBySideWindows_SameTop_ShareTheirSnow`, `SideBySideWindows_NoClumpsFallIntoTheGap`,
  `PileAgainstATallerWindow_BanksUpAgainstTheWall`, `Floor_AtAScreenEdgeWithoutNeighbour_KeepsItsSnow`,
  `Floor_NextToAMonitorWithTheSameFloor_PassesSnowOn`, und für alle: Bilanz.

### 2.4 Weitere Anordnungen (nur prüfen und testen, Verhalten muss stimmen)

- Maximiertes Fenster / Oberkante am Monitorrand: kein Schnee (gibt es schon, Test behalten).
- Fenster teilweise über dem oberen Monitorrand: `Ceiling` = Abstand zum Monitorrand.
- Fenster über zwei Monitore unterschiedlicher Höhe (Hochformat + Querformat): Decke pro Bin aus dem Monitor, in dem
  der Bin liegt. Test mit negativem Ursprung (x = -1080, y = -480).
- Fenster, das von einem höheren Fenster ganz verdeckt ist: Haufen bleibt, wird nicht gezeichnet, bekommt keinen
  neuen Schnee (gibt es schon).
- Kaskadierte Fenster (überlappen schräg): Kombination aus Schutzdach und verdeckten Teilstücken. FrameDump-Szene
  dafür (Phase 6).

---

## 3. Phase 2 – Abwechslungsreiche Haufen

Ziel: Kein Plateau, keine Linealflanken. Jede Fläche hat ihr eigenes, über Zeit stabiles Profil.

### 3.1 Kapazitätsprofil pro Fläche

`SnowField` bekommt `Capacity[b]` (px). Konstruiert aus einem stabilen Seed pro Fläche (Hash aus `SurfaceKey`, nicht
aus Zufall pro Frame, damit das Profil beim Verschieben nicht springt) und **lokalen** Koordinaten (es wandert mit dem
Fenster):

```csharp
// Base height in px at 100 %: narrow windows hold less, wide ones and floors more, each surface a little different.
float widthDip = field.Width / scale;
float baseHeight = Lerp(12f, 34f, Smoothstep(120f, 1400f, widthDip)) * (0.85f + (0.3f * Hash01(seed)));
// Floors: Lerp(18f, 40f, ...) and stronger dunes.
// Dunes (long) and ripples (short): smooth value noise along the surface, see Noise1D.
float dunes = 1f + (DuneAmplitude * Noise1D.Fractal((localX / scale / 220f) + seedOffsetA, 2, seedA));   // amplitude 0.28, floors 0.35
float ripples = 1f + (0.08f * Noise1D.Sample((localX / scale / 38f) + seedOffsetB, seedB));
capacity = Math.Clamp(baseHeight * dunes * ripples, 6f, 42f) * scale;
```

- Berechnet im Konstruktor und in `Resize` (dort nur neue Bins, siehe 5.3). `Noise1D` nur bei Erstellung/Resize, nie
  pro Schritt.
- `MaxPileHeight` bleibt als harte Obergrenze (42 px × scale), Doku anpassen.
- Wind-Wehe (optional, Phase 2b): langsam geglättetes Gefälle `drift` pro Feld (Zeitkonstante 20 s) aus der
  Windrichtung. Leeseite bis +25 % Kapazität, Luvseite bis -15 %.

### 3.2 Weiche Grenze statt Deckel

`SnowField.Add` füllt heute bis zur Grenze und verteilt dann. Neu:

- Ab 75 % der effektiven Kapazität (`min(Capacity, Ceiling)`) bleibt nur ein Anteil liegen:
  `keep = 1 - smoothstep(0.75, 1.05, h / cap)`.
- Der Rest **rollt**: zu einem von zwei zufälligen Kandidaten im Abstand 1 bis 4 Bins, jeweils der niedrigere
  (bergab). Passt es dort auch nicht, weiter wie heute (`SpillDistance`, dann Ende). Zufall aus einem eigenen
  `Pcg32` im Feld (deterministisch, Seed aus dem Flächen-Seed).
- Ergebnis: gerundete Kuppen, die nie exakt gleich hoch sind.

### 3.3 Unregelmäßige Flanken

- `MaxSlope` pro Bin variieren: `Slope[b] = ReposeSlope × binWidth × (0.75 + 0.5 × Hash01(seed, b))`.
  `Settle(i, j)` nimmt den Mittelwert der beiden Bins. Flanken werden leicht unregelmäßig, bleiben aber stabil.
- Bilanz unverändert (Settle verschiebt nur).

### 3.4 Glatte Ablage (behebt 1.3)

- Neue Methode `SnowField.AddSpread(localX, volume)`: verteilt auf drei Bins mit `[0.25, 0.5, 0.25]` (am Rand
  normalisiert). Flocken, Pulver und Klumpen benutzen `AddSpread` (Klumpen behalten ihre breitere Verteilung,
  nur jedes Stück über `AddSpread`).
- `Relax` bekommt eine sehr schwache Glättung für kleine Unterschiede (Schneekriechen): pro Schritt
  `moved = (h[i] - h[i+1]) × CreepRate × dt` mit `CreepRate = 0.6 /s`, nur wenn `|Δ| < MaxSlope`. Bilanzneutral.

### 3.5 Tests Phase 2 (`SnowFieldTests.cs`, `SnowEffectTests.cs`)

- `Capacity_IsStableForTheSameSurface_AndDiffersBetweenSurfaces`
- `Capacity_MovesWithTheWindow` (Fenster verschieben: Profil in lokalen Koordinaten gleich)
- `FullPile_HasNoFlatPlateau` (nach 10 Min. Starkschnee: keine 20 aufeinanderfolgenden Bins mit `|Δh| < 0.05 px`)
- `FullPile_PeaksDifferAcrossTheSurface` (Spannweite der lokalen Maxima > 20 % der mittleren Höhe)
- `ThinLayer_HasNoSpikes` (leichter Schneefall, 60 s: max. `|h[i] - avg(h[i-1], h[i+1])|` < 0.6 px)
- `AddSpread_KeepsTheVolume`, `Creep_KeepsTheVolume`, `VariableSlopes_KeepTheVolume`
- Der bestehende Bilanz-Fuzz-Test (tausende Zufallsoperationen) bekommt die neuen Operationen dazu.
- `Piles_NeverExceedTheMaximumHeightOrTheAngleOfRepose` an die variable Böschung anpassen (Grenze = größte erlaubte).

---

## 4. Phase 3 – Haufen schön zeichnen

`EmitPiles` neu:

- **Anzeigeprofil**: Pro Feld einmal pro Frame `display[b] = (h[b-1] + 2h[b] + h[b+1]) / 4` in einem
  Scratch-Puffer des Felds (nur Anzeige, Simulation unverändert, Puffer mit dem Feld allokiert).
- **Körper**: pro Bin **ein** `SpriteShape.WaterFilm`-Trapez in Schneefarbe, `Variant` = Höhe links
  (Mittel der Anzeigehöhen von `b-1` und `b`), `Param` = Höhe rechts. Glatte, schräge Oberkante ohne Treppen.
  Die eingebaute Glanzlinie der Form ist auf Weiß kaum sichtbar und als leichte Kruste willkommen.
- **Schatten**: ein zweites Trapez mit 30 % der Höhe in `s_shadowColor`, Alpha wie heute.
- **Licht nach Neigung**: Farbe pro Bin leicht nach Neigung `slope = (display[b+1] - display[b-1]) / (2 binWidth)`
  modulieren: nach links oben geneigt bis +4 % heller, nach rechts bis -8 % (leicht bläulich). Premultiplied bleiben
  (`rgb ≤ a`).
- **Glitzer** wie bisher.
- Ergebnis: höchstens 2 Sprites pro Bin statt 3. `HighDpi_ScalesFlakesBinsAndPiles` und Sprite-Zähltests anpassen.
- Render-Test (`SpriteTests` o. ä.): `SnowPile_AdjacentBins_HaveNoSeam` (wie bei WaterFilm im Regen).

---

## 5. Phase 4 – Fensterbewegung weich und physikalisch

### 5.1 Fenstergeschwindigkeit und -beschleunigung glätten

Pro Fenster (heute `_motion`): geglättete Geschwindigkeit (Zeitkonstante 40 ms) aus den Move-Events, daraus die
Beschleunigung. Bei Pausen > `MoveGap` gilt das Fenster als stehend (Geschwindigkeit fällt auf 0, das ergibt den
Bremsruck). Fixed Arrays bzw. das vorhandene Dictionary, keine Allokation pro Event.

### 5.2 Rutschen statt Schwellwert (ersetzt die Ruck-Logik)

Pro Feld ein Gleitzustand `SlideVelocity` (px/s relativ zum Fenster, horizontal):

```csharp
// The snow sticks until the window accelerates harder than static friction allows, then slides with kinetic friction.
float a = -windowAcceleration.X;                       // pseudo force on the snow, px/s²
float stick = StaticFriction * Gravity * scale;        // StaticFriction = 2.5 (sticky snow): slow drags carry it
float slip = KineticFriction * Gravity * scale;        // KineticFriction = 1.2
if (slideVelocity == 0f && MathF.Abs(a) <= stick) { /* stays */ }
else
{
    slideVelocity += (a - MathF.CopySign(slip, slideVelocity == 0f ? a : slideVelocity)) * dt;
    if (MathF.Abs(slideVelocity) < 2f * scale && MathF.Abs(a) <= stick) slideVelocity = 0f;  // comes to rest
}
```

- Ist `slideVelocity ≠ 0`, wird das Höhenfeld pro Schritt um `slideVelocity × dt` verschoben: neue Methode
  `SnowField.Advect(float pixels)` als **Upwind-Fluss** zwischen Nachbar-Bins (volumentreu, bei `|pixels| > BinWidth`
  in Teilschritten). Was über das Ende fließt, geht in `LeftShed`/`RightShed` und fällt als kleine Klumpen mit der
  **Weltgeschwindigkeit** `windowVelocity + slideVelocity` (fliegt in Bewegungsrichtung weiter).
- Nur der **obere** Teil rutscht: Pro Schritt bewegt sich höchstens die Schicht über `0.35 × Höhe` (zweites
  Höhenarray nicht nötig: `Advect` auf den Anteil `share = 0.65` anwenden, Rest bleibt). So bleibt nach einem
  Ruck eine Restschicht, das wirkt natürlich.
- Ergebnis: langsames Ziehen trägt den Schnee mit, schnelles Anfahren lässt ihn nach hinten rutschen und
  kontinuierlich abrieseln, hartes Abbremsen schiebt ihn nach vorn über die Kante. Kein Schalter, keine Sprünge.
- `JerkThreshold`, `OnMoved`-Ruckzweig und `DetectStops` entfallen (Tests umschreiben, Absicht bleibt:
  langsames Ziehen trägt mit, schnelles Rucken wirft ab).

### 5.3 Vertikale Bewegung

- Fenster beschleunigt nach unten stärker als die Schwerkraft (`a_y > Gravity × scale`): Die obere Schicht hebt ab.
  Pro Schritt Anteil `min(1, (a_y / (Gravity × scale) - 1) × 4 × dt)` der Höhe über `0.4 px` als Pulver mit
  **Rücklandung erlaubt** (`homeLocked: false`), Weltgeschwindigkeit = Fenstergeschwindigkeit vor dem Ruck. Steht
  das Fenster wieder, fällt der Schnee zurück auf die Kante. Reißt man weiter, landet er woanders.
- Fenster nach oben gegen eine Decke (2.2): Zusammendrücken wie dort beschrieben.

### 5.4 Größe ändern: Schnee bleibt liegen

`Resize(int width)` resampelt heute. Neu: `ResizeAnchored(int newLeft, int newRight, int oldLeft, int oldRight)`:

- Bleibt der linke Rand gleich, bleiben die Bins am Platz. Wird die Fläche schmaler, fällt der Schnee jenseits des
  neuen rechten Endes als Klumpen herunter (an der Stelle, wo er lag). Wird sie breiter, kommen kahle Bins dazu.
- Linker Rand bewegt: spiegelbildlich, Lokalkoordinaten verschieben (Kapazitätsprofil mit verschieben, damit es
  in Weltkoordinaten stehen bleibt).
- Beide Ränder bewegt (Maximieren/Wiederherstellen, Snap): Schnee fällt komplett als Klumpen von der alten Position
  (siehe 5.5).
- `Resized`-Event liefert `PreviousBounds`, damit ist die Unterscheidung möglich.

### 5.5 Sprung (Snap, Win+Pfeil, Wiederherstellen)

Bewegt sich ein Fenster in einem Event um mehr als `200 px × scale` und war es vorher in Ruhe (kein laufender Drag),
ist es gesprungen. Der Schnee kann nicht folgen: Alles fällt als Klumpen von der **alten** Position
(`PreviousBounds`), leicht gestreut. Bilanz-Test.

### 5.6 Tests Phase 4

- `SlowDrag_CarriesAllSnow` (Beschleunigung < Haftreibung: Volumen bleibt 100 %)
- `HardStart_SnowSlidesBackAndTricklesOffTheTrailingEnd` (Volumen sinkt stetig über mehrere Schritte, nicht in einem)
- `HardStop_SnowSlidesForwardOverTheLeadingEnd`
- `Sliding_LeavesALayerBehind`
- `Sliding_IsContinuous_NoStepInTheShedVolumeOverAccelerations` (Beschleunigung 1000 bis 8000 px/s² in Schritten:
  abgeworfenes Volumen monoton, keine Stufe)
- `YankingTheWindowDown_LiftsSnowThatLandsBackWhenItStops`
- `ResizingFromTheRight_KeepsTheSnowInPlaceAndDropsWhatIsBeyondTheEdge`
- `ResizingFromTheLeft_KeepsTheSnowInPlaceInScreenCoordinates`
- `SnappingAWindow_LeavesItsSnowBehindAsClumps`
- `Advect_KeepsTheVolume`, Bilanz-Fuzz erweitert
- `Shaking_ThrowsTheSnowOff` und `ClosingTheWindow_…` bleiben unverändert grün.

---

## 6. Phase 5 – Mausinteraktion weich und schön (behebt 1.4)

Bild, das entstehen soll: **Der Zeiger schiebt Schnee wie eine Hand oder ein kleiner Schneepflug.** Vor dem Zeiger
wölbt sich eine kleine Bugwelle, ein Teil fliegt in einer weichen Fahne davon (Pulver, das in der Luft wirbelt und
sich sanft setzt, dazwischen ein paar schwerere Brocken in Flugbahnen), eine zarte Staubwolke hängt kurz in der Luft.
Der Graben hat runde Ränder.

### 6.1 Geglättete Wischgeschwindigkeit

- `_brushVelocity`: eigener Tiefpass auf `CursorVelocity` mit Zeitkonstante 70 ms (zusätzlich zur Glättung in
  `CursorMotion`). Alle Startgeschwindigkeiten nutzen `_brushVelocity` (behebt W4).
- Die `power`-Kurve bleibt (Smoothstep 120 → 900 px/s), wird aber auch über 60 ms geglättet, damit das Einsetzen
  und Abklingen weich ist.

### 6.2 Emission entlang des Wegs (behebt W1, W2, W5)

- In `BrushPiles` nicht mehr in einen globalen Topf schreiben, sondern pro abgetragenem Bin einen Eintrag in einen
  festen Ringpuffer `_liftSamples` (Kapazität 256: x, y, Volumen, Home, Floor, Seite). Volumenpartikel entstehen
  **pro Eintrag** proportional zu dessen Volumen (stochastisches Runden mit `_random`), an dessen Ort mit
  ±`0.5 BinWidth` Streuung. Kein Sammelpunkt mehr.
- **Zeitstreuung:** Jedes neue Partikel bekommt ein Startalter `u × dt` (u gleichverteilt) und wird sofort um diese
  Zeit vorintegriert. Die Fahne wird gleichmäßig statt pulsierend.
- **Einblenden:** Alpha und Größe wachsen in den ersten 70 ms von 40 % auf 100 % (neues Array `_powderAge`).
- `MaxPowderPerStep` bleibt als Notbremse, Rest bleibt im Ringpuffer (nicht verworfen, nicht zurück ins Feld außer
  bei vollem Pool wie heute).

### 6.3 Drei Partikelarten (behebt W3, W6)

| Art | Anteil am Volumen | Größe | Physik | Wirkung |
|---|---|---|---|---|
| **Brocken** | 35 % | 1,6 bis 2,8 px, leicht oval (HalfSize x/y 1 : 0,8, langsam rotierend) | Drag 0,9 /s, Schwerkraft 0,85 g | Gewicht, klare Flugbahnen |
| **Pulver** | 65 % | 0,7 bis 1,3 px | Drag 3 /s, Schwerkraft 0,3 g, **Turbulenz** (s. u.), Sway wie Flocken | Fahne, wirbelt, setzt sich sanft |
| **Staub** | 0 % (Deko) | 2,5 bis 5 px, weicher Blob, Alpha 0,12 bis 0,25 | Drag 5 /s, fast schwerelos, wächst über die Lebenszeit ×1,8, blendet aus (0,5 bis 1,1 s) | Weiche Wolke, verbindet alles optisch |

- Turbulenz für Pulver und Staub: dieselbe Böenfront-Tabelle wie die Flocken (`BuildGustFronts`, schon pro Schritt
  vorhanden, Tabelle wiederverwenden statt neu berechnen) plus eine eigene Sway-Phase pro Partikel
  (`sin(phase) × 18 px/s × scale`). Kein Noise-Aufruf pro Partikel.
- Staub: höchstens 1 Staubpartikel pro 2 Volumenpartikel, nur bei `power > 0.3`.
- Volumenpartikel landen mit `AddSpread`. Brocken lösen beim Landen den vorhandenen kleinen Landepuff aus.
- Home-Sperre und „kein Verfall in der Luft“ aus v2.1 bleiben für Brocken **und** Pulver.

### 6.4 Startrichtung

- Richtung: entlang `_brushVelocity`, angehoben um 15° bis 35° (zufällig), Streuung ±20°. Geschwindigkeit:
  `|_brushVelocity| × (0.35 … 0.9)` (Brocken eher unten, Pulver eher oben), begrenzt auf `900 px/s × s`.
- `BrushMinSideSpeed` bleibt für Brocken, für Pulver nur 60 %.
- Zeiger fährt eher senkrecht in den Haufen (|vy| > |vx|): „Stochern“. Schnee spritzt zu **beiden** Seiten
  (Seite nach Bin-Lage relativ zum Zeiger), Krater statt Graben.

### 6.5 Bugwelle (behebt W7)

- Bei horizontaler Bewegung wird ein Anteil des abgetragenen Volumens nicht geworfen, sondern **vor** den Zeiger
  geschoben: `plowShare = Lerp(0.5, 0.15, power)` (langsam: mehr schieben, schnell: mehr fliegen). Ablage mit
  `AddSpread` bei `x + dir × (BrushRadius × 0.6 … 1.0)`.
- Erreicht die Bugwelle das Fensterende, fällt sie über die normale Kanten-Logik ab (Wand/Nachbar/offen aus 2.3).
- Nach dem Abtrag zwei zusätzliche `Relax`-Durchläufe nur für dieses Feld in diesem Schritt: Grabenwände rutschen
  nach, der Graben wird rund.

### 6.6 Luftwirbel der Flocken

- Unverändert in Reichweite und Stärke (v2.1), aber Zielgeschwindigkeit aus `_brushVelocity` (glatt).

### 6.7 Tests Phase 5

- `Brush_ParticlesStartAlongTheSweptPath` (x-Positionen der neuen Partikel decken > 70 % der Wischstrecke über dem
  Haufen ab, nicht nur einen Punkt)
- `Brush_EmissionIsSmooth_AcrossFrameRates` (gleicher Wisch bei 60 und 144 Hz Bildrate: abgetragenes Volumen ± 10 %,
  Partikelzahl ± 15 %, Standardabweichung der Partikel pro Schritt klein)
- `Brush_ParticlesFadeIn` (Alpha im ersten Schritt < 50 %)
- `Brush_ProducesChunksPowderAndDust_InTheConfiguredShares` (Volumenanteile ± 10 %, Staub ohne Volumen)
- `Brush_SlowSweep_PlowsMoreThanItThrows`, `Brush_FastFlick_ThrowsMoreThanItPlows`
- `Brush_PlowWave_FallsOffAtTheWindowEnd`
- `Brush_PokingDown_ThrowsSnowToBothSides`
- `Brush_Trench_HasRoundedWalls` (max. Höhensprung im Graben ≤ Böschung)
- `Brush_DirectionFollowsTheSmoothedVelocity` (zitternde Cursor-Samples: Startrichtungen streuen nicht stärker als
  ±25°)
- Bilanz: Feld + Bugwelle + Luft + andere Flächen + `BlownAwayVolume` = Anfangsvolumen.
- `FrameLoop_WithBrushSweeps_DoesNotAllocate`, Budget-Tests mit Wisch über 10 volle Fenster.

---

## 7. Phase 6 – Szenen, Doku, Abnahme

1. FrameDump-Szenen (eine Monitor-Szene, Fenster und Events wie in `snow-brushed.json`):
   - `snow-docked.json`: zwei übereinander angedockte Fenster (0 und 3 px Spalt) plus eins mit 60 px Spalt. Die Fuge
     bleibt leer, unter dem Überhang liegt weniger Schnee.
   - `snow-side-by-side.json`: zwei angedockte Fenster gleicher Oberkante und ein höheres daneben (Wand).
   - `snow-drifts.json`: 10 Min. Starkschnee auf Fenstern unterschiedlicher Breite und Boden: keine Plateaus,
     unterschiedliche Kuppen.
   - `snow-drag.json`: Fenster langsam ziehen, dann hart anfahren und abbremsen (Window-Events), Schnee rutscht
     und rieselt.
   - `snow-brushed.json` behalten (neue Bilder erwartet).
2. **Goldens:** Alle `snow-*`-Goldens ändern sich (neues Profil, neues Zeichnen). Alte löschen, Kandidaten aus dem
   Artefakt `previews` **nicht selbst committen**, im PR auflisten und auf die Freigabe des Maintainers warten.
   Goldens anderer Effekte nur, wenn 2.1 sie ändert, mit Begründung.
3. ADR-0007: `## Amendment 2026-11: snow v3 (placement, varied piles, smooth motion)` (Englisch). Inhalt: Fugen- und
   Deckenregel, Exposure, Wand/Nachbar, Kapazitätsprofil, weiche Grenze, AddSpread/Kriechen, Zeichnen mit WaterFilm,
   Rutschmodell statt Ruckschwelle, verankerter Resize, Sprung, Bürste mit drei Partikelarten und Bugwelle. Alle
   Werte als Schätzung markiert.
   ADR-0004: kurzes Amendment zur Fugenregel (alle Effekte).
4. Checkliste `docs/manual-tests/snow-v3.md` (Englisch), auf echter Hardware:
   - Zwei Fenster übereinander andocken, Fokus auf drittes Fenster: kein Schnee in der Fuge. Beim Andocken quillt
     vorhandener Schnee seitlich heraus.
   - Zwei Fenster nebeneinander: Schnee liegt durchgehend, nichts fällt in den Spalt.
   - Kleines Fenster neben großem: Schnee lehnt an der Wand.
   - Hochformat- und Querformatmonitor: Bodenschnee in den Bildschirmecken bleibt liegen, am Übergang passt es.
   - Lange schneien lassen: Haufen und Boden haben unterschiedliche Kuppen, keine flache Platte, keine Zacken.
   - Maus langsam durch einen Haufen: Bugwelle, runder Graben. Schnell: weiche Fahne, Brocken, Staubwolke,
     kein Pulsieren, kein Aufpoppen.
   - Fenster langsam ziehen: Schnee fährt mit. Hart anfahren/abbremsen: Schnee rutscht und rieselt ab, nicht alles
     auf einmal. Fenster nach unten reißen: Schnee hüpft.
   - Am rechten Rand verkleinern: Schnee bleibt liegen, fällt über den neuen Rand. Snap: Schnee bleibt zurück.
   - Leistung bei 100 % Intensität, vielen Fenstern und wildem Wischen: CPU/GPU im Task-Manager vorher/nachher.
5. Version nicht anfassen, Release nur auf Anweisung des Maintainers.

---

## 8. Reihenfolge der Commits

1. `Surfaces: no top edge where any window sits on it (seam rule)` + Tests (2.1)
2. `Snow: per-bin ceiling and exposure, squeeze out` + Tests (2.2)
3. `Snow: walls and neighbours at surface ends` + Tests (2.3, 2.4)
4. `Snow: varied capacity profile, soft cap, irregular slopes, spread deposits, creep` + Tests (Phase 2)
5. `Snow: smooth pile drawing with WaterFilm trapezoids` + Tests (Phase 3)
6. `Snow: friction-based sliding, anchored resize, snap, vertical lift` + Tests (Phase 4)
7. `Snow: smooth brush with chunks, powder, dust and plow wave` + Tests (Phase 5)
8. `Snow v3: scenes, ADR amendments, checklist` (Goldens nur auflisten)

## 9. Definition of Done

- [ ] Core- und Render-Tests grün, `dotnet format` sauber, Smoke-Test ohne Allokation, Budget-Tests grün.
- [ ] Bilanz-Tests inkl. aller neuen Operationen (Decke, Wand/Nachbar, Advect, verankerter Resize, Bugwelle) grün.
- [ ] Höchstens 2 Sprites pro Haufen-Bin.
- [ ] Keine neuen Einstellungen, Assets oder Shader. Core ohne Windows-Referenzen. Privacy-Invarianten grün.
- [ ] FrameDump-Bilder der neuen Szenen im PR. Goldens vom Maintainer freigegeben.
- [ ] ADR-Amendments und Checkliste vorhanden. PR-Beschreibung mit Zahlen (Sim-Zeit, Sprites vorher/nachher).
