# LANlib für Windows 11 x64

LANlib verteilt eigene Spielepakete im lokalen Netzwerk und optional über das Internet. Der Server verwaltet die Bibliothek. Der Client lädt, installiert und repariert Spiele. Weitere PCs können Downloads per P2P unterstützen.

[Windows-Downloads](https://github.com/Realm667/LANlib/releases/latest) · [Server](https://github.com/Realm667/LANlib/releases/latest/download/LANlib.Server.exe) · [Client](https://github.com/Realm667/LANlib/releases/latest/download/LANlib.exe)

## Schnellstart

Beim ersten Start mit einem neuen Clientprofil zeigt LANlib eine kurze Einführung und sucht bereits nach dem Server. Über **Einstellungen → Erste Schritte** kannst du sie jederzeit wieder öffnen. Bitte bewerte deine Spiele nach der ersten Partie mit 1 bis 5 Sternen in der Spielansicht. Dafür brauchst du eine Verbindung zum Server und eine LANdash-Anmeldung.

1. Speichere **LANlib.Server.exe** auf dem Server-PC in einem beschreibbaren Ordner. Wähle im Serverfenster einen separaten Paketordner und klicke auf **Server starten**. Die Downloads enthalten keine Spiele.
2. Speichere **LANlib.exe** auf jedem Spiele-PC in einem eigenen beschreibbaren Ordner. Den Client erhältst du über [GitHub](https://github.com/Realm667/LANlib/releases/latest/download/LANlib.exe) oder direkt im LAN über `https://<Servername>:8743/updates/LANlib.exe`. Beim Erstbezug über das LAN den Zertifikatsfingerabdruck prüfen.
3. Der Client sucht beim ersten Start automatisch nach LANlib-Servern. Ein Treffer wird vorausgefüllt. Bei mehreren Treffern einen Server auswählen und **Verbinden** anklicken. Über **Einstellungen → Im LAN suchen** kannst du die Suche wiederholen oder die Adresse manuell eingeben. Vergleiche den SHA-256-Fingerabdruck im Client mit dem Serverfenster. LANlib merkt sich Server und Zertifikat.
4. Öffne eine Kachel und wähle **Herunterladen**. Nach dem Download klickst du auf **Installieren** und anschließend auf **Spielen**. Spiele und Archive liegen standardmäßig in **games** neben der Client-EXE. Der Client reagiert auf Katalogmeldungen und prüft zusätzlich alle 30 Sekunden auf Änderungen.

Die Suche verwendet UDP 8743 im privaten IPv4-Subnetz und auf dem eigenen PC. Der Dienst legt beim Einrichten die passende Firewallregel an. Im Desktopbetrieb den Server im privaten Netzwerk zulassen. Falls Broadcasts zwischen VLANs gesperrt sind, verwende den Rechnernamen oder die IP-Adresse. Ist ein bestätigter Server nach einem IP-Wechsel nicht erreichbar, sucht LANlib erneut und übernimmt die neue Adresse erst nach Prüfung des gespeicherten TLS-Fingerabdrucks.

**Leeres Testprofil** · Liegt neben der Client-EXE die Datei `LANlib.test`, startet jede neue Version mit einem eigenen leeren Profil unter `data\client-test-<Version>` und einer leeren Bibliothek unter `games\<Version>`. Im Fenstertitel steht „Testprofil“. Innerhalb derselben Version bleiben Einstellungen, Katalog, Anmeldungen und Spiele erhalten. Eine neue Anmeldung mit demselben LANdash-Konto ersetzt auch im Testprofil die bisherige LANlib-Kopplung bei LANdash.

**Alte Testdaten löschen** · Enthält `LANlib.test` die Zeile `cleanup-previous-versions`, löscht der Client beim Start ältere versionierte Testprofile dieses Programmordners und die zugehörigen Ordner `games\<Version>` einschließlich Downloads, Installationen und lokaler Spielstände. Beende vorher laufende Testspiele. Eine leere Markierungsdatei behält frühere Teststände. Andere Profile und separat gewählte Speicherorte bleiben unberührt.

## Portable Einstellungen ab 0.4.33

Starte LANlib in einem beschreibbaren Ordner. Die Desktop-Programme verwenden die Einstellungen neben ihrer EXE. Eine einzeln in ein leeres Verzeichnis kopierte EXE startet ohne gespeicherte Anmeldung oder Einstellungen. Beende die Anwendung vor dem Bearbeiten und speichere die Datei als UTF-8. Die Dateien mit der Endung `.exe.json` sind Updateinformationen und bleiben unverändert.

| Datei neben der EXE | Inhalt |
|---|---|
| `LANlib.Client.json` | Spieleordner, Serveradressen, Zertifikat-Fingerabdruck, Netzwerk, Spielername und Listenansicht |
| `LANlib.Server.json` | Paketordner, P2P, Serverlimit, Internetfreigabe, externer Link und ausgeblendete Spiele |
| `LANlib.Client.window.json` und `LANlib.Server.window.json` | Fensterposition und Größe beim Schließen |

Kopiere beim Umzug die JSON-Dateien, den Ordner `data` und die Spieleordner zusammen mit den Programmen. Sichere die Serveridentität vorab wie unten beschrieben. `games` und andere Unterordner beziehen sich auf das Verzeichnis der jeweiligen EXE. Pfade außerhalb bleiben absolut. Prüfe vor dem Start auf einem anderen PC die Serveradresse und die Internetfreigabe. Die Einstellungen können persönliche Angaben wie den Spielernamen enthalten.

### Portable Daten ab 0.4.36

| Ordner neben dem Programm | Inhalt |
|---|---|
| `data\client` | Favoriten, Spielverlauf, Kataloge, Bilder und lokale WebView2-Daten für Videos und P2P |
| `data\server` | Katalog, Versionsindex, Bewertungen, Ereignisse, Sicherungen, Fingerabdruck und verschlüsselte Identität des eigenständigen Servers |
| `data\updates` | Signierte Updateinformationen und zwischengespeicherte Programmupdates |
| `profile` | Windows-gebundene Sitzungen und Browserprofil der Serveroberfläche |
| `games` | Standardordner des Clients für Spielpakete und Installationen |

Eine Installation mit vorhandener Einstellungsdatei übernimmt beim ersten Start ohne eigenen Datenordner die passenden Bibliotheks- oder Serverdaten aus `%LOCALAPPDATA%\LANlib`. Alte Browserprofile und zentrale Sitzungen werden ausgelassen. Die bisherigen Dateien bleiben erhalten. Schütze auch den alten Serverordner, da dort noch der frühere private Schlüssel in `server.pfx` liegen kann. Gib nur die vorgesehenen Programmdateien weiter.

Der Windows-Dienst verwendet weiterhin `%ProgramData%\LANlib\Server`. Windows verwaltet temporäre .NET-Dateien, Schlüsselcontainer und installierte Systemkomponenten selbst. Externe Browser, Desktop-Verknüpfungen, eigene Speicherorte und von Spielen genutzte Profilordner können weitere Dateien außerhalb des Programmordners enthalten.

### Eigenständigen Server umziehen

1. Stoppe den Server im Programmfenster. Klicke auf **Identität exportieren** und wähle ein Passwort mit mindestens zwölf Zeichen. Die PFX-Datei enthält den privaten Schlüssel. Bewahre sie getrennt vom Passwort auf.
2. Notiere den SHA-256-Fingerabdruck aus `data\server\Fingerprint.txt`. Beende LANlib und kopiere den Programmordner und ggf. externe Spieleordner auf den neuen PC.
3. Öffne dort die Oberfläche. Wähle vor dem Serverstart **Identität importieren**, öffne die PFX-Datei und prüfe den angezeigten Fingerabdruck. Bestätige nur bei Übereinstimmung. LANlib schützt den Schlüssel erneut für das aktuelle Windows-Konto.
4. Prüfe den Paketpfad und die Internetfreigabe, dann starte den Server. Die Clients behalten den bisherigen Fingerabdruck. Passe geänderte Adressen an und melde dich bei einem Wechsel des Windows-Kontos erneut an.

Die normale ZIP-Sicherung enthält keinen privaten Schlüssel. Export und Import sind ausschließlich im lokalen Startfenster des eigenständigen Servers verfügbar.

### Anmeldungen ab 0.4.35

Client und Server speichern ihre Sitzungen verschlüsselt im Unterordner `profile\<Windows-SID>\` neben der jeweiligen EXE. Die SID ist die Kennung des Windows-Kontos. Der Windows-Datenschutz (DPAPI) bindet die Dateien an dieses Konto. Kopiere für eine neue Installation nur die EXE. Beim Update im selben Ordner bleibt die Anmeldung erhalten. Gib den Ordner `profile` nicht weiter.

Beim Wechsel von 0.4.34 oder älter ist eine neue Anmeldung nötig. LANlib ignoriert frühere zentrale Sitzungen. Die alten Dateien bleiben für ältere Installationen erhalten. Bei einer neuen Serveridentität den Fingerabdruck erneut prüfen.

- Der Client verwendet `landash.bin` und `internet.bin`. Das isolierte Testprofil hat innerhalb des Profilordners einen eigenen Unterordner `test-<Version>`.
- Das Serverfenster speichert die Anmeldung am Windows-Dienst in `server-window.bin`. Die eigene lokale Serverinstanz lässt sich weiterhin direkt offline verwalten.
- Der Server speichert die Sitzungsprüfdaten in `admin-sessions.bin` und `internet-access.bin`. Beim Windows-Dienst liegt sein Profil neben der laufenden Server-EXE unter `%ProgramData%\LANlib\Server\Updates\Runtime\profile`. Ein externer Browser verwaltet sein Cookie weiterhin selbst.

Der Windows-Dienst verwendet die Datei neben seinem laufenden Serverprogramm unter `%ProgramData%\LANlib\Server\Updates\Runtime\LANlib.Server.json`. Zum Bearbeiten den Dienst stoppen. Für den Paketordner hat der bei der Dienstinstallation angegebene Pfad Vorrang. Beim isolierten Testclient enthalten die Dateinamen zusätzlich `.test-<Version>`, damit der Versionswechsel das normale Profil unberührt lässt.

## Persönliche Bibliothek und Downloads

- **Downloads → Alle Spiele herunterladen** lädt fehlende Archive ohne Installation. Bei mehreren Downloads zeigt der gelbe Balken das übertragene Datenvolumen und die geschätzte Restzeit der gesamten Warteschlange, der türkise Balken den aktuellen Vorgang. Die Schätzung verwendet die geglättete Übertragungsgeschwindigkeit und berücksichtigt nur die Downloadzeit. Während der ersten Messung und bei längerem Stillstand erscheint „Restzeit wird berechnet …“.
- Vor dem gemeinsamen Herunterladen, Installieren oder Aktualisieren zeigt eine Tabelle für jedes Spiel Version, Paketgröße und geplante Schritte. Beim Installieren und Aktualisieren steht zusätzlich die entpackte Größe dabei. Bereits vorhandene Pakete können direkt installiert werden.
- **Installiert → Alle Spiele installieren** installiert noch nicht installierte Spiele und lädt fehlende Pakete vorab.
- **Updates → Alle Spiele aktualisieren** aktualisiert installierte Spiele und lädt bei reinen Archiven nur das neue Paket.
- Vor dem Start zeigt LANlib die Aufträge und den geschätzten Platzbedarf. Die Sammelaktionen gelten unabhängig von Suche und Filtern. Versteckte Spiele, Komponenten und bereits vorgemerkte Spiele werden übersprungen.

Der Server kombiniert Titelgrafik und Logo zu einer JPEG-Vorschau mit 630 × 345 Pixeln. Der Client bevorzugt sichtbare Kacheln, lädt bis zu vier Vorschauen gleichzeitig und zeigt jede einzeln an. Er speichert die Bilder lokal und erkennt Änderungen an den Metadaten. Die Originalbilder und Screenshots lädt er beim Öffnen der Spieleansicht. Nicht installierte Titel erscheinen zu 50 % entsättigt und wechseln unter dem Mauszeiger zur vollen Farbe.

- **Auswahl** zeigt die sichtbaren Spiele gruppiert nach möglicher Aktion. Markiere einzelne Titel oder die ganze Gruppe. Du kannst mehrere Pakete herunterladen oder bereits heruntergeladene Spiele nacheinander installieren. Ein Download startet keine Installation.
- Unter **Downloads** kannst du den laufenden Download pausieren, die Warteschlange fortsetzen, Titel mit **Zuerst** vorziehen und wartende Einträge entfernen. Eine Installation pausiert erst nach ihrem Abschluss. Die Reihenfolge gilt für die aktuelle Sitzung. Nach einem Neustart lassen sich bereits geprüfte Blöcke beim erneuten Herunterladen weiterverwenden.
- Vor der Aktion zeigt LANlib den voraussichtlich verbleibenden Speicherplatz an. Für teilweise geladene P2P-Pakete rechnet die Vorschau vorsichtshalber mit der vollen Größe. Die Fortschrittsanzeige nennt Transferrate, geschätzte Restzeit und den Anteil von Server und P2P.
- **Liste** schaltet die Bibliothek auf eine sortierbare Tabelle um. Klicke erneut auf denselben Spaltenkopf, um die Sortierung umzukehren.
- Über **☆ ⋯** neben dem Titel verwaltest du persönliche Favoriten, siehst Spielzeit und letzten Start und kannst eine Desktop-Verknüpfung anlegen. Diese startet LANlib mit der Spiel-ID und nutzt auch bei bereits geöffnetem Client die normalen Update-, Profil- und Systemprüfungen. Serverfavoriten stehen unter **Empfohlen**.
- **Zuletzt gespielt** zeigt die letzten fünf über LANlib gestarteten Spiele. Die Zeit zählt, solange LANlib und der Spielprozess oder ein im Paket deklarierter Folgeprozess laufen. Favoriten und Spielstatistik liegen unter `data\client\library.json` und werden nicht übertragen.

## Spiele bewerten

Über **★ Bewertung** neben dem Filter sortierst du die Kacheln oder die Liste nach dem Durchschnitt. Der erste Klick zeigt die besten Spiele zuerst, der zweite die niedrigsten Bewertungen und der dritte stellt die Standardreihenfolge wieder her. In der Liste funktioniert das auch über den Spaltenkopf **Bewertung**. Bei gleichem Schnitt entscheidet der Titel. Spiele ohne Stimmen stehen in beiden Richtungen am Ende.

Die Serverübersicht zeigt unter **Spielepakete** den Durchschnitt und in Klammern die Anzahl der Stimmen. Zeige mit der Maus auf die Bewertung oder wähle sie mit der Tabulatortaste aus, um die Nicknames und die vergebenen Sterne zu sehen. Ausgeblendete Spiele bleiben für die Serververwaltung sichtbar.

Ab 0.4.31 zeigen die Sterne unten auf einer Kachel den Durchschnitt aller Stimmen für dieses Spiel auf deinem LANlib-Server. Graue Sterne bedeuten, dass noch keine Bewertung vorliegt. In der Spielansicht zeigt die Maus über den Sternen, wer wie abgestimmt hat. Ein Klick auf den Durchschnitt öffnet die vollständige Liste.

Mit einem angemeldeten LANdash-Konto kannst du einen bis fünf Sterne anklicken. Ein weiterer Klick ändert deine Stimme. Über den Durchschnitt und **Eigene Bewertung entfernen** nimmst du sie zurück. Auch im LAN müssen Client und Server dafür LANdash erreichen können. Ohne Anmeldung kannst du Bewertungen lesen.

Der Server speichert die Bewertungen in `ratings.json` pro Spiel-ID und LANdash-Konto. Die Stimme bleibt bei Paketupdates, erneuter Anmeldung und Namenswechsel erhalten. Andere Spieler sehen den Nickname zum Zeitpunkt der Stimmabgabe und die Sterne. Die dauerhafte Bewertungskennung bleibt auf dem Server.

## Serververwaltung

**Verfügbarkeit** zeigt pro Spiel und verbundenem PC den Paketstand. „Update lokal“ bedeutet, dass das Update noch installiert werden muss. Bei älteren Clients können Angaben fehlen. **Live-Transfers** zeigt den vom Client gemeldeten Fortschritt und die Netzwerkgeschwindigkeit. Der Graph summiert die Downloads der verbundenen PCs über die letzten zwei Minuten. Das Ereignisprotokoll speichert bis zu 300 Einträge lokal, einschließlich angezeigter PC- oder Spielernamen.

Lege fertige Pakete im Spieleordner ab. Bereits vorhandene Pakete unter **imports** bleiben im Katalog. Ab 0.4.24 entfallen der Erstellungsdialog und der Ordnerupload in der Serververwaltung.

Unter **Einstellungen → Verteilung** kannst du P2P und das Serverlimit in MB/s ändern. Der gemeinsame Button **P2P und Serverlimit speichern** übernimmt beide Werte. P2P ist bei der Ersteinrichtung aktiv. Gespeicherte Einstellungen bleiben beim Update erhalten. Ein Serverlimit von 0 erlaubt unbegrenzten Upload.

**Einstellungen → Sicherungen** bietet tägliche ZIP-Dateien und einen manuellen Lauf. LANlib behält sieben Tagesstände unter **backups** im Server-Datenverzeichnis. Die Archive enthalten die XML-Dateien, Bilder, Servereinstellungen sowie den Versionsindex. Spielearchive, Zertifikate, Anmeldesitzungen und Spielstände sind ausgeschlossen. Lade wichtige Stände zusätzlich auf einen anderen Datenträger. Zur manuellen Wiederherstellung den Server stoppen und die passenden Side-Ordner unter **games** neben die vorhandenen Pakete zurückkopieren. Ab 0.4.33 die gesicherte **server.json** als **LANlib.Server.json** neben die Server-EXE legen und Paketordner sowie Internetfreigabe prüfen. Bei älteren Sicherungen die Werte aus **network.json** in das Feld **network** übernehmen. **versions.json** gehört in das Server-Datenverzeichnis.

## Programmupdates

Client und Server zeigen links das LANlib-Logo, die Version und **Nach Updates suchen**. Rechts stehen Verbindungsstatus und **Einstellungen**. **Externen Link kopieren** und die Abmeldung liegen beim Server in der Navigationszeile darunter. Im Dienstbetrieb vergleicht das Serverfenster unten die Version der Oberfläche mit der des laufenden Serverprozesses. Grün bedeutet Übereinstimmung. Bei einer Abweichung zeigt die gelbe Meldung, welche Seite älter ist. Ab Dienstversion 0.4.10 funktioniert die Anzeige schon vor der Anmeldung über die geprüfte lokale HTTPS-Verbindung. Bei älteren Diensten liest das Fenster die Version nach der Anmeldung aus der Webverwaltung. Fehlt die Angabe, bleibt der Vergleich offen. Im Browser steht die Serverversion neben dem Logo.

Wenn der installierte Windows-Dienst älter ist oder keine Version meldet, erscheint unten im lokalen Serverfenster **Dienst aktualisieren**. Aktualisiere zunächst die Oberfläche und beende laufende Übertragungen. Nach Bestätigung und Windows-Rechteabfrage prüft LANlib das signierte Serverpaket der laufenden Oberfläche, stoppt den Dienst kurz und startet ihn mit dem Update wieder. Die Funktion ist auch ohne Lesezugriff auf **Fingerprint.txt** erreichbar. Bei Bedarf erneut als LANdash-Admin anmelden.

Startet der Dienst unter **LocalService** direkt über **LANlib.Server.exe**, richtet die Oberfläche ab 0.4.12 beim Dienstupdate einen separaten Starter unter **%ProgramData%\LANlib\Server\LANlib.Service.exe** ein. Dienstkonto, Paketpfad und bisherige EXE bleiben erhalten. Falls Windows die alte EXE sperrt, lade die aktuelle **LANlib.Server.exe** mit der zugehörigen **LANlib.Server.exe.json** in einen separaten Ordner auf dem Server-PC, starte diese Kopie und wähle **Dienst aktualisieren**.

Server und Client speichern beim Schließen ihre Fensterposition, Größe und Maximierung getrennt neben ihrer EXE. Ein minimiertes Fenster öffnet beim nächsten Start wieder sichtbar.

Server und Client prüfen beim Start und alle zehn Minuten im Betrieb die neueste stabile [GitHub-Veröffentlichung](https://github.com/Realm667/LANlib/releases/latest). Version 0.3.0 holt diese Funktion beim nächsten Start. Bei älteren Installationen die EXE-Dateien einmalig ersetzen. Die Spieleordner bleiben bestehen.

Mit **Nach Updates suchen** kannst du die Prüfung sofort starten. Im Client steht die Schaltfläche in der Kopfzeile neben der Clientversion. Auf dem Server steht sie neben der Versionsnummer im Programm und in der Webverwaltung sowie im Startfenster bei gestopptem Server. In der Webverwaltung ist dafür die Admin-Anmeldung erforderlich. Im Dienstbetrieb aktualisiert die Verwaltung den laufenden Serverdienst. Eine neuere Version wird direkt geladen und installiert, sobald laufende Vorgänge abgeschlossen sind. Wenn keine Quelle erreichbar ist, zeigt LANlib das gesondert an.

Der Client fragt auch den gekoppelten LAN-Server ab und prüft das Angebot bei der ersten Verbindung. Der Server enthält den signierten Client seines Releases. LANlib wählt die höchste gültige Version, lädt bevorzugt aus dem LAN und verwendet bei Bedarf GitHub. Eine ältere Version wird nicht installiert. Spielepakete werden nicht an GitHub gesendet.

Eine erkannte neuere Programmversion ist Pflicht. Nach Prüfung von Signatur, Dateigröße und SHA-256 wird die Anwendung ersetzt und neu gestartet. Während eines Pflichtupdates sperrt der Client neue Spielstarts. Der Neustart wartet auf laufende Spiele und Übertragungen. Ein aktiver Desktop-Server startet wieder mit demselben Paketordner. Scheitert der Download im Betrieb, wiederholt LANlib die Prüfung nach einer Minute. Das Pflichtupdate bleibt auch beim nächsten Start vorgemerkt. Ohne Internet funktioniert der LAN-Betrieb weiter, wenn keine unerfüllte Updatepflicht vorliegt. Die gespeicherten Updateinformationen liegen unter `data\updates`. Laufende Partien werden nicht für Programmupdates beendet.

Der Dienst verwendet einen festen Windows-Dienststarter und eine aktualisierbare Serverkopie im Verzeichnis **%ProgramData%\LANlib\Server\Updates\Runtime**. Fehler beim Start protokolliert der Starter dort in **Updatefehler.txt**. Für die automatische Aktualisierung im laufenden Dienst muss der Dienststarter mindestens Version 0.4.0 haben. Die Desktop-EXE lässt sich bei getrenntem Starter unabhängig vom Dienst ersetzen.

Beim Start schreibt der Dienst den öffentlichen SHA-256-Fingerabdruck in **%ProgramData%\LANlib\Server\Fingerprint.txt**. Kann das Serverfenster die Datei nicht lesen, fragt es den Wert automatisch über einen lokalen Windows-Kanal beim Dienst ab. Dafür benötigen Dienst und Fenster mindestens Version 0.4.9. Das Fenster prüft, ob der Kanal dem Dienstkonto **LocalService** gehört, und gleicht den Fingerabdruck mit dem HTTPS-Zertifikat auf Port 8743 ab. Ein abweichendes Zertifikat wird abgewiesen. Die LANdash-Admin-Anmeldung bleibt erforderlich.

Falls beide Wege ausfallen, öffne die Datei auf dem Server-PC mit Administratorrechten und übernimm den 64-stelligen Wert ins Fenster. Mit **Fingerabdruck prüfen** bestätigst du ihn für diese Sitzung. Die Zugriffsrechte des Dienstordners kannst du unverändert lassen.

Auf den Spielkarten steht unten rechts die maximale Spielerzahl, sofern sie hinterlegt ist. Nicht installierte Titel erscheinen leicht transparent und entsättigt. Beim Überfahren mit der Maus blenden sie auf volle Deckkraft und Farbe und danach wieder zurück.

Unter **Heruntergeladen** in der linken Navigation siehst du die Anzahl und die Liste der Spiele, deren aktuelles Paket lokal vorliegt und die noch nicht installiert sind. Behältst du das Paket bei der Deinstallation, erscheint das Spiel dort wieder. **Downloads** zeigt laufende Übertragungen. Neue Versionen bereits installierter Spiele findest du unter **Updates**.

Ein Klick auf eine Spielkarte öffnet die kompakte Spieleansicht. Der Button neben dem Titel zeigt den nächsten Schritt an. Die Markierung **Heruntergeladen** in der Bibliothek bedeutet, dass das aktuelle Paket lokal zur Installation bereitliegt. Darunter siehst du Spielerzahl, Archivgröße, entpackte Größe und Paketdatum in einer Zeile. Links stehen Beschreibung und Medien, rechts die Spielmodi und die Ausstattung. **Mehr …** öffnet längere Beschreibungen vollständig.

Klicke auf die Titelgrafik oder einen Screenshot, um das Bild zu vergrößern. Mit den Pfeiltasten wechselst du zwischen den Bildern. Der Client speichert geladene Galeriebilder lokal. **Gameplay** öffnet den YouTube-Player, der eine Internetverbindung und die Microsoft Edge WebView2 Runtime benötigt. **Esc** schließt die Medienansicht. Aus der Spieleansicht kehrst du mit **Bibliothek** oder **Esc** zur Übersicht zurück. Die zuletzt gewählte Karte bleibt türkis umrandet.

Über **Einstellungen → Standard** wählst du wieder den Ordner **games**. Bei einem abweichenden Speicherort verwendet der Client wie bisher den Unterordner **LANlib**. Vorhandene Bibliotheken bleiben an ihrem bisherigen Ort.

Klicke auf **Server stoppen**. Starte den Client erneut und probiere **Reparieren** aus. Die aktive Version und ihr Archiv bleiben auf dem Spiele-PC. Im Normalbetrieb brauchen die Spieler nur den Ordner **Client**.

## Neue Spiele und Pflichtupdates für Spiele

Der Server überwacht den Paketordner auf Änderungen an **.lanlib.zip** und prüft ihn zusätzlich alle 15 Sekunden. Du kannst fertige Pakete direkt hineinkopieren. Der Server wartet nach der letzten erkannten Änderung mindestens zwei Sekunden und prüft, ob der Schreibzugriff beendet ist. Anschließend kontrolliert er die Größe und CRC-Prüfsumme jeder Datei im ZIP sowie das Paketmanifest. Bei großen Spielen kann diese Prüfung etwas dauern.

Im Serverfenster und in der geschützten Webansicht siehst du laufende Importe mit Dateiname und Bearbeitungsschritt. Beim Kopieren zeigt ein animierter Balken die Aktivität. Die angezeigte Dateigröße kann bereits vorab reservierten Speicher enthalten. Die Prüfung hat einen gemeinsamen Prozentbalken für den entpackten ZIP-Inhalt und das Archiv selbst (SHA-256). Deshalb kann die angezeigte Gesamtmenge größer sein als das Archiv. Temporäre **.part**-Dateien erscheinen erst nach dem Umbenennen in **.lanlib.zip**.

Ein unvollständiges neues Spiel bleibt für Clients unsichtbar. Überschreibst du ein vorhandenes Archiv, bleibt der letzte gültige Eintrag im Katalog. Der Server sperrt Downloads der betroffenen Datei, bis die neue Kopie geprüft ist. Eine abgebrochene oder beschädigte Kopie erscheint als Importfehler. Sobald du die Datei ergänzt oder ersetzt, prüft der Server sie automatisch erneut. Wenn die alte Version während der Übertragung verfügbar bleiben soll, kopiere die neue Datei als **.part** und ersetze das alte Archiv erst nach Abschluss durch Umbenennen.

Vergib für geänderte Inhalte eine höhere Paketversion. Sobald eine Änderung eingelesen ist, meldet der Server den neuen Katalogstand mit der nächsten Client-Rückmeldung. Die Clients aktualisieren ihren Katalog auch bei deaktiviertem P2P automatisch.

Beim ersten Verbinden gilt der aktuelle Katalog als Ausgangsbestand. Später hinzugefügte Spiele tragen **Neu**, bis du die Karte auf diesem PC öffnest. Eine höhere Version erhält **Update**. Öffne das Spiel, lade das neue Paket über **Herunterladen** und bestätige den Wechsel mit **Installieren**. Bis zum erfolgreichen Wechsel bleibt der alte Spielstart über LANlib gesperrt, auch offline. Eine laufende Partie bleibt offen.

## LANcade über GitHub

Ab 0.4.28 kannst du in der Serverübersicht unter **Spielepakete** für jedes Spiel über das Augensymbol in der Spalte **Client** oder per Rechtsklick die Sichtbarkeit ändern. Anfangs ist nur LANcade ausgeblendet. Der Server speichert die Auswahl pro Spiel-ID in `hidden-games.json`, unabhängig von Paketversion und Dateiname. Windows-Komponenten bleiben verfügbar.

Die Auswahl gilt für LAN und Internet. Mit der nächsten Katalogaktualisierung verschwinden ausgeblendete Spiele auch aus den Zählern und der Speicherverwaltung. Offline gilt die zuletzt empfangene Auswahl. Installationen, Spielstände und Archive bleiben erhalten. Das Ausblenden ist keine Sperre für den direkten Start vorhandener Dateien. Der automatische LANcade-Import läuft weiter.

Der Server prüft beim Start und alle 15 Minuten automatisch, ob auf GitHub eine neue LANcade-Version verfügbar ist. Unter **Einstellungen → Verteilung** siehst du den Status. Ab 0.4.24 gilt das auch für zuvor deaktivierte Importe. Wenn du das Paket löschst, lädt der Server es bei der nächsten erfolgreichen Prüfung erneut.

LANlib verwendet ausschließlich das [stabile Windows-Release von LANcade](https://github.com/Bibedibabedibuh/LANcade/releases/latest). Der Server prüft Dateigröße, SHA-256, ZIP-Inhalt, Produktname und EXE-Version. Erst danach ersetzt er das Paket unter **lancade-github\lancade.lanlib.zip**. Bei einem Fehler bleibt die bisherige Version erhalten. Der Side-Ordner **lancade-github\lancade.lanlib** enthält die bearbeitbaren Metadaten, die Grafiken und die Screenshots.

Mit diesem Aufruf lädst du die aktuelle Fassung direkt in den angegebenen Paketordner.

~~~powershell
.\LANlib.Server.exe lancade 'D:\LANlib\Pakete'
~~~

Ab LANlib 0.4.3 und LANcade 1.28.1 übernimmt der LANlib-Server die Versionsprüfung für LANcade. Beim Start über die Spielkarte startet LANcade keinen eigenen GitHub-Updater. Bei einem neuen Paket wählst du **Herunterladen** und danach **Installieren**. Die Downloads kommen aus dem LAN, das Archiv bleibt auf dem PC. Vor dem nächsten Spielstart muss ein bekanntes Paketupdate installiert sein. Beim direkten Start von **LANcade.exe** bleibt die eigenständige Updateprüfung aktiv.

Bei einem Windows-Dienst benötigt **LocalService** Änderungsrechte im Unterordner **lancade-github**. Das Dienstskript richtet sie bei der Installation ein. Meldet der Import fehlende Rechte, öffne das Serverprogramm direkt auf dem Dienst-PC, melde dich an und klicke neben dem LANcade-Import auf **Ordnerzugriff reparieren**. Bestätige die Windows-Administratorabfrage. LANlib liest den Paketordner aus der Dienstregistrierung, ergänzt die Berechtigungen nur im LANcade-Importordner und fordert eine neue Prüfung an. Der Dienst läuft dabei weiter. Im externen Browser ist diese lokale Reparatur nicht verfügbar.

## Serververbindung ab 0.4.23

Im Client unter **Einstellungen** bleiben die lokale und externe Adresse getrennt gespeichert. Die automatische Suche trägt den bekannten LAN-Server oder beim ersten Start einen eindeutigen Treffer ein. Bei mehreren unbekannten Servern wählst du den richtigen aus. Für **Externe Adresse** trägst du den Hostnamen ohne Port ein. Das separate Portfeld ist mit **8745** vorbelegt. Bei abweichendem externen Port muss der Router ihn intern auf TCP 8745 weiterleiten.

Über **Externen Link kopieren** fragt der Server bei der Ersteinrichtung und bei jedem Kopieren die aktuelle öffentliche IPv4 per HTTPS bei [ipify](https://www.ipify.org/) ab. Der Anbieter sieht dabei die IP des Servers. LANlib übermittelt keine Kontodaten. Bei automatischer Ermittlung speichert LANlib nur den externen Port und die Auswahl der Automatik. Für MyFRITZ! oder eine feste Adresse schaltest du die Automatik aus. Bereits gespeicherte Adressen bleiben manuell, bis du die Automatik aktivierst. Die ermittelte IP prüft keine Portfreigabe. Später kannst du die Adresse unter **Einstellungen → Erreichbarkeit** ändern. Füge den HTTPS-Link im Client in **Externe Adresse** ein. LANlib übernimmt auch den Port. Der Link enthält keine Anmeldedaten und öffnet keinen Zugang zur Verwaltung. Die Internetfreigabe bleibt beim Kopieren unverändert.

**Automatisch** bevorzugt das LAN. Sobald der LAN-Katalog nicht mehr erreichbar ist, kann der Client zum bereits gekoppelten Internetzugang desselben Servers wechseln. Bei der nächsten erfolgreichen LAN-Prüfung kehrt er zurück. Laufende Downloads werden nicht umgeschaltet. Beide Adressen müssen zum selben Zertifikat gehören. **Nur LAN** und **Nur Internet** legen den Weg fest. Für die Erstkopplung oder zum Test über einen Hotspot wähle **Nur Internet**, anschließend bei Bedarf wieder **Automatisch**. Mit **Verbinden** speicherst du die Einstellungen nach erfolgreicher Prüfung.

## Internetzugriff ab 0.4.22

Standardmäßig ist **Nur LAN** aktiv. LANlib verwendet für externe Clients einen getrennten HTTPS-Zugang. Verwaltung, Serversuche und lokale Peer-Ports bleiben im LAN. Bei **LAN + Internet** können alle freigegebenen LANdash-Konten **alle angebotenen Pakete** herunterladen. Stelle nur Inhalte bereit, die du mit allen freigegebenen Personen teilen darfst.

1. Installiere Server und Client ab 0.4.27. Prüfe bei einem Windows-Dienst auch die laufende Dienstversion.
2. Öffne am Server **Einstellungen → Erreichbarkeit**. Wähle **LAN + Internet** und anschließend **Speichern**. Mit **Nur LAN** schaltest du den externen Zugang wieder aus. Unter 0.4.22 heißt der Reiter **Internet**. Falls nach dem Update noch die bisherige Ansicht erscheint, öffne das Dienstfenster erneut oder lade im Browser die Seite neu. Vergleiche den dort angezeigten SHA-256-Fingerabdruck mit dem des Clients über einen zweiten vertrauenswürdigen Weg.
3. Beim Einschalten im lokalen Dienstfenster bietet LANlib die Einrichtung der Windows-Firewall an. Bestätige den Dialog und die Windows-Administratorabfrage. Das Programm enthält die passende Dienst.ps1 und ruft nur die Firewall-Funktion auf. Bei aktivem Zugang lässt sich der Vorgang unter **Einstellungen → Erreichbarkeit → Windows-Firewall einrichten** wiederholen. Alternativ kannst du im Ordner der aktuellen **Dienst.ps1** als Administrator **.\Dienst.ps1 -InternetFirewall An** ausführen. Die Regel erlaubt eingehend nur TCP 8745 für die Server-EXE des Dienstes bzw. ohne Dienst für die EXE neben dem Skript. **.\Dienst.ps1 -InternetFirewall Aus** entfernt die Regel. Updates und der Zugriff über den Browser ändern keine Firewall-Regeln. Beim Ausschalten stoppt der externe HTTPS-Zugang, die Regel bleibt erhalten.
4. Am Serverstandort mit öffentlicher IPv4 in der FRITZ!Box unter **Internet → Freigaben → Portfreigaben** für den Server-PC eine IPv4-Freigabe anlegen. Extern und intern **TCP 8745** wählen. Keine Weiterleitung für 8743, 8744 oder UDP einrichten. Keinen Reverse Proxy vor den LAN-Port setzen.
5. Unter **Einstellungen** den externen Link einfügen und für die erste Verbindung **Nur Internet** auswählen. Öffne **Mit LANdash anmelden**, vergleiche beim ersten Mal den angezeigten Fingerabdruck und gib Benutzername oder E-Mail und Passwort ein. Mit **LANlib verbinden** übernimmt der Client den Nickname und öffnet die Bibliothek. Bei einer vorhandenen Anmeldung genügt **Verbinden**. Wechselt ein bekannter Server sein Zertifikat, prüfe die Sicherheitsabfrage. LANlib verwendet für die Internetanmeldung einen einmaligen, 60 Sekunden gültigen Nachweis für diesen Server.
6. Der Katalog öffnet sich ohne separate PC-Freigabe. Bei einer offenen Anfrage aus einer älteren Version klicke nach dem Update noch einmal auf **Verbinden**. Wechsle bei Bedarf zurück auf **Automatisch**.

Eine LAN-Verbindung erzeugt keinen gespeicherten Internetzugang. Der vom LAN-Client unter **Übersicht → Verbundene PCs** gemeldete LANdash-Status dient nur zur Anzeige.

Die Zugangsdaten liegen auf dem Client mit Windows-Benutzerschutz. Der Server speichert die Internetanmeldung mit Profilkennung, Nickname und einem Hash des zufälligen Zugriffsschlüssels. Unter **Einstellungen → Erreichbarkeit → Nur LAN** schaltest du den Internetzugang für alle PCs aus. Gespeicherte Anmeldungen bleiben dabei erhalten. Der Server übernimmt Änderungen der LANdash-Kopplung nicht automatisch.

**Nur LAN** stoppt den HTTPS-Zugang samt laufenden Serverdownloads. Externe LANlib-Clients stellen die Direktübertragung nach Verlust der Serverfreigabe innerhalb weniger Sekunden ein. Bereits übertragene Daten bleiben auf den PCs. Der LAN-Betrieb läuft weiter.

Bei aktivem P2P auf Server und Clients nutzt LANlib zwischen externen PCs WebRTC-Datenkanäle über WebView2 mit [Cloudflare STUN](https://developers.cloudflare.com/realtime/turn/). Der STUN-Dienst und die beteiligten PCs können die öffentliche IP-Adresse sehen. Das Verzeichnis der LAN-Peers bleibt getrennt. LANlib prüft jeden Block anhand des Katalogs und lädt bei Ausfall der Direktverbindung vom Server über HTTPS. Es gibt keinen TURN-Relay. Für reinen Serverbezug im Client **Downloads ausschließlich vom Server** wählen.

## Spiele über P2P verteilen

1. Starte die Clients auf den vorgesehenen PCs und verbinde sie mit demselben Server. Die Windows-Firewall muss im privaten LAN TCP und UDP 8743 am Server und TCP 8744 für eingehende Peer-Verbindungen am Client erlauben.
2. Wähle im Client ein Spiel und klicke auf **Herunterladen**. Du kannst es sofort oder später über **Installieren** einrichten. Das geprüfte Archiv bleibt für Reparaturen und zur Verteilung an andere PCs erhalten.
3. Lass die Clients als Quellen geöffnet oder minimiert. Nachfolgende Rechner beziehen bis zu sechs Blöcke parallel. Der Server liefert die Prüfsummen und springt bei fehlenden, fehlerhaften oder unerreichbaren Quellen ein. LANlib prüft jeden 8-MiB-Block und das gesamte Archiv mit SHA-256. Abgebrochene Downloads werden anhand der bereits geprüften Blöcke fortgesetzt.
4. Über **Einstellungen** steuerst du P2P, Upload und Download, reinen Serverbezug, die Freigabe beim Minimieren. Im Spiel kann LANlib den Upload auf 2 MiB/s begrenzen. Ein Limit von 0 bedeutet unbegrenzt. Der Server begrenzt den gesamten Paket-Upload und kann P2P zentral abschalten.

Im Client findest du unter **Systemcheck → P2P und Firewall** drei Prüfungen.

- **P2P im LAN** prüft zuerst den lokalen Empfang. Anschließend versucht der LANlib-Server, den Client über TCP 8744 zu erreichen. Läuft der Server auf demselben PC oder unterstützt er die Prüfung noch nicht, zeigt LANlib nur die lokale Bereitschaft an.
- **WebRTC** sendet in WebView2 eine Testnachricht über einen lokalen Datenkanal und prüft die Antwort. Ob eine direkte Verbindung zu einem bestimmten Spieler im Internet gelingt, hängt zusätzlich von beiden Netzwerken ab.
- **Windows-Firewall** prüft die privaten Programmregeln für diese LANlib.exe. Fehlt die Freigabe und ist die Erreichbarkeit noch unbestätigt, kannst du **Firewall automatisch konfigurieren** wählen. Nach der Windows-Administratorbestätigung erlaubt die neue Regel eingehende Verbindungen ausschließlich für diese EXE über TCP 8744 aus dem lokalen Subnetz im privaten Netzwerkprofil. Bestehende Blockregeln und Routereinstellungen bleiben unverändert. Der Systemcheck läuft danach erneut.

## Verbundene PCs und Übertragungen

Das Windows-Programm verwendet dieselbe Oberfläche wie **https://RECHNERNAME:8743/** im Browser. Für das Fenster wird Microsoft Edge WebView2 benötigt. **Webadresse kopieren** liefert die Adresse für andere Geräte im LAN. Die eigene Serverinstanz öffnet ihre Verwaltung direkt im Programm, auch ohne Internet. Ein zufälliger Schlüssel gilt nur für das aktuelle Fenster auf dem Server-PC. Der Browser und der Zugriff auf den Windows-Dienst verlangen eine LANdash-Anmeldung. Die Anwendung lädt die Schriften Chakra Petch und Barlow Condensed lokal.

Unter **Übersicht → Verbundene PCs** steht neben dem Spielernamen **LAN** oder **Internet**. Die Zeile **LANdash** zeigt **Angemeldet**, **Gast** oder **Keine Angabe**, wenn der Client keinen Anmeldestatus meldet. Das gilt im Serverfenster und im Browser.

Unter jedem Profil stehen LANdash-Anmeldung, P2P-Status und Clientversion nebeneinander. Fahre für eine Erklärung mit der Maus über den P2P-Status. Bei Aktivität erscheinen das Paket und die Übertragungsraten darunter.

**Transfers** öffnet die Live-Ansicht. Sie zeigt für jeden Download, wie viele Daten der Server und welche anderen PCs geliefert haben. Ein grüner Punkt kennzeichnet die aktuell verwendeten Quellen. Bei den liefernden PCs steht der Empfänger. Die Datenanteile zählen erfolgreich geladene Blöcke nach der Prüfung und dem Schreiben. Beim Fortsetzen bereits vorhandene Blöcke zählen nur zum Paketfortschritt. Die letzte Aufteilung bleibt bis zu zehn Sekunden oder bis zum nächsten Download sichtbar. Bei älteren Clients ohne Aufteilung steht „Keine Quellenangabe“.

- **P2P · LAN** meldet **Erreichbar**, wenn der Server den Client über TCP 8744 erreicht hat. Der Client fordert den Rücktest beim Verbinden und danach etwa alle 45 Sekunden an. **Lokal bereit** bedeutet, dass beide Programme auf demselben PC laufen und der Empfang aus dem LAN noch ungeprüft ist.
- **P2P · WebRTC** meldet **Erreichbar** nach einem direkten Datenaustausch mit mindestens einem anderen Internet-Client. Der Server bildet dafür bei aktivem P2P Testpaare. Sie tauschen auch ohne Download kurze Nachrichten über den Datenkanal aus. Eine erfolgreiche Prüfung gilt für diese Verbindung. **Kein Gegenüber** bedeutet, dass ein zweiter Client mit aktivem WebRTC fehlt.
- **Nicht erreichbar** weist auf einen fehlgeschlagenen Test hin. Auch eine Pause, deaktiviertes P2P und der reine Serverbezug sind erkennbar. Ältere Clients ohne Statusmeldung zeigen **Keine Angabe**.

Außerdem siehst du die laufende Client-Version, den Update-Status und die Übertragungsraten. **Aktuell** bedeutet, dass weder der Server noch der Client eine neuere Version gemeldet hat. **Update auf … ausstehend** nennt die höhere Version aus dem LAN oder der Updateprüfung des Clients. Die Meldung bleibt bis zum Start der neuen Version sichtbar. Clients vor 0.4.17 melden ihre Version noch nicht. Bei ihnen steht **Client-Version unbekannt**.

Für die Anmeldung über **landash.dg-media.com** verwendest du den Nickname oder die E-Mail-Adresse und das Passwort eines LANdash-Admins. Prüfe vor der Passworteingabe den Zertifikat-Fingerabdruck am Server. Im eigenständigen Programm zeigt der Online-Status beim Überfahren mit der Maus den Fingerabdruck. Im Dienstbetrieb findest du ihn unter **%ProgramData%\LANlib\Server\Fingerprint.txt**. LANlib prüft die Anmeldung über HTTPS bei LANdash und speichert das Passwort nicht. Für die Anmeldung braucht der Server eine Internetverbindung.

Ab Version 0.4.18 bleibt die Admin-Anmeldung in diesem Browserprofil oder Dienstfenster über Updates und Neustarts hinweg gültig, bis du auf **Abmelden** klickst. Melde dich auf gemeinsam genutzten PCs vor dem Verlassen ab. Andere Browserprofile bleiben unabhängig angemeldet.

Die Prüfsummen für Admin-Sitzungen sind an das Serverzertifikat gebunden. Bei einem Zertifikatswechsel oder wenn der Browser das geschützte Cookie löscht, musst du dich erneut anmelden. Die Windows-Clients können weiter ohne Webanmeldung Pakete im LAN laden.

## Office-PC als dauerhafter Server

Kopiere den Ordner **Server** an einen festen, für das Dienstkonto lesbaren Ort, etwa unter `C:\Program Files\LANlib`. Lege einen lokalen Paketordner an. Beende zuerst den Server im Desktopfenster. Führe in einer PowerShell als Administrator aus dem Serverordner folgenden Befehl aus.

~~~powershell
.\Dienst.ps1 -Paketordner 'D:\LANlib\Pakete'
~~~

Das Skript registriert **LANlib** mit automatischem Start als **LocalService**, erteilt dem Konto Leserechte am Paketordner und Rechte zum Anlegen und Pflegen der Metadaten in Unterordnern und erlaubt TCP und UDP 8743 aus dem lokalen Subnetz im privaten Windows-Netzwerkprofil. Der PC muss für Downloads wach sein. Der Dienst legt seine eigene Identität, den Katalog und den Fingerabdruck unter **%ProgramData%\LANlib\Server** ab. Beim Start im Fenster liegt das entsprechende Verzeichnis unter `data\server`. Bei einem Wechsel des Zertifikats verbindest du den Client über **Einstellungen** erneut und vergleichst den neuen Wert mit **Fingerprint.txt**.

Beim Öffnen erkennt die Serveroberfläche den lokalen Windows-Dienst **LANlib**. Ist er aktiv, öffnet sie die geschützte Verwaltung direkt im Programmfenster. Sie startet keine zweite Instanz. Das Schließen des Fensters lässt den Dienst weiterlaufen. Bei gestopptem oder fehlendem Dienst steht der eigenständige Desktopbetrieb zur Verfügung.

Die Statusseite unter **https://RECHNERNAME:8743/** zeigt Pakete und Importfehler. Der Server verwendet ein selbstsigniertes Zertifikat. Browser melden es beim ersten Zugriff als unbekannt. Prüfe den Fingerabdruck am Office-PC. Alle erreichbaren LAN-Teilnehmer können freigegebene Pakete lesen. Neue Pakete kopierst du in den Paketordner. Zum Bearbeiten oder Löschen braucht das Dienstkonto die entsprechenden Windows-Dateirechte. Ohne Löschrechte bleibt das Paket erhalten.

Mit **.\Dienst.ps1 -Entfernen** entfernst du Dienst und Firewallregeln. Paketordner, Daten des Dienstes und die vergebenen Ordnerrechte bleiben bestehen. Für einen Ordnerwechsel registrierst du den Dienst anschließend mit dem neuen Pfad.

## Ein eigenes Spiel paketieren

Bereite einen portablen Windows-Spielordner vor. Lege darin **lanlib.json** als UTF-8-Datei an. Die ersten vier Felder sind Pflicht. Die übrigen Einträge kannst du weglassen.

~~~json
{
  "id": "mein-spiel",
  "title": "Mein Spiel",
  "version": "1.0.0",
  "exe": "bin/Spiel.exe",
  "workingDirectory": "bin",
  "arguments": ["-lan"],
  "notes": "Im Hauptmenü Mehrspieler und dann LAN wählen.",
  "cover": "cover.jpg",
  "saves": ["bin/Saves", "bin/Profiles"],
  "settings": ["bin/spieler.ini"],
  "templates": ["bin/spieler.ini"]
}
~~~

Verwende relative Pfade mit Schrägstrichen. Die ID besteht aus Kleinbuchstaben, Ziffern, Bindestrichen oder Unterstrichen und beginnt mit einem Buchstaben oder einer Ziffer. Das Arbeitsverzeichnis ist standardmäßig die Spielwurzel. Ein optionales Cover im Querformat als JPEG oder PNG darf maximal 512 KiB groß sein. Vorlagen sind UTF-8-Dateien mit den Endungen INI, CFG oder TXT innerhalb der Einstellungen. Beim Einrichten ersetzt LANlib die Platzhalter **{Player}** und **{Computer}** durch Windows-Benutzername und Rechnername.

Erstelle aus dem Serverordner das vollständige Archiv mit folgendem Befehl.

~~~powershell
.\LANlib.Server.exe pack 'D:\Vorbereitung\MeinSpiel' 'D:\LANlib\Pakete'
~~~

Der Befehl prüft das Paket und veröffentlicht es durch Umbenennen der temporären Datei. Der Dienst liest die oberste Ebene des Paketordners. Änderungen am Paket erhalten eine höhere Versionsnummer, etwa **1.0.1**. Die neue Version ersetzt das bisherige Archiv unter demselben Namen. Der Server merkt sich die Prüfsumme veröffentlichter Versionen.

## Metadaten, Title Art, Logo und Screenshots

Zum Archiv **mein-spiel.lanlib.zip** gehört der Unterordner **mein-spiel.lanlib**. Der Server erstellt fehlende Begleitordner beim Einlesen. Die Version steht in **lanlib.json** und **metadata.xml**. Die Dateinamen bleiben bei Updates stabil. Archivgröße und entpackte Größe werden in Bytes ermittelt. Beim Versionswechsel aktualisiert der Server das Paketdatum.

Ein Klick auf einen Spielnamen öffnet den Editor. Ein Rechtsklick oder **⋯** öffnet die Aktionen für genau diese Zeile. Im Programm und nach der LANdash-Admin-Anmeldung im Browser kannst du Metadaten bearbeiten, Grafiken ablegen und Pakete löschen. **Löschen …** listet alle betroffenen Archive und Side-Ordner auf. Erst **Endgültig löschen** entfernt diese samt Inhalt vom Server. Bei einem geänderten Katalog ist eine neue Bestätigung erforderlich. Kopien auf den Clients bleiben erhalten. Die Explorer-Befehle und das Kopieren des lokalen Pfads stehen in der eigenständigen Windows-App zur Verfügung.

Markiere ein Spiel im Serverfenster und wähle **Metadaten bearbeiten**. Im Dialog kannst du Titel, Beschreibung, Genre, Jahr, Spielerzahl, Paketdatum, Favorit und YouTube-Link bearbeiten. Bei Spielmodi und Voraussetzungen wechselt ein Klick zwischen **Offen**, **Ja** und **Nein**.

Ab 0.4.19 kannst du im Feld **Wichtige Information** eine kurze LAN-Anleitung hinterlegen. Der Client zeigt dafür in der Detailansicht direkt unter **Spielen** einen Button an. Ein Klick öffnet den Hinweis mit den eingegebenen Zeilenumbrüchen. Bei leerem Feld bleibt der Button ausgeblendet. Der Server speichert den Text in `metadata.xml` unter `ImportantInfo`. Du kannst ihn ändern, ohne das Spiel neu zu packen.

Unter **Status** wählst du **Offen** (grau), **Funktioniert** (grün) oder **Defekt** (rot). Neue Spiele und ältere Pakete ohne Status beginnen mit **Offen**. Die Auswahl bleibt bei Paketupdates erhalten und erscheint nach dem nächsten Katalogabruf im Client. Auch als **Defekt** markierte Spiele lassen sich starten.

Unter **Spielkachel** ziehst du je ein Bild auf **Title Art** und **Logo** oder wählst die Dateien über die beiden Schaltflächen aus. Die Vorschau zeigt sofort, wie die Kachel im Client aussieht. Als Hintergrund eignet sich ein Querformat ohne Schrift. Verwende für das Logo am besten ein transparentes PNG. LANlib passt das Logo ohne Verzerrung ein und lässt oben Platz für den Spielstatus.

Mit **×** entfernst du die Logo-Zuordnung. LANlib verwendet für die Spielkachel und das erste Motiv in der Spieleansicht die Dateien **titleart.\*** und **logo.\*** aus dem Begleitordner. PNG und JPEG werden unterstützt. Screenshots werden einzeln in der Galerie angezeigt.

Ziehe bis zu 24 Bilder auf **Screenshots** oder klicke auf **Hinzufügen**. Alle Bildfelder akzeptieren PNG und JPEG mit bis zu 16 MiB pro Datei. Die Pfeile verschieben Screenshots, das Kreuz entfernt ein Bild aus der Galerie. Bereits gespeicherte Bilddateien bleiben im Begleitordner.

**Speichern** übernimmt die neuen Dateien und aktualisiert die XML. **Abbrechen** verwirft den Entwurf. Die Clients zeigen die Änderungen nach dem nächsten Katalogabgleich. Für einen sofortigen Abgleich klickst du im Client auf den Servernamen. Die Felder in **metadata.xml** können so aussehen.

~~~xml
<Description>Kurze Beschreibung</Description>
<PlayersMin>2</PlayersMin>
<PlayersMax>8</PlayersMax>
<Favorite>true</Favorite>
<TitleArt>hintergrund.jpg</TitleArt>
<Logo>logo.png</Logo>
<Screenshots>
  <Image>szene1.jpg</Image>
  <Image>szene2.jpg</Image>
</Screenshots>
<YouTube />
<Year>2004</Year>
<Genre>Strategie</Genre>
~~~

Für ein Gameplay-Video trägst du eine HTTPS-Adresse von YouTube ein. Die Favoritenmarkierung gilt für alle Clients. Beim ersten Packen übernimmt LANlib das Cover und bis zu 24 Bilder aus dem Unterordner **screenshots**. Ohne eigenes Cover verwendet LANlib das LANdash-Motiv.

## Was bleibt auf dem Spiele-PC?

- **Reparieren** baut das Spiel aus dem geprüften Archiv neu auf und übernimmt zusätzliche Dateien, deklarierte Einstellungen und Spielstände.
- **Setup zurücksetzen** stellt die Paketvorgaben wieder her und übernimmt die unter **saves** angegebenen Daten.
- Die Installation eines Updates übernimmt **saves** und **settings** aus der bisherigen Installation. Pflege diese Pfade vor der ersten Veröffentlichung sorgfältig. Sonstige Dateien im alten Installationsordner werden beim Versionswechsel entfernt. Spielstände außerhalb der Installation verwaltet weiterhin das Spiel.
- Für eine Neuinstallation brauchst du Platz für Archiv und entpacktes Spiel. Bei Updates bleibt die alte Installation samt Archiv bis zum erfolgreichen Wechsel erhalten. Bei einem Downloadabbruch setzt derselbe Installationsbefehl den Transfer fort.

Unter **Speicher** siehst du Spiele und Windows-Komponenten in getrennten Tabellen. Jede Zeile zeigt Titel, Version, lokalen Status, geschätzte entpackte Größe und Archivgröße. **Details** zeigt einzelne Archivversionen, unvollständige Downloads, weitere vollständige P2P-Quellen laut letzter Rückmeldung und die verfügbaren Aktionen. Über **Speicher verwalten** in der Spieleansicht öffnest du die Details direkt für dieses Spiel.

Bei Windows-Komponenten entfernt LANlib nur lokale Setup-Dateien, Archive und zugehörige Daten. Bereits installierte Windows-Komponenten bleiben erhalten.

Unter **Deinstallieren** wählst du, ob du das Paket der installierten Version behalten oder löschen möchtest. **Paket behalten** ist vorausgewählt und ermöglicht eine spätere Offline-Installation. Andere Paketversionen bleiben erhalten. Du kannst auch nur ein Archiv entfernen und weiterspielen. Nach dem Entfernen des Archivs braucht die Reparatur eine Verbindung zum Server mit genau dieser Version. Deinstallation und vollständiges Entfernen sichern die in **saves** und **settings** erfassten Pfade. Nur mit dem zusätzlichen Haken beim vollständigen Entfernen wird diese Sicherung gelöscht. Nicht deklarierte Dateien im Installationsordner gehen verloren. Installiere dasselbe Spiel erneut, um die weiterhin deklarierten Pfade zu übernehmen.

## Spielername für die Spiele

Nach der Anmeldung verwendet LANlib deinen LANdash-Nickname für unterstützte Spiele. Auch beim Aktualisieren des Profils folgt der Spielername dem Nickname. Im Client unter **Spielername** kannst du einen eigenen Namen eingeben und **Übernehmen** wählen. Diese Einstellung hat in dieser Installation Vorrang und ändert dein LANdash-Profil nicht. Mit **LANdash verwenden** wechselst du wieder zum aktuellen Profilnamen. **Automatik aus** bleibt auch nach einer erneuten Anmeldung wirksam. Bereits eingetragene Namen bleiben in den Spielen erhalten.

Die Automatik gilt für installierte Spiele, spätere Installationen, Reparaturen, Updates und Spielstarts. Laufende Spiele übernehmen Änderungen beim nächsten Start. Falls dein Nickname die Namensregeln der Spiele nicht erfüllt, wähle einen eigenen Namen mit 1 bis 16 Zeichen aus A–Z, a–z, 0–9, Punkt, Bindestrich oder Unterstrich. Mindestens ein Buchstabe oder eine Zahl ist erforderlich. „Open“ und „Closed“ sind reserviert. Die Übersicht zeigt nur Spiele und erklärt manuelle Ausnahmen.

## Profil aus LANdash

Ab 0.4.27 genügt ein freigegebenes LANdash-Konto für den Internetzugang. Neue LANdash-Konten müssen zuerst durch die Spielleitung aktiviert werden.

- **LANdash verbinden** öffnet die Anmeldung direkt im Client. Gib deinen Benutzernamen oder deine E-Mail und dein Passwort ein. Drücke die Eingabetaste oder klicke **LANlib verbinden**. LANlib übermittelt das Passwort ausschließlich per HTTPS an landash.dg-media.com und speichert es nicht. Auch Admins melden sich hier als Spieler an. Über **Konto wechseln** in den Verbindungseinstellungen kannst du die lokale Anmeldung ersetzen.
- Per Rechtsklick auf **LANdash verbinden** erreichst du **Als Gast spielen**. Der Gastname gilt für diese Sitzung im LAN.

LANlib und LANcade können mit demselben LANdash-Konto gleichzeitig angemeldet bleiben. Jede App hat einen eigenen Zugang. LANcade behält seine eigene Namensfreigabe. Eine neue LANlib-Kopplung ersetzt nur die vorherige LANlib-Kopplung. Bei einem Profil aus einer älteren LANlib-Version wählst du einmal **LANlib separat verbinden**, bevor du dich neu bei LANcade anmeldest. Die bisherige Kopplung bleibt bis dahin über die ältere Schnittstelle abrufbar.

Die Kopplung bleibt ohne regelmäßige Erneuerung bestehen. LANlib speichert sie verschlüsselt für das aktuelle Windows-Konto und legt das Bild separat ab. **Profil aktualisieren** übernimmt Änderungen aus LANdash und schließt bei Erfolg das Profilfenster. Bei Verbindungsfehlern bleibt die Kopplung gespeichert. **In dieser Installation abmelden** entfernt die lokale Zuordnung. Unter **LANdash → Profil → LANlib verbinden** kannst du den LANlib-Zugang unabhängig von LANcade widerrufen.

Oben links im Client und unter **Verbundene PCs** auf dem Server steht neben dem LANdash-Avatar der Nickname in der Spielerfarbe. Darunter erscheint der vollständige Name aus LANdash. Bei bestehenden eigenständigen LANlib-Profilen ohne Namen ruft der Client ihn beim Start automatisch ab. Änderungen aus LANdash übernimmst du im Client mit **Profil aktualisieren**. Die Avatar-Vorschau, Spielerfarbe und der vollständige Name werden weder in der öffentlichen Webansicht noch an P2P-Partner weitergegeben.

Im Serverfenster stehen unter dem Profil zusätzlich die Rechnerdaten. In beiden Tabellen zeigt ein Mauszeiger über der Zeile weitere Details wie die Anzahl installierter Kopien und Archive oder die angebotenen Spiele.

Mit Profil verwendet LANlib den Nickname in der Serverübersicht und für **{Player}** beim Einrichten von Vorlagen. Bereits eingerichtete persönliche Konfigurationsdateien bleiben bestehen. Ohne Kopplung gelten Rechnername und Windows-Benutzername.

## Spiele filtern

**Filter** kombiniert die Suche mit den Spielergrenzen, Genre, Erscheinungsjahr, entpackter Größe, lokalem Bestand und Spieleigenschaften. Genres können in der XML durch Komma getrennt sein. **Coop**, **Pvp**, **Team**, **FreeForAll**, **GameServer**, **Controller** und **Internet** akzeptieren true, false oder ein leeres Feld. GameServer beschreibt die im Katalog angegebene Verfügbarkeit. Internet steht für eine Internetpflicht. Fehlende Angaben zählen bei gezielter Auswahl weder als Ja noch als Nein.

## Startprofile und Systemcheck

Optionale Felder in **lanlib.json** zeigen am Beispiel eines Pakets mit mehreren EXE-Dateien, wie sich Startvarianten, weitere laufende Prozesse und Voraussetzungen angeben lassen.

~~~json
{
  "launchers": { "Grundspiel": "game.exe", "Erweiterung": "addon.exe" },
  "profileArguments": { "Erweiterung": ["-addon"] },
  "processes": ["engine.exe"],
  "requires": ["vc14-x64", "d3dx9-x86"],
  "inbound": true
}
~~~

Das Pflichtfeld **exe** und die Einträge in **launchers** unterstützen `.exe`, `.cmd` und `.bat`. Alle angegebenen Startdateien müssen im Archiv stehen. Bei mehreren Startprofilen zeigt der Client eine Auswahl. Ein Skript verwendet das angegebene **workingDirectory** und bekommt globale sowie profilspezifische Argumente. Argumente für Skripte werden automatisch einzeln übergeben. Schreib sie ohne zusätzliche Anführungszeichen in die JSON-Liste. Wenn ein Startskript das Spiel in einem separaten Prozess startet und selbst endet, gib dessen EXE-Pfad unter **processes** an, damit LANlib weiter auf das Spielende wartet.

**inbound** ergänzt die Prüfung auf eingehende Programmregeln. Bei einem Skript als Hauptstartdatei zeigt der Systemcheck die Regeln der im Paket angegebenen EXE-Dateien. Der Systemcheck zeigt außerdem IPv4-Adressen, Paketserver, Speicher und erkannte Komponenten. Fehlende Komponenten werden vor dem Start gemeldet. Die Erkennung nutzt Systemdateien und Registry-Einträge. Lokal mitgelieferte DLLs können einen Start trotzdem ermöglichen.

Unterstützt werden **net35**, **net48**, **directplay**, **physx** sowie **vc14**, **openal**, **d3dx9**, **xinput** und **xaudio** jeweils mit **-x86** oder **-x64**. Für ein offline verfügbares Setup kannst du einen zur Weitergabe freigegebenen Installer als eigenes LANlib-Paket mit der ID **runtime-** plus Komponenten-ID bereitstellen, etwa **runtime-vc14-x64**. Der Systemcheck bietet dieses Paket bei Bedarf an. Der Client startet das Setup erst nach Bestätigung. Windows entscheidet über die benötigten Rechte. Beim Start der Komponenteninstallation ändert LANlib selbst keine Firewallregeln oder Windows-Funktionen.

Entpacke **LANlib-Windows-Komponenten.zip** ab Server 0.4.10 direkt in den gewählten Paketordner. Das ZIP enthält bereits **components/** mit den Setup-Paketen, dazugehörigen Side-Ordnern, Anleitung und Prüfsummen. Bei einem Paketordner namens **games** liegt zum Beispiel **games/components/runtime-directx.lanlib.zip** neben **games/components/runtime-directx.lanlib/**.

Der Server zeigt diese Pakete unter **Komponenten** an. Der Ordner **components** gehört zum Paketordner des Servers und ist unabhängig vom Speicherort auf dem Client. Der Systemcheck lädt beim Öffnen und bei **Erneut prüfen** den Katalog und zeigt die Anzahl der Windows-Setups an. Bei fehlender Verbindung kennzeichnet er den gespeicherten Katalog. Jedes benötigte Paket wird einmal angeboten. Bestehende **runtime-**-Pakete im Hauptordner bleiben nutzbar. Du kannst sie zusammen mit ihren Side-Ordnern nach **components** verschieben. Spiele gehören in den Hauptordner.

Mit **Alle fehlenden Komponenten installieren** startest du alle verfügbaren Setups für den gesamten PC, auch aus der Spielansicht. Prüfe die Paketliste vor der Bestätigung. LANlib lädt fehlende Pakete bei Bedarf, entpackt sie und wartet jeweils auf das Ende des Installationsprogramms. Bereits vorhandene Pakete werden wiederverwendet. Bestätige die Windows- und Herstellerdialoge einzeln. **Abbrechen** stoppt den Download oder beendet die Reihe nach dem laufenden Setup. Zum Schluss prüft LANlib den PC erneut. Komponenten mit unklarem Status und Windows-Features ohne Paket bleiben zur manuellen Prüfung sichtbar.

- **runtime-directx** enthält die entpackten [DirectX-Laufzeiten vom Juni 2010](https://www.microsoft.com/en-us/download/details.aspx?id=8109) mit **DXSETUP.exe** für D3DX9_43, XInput 1.3 und XAudio 2.7 in x86 und x64.
- **runtime-openal** enthält [OpenAL 1.1](https://www.openal.org/downloads/) für beide Architekturen. Für [Visual C++ v14](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist) gibt es **runtime-vc14-x86** und **runtime-vc14-x64**. **runtime-physx** enthält [NVIDIA PhysX](https://www.nvidia.com/en-us/drivers/physx/physx-9-23-1019-driver/).
- **runtime-net35-26h1** ist für [.NET Framework 3.5 ab Windows 11 Build 28000](https://learn.microsoft.com/dotnet/framework/install/dotnet-35-windows-11) vorgesehen. Auf älteren Windows-11-PCs öffnet der Systemcheck dafür die Windows-Features. Eventuell sind Windows Update oder passende Windows-Installationsdateien erforderlich.
- **DirectPlay** steht in den Windows-Features unter **Legacykomponenten**. [.NET Framework 4.8 oder höher](https://learn.microsoft.com/dotnet/framework/install/on-windows-and-server) ist in Windows 11 enthalten.

## Aus dem Quellcode bauen

Benötigt werden Windows x64, das .NET 10 SDK und PowerShell 7.2 oder neuer.

~~~powershell
.\Release.ps1
dotnet build LANlib.slnx -c Release
dotnet run --project Tests/Checks.csproj -c Release -- --runtime dist\Release
dotnet run --project Tests/Checks.csproj -c Release -- --names
dotnet run --project Tests/Checks.csproj -c Release -- --login
~~~

Die Tests erzeugen temporäre Dateien unter **.test**. Der lokale Build lässt sich ohne privaten Schlüssel erstellen. Die Verteilung des Clients über den Server erfordert einen signierten Release-Build.

## Einen offiziellen Release erstellen

1. Die dreiteilige Versionsnummer in **Directory.Build.props** erhöhen. Einmal veröffentlichte Versionsnummern und Dateien unverändert lassen.
2. Auf dem autorisierten Windows-Buildkonto **.\Release.ps1 -Sign** ausführen. Das Skript signiert zuerst das Clientmanifest, bindet Client und Manifest in den Server ein und signiert anschließend das Servermanifest. Der private ECDSA-Schlüssel ist nicht Teil dieses Projekts.
3. **dotnet run --project Tests/Checks.csproj -c Release -- --updates dist\Release** ausführen. Dieser Test prüft die signierten Dateien und die Verteilung mit einem temporären lokalen Server.
4. Unter dem Tag **vX.Y.Z** die vier Dateien **LANlib.exe**, **LANlib.exe.json**, **LANlib.Server.exe** und **LANlib.Server.exe.json** sowie **Dienst.ps1** und die Lizenzhinweise gemeinsam als stabile GitHub-Veröffentlichung bereitstellen. Erst nach vollständigem Upload als neuestes Release veröffentlichen.

Die GitHub-Prüfung lädt nur die beiden Komponenten des Projekts über feste Release-Adressen. Forks sollten vor der Verteilung einen eigenen Prüfschlüssel und eigene Release-Adressen konfigurieren.
