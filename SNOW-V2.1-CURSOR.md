# Schnee v2.1 – Cursor-Interaktion richtig machen (Anleitung für Cursor)

> Auftrag: Die Maus-Interaktion des Schnees (Release 0.1.3, `SNOW-V2-CURSOR.md`) fühlt sich auf echter Hardware falsch
> an. Drei konkrete Befunde vom Maintainer, alle drei sind zu beheben:
>
> 1. **Der Effekt sitzt nicht am Cursor.** Wo die Animation reagiert, ist nicht dort, wo der Mauszeiger ist (der
>    Maintainer hat den Cursor mit einem roten X markiert, der Versatz war deutlich sichtbar).
> 2. **Der Wirkungsbereich um die Maus ist viel zu groß.**
> 3. **Aufgewirbelter Schnee fliegt nicht wirklich weg.** Beim Bewegen über ein Fenster stiebt etwas auf, der Haufen
>    auf dem Fenster bleibt aber liegen. „Es fliegen nur Phantom-Schnee-Partikel weg.“
>
> Lies vorher `CLAUDE.md`, `SNOW-V2-CURSOR.md` (Abschnitte 3 und 4), `docs/adr/0007-snow.md` (inkl. Amendment snow v2),
> `src/Sillfall.Core/Effects/Snow/SnowEffect.cs` (`ApplyCursorWake`, `BrushPiles`, `SimulatePowder`),
> `src/Sillfall.Core/Simulation/CursorMotion.cs` und `src/Sillfall.Platform/Overlay/OverlayHost.cs`
> (`RenderAnimationFrame`, Abschnitt „The cursor once per frame“). Alle Regeln aus `CLAUDE.md` gelten weiter
> (0 B Allokation im Frame-Loop, Core Windows-frei, Privacy-Invarianten, Goldens nicht selbst committen). Code,
> Bezeichner, Kommentare, ADR und Checklisten schreibst du auf **Englisch**.
>
> Hinweis zur Quelle: Das Screenshot des Maintainers lag der Analyse **nicht** vor. Die Ursachen unten stammen aus
> dem Lesen des Codes. Befund 3 ist im Code eindeutig belegt, Befund 1 und 2 sind begründete Hypothesen. Deshalb
> beginnt die Arbeit mit Phase 0 (sichtbar machen, beweisen), erst danach wird gefixt.

---

## 0. Rahmen

- Branch `feat/snow-v2-1` von `main`. Ein PR. Nur Core-Verhalten plus ein kleiner Debug-Marker, **kein Shader-Umbau**,
  keine neue Einstellung in `AppSettings`, keine neuen Assets.
- Remote-Session (Linux): wie in `RAIN-V2-CURSOR.md` Abschnitt 0.1. Lokal nur Build, Core-Tests und
  `dotnet format --verify-no-changes`. Optik siehst du nur über das CI-Artefakt `previews`. Neue Goldens
  (`snow-brushed-*`) **nicht selbst committen**, im PR auflisten und auf die Freigabe warten.
- Alle Zahlen unten sind **Startwerte**, nicht gemessen. Im ADR als Schätzung markieren.

---

## 1. Diagnose

### 1.1 Befund 3 (Schnee bleibt liegen): im Code belegt

`BrushPiles` + `SimulatePowder` aus Release 0.1.3 haben vier zusammenwirkende Fehler:

