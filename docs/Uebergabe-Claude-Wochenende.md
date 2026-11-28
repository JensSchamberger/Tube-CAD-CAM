# Übergabe an Claude · Tube CAD/CAM

Stand 27.11.2026. Lokaler Branch `development/tube-weekend-2026-11-28`.

- `dc5fe60` war die bisherige Branchspitze. `5debc28` sichert die vorgefundenen 18 geänderten oder neuen Projektdateien inklusive OpenCascade-Adapter, Dokumentpersistenz und Importtests. Die ausführliche Dateiliste steht in `git show --stat 5debc28`.
- `524505e` ergänzt `docs/Wochenende-P0.md` und ändert `src/TubeCadCam.Infrastructure/FacetedStepImporter.cs` sowie `tests/TubeCadCam.Tests/StepImportTests.cs`. Die Korrektur prüft die zyklische Reihenfolge der Seitenkanten. Der WPF-Öffnen-Dialog nutzt weiterhin den separaten OpenCascade-Adapter.
- Der lokale Wissensexport liegt in `docs/Wissensexport-v1.json`. Er enthält eine versionierte Liste mit stabiler Kennung, Kategorie, Quelle, Funktion, Geltungsbereich, Status, Test, Commit, Datum und Einschränkungen. Für weitere Einträge stehen sinngemäß die Statuswerte `hypothesis`, `technically-confirmed` und `domain-approved` bereit. Eine zentrale Importspezifikation lag im Rohrprojekt nicht vor.

## Nachprüfung

- Synthetisches STEP-Prisma. Vor der Korrektur schlug der Ablehnungstest fehl, die zwei gültigen Seitenumlaufrichtungen bestanden. In der anschließenden Kernregression bestanden alle 285 Tests ohne Überspringen.
- Separat liefen alle drei WPF-Tests ohne Überspringen. Zwei prüfen WPF-Szenen und Bindings. Ein Test verarbeitet die zehn Dateien aus dem lokalen Referenzkorpus mit OpenCascade und prüft Netz, Volumen, Szenenaufbau und JSON-Roundtrip. Die Dateien bleiben lokal. Ihre Herkunft als tatsächlich gefertigte Industriebauteile ist unbestätigt.
- Befehle. `TUBECAD_STEP_DIR` in PowerShell auf den lokalen Referenzordner setzen, danach `dotnet test TubeCadCam.slnx --no-restore -m:1` und `dotnet test tests/TubeCadCam.Host.Wpf.Tests --no-restore -m:1`. Der erste Sandbox-Lauf konnte den Testhost nicht verbinden. Die erfolgreichen Läufe nutzten die Freigabe für den lokalen Testhost.

## Separate Beta

`dist/Tube_CAD_CAM_Beta_Weekend_2026-11-29/TubeCadCam.exe` ist ein separater, selbstenthaltender Windows-x64-Release-Build von `524505e`. Im Starttest der veröffentlichten EXE wurde das Hauptfenster „Tube CAD/CAM“ erzeugt. Die Import- und Rendering-Tests liefen im separaten WPF-Testhost. Zum Starten die EXE im veröffentlichten Ordner öffnen und die Begleit-DLLs im Ordner belassen. Die Beta enthält den WPF-Editor, parametrische Geometrie und den vorhandenen OpenCascade-Import mit 3D-Vorschau und Dokumentpersistenz. Importprofile bleiben approximierte CustomProfiles. Der STEP-Korrekturcommit betrifft den separaten facettierten Pfad.

## Fortsetzung und Abnahme

Als Nächstes die Längeneinheiten mit geometrisch bekannten STEP-Dateien außerhalb des Millimeterfalls prüfen. AP214 und AP242 separat abdecken. Danach Profilmaße und Topologie aus B-Rep für CAM validieren. Die Prioritäten stehen in `docs/Wochenende-P0.md`.

Die vier Simulationsabnahmen und der durchgängige STEP-zu-NC-Test stehen aus. Für die fachliche Abnahme werden Referenzmaße und Sollkonturen für Profile, Durchbrüche und Gehrungen benötigt. Maschinenprüfung erfordert belegte Kinematik, Spannmittel- und Kopfgeometrie, Technologiedaten und eine dokumentierte NC-Schnittstelle. Zur späteren Suite-Anbindung die vorhandenen ControlCenter-Verträge v1 mit dem zentralen Vertrag für Identitäten, Status, Material, Maschinen und Planung abgleichen.

## P0-Fortsetzung · analytische STEP-Ausrichtung

