# STEP-Referenzkorpus

## P0 – analytische Ausrichtung

Der Windows-Importer leitet Achskandidaten aus zylindrischen Flächen und aus Kreuzprodukten der flächenstärksten planaren Normalenrichtungen ab. Für die Bewertung zählt die analytisch berechnete Fläche der Zylinder mit paralleler Achse und der längs verlaufenden Ebenen. Die führende Richtung muss mehr als die Hälfte der Körperoberfläche erklären und bei mehreren Richtungen einen Vorsprung von mindestens zehn Prozent der Gesamtfläche haben. Die gefundene Basis richtet Vorschau und Querschnitt rechtshändig auf +X aus. Bei unklarem Ergebnis verwendet die Vorschau die globale Ausdehnung und meldet `step.axis-unconfirmed`. Wenn der mittige Schnitt getrennte Bereiche ergibt, meldet der Import `step.section-disconnected`. Das Dokumentmodell unterstützt einen Außenumriss mit eingeschlossenen Innenumrissen.

Die Richtungsbewertung ist eine Heuristik. Kurze oder annähernd symmetrische Körper, große Querbohrungen und Flächen ohne analytische Klassifikation erfordern weitere Prüfung. Ein kurzes Testrohr mit 100 × 10 mm Querschnitt und 1 mm axialer Länge zeigt, dass die Flächenwertung allein eine Querachse auswählen kann. Der getrennte Querschnitt löst in diesem Fall eine Fehlermeldung aus. Das axiale Hüllmaß und der mittige CustomProfile-Querschnitt stammen weiterhin aus dem Darstellungsnetz. Neue Importe speichern zusätzlich eine reversible Abbildung zwischen dem von OpenCascade übertragenen Koordinatensystem und dem Rohrkoordinatensystem. Der STEP-Quelltext bleibt als eigene Referenz erhalten. Die Formeln und die Kompatibilität mit älteren Dokumenten stehen in [Koordinatensystem.md](Koordinatensystem.md).

Die zehn lokalen Referenzdateien deklarieren `CONFIG_CONTROL_DESIGN` (AP203) und Millimeter für Längen. Synthetische Testkörper haben separat definierte Sollmaße. AP214, AP242 und andere Längeneinheiten benötigen eigene Abnahmedaten.

## Historischer Stand vom 21.11.2026

Stand 21.11.2026. Alle zehn lokalen Referenzdateien wurden mit OpenCascade eingelesen. Der Windows-Importer ist über den vorhandenen Öffnen-Dialog erreichbar. Der Querschnitt wird in der Bauteilmitte aus dem Netz ermittelt. Die längste globale Achse wird zur Rohrachse X. Die Original-STEP-Daten und das Darstellungsnetz werden im Modelldokument gespeichert. Importierte Dokumente verwenden Schema 2. Bestehende Schema-1-Dokumente bleiben lesbar.

Der Test `Reference_files_import_render_and_survive_save_reload` prüft alle Dateien, die Volumenabweichung, den Szenenaufbau, Speichern/Laden, Editorübernahme und das Zurücksetzen mit Neu. Voraussetzung ist `TUBECAD_STEP_DIR`. Die zehn Netze sind geschlossen und konsistent orientiert. Die maximale gemessene Volumenabweichung zum OpenCascade-Körper liegt unter 0,002 Prozent. 283 Kerntests und drei Windows-Tests bestanden.

Bei HSample.stp wird der eigentliche Volumenkörper verwendet. Zusätzliche freie Flächendarstellungen gehören nicht zum Körpernetz. SquareSample.stp wird aus einzelnen Hüllen mit einer Verbindungstoleranz von 0,01 mm aufgebaut und anschließend auf gültige Netztopologie geprüft. Die Triangulierung verwendet 0,005 mm lineare und 0,05 Radiant Winkelabweichung.