| # | Fehler | Stelle | Folge |
|---|---|---|---|
| B1 | Pro Bin und Schritt wird **mindestens 1 Partikel** erzeugt, egal wie wenig Schnee wirklich abgetragen wurde (`pieces = Clamp(Ceiling(volume / 3), 1, 3)`) | `BrushPiles` | Hunderte sichtbare Partikel pro Sekunde (bis 24 pro Schritt, Pool 3000) für Bruchteile eines Pixels Volumen. Das sind die „Phantom“-Partikel: viel Staub, kaum weniger Haufen |
| B2 | Die Abtragsrate ist klein und zeitbasiert: `height * 3.5 * power * falloff² * dt`, `falloff` quadratisch | `BrushPiles` | Bei normaler Mausgeschwindigkeit (500 bis 800 px/s, `power` ≈ 0,3 bis 0,6) verliert der Haufen pro Schritt nur ca. 0,1 % bis 1 % |
| B3 | Das Pulver **landet wieder auf demselben Fenster**: Startgeschwindigkeit nur ca. 60 bis 140 px/s nach oben, Luftwiderstand 4/s zieht die Geschwindigkeit auf Windwert, es steigt 15 bis 35 px und fällt auf die Kante zurück, `TryFindLanding` gibt das Volumen dem Haufen zurück | `SimulatePowder` | Der Schnee fliegt hoch und liegt gleich wieder da. Netto passiert nichts |
| B4 | Volumentragendes Pulver **verschwindet in der Luft nach 0,8 bis 1,6 s** (`_powderLife`) und wird als `BlownAwayVolume` verbucht | `SimulatePowder` | Partikel lösen sich mitten im Flug auf: wirkt wie Phantom-Schnee, ohne dass er irgendwo ankommt |

Zusammen: Es wird sichtbar viel „abgeworfen“, aber weder merklich abgetragen noch irgendwo hingebracht.

### 1.2 Befund 2 (Bereich zu groß): im Code belegt

- Reichweite der Flockenkraft `CursorReach = 120 px × PixelScale` (bei 150 % Skalierung 180 px, bei 200 % 240 px).
- Dazu sind die Zielgeschwindigkeiten sehr hoch: `0,55·v + 0,35·v (Wirbel) + 0,15·v (nach außen)`, bei 1200 px/s
  also über 1000 px/s. Flocken im Bereich werden nicht „angestupst“, sondern weggeschossen. Die gestörte Wolke wirkt
  dadurch noch größer als der Radius.
- `BrushPiles` nimmt Flächen bis `cursor.Y - reach` (darüber) und `cursor.Y + 0,5·reach` (darunter) mit: ein Fenster
  bis ca. 120 px über dem Zeiger wird schon angegriffen.
- `PixelScale` stammt vom **Primärmonitor**. Auf einem Zweitmonitor mit anderer Skalierung stimmen Radius und
  Geschwindigkeiten nicht zur Pixeldichte unter dem Zeiger.

### 1.3 Befund 1 (Versatz): Hypothesen, Phase 0 klärt es

Geprüft: `GetCursorPos` läuft im Overlay-Thread (`Run` setzt `PER_MONITOR_AWARE_V2`, `app.manifest` ebenfalls
PerMonitorV2), die Koordinaten sind also physisch. Ein reiner Koordinatenraum-Fehler ist deshalb **unwahrscheinlich**,
aber nicht ausgeschlossen. Wahrscheinliche Ursachen, in dieser Reihenfolge:

- **H1 Latenz:** Der Zeiger wird einmal pro Frame abgetastet (`RenderAnimationFrame`), die Animation erscheint 1 bis
  2 Frames später (Simulation, Present, DirectComposition), der Systemzeiger wird dagegen sofort gezeichnet. Bei
  1000 px/s und 25 bis 33 ms sind das 25 bis 33 px Versatz. Und der Effekt wirkt **nur bei schneller Bewegung** (ab
  120 px/s), also genau dort, wo der Versatz am größten ist.
- **H2 Wolke statt Punkt:** Die Flocken bekommen `0,55·v` in Bewegungsrichtung und `dir·0,15·v` nach außen. Die
  sichtbare Störung (leere Zone, Wirbel) liegt dadurch vor und neben dem Zeiger, nicht darunter.
- **H3 Skalierung:** Radius mit `PixelScale` des Primärmonitors, siehe 1.2. (Beim Maintainer ausgeschlossen: beide Monitore 100 %, siehe 1.4.)
- **H4 Mehrmonitor-Ursprung:** DesktopBounds mit negativen Koordinaten (Monitor links oder über dem Primärmonitor).
  Alle Effekte rechnen in Desktop-Koordinaten, Sprites werden pro Overlay verschoben. **Beim Maintainer wahrscheinlich**
  (Querformat 2560 × 1440 plus Hochformat 1080 × 1920, siehe 1.4): in Phase 0 zuerst prüfen.

### 1.4 Beobachtung aus dem Screenshot des Maintainers (nachgereicht)

