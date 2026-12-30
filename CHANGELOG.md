# Änderungen

## 3.3.0
- Wartung: Bei OK-Punkten bleibt das Textfeld nutzbar – ein eingetragener Wert wird übernommen (auch im Export), ohne Wert steht wie bisher „OK“ da
- Wartung: **Verbindung selbst zuweisen** (Knopf „Zuweisen“ bzw. Stift am Gerät) – eine Royal-Verbindung suchen und auswählen oder eine eigene IP/Host (RDP, SSH) bzw. Webadresse eintragen. Die Zuweisung wird beim Kunden pro Gerät gespeichert und gilt auch für künftige Wartungen; „Fertig & weiter“ nutzt sie ebenfalls

## 3.2.1
- SSH-Bibliotheken liegen jetzt im Unterordner `ssh` statt neben der EXE – sie können so nicht mit den Bibliotheken der Royal-Module kollidieren. Von 3.2.0 übrig gebliebene Dateien werden beim Start entfernt

## 3.2.0
- **Wartungs-Panel in der Sitzung:** Prüfpunkte des Geräts direkt neben der RDP-, SSH- oder Web-Sitzung ausfüllen, Abgleich mit dem Wartungsfenster in beide Richtungen. *Fertig & weiter* öffnet das nächste offene Gerät, auf Wunsch wird der bisherige Tab geschlossen
- **SSH im Launcher:** eingebautes Terminal als Tab (SSH.NET + xterm.js), Host-Schlüssel-Prüfung, Passwort, Keyboard-Interactive und eigene Schlüssel
- **Webseiten im Launcher:** als Tab im eingebetteten Edge, automatische HTTP-Anmeldung und Formular-Ausfüllen, Rückfrage bei selbst signierten Zertifikaten
- Web-Links der Geräte im Wartungstool öffnen sich als Tab und gehören zum Gerät

## 3.1.1
- Verbindungsliste: Favoriten-Stern und Symbol werden nicht mehr abgeschnitten (breitere Spalten), Kategorie des Symbols als Tooltip
- Sortieren nach Symbol/Kategorie (Spalte „Kat.“) und allen anderen Spalten; Klick auf den Spaltenkopf: aufsteigend → absteigend → Standard. Die Sortierung bleibt beim Suchen und nach dem Neustart erhalten und gilt auch in der Kachelansicht

## 3.1.0
- **TOTP (2FA):** Ist bei einem Credential ein TOTP-Geheimnis hinterlegt (TOTP-Feld oder `otpauth://`-Link in Beschreibung/Notizen), zeigt RoyalLauncher den aktuellen Code mit Restzeit an – kopieren per Knopf oder `Strg+Umschalt+P`, Spalte „TOTP“ in der Credential-Liste, im Passwort-Panel der Sitzung kopieren (Klick) oder eintippen (Rechtsklick)
- **Mehrere Konten pro Verbindung:** unter „Anmelden als“ eigene Konten hinzufügen (oder ein Credential des Dokuments übernehmen), per Dropdown wechseln; die letzte Wahl wird pro Verbindung gemerkt. Passwörter DPAPI-verschlüsselt
- **Konto wechseln** in der laufenden Sitzung (Sitzungsmenü) – verbindet mit dem gewählten Konto neu

## 3.0.3
- Update-Funktion: RoyalLauncher beendet sich vor dem Ersetzen der Dateien jetzt vollständig (Hintergrund-Threads hielten den Prozess am Leben); das Update-Skript wartet höchstens 20 s, beendet den Prozess notfalls selbst, verträgt Umlaute im Pfad und schreibt ein Protokoll (`%LOCALAPPDATA%\RoyalLauncher\update\install.log`)

## 3.0.2
- Wartungsfenster: WebView2-Loader für 64 Bit (und ARM64) wird jetzt mitgeliefert – behebt endgültig den Fehler 0x8007000B
- Dateien in die Sitzung: einfach in das Sitzungsfenster ziehen oder Knopf „Dateien senden …“ – die Dateien werden per Zwischenablage übertragen und in der Sitzung eingefügt (Strg+V, Ziel: aktives Explorer-Fenster bzw. Desktop)
- Optional: lokale Laufwerke in RDP-Sitzungen einbinden (\\tsclient), Einstellung unter „Verbinden“

## 3.0.1
- Wartungsfenster startet wieder (Fehler 0x8007000B): die App läuft jetzt als 64-Bit-Prozess und wählt den WebView2-Loader passend zur Architektur
- Kachelansicht: Namen im Dunkelmodus gut lesbar
- **Updates aus der App:** beim Start wird nach einer neuen Version gesucht; der Knopf „Update“ lädt sie, ersetzt die Dateien und startet neu. Für das private Repository wird einmalig ein GitHub-Token (nur Leserechte) in den Einstellungen hinterlegt

