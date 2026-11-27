# P0 – Bestandsaufnahme und Entwicklungsplan

Stand 27.11.2026 · Rohrprojekt · Ausgangspunkt dc5fe60 · Sicherung des vorgefundenen Arbeitsstands 5debc28

| Bereich | Reifegrad | Befund |
| --- | --- | --- |
| Parametrische Profile und 3D-Festkörper | Implementiert und automatisiert getestet im bisherigen Funktionsumfang | Domain-Profile, SectionBuilder, Boolesche 2D-Operationen mit Clipper2 und eigener 3D-Netzaufbau für unterstützte Features. |
| Dokumente, Katalog und Editor | Implementiert mit automatisierten Tests | JSON-Dokumente, Profilkatalog, lokale Speicherung und Bearbeitung parametrischer Modelle. Importierte Körper haben ein separates Dokumentmodell. |
| STEP-Korpusscan | Implementiert mit automatisierten Tests | Read-only-Scan und Metadaten. Der lokale Referenzkorpus ist erreichbar und enthält zehn Dateien. Herkunft und Fertigungsfreigabe der einzelnen Dateien sind unbestätigt. |
| Windows-STEP-Import | Teilweise implementiert | OpenCascade liest und vernetzt Körper. Planare und zylindrische Flächen liefern Kandidaten für die Rohrachse. Die beiden frei orientierten synthetischen Rohre sind geprüft. Uneindeutige Richtungen erhalten eine Vorschauwarnung. Exakte B-Rep-Querschnitte für CAM, Profilklassifikation und Feature-Erkennung fehlen. |
| Facettierter STEP-Import | Teilweise implementiert | Separater Infrastrukturpfad für achsparallele FACETED_BREP-Prismen in Millimetern. Der WPF-Dialog verwendet OpenCascade. Die Seitenprüfung verwirft überkreuzte Randkanten. |
| WPF-3D | Teilweise implementiert | Perspektivansicht, Orbit, Zoom, Verschieben und Feature-Picking sind im Code vorhanden. Für importierte Körper fehlen topologische Flächen- und Konturauswahl sowie Bearbeitungs- und Maschinenvisualisierung. |
| Konturen und CAM | Teilweise implementiert | Der Recognizer übersetzt unterstützte parametrische Features in 2D-Polygone. Importkonturen, Maschinenbewegungen, Schnitttechnologie und die gemeinsame Bewegungsbeschreibung fehlen. Ein CAM-Plan ist ein Entwurf. |
| Maschine und NC | Teilweise implementiert | Konfigurierbare Achsdefinitionen, Kompatibilitätsprüfung, Freigabegate und Postprozessor-Schnittstelle. Kinematik, reale Technologiedaten und ein belegter Postprozessor fehlen. |
| Bearbeitungssimulation | Noch nicht implementiert | Der vorhandene Szenenaufbau zeigt das Bauteil. Die vier Abnahmeszenarien benötigen eine CAM-Bewegungsbeschreibung und sind offen. |
| Nesting | Teilweise implementiert | Deterministische eindimensionale Belegung mit Profil- und Materialschlüssel, Mengen, Beschnitt, Schnittspalt und Restlänge. Manuelle Platzierung, kinematische Spannbereiche, gemeinsame Schnitte, Bestandsverwaltung und Stangensimulation fehlen. |
| Suite und Wissen | Teilweise implementiert | ControlCenter-Verträge v1 und kontrollierte Anwendungsfunktionen sind lokal vorhanden. In Code und Projektdokumentation wurde kein Wissensaustauschformat gefunden. |
| Auslieferung | Implementiert, separat zu verifizieren | Windows-x64-Paketskripte und Testanleitung vorhanden. Ein eigener Wochenend-Build braucht ein neues Ausgabeziel. |

Der erste Testlauf im Sandbox-Kontext baute die Kernprojekte, brach aber beim Verbindungsaufbau zu VSTest ab. Die Bewertung unterscheidet vorhandene automatisierte Abdeckung von der aktuellen Nachprüfung.

## P0 – zuerst abschließen

1. Ausgang Stand und ungesicherte Quellen separat sichern. Testbasis mit lokalem STEP-Korpus prüfen.
2. Die Lücke im facettierten Import mit einem synthetischen Test schließen. In StepImportTests einen Seitenloop mit vier korrekten Ecken in überkreuzter Reihenfolge erzeugen. Er muss als nicht unterstützte Geometrie zurückkommen. In FacetedStepImporter.Parse die zyklische Kantenfolge gegen die erwartete rechteckige Seite prüfen. Den bestehenden gültigen Test und die gesamte Suite erneut ausführen.
3. Körperkoordinaten aus analytischer Flächengeometrie ermitteln. Das erste Inkrement deckt frei orientierte Rund- und Rechteckrohre, eine Mehrdeutigkeitswarnung und einen zurückgewiesenen getrennten Querschnitt ab. Inkonsistente Einheiten und weitere nicht eindeutige Körper bleiben Prüffälle. Das Darstellungsnetz bleibt eine Vorschau.
4. Die reversible Transformation zwischen den übertragenen STEP-Koordinaten und Rohrkoordinaten in Schema 2 speichern. Bestehende Dokumente ohne Transformationsblock bleiben lesbar. Synthetische gedrehte Körper prüfen bekannte Quellkoordinaten und den Dokument-Roundtrip.
5. Längeneinheiten mit geometrisch bekannten STEP-Dateien außerhalb des Millimeterfalls und AP214/AP242 separat prüfen. Danach analytische Querschnitte, Innen-/Außentopologie und Endflächen auswerten und gegen Referenzmaße prüfen. Vollständige Profilfamilien und Bedienung des 3D-Viewports darauf aufbauen. Erst nach reproduzierbaren Maßen, eindeutiger Achse und stabilem Dokument-Roundtrip abhängige CAM-Arbeit aufnehmen.

## P1 bis P5 – Abhängigkeiten und Abnahme

- P1: Topologische Kontur-IDs und gekennzeichnete unbekannte Fälle. Danach technologische Operationen, Transformationen und Achsprüfungen anhand konfigurierter Testmaschinen.
- P2: Simulation und künftigen Postprozessor aus derselben CAM-Bewegungsfolge speisen. Rechteckrohr, Rundrohr und Grenzwertfehler als erste Abnahmen. Für Zeiten und Kollisionen die vorhandene Datenbasis ausweisen.
- P3: Stangenbelegung um Spann- und Restlängenregeln erweitern und manuelle Bearbeitung validieren. Die Rohstangensimulation verwendet die gemeinsamen CAM-Bewegungen und individuelle Teilepositionen. Die vollständige gemischte Stange ist ein eigener Abnahmetest. Der [Entwicklungsplan zur Rohstangensimulation](Nesting-Simulation.md) beschreibt den Eingangsvertrag und die Abhängigkeiten.
- P4: Lesbare Referenzausgabe aus den bereits simulierten Operationen. Herstellerschnittstelle und Maschinenabnahme als Voraussetzung der Produktionsfreigabe.
- P5: End-to-End-Regression, separater Build, Wissensexport und Übergabe. Industrielle Anwendungstests benötigen belegte Sollgeometrie sowie fachlich und maschinenseitig bestätigte Parameter.