Das Bild zeigt ein Fenster („Windows Security“) mit Schnee auf der Oberkante. Das rote X (echter Zeiger) liegt
**ca. 40 px über der Fensterkante, mitten in der Luft**. Auf der Kante liegt **links vom Zeiger ein dicker, schmaler
Hügel** (ca. 90 px breit, Mitte ca. 100 bis 170 px links vom X), rechts davon (unter und rechts vom Zeiger) liegt nur
eine dünne Schicht. In der Luft um den Zeiger sind nur wenige Flocken.

Einordnung (aus dem Bild allein nicht zu beweisen, aber stimmig mit 1.1 bis 1.3):
- Der Hügel passt zu **B3**: Die Bürste hebt Schnee in der Nähe des Zeigers an, wirft ihn mit der Zeigergeschwindigkeit
  seitlich und er landet nach ca. 0,5 s als Hügel wieder auf derselben Kante, 100 bis 170 px vom Zeiger entfernt. Das
  sieht aus, als säße die Reaktion versetzt zum Zeiger. Das ist der „Phantom“-Effekt.
- Dass die Bürste überhaupt greift, obwohl der Zeiger 40 px **über** der Kante schwebt, passt zu **1.2**: Fenster bis
  120 px unter dem Zeiger werden mit angefasst, der Bereich ist viel zu groß.
- Ein **Latenz-Versatz (H1)** lässt sich auf einem Standbild nicht erkennen. Phase 0 muss ihn mit dem Marker und
  einer schnellen Bewegung messen.

**Der Maintainer testet mit zwei Monitoren, beide auf 100 % Skalierung:** ein Monitor 2560 × 1440 (Querformat) und
ein Monitor 1080 × 1920 (**Hochformat**). Welcher davon der Primärmonitor ist und wie sie angeordnet sind, ist offen
(der Screenshot zeigt ein Fenster ohne erkennbaren Monitor). Folgen:

- **H3 (unterschiedliche Skalierung) ist damit ausgeschlossen.** `CursorScale` aus 3.1 bleibt trotzdem drin, weil es
  korrekt und billig ist, ist aber **nicht** die Ursache. Erwarte davon keine Besserung.
- **H4 (Desktop-Koordinaten) ist jetzt der Hauptverdächtige neben H1.** Ein Hochformatmonitor ragt typischerweise
  über oder unter den Querformatmonitor hinaus. Dann hat `DesktopBounds` einen **negativen oder verschobenen
  Ursprung** (z. B. `Top = -480`), und `DesktopBounds.Height` ist die Höhe der Vereinigung (1920 und mehr), nicht die
  des Monitors. Prüfe gezielt jede Stelle im Schneeeffekt und im Overlay, die annimmt, der Ursprung sei (0, 0) oder
  alle Monitore seien gleich hoch:
  - Wohin werden Sprites pro Overlay-Fenster verschoben (Monitorursprung abziehen)? Stimmt das für den Monitor
    mit negativem Ursprung?
  - Spawn und Verschwinden der Flocken (`desktop.Top`, `desktop.Bottom`) bei unterschiedlich hohen Monitoren: Fallen
    Flocken auf dem Querformatmonitor durch Bereiche, in denen gar kein Monitor liegt, und werden sie dort
    mitgezählt, gebürstet oder gelandet?
  - Wird der Zeiger irgendwo in Monitor- statt Desktop-Koordinaten verglichen?
- Der Hochformatmonitor kann auch eine **andere Bildwiederholrate oder Latenz** haben. Miss H1 daher auch pro Monitor.

Phase 0 muss deshalb **auf beiden Monitoren** geprüft werden, getrennt nach Primär- und Zweitmonitor, und die
Ergebnisse (welcher Monitor, Anordnung, Versatz in px bei langsamer und bei schneller Bewegung) kommen in den PR. Der
Debug-Ring für den Wirkbereich wird in **Desktop-Pixeln** gezeichnet und sollte beim Überfahren der Monitorgrenze
sichtbar mitlaufen. Springt er oder verschiebt sich sein Mittelpunkt gegenüber dem Fadenkreuz, ist H4 bestätigt.
Zusätzlich ein Core-Test mit **negativem Ursprung** (Monitor bei x = -1080, y = -480): `Wake_*` und `Brush_*` müssen
dort dasselbe Verhalten zeigen wie am Ursprung (0, 0).

