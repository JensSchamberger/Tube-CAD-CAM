# Simulation genesteter Rohstangen

## Erster Entwicklungsabschnitt

Der CAM-Kern definiert mit `PartMotionProgram` eine Folge gerader Segmente im 3D-Rohrkoordinatensystem. Das Nesting liefert Stange, Teilepositionen und Restlänge. `NestedBarMotionComposer` verbindet beide Eingaben in der Anwendungsschicht.

- Die Zuordnung verwendet die Bauteilkennung. Wiederholte Teile bleiben einzelne Instanzen in der Reihenfolge der übergebenen Belegung. In der Stange verschieben sich die bekannten Bewegungen entlang X um den ermittelten Teileoffset. Die Querkoordinaten Y und Z werden direkt übernommen.
- `NestedBarMotionReplay` ermittelt die Position innerhalb eines Segments über einen normierten Fortschritt zwischen 0 und 1. Die Abfrage gehört zu genau einer Teileinstanz und einem Segment. Die Orientierung folgt später aus der Maschinenkinematik.
- Die Kernabnahme verwendet eine synthetische Stangenbelegung mit mehreren Teilen und explizit vorgegebenen Testbewegungen. Geprüft werden Platzierung, Reihenfolge, Abtastung sowie fehlende oder ungültige Eingangsdaten.

## Vollständiger Workflow

1. CAM erzeugt zusammenhängende 3D-Bearbeitungsabläufe aus geprüften Konturen. Explizite Trenn-, Beschnitt- und Positionierbewegungen gehören zum Stangenablauf.
2. Eine Maschinenkonfiguration setzt den Ablauf in synchronisierte Rohr- und Kopfbewegungen um. Die Prüfungen für Achsgrenzen, Spannbereiche und modellierte Kollisionen liefern eigene Ergebnisse.
3. Eine Rohstangenansicht stellt das Ausgangsprofil, die Teileinstanzen, den Nutzrest und die tatsächlichen Bewegungen dar. Die Steuerung kann Operationen auswählen und einen zeitparametrierten Maschinenablauf wiedergeben.
4. Die Abnahme verwendet eine gemischte Rohstange mit mehreren Bauteilen, Trennschnitten und Restlänge. Die Geometrie, Reihenfolge, Bewegungsübergänge und Grenzen werden gegen unabhängig bekannte Sollwerte geprüft.

Aktuell erzeugt der CAM-Planer Konturen im Entwurfsstatus. Der erste Abschnitt arbeitet mit explizit gelieferten Bewegungsdaten. Der Bereich für die Vorschau reicht axial vom Stangenanfang bis zum Stangenende. Die Prüfung dieses Bereichs bewertet weder die Freigängigkeit noch den Schnitt im Bereich benachbarter Teile. Abstände zwischen Segmenten und Teileinstanzen tragen keine abgeleitete Maschinenbewegung. Zykluszeit und Fertigungsfreigabe erfordern eigene Eingabedaten und Prüfungen.

## Zweiter Entwicklungsabschnitt

1. Eine Teileinstanz axial verschieben und Belegung, Beschnitt, Schnittspalt und Nutzrest erneut prüfen.
2. Aus Rohprofil und CAD-Teilen eine 3D-Szene in Stangenkoordinaten erzeugen. Die Teilekörper beschreiben die CAD-Zielgeometrie. Die Wiedergabe tastet separat die gelieferten Segmente ab.
3. Im Integrationstest dieselbe geänderte Position für Stangenbelegung, Teilekörper und aufgezeichnete Bewegung prüfen.

`BarPlacementEditor.Move` ändert eine einzelne Teileinstanz innerhalb derselben Stange. Die Berechnung verwendet die Beschnitt- und Schnittspaltwerte der ursprünglichen Belegung. Der Nutzrest ist die zusammenhängende Länge hinter dem letzten Schnittspalt bis zum Endbeschnitt. Die Reihenfolge der Instanzen bleibt erhalten.

`NestedBarSceneBuilder` erzeugt das Netz der Rohstange und die positionierten CAD-Zielkörper. Er prüft Material, Profildaten und Bauteillänge und meldet nicht darstellbare Bearbeitungen. Bei benutzerdefinierten Profilen müssen die Punktkoordinaten der Konturen übereinstimmen. Startpunkt und Laufrichtung einer Kontur können abweichen, die Reihenfolge der Innenkonturen muss übereinstimmen. Die Szene beschreibt Ausgangs- und Zielgeometrie. Der Werkzeugpunkt stammt aus den separat abgetasteten Segmenten. Die Bedienoberfläche, der zeitabhängige Materialabtrag und die Maschinenkinematik sind noch offen.