## 3.0.0
- **RoyalLauncher ist jetzt eine native .NET-Anwendung** (WPF, .NET Framework 4.8) – deutlich schneller, weiterhin portabel ohne Installation
- Alle Funktionen der PowerShell-Version 2.1: Royal Server mit MFA, Kundenliste mit verschlüsseltem Zwischenspeicher, Suche über alle Kunden, RDP-Tabs mit Seitenpanels, Sitzungsmenü, Eintippen, mstsc/SSH/Web, Hauptadmin und Kontoauswahl, Symbole, Favoriten, Kacheln, eigene Gruppen per Drag & Drop, Einstellungen mit frei belegbaren Tastenkürzeln, Zoom, Wartungsfenster
- Dokumente werden im Hintergrund geöffnet und indiziert – das Fenster bleibt immer bedienbar
- Gleiche Daten wie die PowerShell-Version: Einstellungen, Kunden, Zwischenspeicher, Gruppen und Wartungsdaten werden gemeinsam genutzt
- Release enthält `RoyalLauncher-<Version>.zip` (.NET) und `RoyalLauncher-PowerShell-<Version>.zip` als Rückfall

## 2.1.0
- Sitzungsmenü wie in RDM (Knopf „…“ oder Rechtsklick auf den Tab): neu verbinden, Auflösung an das Fenster anpassen (notfalls automatisch neu verbinden), Bild skalieren (Smart Sizing), Vollbild, Strg+Alt+Entf senden, Host/Benutzer/Passwort kopieren, Sitzung duplizieren, im Remotedesktop-Fenster öffnen, trennen, andere Tabs schließen
- Eintippen: Zwischenablage oder Passwort als simulierte Tastatureingabe in die Sitzung senden – funktioniert auch in Windows-Anmeldemasken (Knopf mit Tastatur-Symbol, im Passwort-Panel Tastatur-Knopf oder Strg+Enter)
- „+“ in der Tab-Leiste öffnet die Verbindungsliste
- Modernere Oberfläche: neue Farbpalette (hell/dunkel), Knöpfe mit weichen Hover- und Klick-Animationen, Schalter statt Häkchen, abgerundete Kontextmenüs mit Symbolen
- Schneller: Eigenschaften der Royal-Objekte werden beim Indizieren über C# gelesen; der C#-Teil liegt fertig kompiliert bei (RoyalLauncher.Native.dll) statt beim Start übersetzt zu werden
- Fix: Absturz beim Öffnen der Verbindungsliste, wenn nur ein Royal-Dokument geladen ist

## 2.0.0
- RDP-Verbindungen öffnen als Tabs direkt im RoyalLauncher (eingebettetes Remotedesktop-Steuerelement wie in Royal TS / RDM), mehrere Sitzungen gleichzeitig
- Während einer Sitzung: links aufklappbare Verbindungsliste des Kunden (Royal-Ordnerstruktur, Suche, Klick verbindet), rechts Passwortsuche (Kundenordner, Dokument oder alle Kunden; Klick kopiert das Passwort) – beide überlagern die Sitzung und verschwinden nach der Auswahl
- Aufklappen über die Knöpfe in der Sitzungsleiste oder die Ränder links/rechts
- Weiche Animationen für Tabs, Seitenpanels und Rückmeldungen
- Tab-Leiste mit „Start“: Die bisherige Startseite (Suchen, Kopieren, Verbinden) bleibt jederzeit erreichbar und ist ohne laufende Sitzung unverändert
- Getrennte Sitzungen zeigen den Grund und bieten „Neu verbinden“, „Tab schließen“ oder „Mit mstsc öffnen“; Auflösung passt sich der Fenstergröße an
- Schalter „Im Launcher öffnen (Tabs)“ bei den RDP-Optionen; ausgeschaltet wird wie bisher mstsc gestartet
- Build prüft zusätzlich die Oberfläche (XAML) und den C#-Teil der Sitzungen

## 1.7.0
- GitHub-Projekt mit automatischem EXE-Build (GitHub Actions + PS2EXE), Releases per Versions-Tag
- Server-Dokumente liegen nie unverschlüsselt auf dem PC: EFS-verschlüsselter Arbeitsordner, Überschreiben vor dem Löschen, Aufräumen beim Start
- Keine Dokumentinhalte mehr im Protokoll
- Versionsnummer im Fenstertitel
- Wartungsfenster: Wartungstool im Launcher, Geräte werden automatisch der passenden Royal-Verbindung zugeordnet und per Klick gestartet (RDP/Web/SSH)
- Beim Start Frage, ob alle Favoriten geöffnet werden sollen (sonst erst beim Anklicken)
- Kein Einfrieren mehr beim Öffnen: Royal-Dokument wird im Hintergrund geöffnet, Fenster bleibt beim Indizieren bedienbar
- Fehler „Eigenschaft TileGroup nicht gefunden“ bei Suche ohne Treffer in der Kachelansicht behoben
- Wartung: Kunden fest mit ihrem Royal-Dokument verknüpfen (auch automatisch nach Name), Dokument wird beim Start der Wartung geladen
- Wartung: beim Verbinden Konto wählen – Hauptadmin oder Credential des Kunden mit Suche
- Credentials: Link (URL-Feld oder Link in der Beschreibung) per „Öffnen“, Strg+O oder Doppelklick im Browser öffnen – Passwort liegt dabei schon in der Zwischenablage; beides in den Einstellungen abschaltbar

## 1.6.x
- Kundenliste mit automatischem Laden aller Favoriten, Suche über alle Kunden
- Kachelansicht (5er-Raster, Ordner-Navigation, Symbole, Favoriten-Verbindungen)
- Eigene Gruppen per Drag & Drop, Hauptadmin pro Dokument, RDP/SSH/Web-Start
- Darkmode, Zoom-Stufen, frei belegbare Tastenkürzel