---

## 2. Phase 0 – Sichtbar machen (vor jedem Fix)

Ziel: Der Maintainer (und du in CI) sieht, wo die Simulation den Zeiger vermutet. Ohne diesen Schritt wird nicht
gefixt, was nicht belegt ist.

1. `SimulationContext` bekommt `CursorPredicted` (Position nach Phase 1, bis dahin = `Cursor`) und `CursorScale`
   (siehe 3.1). Beides `internal set`, gesetzt in `SimulationEngine.SetCursor`.
2. **Debug-Marker im echten Overlay** hinter der Umgebungsvariable `SILLFALL_DEBUG_CURSOR=1` (nicht in `AppSettings`,
   keine UI, kein Text, in `OverlayHost` gelesen, einmal beim Start): zeichne mit vorhandenen Sprite-Formen
   (`SpriteShape.Ring`/`Disc`, kein neuer Shader) pro Frame
   - ein Fadenkreuz an `Context.Cursor` (rot),
   - einen Punkt an `CursorPredicted` (gelb),
   - je einen Ring mit Radius des Flockenwirkbereichs (blau) und des Bürstenradius (grün).
   Der Marker darf nur in `RenderFrame` landen, wenn die Variable gesetzt ist, sonst 0 Sprites und 0 Kosten.
   Dokumentiere sie in `docs/manual-tests/snow-v2-1.md` und im ADR als Diagnosewerkzeug.
3. Gleiche Marker in der Sandbox (`tools/Sillfall.Sandbox`) und optional in einer FrameDump-Szene, damit Linux-CI
   Bilder liefert.
4. **Prüfe auf Windows/CI (oder lass den Maintainer prüfen)** und halte das Ergebnis im PR fest:
   - Bei langsamer Bewegung sitzt das rote Fadenkreuz **unter** dem Systemzeiger? Dann Koordinaten ok (H4/H3 vom Tisch).
   - Bei schneller Bewegung läuft der gelbe/rote Marker dem Systemzeiger **hinterher**? Dann ist H1 bewiesen.
   - Unterscheidet sich der Versatz zwischen Primär- und Zweitmonitor? Dann H3/H4.
5. Erst danach Phase 1. Zeigt sich ein konstanter Versatz, der in keine Hypothese passt: nicht raten, im PR
   beschreiben und den Maintainer fragen (Regel 6).

---

## 3. Phase 1 – Zeigerposition und Skalierung

### 3.1 Skalierung unter dem Zeiger (H3)

- `SimulationContext.CursorScale` (float): Skalierung des Monitors, der den Zeiger enthält (`MonitorInfo.Dpi / 96f`),
  sonst `PixelScale`. Berechnung in `SimulationEngine.SetCursor` (einmal pro Frame, allokationsfrei, lineare Suche über
  die wenigen Monitore).
- Alle Cursor-Radien und -Geschwindigkeitsgrenzen verwenden `CursorScale` statt `_scale`. Alles andere im
  Schneeeffekt bleibt bei `PixelScale`.

### 3.2 Latenzausgleich (H1)

- `SimulationContext.CursorPredicted = Cursor + Velocity * CursorLatency`, mit `CursorLatency = 0.025f` Sekunden
  (Schätzung: 1,5 Frames bei 60 Hz) und einer Obergrenze des Versatzes von `32 px × CursorScale`. Bei
  `Velocity ≈ 0` ist `CursorPredicted == Cursor`.
- Alle Cursor-Effekte des Schnees (Flockenkraft, Bürste) benutzen `CursorPredicted`.
- Zusätzlich `SimulationContext.CursorPrevious` (Zeiger beim vorherigen **neuen** Abtastwert, in `SetCursor` gesetzt).
  Die Bürste (Phase 3) überstreicht die Strecke `CursorPrevious → CursorPredicted` als Kapsel, damit ein schneller Zug
  zwischen zwei Frames keine Bins überspringt.
- Der Wert 25 ms ist ein Startwert. Phase 0 zeigt, ob er stimmt. Kommentar im Code: „tune on hardware“.

