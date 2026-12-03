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

`NestedBarSceneBuilder` erzeugt das Netz der Rohstange und die positionierten CAD-Zielkörper. Er prüft Material, Profildaten und Bauteillänge und meldet nicht darstellbare Bearbeitungen. Bei benutzerdefinierten Profilen müssen die Punktkoordinaten der Konturen übereinstimmen. Startpunkt und Laufrichtung einer Kontur können abweichen, die Reihenfolge der Innenkonturen muss übereinstimmen. Die Szene beschreibt Ausgangs- und Zielgeometrie. Der Werkzeugpunkt stammt aus den separat abgetasteten Segmenten. Der zeitabhängige Materialabtrag und die Maschinenkinematik sind noch offen.

## Rohstangen-Nesting im Windows-Editor

Über **Auftragspool** können mehrere STEP-Dateien und das aktuelle Editormodell gesammelt werden. Stückzahl und Material sind pro Eintrag einstellbar. Die Belegung kombiniert Teile mit passenden Profilen und gleichem Material auf gemeinsamen Rohstangen. Jede berechnete Stange kann separat in der 3D-Vorschau geöffnet werden.

Unter **Fertigung → Rohstangen-Nesting…** übernimmt der Dialog Profil, Material und Geometrie aus dem geöffneten CAD-Modell. Er berechnet aus Rohstangenlänge, Stückzahl, Schnittspalt und Beschnitten eine Belegung mit Kopien dieses Teils auf einer Stange. Die Teileliste zeigt die X-Position jeder Instanz. Eine gültige neue X-Position aktualisiert Teileliste, 3D-Ansicht und Nutzrest gemeinsam. Bei einer abgelehnten Verschiebung bleibt die letzte gültige Belegung sichtbar. Änderungen an den Stangenparametern werden beim nächsten Berechnen übernommen. Die Belegung gilt für den geöffneten Dialog.

Die Bahnvorschau fährt je Teileinstanz zuerst die erkannten geschlossenen Öffnungskonturen und danach die Trennkonturen ab. **Schneidreihenfolge** zeigt die Innenkonturen der ausgewählten Teileinstanz. Diese lassen sich in der Liste auswählen und nach oben oder unten verschieben. Eine Lücke über den Schnittspalt hinaus löst einen zusätzlichen Trennumlauf am Teileanfang aus. Der Werkzeugpunkt folgt den Segmenten gemäß ihrer Länge. Start, Pause und Fortschrittsregler steuern die Vorschau.

Der STEP-Import erfasst geschlossene Innenkonturen auf erkannten Längsflächen. Über Flächengrenzen laufende Ausschnitte werden als durchgehende Bahn übernommen, wenn sich ihre Randkanten eindeutig zu einem geschlossenen Umlauf verbinden lassen. Die Trennbahn folgt der parametrischen Gehrungsebene oder der erkannten äußeren STEP-Endkante. Bei einer offenen stirnseitigen Ausklinkung wird dazu der äußere Rand über mehrere Längsflächen zusammengesetzt, wie bei `HSample.STEP`. Für nicht erkannte Stirnflächen verwendet die Vorschau den nominalen Profilquerschnitt. Verfahrwege und Kollisionsgrenzen brauchen für eine reale Maschine zusätzliche CAM-Daten.

Im Nesting folgt ein schematischer Laserkopf der Bahn. Beim Umlauf ist der Strahl eingeblendet. **Schnitt einpassen** richtet die Kamera auf die aktuelle oder nächste Trennstelle. Die Wiedergabe verbringt mehr Zeit auf den Trennkonturen als auf gleich langen Verfahrwegen. Sobald der Umlauf am Teileende geschlossen ist, wird das Teil für die Darstellung nach unten versetzt und der sichtbare Rohstangenrest beginnt an dieser Trennstelle. Der Fortschrittsregler kann auch rückwärts bewegt werden und setzt die Darstellung entsprechend zurück.

Der Rohrdrehbock mit Dreibacken-Spannfutter sitzt am hinteren Rohstangenende. **Spannfutter einpassen** zeigt den Einspannbereich aus der Nähe. In der Vorschau drehen sich Rohstange, Spannbacken und Konturmarkierungen um die Rohrachse, bis der jeweilige Bahnpunkt unter der Düse liegt. Der Kopf behält seine senkrechte Orientierung und seine Querposition. Er verfährt längs der Stange und in der Höhe. Die Form des schematischen Kopfmodells orientiert sich am [Precitec ProCutter 2.0](https://www.precitec.com/us/laser-cutting/products/laser-cutting-head/pro-cutter/).

**Schneidreihenfolge** übernimmt den eingestellten Vektorabstand für die Richtungspfeile entlang der Schnittkonturen. Der Abstand wird entlang der Kontur gemessen. Die Reihenfolge bleibt in der laufenden Sitzung beim erneuten Öffnen derselben Belegung erhalten. Bei älteren Dokumenten kann ein erneuter Import der STEP-Datei nötig sein, um vorhandene Öffnungen zu erkennen.

## Auftragspool

Über **Auftragspool** mehrere STEP-Dateien auswählen oder das aktuelle Teil aus dem Editor hinzufügen. In der Teileliste lassen sich Stückzahlen und Material bearbeiten. **Nesting berechnen** verwendet die eingegebene Stangenlänge, den Schnittspalt und die Beschnitte. Kompatible Teile werden nach Profil und Material gemeinsam belegt. Bei STEP-Profilen werden dafür die gemessenen Konturen verglichen. Teile mit Materialangabe **Unbekannt** bleiben bis zur Materialzuordnung in getrennten Gruppen. Die Ergebnisliste zeigt die berechneten Stangen, Belegung und Nutzrest. Ein ausgewähltes Ergebnis lässt sich als **3D-Vorschau** öffnen. Der Auftragspool bleibt während der laufenden Editorsitzung verfügbar.

## Auftrag speichern und Planreststücke übernehmen

Im Auftragspool speichert **Auftrag speichern** die Modelle einschließlich eingebetteter STEP-Daten, Teilmengen, Materialien, Bestandszeilen und Nesting-Einstellungen als `.tubeorder`. Beim Öffnen berechnet der Auftragspool die Standardbelegung erneut und stellt in der 3D-Vorschau pro Stange die gespeicherte Schnittreihenfolge, Fasen, Einstichpunkte, Ausfahrten und Stege wieder her. Änderungen an Teilen, Bestand oder Nesting-Einstellungen machen die bisherige Belegung samt Vorschauänderungen ungültig.

Für einen begrenzten Bestand ein Teil mit bekanntem Material wählen, Rohstangenlänge und Menge eingeben und **Stangen für gewähltes Teil hinzufügen** wählen. Weitere Längen und Profile als eigene Zeilen hinzufügen. Bei eingetragenem Bestand zeigt die Planung nicht belegbare Mengen an.

**Planreststücke als Folgeauftrag** speichert berechnete Nutzreste mit Profil und Material in einer eigenen Auftragsdatei. Nach dem Öffnen die tatsächlich verfügbaren Reststücke prüfen und die Teile des Folgeauftrags hinzufügen.

Mit **Passende Gehrungen gemeinsam trennen** können nachfolgende Teile mit passender parametrischer Gehrung und gleichem Profil in ihrer aktuellen Drehlage näher zusammenrücken. Die Belegung berücksichtigt die Neigung beim Schnittspalt und die Vorschau zeigt einen gemeinsamen Trennschnitt. Die Einstellung wird im Auftrag gespeichert. Bei Plasma-Anschnitt bleibt der Gehrungssparschnitt deaktiviert.