Zusätzliche Bohrungen und Schnitte am importierten Körper werden derzeit als nicht angewendet gemeldet. Änderungen von Länge und Profil erzeugen Validierungsfehler. Die Erkennung vorhandener Bearbeitungen als einzelne editierbare Features und die B-Rep-Bearbeitung sind offen. Die globale Achsenausrichtung ist für beliebig gedrehte Bauteile noch zu erweitern.

Windows-Tests ausführen mit gesetztem `TUBECAD_STEP_DIR` und `dotnet test tests/TubeCadCam.Host.Wpf.Tests`. Die STEP-Dateien bleiben außerhalb des Repositorys.

## Historische Bestandsaufnahme vor dem Windows-Import
Status: **Infrastruktur vorbereitet, reale Daten nicht verfuegbar.**

## Datenquelle
`C:\Users\JSFot\OneDrive\Dokumente\Schneiddaten\STEP_FILES\STEP-Tubes` (Windows-Pfad des Nutzers).
Die Ausfuehrungsumgebung dieser Sitzung ist ein Linux-Container ohne `C:`-Laufwerk; es war kein Nutzerrechner
angebunden und eine Suche nach `*.step`/`*.stp` im Container ergab keine Treffer. Der Ordner war daher **nicht erreichbar**.
Es wurden keine Daten erfunden und keine Ergebnisse simuliert.

## Was vorbereitet ist
- `TubeCadCam.Infrastructure.StepCorpus.StepCorpusScanner`: rekursive, read-only Erfassung (`*.step`, `*.stp`,
  Gross/Kleinschreibung egal), sortiert, SHA-256, Groesse, Part21-Header (Schema, Dateiname, Hersteller),
  Entitaetsstatistik (u. a. `ADVANCED_FACE`, `CYLINDRICAL_SURFACE`, `PLANE`, `CIRCLE`) und Hinweise
  (`step.no-part21-header`, `step.truncated`, `step.no-faces`, ...). Das Manifest enthaelt keine Dateiinhalte
  und keine absoluten Pfade und ist reproduzierbar (gleiche Dateien -> gleiches Manifest).
- Tests `StepCorpusTests`: Scanner auf kleinen Text-Fixtures (nur Parser, keine Rohrdaten), Determinismus,
  Quelldateien unveraendert, fehlender Ordner = expliziter Fehler `corpus.root-missing`.
  Der Test `Real_corpus_scan_has_no_read_errors` liest `TUBECAD_STEP_DIR`; ohne Daten gibt er
  als **Uebersprungen** (xUnit-Skip ueber `RequiresStepCorpusFact`) gemeldet – nie als bestanden.
- `.gitignore` schliesst `*.step`, `*.stp` und `step-corpus/` aus. Es werden keine STEP-Dateien committet.

## Nicht umgesetzt (blockiert durch fehlende Daten bzw. fehlenden Importer)
- Punkt 3-4 (Geometrieanalyse, Erkennung von Bohrungen/Ausschnitten/Gehrungen): braucht einen STEP-Importer
  (B-Rep-Parser, Flaechen-/Kantentopologie). `NotSupportedStepImporter` liefert bisher `step.not-implemented`.
  Ohne reale Dateien waere jede Erkennungslogik ungetestet geraten.
- Punkt 6 (Vergleich mit eigener Geometrie) und Punkt 7 (Fehler-/Abweichungsbericht): erst nach Importer und Daten.
  Vorgesehene Kennzahlen: Volumen, Bounding Box, Schnittprofil-Flaeche, Anzahl Oeffnungen, Abweichung Hausdorff-Naeherung.

## Vorgehen, sobald Daten da sind
1. Lokal ausfuehren: `TUBECAD_STEP_DIR="C:\...\STEP-Tubes" dotnet test --filter StepCorpusTests`.
2. Manifest erzeugen (Scanner) und ausserhalb des Repos ablegen; nur Hashes/Statistik duerfen ins Repo (nach Freigabe).
3. Danach Importer (Phase 3) gegen den Korpus entwickeln. NC-Ausgabe bleibt gesperrt.