### 3.3 Tests Phase 1 (`SimulationEngineTests.cs`, `CursorMotionTests.cs`)

- `SetCursor_Stationary_PredictedEqualsCursor`
- `SetCursor_Moving_PredictedLeadsByLatencyTimesVelocity`
- `SetCursor_FastMove_PredictionIsCapped`
- `SetCursor_OnSecondMonitor_UsesThatMonitorsScale` (zwei Monitore, 100 % und 200 %, Zeiger auf dem zweiten)
- `SetCursor_OutsideAllMonitors_FallsBackToPixelScale`
- Bestehende Cursor-Tests der Blätter und des Grases dürfen sich nicht ändern (sie lesen `Cursor`, nicht
  `CursorPredicted`). Die Blätter und das Gras bleiben in diesem PR unverändert.

---

## 4. Phase 2 – Wirkungsbereich und Luftkraft verkleinern

Befund 2. Konstanten in `SnowEffect`:

| Konstante | alt | neu (Startwert) | Bedeutung |
|---|---|---|---|
| `CursorReach` | 120 | **56** | Reichweite der Flockenkraft in px bei 100 % (nun mit `CursorScale`) |
| `CursorCoupling` | 0,55 | **0,35** | Anteil der Zeigergeschwindigkeit, den eine Flocke übernimmt |
| `CursorSwirl` | 0,35 | **0,18** | Wirbelanteil |
| Auswärtskomponente | 0,15 | **0,06** | `dir * speed * 0.06` |
| `MaxWakeSpeed` (neu) | – | **380** | Betrag der Zielgeschwindigkeit ist auf `MaxWakeSpeed × CursorScale` begrenzt |

- Falloff weicher, damit nichts hart an der Kante abbricht: `falloff = 1 - smoothstep(0, 1, distance / radius)`
  statt `(1 - d/r)²`. Die Bounding-Box-Vorprüfung vor dem `Sqrt` bleibt.
- Zielgeschwindigkeit nach der Summe auf `MaxWakeSpeed` begrenzen (`if (target.LengthSquared() > max²) target *= max / length`).
- `CursorMinSpeed` bleibt 120, `CursorFullSpeed` sinkt auf **900** (bei normaler Hand voller Effekt).
- Der Bürstenbereich ist unabhängig von `CursorReach` (Phase 3).
- Klumpen und Pulver in der Luft bekommen dieselbe Kraft wie bisher mit Faktor 0,4 bzw. 1, jetzt mit den neuen Werten.

### Tests Phase 2

Bestehende `Cursor_*`-Tests in `SnowEffectTests.cs` anpassen (sie nutzen die öffentliche `CursorReach`). Neu:
- `Wake_TargetSpeed_IsCapped` (Cursor 3000 px/s: keine Flocke wird schneller als `MaxWakeSpeed` plus Grundfall).
- `Wake_OutsideNewReach_AffectsNothing` (Abstand 70 px).
- `Wake_FalloffHasNoStepAtTheEdge` (Auslenkung bei 0,95·r ist kleiner als bei 0,5·r, ohne Sprung).

---

## 5. Phase 3 – Bürste: Schnee wirklich wegschieben

Das ist der Kern von Befund 3. Das Verhalten soll sein: **Der Zeiger fährt über einen Haufen, ein Streifen wird
abgetragen, der Schnee fliegt seitlich davon und landet woanders (anderes Fenster, Boden) oder verlässt den
Bildschirm. Er kommt nicht zurück auf dasselbe Fenster, und er löst sich nicht in der Luft auf.**

### 5.1 Bereich und Abtrag

- Bürstenradius `BrushRadius = 40 × CursorScale` (Halbbreite der überstrichenen Kapsel). Unabhängig von der
  Flockenreichweite.
- Vertikal: Der Zeiger muss nahe am Haufen sein: `top - height - 24·s ≤ cursor.Y ≤ top + 36·s` (also knapp über dem
  Haufen bis in die Titelleiste hinunter). Fenster weit darüber oder darunter werden nicht angefasst.
- Pro Bin: Abstand `d` des Bin-Mittelpunkts (x, `top`) zur Strecke `CursorPrevious → CursorPredicted`. Gewicht
  `w = 1 - smoothstep(0.35, 1, d / BrushRadius)` (Kern voll, Rand weich).
