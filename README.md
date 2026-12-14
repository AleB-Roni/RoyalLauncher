# RoyalLauncher

Schneller Zugriff auf Verbindungen und Credentials aus **Royal TS / Royal Server** – mit Suche über alle Kunden, Kachelansicht, Favoriten und direktem Start von RDP-, SSH- und Web-Verbindungen.

> ⚠️ Das Tool verarbeitet Zugangsdaten. Repository bitte **privat** halten.

## Download

Fertige Versionen liegen unter **Releases** als ZIP:

| Inhalt | Zweck |
|---|---|
| `RoyalLauncher.exe` | das Programm |
| `RoyalLauncher.Native.dll` | fertig kompilierte Hilfsfunktionen (RDP-Tabs, schneller Index, Eintippen) – bitte mitkopieren |
| `RoyalLauncher.exe.config` | erlaubt das Laden der mitgelieferten DLLs auch aus einem heruntergeladenen ZIP – bitte mitkopieren |
| `Modules\` | Royal-PowerShell-Module – damit muss auf dem PC nichts installiert werden |
| `wartung\`, `WebView2\` | Wartungstool und eingebetteter Edge für das Wartungsfenster |
| `README.md` | diese Anleitung |

ZIP entpacken (z. B. nach `C:\Tools\RoyalLauncher\`) und `RoyalLauncher.exe` starten.

Beim Start entfernt RoyalLauncher die Windows-Markierung „aus dem Internet heruntergeladen“ von den mitgelieferten DLLs selbst. Falls Windows die EXE trotzdem blockiert: vor dem Entpacken Rechtsklick auf das ZIP → *Eigenschaften* → *Zulassen*.

Da die EXE nicht signiert ist, kann Windows SmartScreen beim ersten Start warnen → *Weitere Informationen* → *Trotzdem ausführen*. Manche Virenscanner melden mit PS2EXE gebaute Programme fälschlich; dann alternativ `Start-RoyalLauncher.cmd` aus dem Quellcode nutzen.

## Sitzungen im Launcher (ab 2.0)

RDP-Verbindungen öffnen als **Tabs im RoyalLauncher** – ähnlich wie in Royal TS oder Remote Desktop Manager. Mehrere Sitzungen laufen parallel (*+* in der Tab-Leiste öffnet weitere), der Tab **Start** führt jederzeit zurück zur gewohnten Startseite zum Suchen und Kopieren.

- **Links – Verbindungen:** Knopf *Verbindungen* oder Maus an den linken Rand. Zeigt die Ordnerstruktur des Royal-Dokuments der Sitzung (der Ordner der aktuellen Verbindung ist aufgeklappt), mit Suche und Auswahl anderer geladener Dokumente. Klick verbindet (RDP als neuer Tab, SSH/Web wie bisher), Rechtsklick: Konto wählen, Host/Benutzer/Passwort kopieren.
- **Rechts – Passwörter:** Knopf *Passwörter* oder Maus an den rechten Rand. Suche im Kundenordner, im ganzen Dokument oder in allen Kunden. Klick/Enter kopiert das Passwort (wird nach der eingestellten Zeit geleert), Rechtsklick/Umschalt+Enter den Benutzer. Die Zwischenablage wird in die Sitzung übertragen.
- Beide Panels legen sich über die Sitzung und verschwinden nach der Auswahl, mit Esc oder beim Klick in die Sitzung.
- Leiste oben: Neu verbinden, Vollbild (zurück über die Verbindungsleiste oder `Strg+Alt+Pause`), Trennen. Tab schließen auch per Mittelklick.
- Ohne gespeichertes Passwort fragt der Launcher Benutzer und Passwort für die Sitzung ab (nicht gespeichert).
- **Sitzungsmenü** (Knopf *…* oder Rechtsklick auf den Tab): neu verbinden, Auflösung anpassen, Bild skalieren, Strg+Alt+Entf, Sitzung duplizieren, in mstsc öffnen, trennen, andere Tabs schließen. Stimmt die Größe nicht, hilft der Knopf *Auflösung anpassen* neben *Neu verbinden*.
- **Eintippen** (Tastatur-Symbol): sendet den Text der Zwischenablage als Tastatureingabe – praktisch für Windows-Anmeldemasken, in die man nicht einfügen kann. Im Passwort-Panel tippt der Tastatur-Knopf bzw. `Strg+Enter` das Passwort direkt ein.
- Wer lieber das normale Remotedesktop-Fenster nutzt: Haken *Im Launcher öffnen (Tabs)* bei den RDP-Optionen entfernen.

Verwendet das in Windows enthaltene Remotedesktop-Steuerelement (`mstscax.dll`); ist es nicht verfügbar, startet automatisch `mstsc`.

## Wartung

Der Knopf **Wartung** oben rechts (oder `Strg+M`) öffnet das Wartungstool in einem eigenen Fenster des Launchers.

- **Kunde ↔ Royal-Dokument:** Im Kunden-Dialog (Stift an der Kundenkarte) unter *Royal TS* das Dokument des Kunden wählen – angeboten werden Favoriten, die Dokumentliste des Royal Servers und geladene Dokumente. *Mehr → Royal-Dokumente automatisch zuordnen* erledigt das für alle Kunden mit eindeutig passendem Namen. Beim Start einer Wartung lädt der Launcher das verknüpfte Dokument automatisch und sucht nur darin.
- Für jedes Gerät der laufenden Wartung sucht der Launcher die passende Royal-Verbindung – nach Gerätename (so wie in Royal TS benannt), Hostname/IP sowie RDP-Host und Web-Link aus der Vorlage. Gesucht wird im Royal-Dokument, dessen Name zum Kunden passt; gibt es keins, in allen geladenen Dokumenten.
- Der Treffer erscheint als Chip am Gerät: **Klick** verbindet (RDP mit automatischer Anmeldung, Web mit Passwort in der Zwischenablage, SSH), **Rechtsklick** oder das Personen-Symbol daneben öffnet die Kontoauswahl: Hauptadmin, zugeordnetes Credential oder Suche in allen Credentials des Kunden. Mit dem Schalter *Konto wählen* in der Wartung wird bei jedem Verbinden gefragt. Bei mehreren Treffern öffnet der kleine Pfeil daneben die Auswahl.
- Ist das Kundendokument ein Favorit, aber noch nicht geladen, bietet die Wartung an, es zu laden.
- Kunden, Vorlagen und laufende Wartungen bleiben in `%LOCALAPPDATA%\RoyalLauncher\WebView2` gespeichert. Daten aus der bisherigen Browser-Version übernimmt man über *Mehr → Backup exportieren* im Browser und *Backup importieren* im Wartungsfenster.

Benötigt die Microsoft Edge WebView2 Runtime (bei Windows 11 und aktuellem Windows 10 vorhanden). Beim Start aus dem Quellcode einmal `build\Build-Exe.ps1 -WebView2Only` ausführen.

## Neue Version veröffentlichen

1. Änderungen in `src/RoyalLauncher.ps1` vornehmen.
2. **Doppelklick** auf `GitHub-Upload.command` (Mac) bzw. `GitHub-Upload.cmd` (Windows).
3. Kurz beschreiben, was geändert wurde, und bei der Frage nach der Version z. B. `1.7.1` eingeben.
4. GitHub baut die EXE automatisch (Reiter **Actions**, ca. 2–3 Minuten) und legt sie unter **Releases** ab.

Ohne Versionsnummer wird nur hochgeladen; die EXE gibt es dann als Build-Ergebnis im jeweiligen Actions-Lauf.

Beim allerersten Upload legt das Skript das private Repo `AleB-Roni/RoyalLauncher` an (mit GitHub-CLI `gh`) oder fragt nach der Repo-URL.

## Lokal bauen (Windows)

```powershell
powershell -ExecutionPolicy Bypass -File .\build\Build-Exe.ps1 -Version 1.7.0 -IncludeModules
```

oder Doppelklick auf `Build-Exe.cmd`. Ergebnis liegt in `dist\`.

## Sicherheit

| Was | Wie es geschützt ist |
|---|---|
| Dokumente vom Royal Server | werden nur im Arbeitsspeicher gehalten. Das Royal-Modul kann nur aus einer Datei lesen – diese liegt Millisekunden in einem **EFS-verschlüsselten** Arbeitsordner (`%LOCALAPPDATA%\RoyalLauncher\work`), ist als temporär markiert und wird danach **mit Nullen überschrieben und gelöscht**. Reste nach einem Absturz werden beim nächsten Start entfernt. |
| Zwischenspeicher der Favoriten | `%LOCALAPPDATA%\RoyalLauncher\cache`, **DPAPI-verschlüsselt** (nur dein Windows-Benutzer auf diesem PC) |
| Hauptadmin-Passwörter, Dokument-Passwörter | DPAPI-verschlüsselt in den Einstellungen |
| Royal-Server-Passwort | wird nie gespeichert |
| RDP-Anmeldung | nur ~45 s im Windows-Anmeldeinformationsspeicher, danach gelöscht |
| Protokoll `%TEMP%\RoyalLauncher.log` | enthält keine Passwörter und keine Dokumentinhalte |

Ob EFS verfügbar ist (Windows Pro/Enterprise, NTFS), steht beim Start im Protokoll: `Arbeitsordner verschlüsselt (EFS): ja`.

## Aufbau

```
src/RoyalLauncher.ps1          Programm (WPF / PowerShell 5.1)
src/wartung/Wartungstool.html  Wartungstool (läuft im Wartungsfenster oder eigenständig im Browser)
assets/RoyalLauncher.ico       Symbol
build/Build-Exe.ps1            baut die EXE (PS2EXE)
.github/workflows/build.yml    automatischer Build bei jedem Push / Release-Tag
GitHub-Upload.command / .cmd   Doppelklick-Upload nach GitHub
Start-RoyalLauncher.cmd        ohne EXE direkt aus dem Quellcode starten
```

## Voraussetzungen

- Windows 10/11 mit Windows PowerShell 5.1 (vorinstalliert)
- Royal-Module `RoyalServer.PowerShell` und `RoyalDocument.PowerShell` – im Release-ZIP enthalten