- `c8601a8` zeigt erfolgreiche STEP-Importwarnungen im Editor an. `f2b2a2d` verbindet den achsbezogenen Warnfall mit der neuen analytischen Ausrichtung und behält den Material- und Speicherhinweis bei. Der Code liegt in `TubeAxisDetector.cs`, `OpenCascadeStepImporter.cs` und `MainViewModel.cs`. Tests und WPF-Referenz sind in den jeweiligen Testprojekten ergänzt. Details stehen in `docs/STEP-Korpus.md`.
- Vor dem Fix ergab die globale Bounding Box 106,53 mm und 102,36 mm für zwei gedrehte Rohre mit je 120 mm Soll-Länge. Die aktuelle Regression prüft Länge, Querschnittsfläche und Volumen und meldet den Würfel als mehrdeutig. Ein sicher erkanntes Gegenbeispiel zur Flächenwertung, das sehr kurze Rechteckrohr mit getrenntem mittigem Querschnitt, wird als `step.section-disconnected` abgewiesen.
- Nach der Korrektur bestanden 286 Kerntests und sieben Windows-Tests ohne Überspringen, darunter der Durchlauf aller zehn lokalen AP203-Dateien. Der lokale Wissensexport enthält `TUBE-STEP-002`.
- Die zuvor veröffentlichte Beta enthält den Stand `524505e`. Die neue Achserkennung ist im Testbuild geprüft.

## P0-Fortsetzung · reversible STEP-Koordinaten

`3046aea` ergänzt `StepCoordinateTransform.cs` und die optionale Transformation in `TubeModel.cs`. Die Windows-Importdateien übernehmen den tatsächlichen Rahmen der Netzprojektion. Die Testdateien `StepImportTests.cs` und `DocumentAndCatalogTests.cs` prüfen Rücktransformation, den Vorschauachsstatus, Speicherung, historische Dokumente und abgelehnte ungültige Transformationsblöcke. Die Koordinatenkonvention steht in `docs/Koordinatensystem.md`. Der Wissensexport enthält `TUBE-STEP-003`.

290 Kerntests und sieben Windows-Tests bestanden ohne Überspringen. Der lokale AP203-Referenzkorpus war in beiden Läufen aktiviert. Bei älteren Schema-2-Dokumenten fehlt die Ursprungslage. Teilweise fehlende numerische Komponenten innerhalb eines vorhandenen Ursprungsvektors werden gemäß dem bestehenden Vektor-JSON-Vertrag mit 0 belegt. Die Achsbestätigung bleibt eine Aussage über die Importheuristik. Für Maße und Einheiten außerhalb der Testdaten ist eine separate Abnahme erforderlich.

Die neue selbstenthaltende Windows-x64-Beta basiert auf `3046aea`. Sie enthält die analytische Achserkennung und die speicherbare STEP-Transformation. Start über `dist/Tube_CAD_CAM_Beta_Weekend_2026-11-29_STEP_Koordinaten/TubeCadCam.exe`. Die Begleitdateien bleiben im selben Ordner. Der Release-Build war erfolgreich und die veröffentlichte EXE zeigte im Starttest das Hauptfenster „Tube CAD/CAM“. STEP-Import und Dokument-Roundtrip wurden im separaten Windows-Testhost geprüft. Frühere Betas liegen weiterhin in ihren eigenen Ausgabeordnern.

## Rohstangensimulation

Der im Kern umgesetzte Einstieg überträgt explizite lineare Bewegungen aus dem Rohrkoordinatensystem auf jede Teileinstanz der Stangenbelegung. Zusätzlich kann die Position in einem ausgewählten Segment abgefragt werden. Der nächste benötigte Eingang ist ein CAM-Bewegungsproduzent für validierte Konturen samt Trenn- und Positionierbewegungen. Danach folgen Kinematik und die WPF-Rohstangenansicht. Der bestehende Beta-Build enthält die neue Kernfunktion noch nicht. Umfang, Eingangsgrenzen und Abnahmeplan stehen in `docs/Nesting-Simulation.md`.

Die Fortsetzung ergänzt die axiale Verschiebung im Nesting-Kern und die 3D-Szenenerzeugung in der Anwendungsschicht. Der Integrationstest beginnt mit einem automatischen Nesting, verschiebt eine Teileinstanz und prüft Nutzrest, 3D-Körper und abgetasteten Werkzeugpunkt im selben Koordinatensystem. Die neue Funktion ist in der Anwendungsschicht verfügbar. Die grafische Bedienung für beide Funktionen steht aus.