- **Zeitbasierte, aber starke Rate**, damit es unabhängig von der Teilschrittzahl pro Frame bleibt:
  `fraction = 1 - exp(-BrushRate * power * w * dt)` mit `BrushRate = 14` (1/s). Bei voller Geschwindigkeit sind nach
  ca. 0,1 s über 75 % des Haufens im Kern weg. `Exp` pro Bin im Radius ist ok (wenige Bins), nur bei `power > 0`.
- Es bleibt wie bisher eine dünne Restschicht `BrushFloor = 0,4 px` stehen.
- Der abgetragene Streifen glättet sich über `Relax` von selbst, das ist gewollt.

### 5.2 Partikel folgen dem Volumen (behebt B1)

- Keine Mindestanzahl pro Bin mehr. Das abgetragene Volumen sammelt sich in `_brushVolumeDebt` (ein `float` im
  Effekt, reset bei Szenenwechsel). Solange `_brushVolumeDebt ≥ PowderPieceVolume` (`= 3 × scale²` px²), wird **ein**
  Partikel mit genau `PowderPieceVolume` erzeugt, die Schuld sinkt entsprechend. Position: der Bin, der das
  Volumen geliefert hat.
- Ist `MaxPowderPerStep` (24) erreicht, bleibt der Rest in der Schuld (kein Verlust, kein Rückschreiben ins Feld).
  Ist der Pool voll: Schuld bleibt ebenfalls, wird aber auf `20 × PowderPieceVolume` begrenzt und der Rest dem Feld
  zurückgegeben (wie bisher bei Pool voll, Bilanz bleibt).
- Radius des Partikels folgt dem Volumen: `size = sqrt(volume / π) × 1.25` (mind. 0,9 px).
- Zusätzlich 1 bis 2 **Dekorationspartikel** (Volumen 0, `life` 0,3 bis 0,6 s) pro Volumenpartikel als Stauberlebnis.
  Das ist die einzige Stelle, an der Partikel ohne Volumen entstehen dürfen.

### 5.3 Flugbahn: wirklich wegfliegen (behebt B3)

- Startgeschwindigkeit: `0.7 × CursorVelocity` (Betrag auf `900 × s` begrenzt) plus Aufwärtsanteil
  `40 bis 120 × s` plus Zufall `±25 × s`.
- **Mindest-Seitengeschwindigkeit** `|vx| ≥ 220 × s`: Ist `vx` zu klein (Zeiger fährt fast senkrecht oder wenig),
  nimm das Vorzeichen der Richtung „vom Haufenmittelpunkt zum Bin“ (nach außen zur nächsten Fensterkante), so fliegt
  der Schnee zur Seite weg statt senkrecht hoch.
- Luftwiderstand für Volumenpartikel nur `1.2 /s` (Dekoration wie bisher 4/s), Schwerkraft `0.6 × Gravity`. Der
  Partikel fliegt weiter und fällt in einer erkennbaren Parabel.
- **Home-Sperre wie bei den Klumpen:** `_powderFloor[i] = top + 1` und `_powderHome[i]`. `TryFindLanding` wird bei
  Volumenpartikeln mit `from = MathF.Max(_powderY[i], _powderFloor[i])` aufgerufen, sie können nicht wieder auf das
  Fenster fallen, von dem sie stammen. Sie landen auf tieferen Flächen (anderes Fenster, Boden) oder verlassen den
  Bildschirm. Sichtbarkeit wie bei Klumpen (vor dem Heimfenster sichtbar, vor fremden Fenstern verdeckt:
  `WindowOcclusion.HidesFalling`).
- Neues Array `_powderFloor` (float) in alle Pulver-Methoden (Spawn, `RemovePowder`) aufnehmen.

### 5.4 Keine Auflösung in der Luft (behebt B4)

- Volumenpartikel (`volume > 0`) haben **kein** Lebensende. Sie enden nur durch Landung (Volumen kommt auf die
  Fläche, auf der sie landen) oder indem sie den Bildschirm verlassen (`nextY > bottom`, zusätzlich
  `x` außerhalb `DesktopBounds ± 200 px`). Nur dann `BlownAwayVolume += volume`.
- Nur Dekoration (`volume == 0`) blendet über `life` aus.
- Die Spindrift-Partikel (Phase 3 aus v2) sind Volumenpartikel mit der Regel aus 5.4 und **ohne** Home-Sperre
  (Wind trägt sie weiter, sie dürfen auf der Lee-Seite wieder landen). Ändere sie nur so weit, dass sie nicht mehr in
  der Luft verfallen. Sicherheitsnetz: nach 6 s in der Luft zählt das Restvolumen als verweht und das Teilchen
  verschwindet (Test!), damit ein Partikel nie ewig lebt.

### 5.5 Pool und Kosten

- `MaxPowder` bleibt 3000. Wegen der Volumenregel entstehen bei normalem Wischen pro Sekunde einige Dutzend, nicht
  Tausende Partikel.
- Bürsten-Schleife: nur Segmente innerhalb der Kapsel-Bounding-Box, nur bei `power > 0`.

### 5.6 Tests Phase 3 (`SnowEffectTests.cs`, `SnowFieldTests.cs`)

Testaufbau: Fenster mit Haufen (`snow.Fill`), `Frozen = true`, Intensität 0 (nichts schmilzt, nichts fällt dazu),
Zeiger fährt mit 800 px/s über den Haufen.

- `Brush_OnePass_RemovesMostOfThePileUnderTheCursorPath` (Volumen im Streifen nach 0,5 s < 30 % des Anfangswerts).
- `Brush_ThrownSnow_NeverLandsBackOnItsOwnWindow` (nach 10 s Simulation: Feldvolumen des Fensters ≤ Restschicht plus
  Rest außerhalb des Streifens, kein Zuwachs im Streifen).
- `Brush_ThrownSnow_EndsOnLowerSurfacesOrLeavesTheScreen` (Volumenbilanz: Feld + Boden + andere Fenster + Luft +
  `BlownAwayVolume` = Anfangsvolumen, ± 1e-3 relativ).
- `Brush_ParticleCount_FollowsTheLiftedVolume` (`PowderCount` ≤ `abgetragenes Volumen / PowderPieceVolume + 2`,
  Dekoration ausgenommen: über `PowderVolumes`).
- `Brush_VolumeCarryingPowder_NeverExpiresInTheAir` (nach 3 s sind alle Volumenpartikel noch da oder gelandet/
  verlassen den Schirm, keine ist durch Zeit verschwunden: `BlownAwayVolume` wächst nur bei Verlassen des Schirms).
- `Brush_DecorationPowder_CarriesNoVolumeAndFades`.
- `Brush_ThrownSnow_HasAMinimumSidewaysSpeed` (auch bei rein senkrechter Zeigerbewegung).
- `Brush_FastSweepBetweenTwoFrames_DoesNotSkipBins` (Zeiger springt 400 px in einem Frame: alle Bins entlang der
  Strecke sind abgetragen).
- `Brush_RadiusFollowsTheMonitorUnderTheCursor` (200 %-Monitor: doppelter Radius in Pixeln).
- `Brush_CursorFarAboveOrBelowThePile_DoesNothing`.
- `Brush_LeavesAThinLayer`.
- `Brush_StationaryCursor_DoesNothing`.
- `Spindrift_Powder_NeverExpiresBeforeSixSeconds_AndThenIsBookedAsBlownAway`.
- `FrameLoop_WithBrushSweeps_DoesNotAllocate` und `SimulationStep_WithBrushSweeps_StaysWithinTheBudget`
  (bestehende Varianten behalten und mit den neuen Werten laufen lassen).
- Die bisherigen Tests `Cursor_OverAPile_LiftsSnowIntoPowder_WithoutLosingAny`, `Powder_ExpiredInTheAir_IsCountedAsBlownAway`,
  `Brushing_NeverExceedsThePowderBudgetPerStep`: an die neuen Regeln anpassen (nicht löschen, Absicht bleibt).

---

## 6. Phase 4 – Szenen, Doku, Abnahme

1. `tools/Sillfall.FrameDump/Scenes/snow-brushed.json` so anpassen, dass der Zug klar einen Streifen räumt (Zeiger
   mit ca. 800 px/s quer über beide Haufen, 3 bis 4 Zeitpunkte: vorher, mitten im Zug, kurz danach, 3 s später).
   Auf dem letzten Bild muss der Streifen **leer bleiben** (nicht wieder aufgefüllt), Schnee liegt auf Boden oder
   anderen Fenstern. Die Goldens `snow-brushed-*` ändern sich dadurch: alte löschen, Kandidaten aus dem Artefakt
   `previews` **nicht selbst committen**, auflisten und auf Freigabe warten.
2. ADR-0007 um `## Amendment 2026-11: snow v2.1 (cursor alignment and sweeping)` (Englisch) ergänzen: Latenzausgleich,
   `CursorScale`, neue Reichweite und Kräfte, Bürstenmodell (Kapsel, Rate, Volumen-Schuld, Home-Sperre, kein
   Verfall), Debug-Marker `SILLFALL_DEBUG_CURSOR`, Schätzwerte als Schätzung markieren.
3. Checkliste `docs/manual-tests/snow-v2-1.md` (Englisch), auf echter Hardware abzuhaken:
   - Marker an: rotes Fadenkreuz liegt bei langsamer Bewegung exakt unter dem Systemzeiger.
   - Marker an, schnelle Bewegung: Versatz zum Systemzeiger nicht mehr sichtbar (Latenzwert gegebenenfalls anpassen,
     Wert und Ergebnis im PR notieren).
   - 100 %, 150 %, 200 %: Wirkbereich fühlt sich gleich groß an. Zweitmonitor mit anderer Skalierung: ebenso.
   - Zeiger durch fallenden Schnee: Flocken weichen sanft aus, nichts wird weggeschossen, der Bereich ist klein
     (ca. Handflächengröße).
   - Zeiger über einen Haufen: ein Streifen wird geräumt, Schnee fliegt zur Seite weg, **bleibt leer**, landet auf
     Boden oder anderem Fenster oder verlässt den Schirm. Kein Staub, der sich in der Luft auflöst.
   - Sehr kurz über die Titelleiste streifen: etwas Schnee fliegt, der Rest bleibt.
   - Zeiger ruhig oder sehr langsam: nichts passiert.
   - Leistung bei Intensität 100 % mit wildem Mauswischen: CPU und GPU im Task-Manager vorher/nachher.
   - Fenster ziehen und schütteln funktionieren weiter wie vorher.
4. Version nicht anfassen, Release nur auf Anweisung des Maintainers.

---

## 7. Reihenfolge der Commits

1. `Snow: debug cursor markers (SILLFALL_DEBUG_CURSOR) and context fields` (Phase 0)
2. `Core: CursorScale and latency-compensated cursor` + Tests (Phase 1)
3. `Snow: smaller, capped cursor wake` + Tests (Phase 2)
4. `Snow: brush removes snow for real, powder follows volume, no landing back, no decay` + Tests (Phase 3)
5. `Snow v2.1: scene, ADR amendment, checklist` (Goldens nur auflisten)

Nach jedem Commit lokal: Build, Core-Tests, `dotnet format --verify-no-changes`. Vor dem PR CI prüfen.

## 8. Definition of Done

- [ ] Core-Tests grün, `dotnet format` sauber, Smoke-Test ohne Allokation, Budget-Tests grün.
- [ ] Massenbilanz-Tests grün (Feld + Boden + andere Fenster + Luft + `BlownAwayVolume` = Anfangsvolumen).
- [ ] Debug-Marker zeigen (Screenshot im PR), dass der Zeiger bei langsamer Bewegung exakt getroffen wird, und
      der Latenzausgleich bei schneller Bewegung den Versatz aufhebt (oder die Restabweichung ist beschrieben).
- [ ] Bürstenszene zeigt einen dauerhaft geräumten Streifen, kein Schnee kehrt auf das Heimfenster zurück.
- [ ] Keine neuen Einstellungen, Assets oder Shader. Core ohne Windows-Referenzen. Privacy-Invarianten grün.
- [ ] Goldens vom Maintainer freigegeben. ADR-Amendment und Checkliste vorhanden. PR-Beschreibung mit Zahlen und Bildern.
