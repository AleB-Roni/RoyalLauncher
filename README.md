# RoyalLauncher

Schneller Zugriff auf Verbindungen und Credentials aus **Royal TS / Royal Server** – mit Suche über alle Kunden, Kachelansicht, Favoriten und direktem Start von RDP-, SSH- und Web-Verbindungen.

> ⚠️ Das Tool verarbeitet Zugangsdaten. Repository bitte **privat** halten.

## Download

Fertige Versionen liegen unter **Releases**. Ab 3.0 ist RoyalLauncher eine native .NET-Anwendung – deutlich schneller als die bisherige PowerShell-Version und weiterhin **portabel** (nichts installieren, keine Admin-Rechte).

| Datei | Zweck |
|---|---|
| `RoyalLauncher-<Version>.zip` | **das Programm** (.NET) – empfohlen |
| `RoyalLauncher-PowerShell-<Version>.zip` | bisherige PowerShell-Version als Rückfall |

Inhalt des ZIPs:

| Inhalt | Zweck |
|---|---|
| `RoyalLauncher.exe`, `*.dll`, `RoyalLauncher.exe.config` | das Programm (braucht nur das in Windows 10/11 enthaltene .NET Framework 4.8) |
| `Modules\` | Royal-PowerShell-Module zum Lesen der Royal-Dokumente und für den Royal Server |
| `wartung\`, `runtimes\` | Wartungstool und eingebetteter Edge (WebView2) für das Wartungsfenster |
| `README.md` | diese Anleitung |

ZIP entpacken (z. B. nach `Dokumente\RoyalLauncher`) und `RoyalLauncher.exe` starten. Alle Dateien müssen zusammen bleiben.

Falls Windows die EXE blockiert: vor dem Entpacken Rechtsklick auf das ZIP → *Eigenschaften* → *Zulassen*. Da die EXE nicht signiert ist, kann SmartScreen beim ersten Start warnen → *Weitere Informationen* → *Trotzdem ausführen*.

**Umstieg von der PowerShell-Version:** nichts zu tun – beide Versionen nutzen dieselben Einstellungen (`%APPDATA%\RoyalLauncher\settings.json`), Kunden/Favoriten samt Zwischenspeicher, Hauptadmins, eigene Gruppen, Symbole, Tastenkürzel und die Daten des Wartungstools. Man kann beide parallel verwenden.

## Updates

RoyalLauncher sucht beim Start nach einer neuen Version. Gibt es eine, erscheint oben der Knopf **Update** – ein Klick lädt sie, ersetzt die Dateien im Programmordner und startet neu (laufende Sitzungen werden dabei getrennt). Manuell: *Einstellungen → Updates → Jetzt nach Updates suchen*.

Da das Repository privat ist, braucht RoyalLauncher dafür einmalig ein GitHub-Token mit **nur Lesezugriff**:
GitHub → *Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token* → *Repository access: Only select repositories* → `RoyalLauncher` → *Permissions: Contents = Read-only*. Das Token in den Einstellungen unter *Updates* eintragen – es wird DPAPI-verschlüsselt gespeichert.

Der Programmordner muss beschreibbar sein (z. B. `Dokumente\RoyalLauncher`, nicht `C:\Programme`).

## Kunden, Suche, Gruppen

- **Kundenliste links:** gemerkte Kunden (☆ merkt das aktuelle Dokument), Klick wechselt sofort, `Strg+1 … 9`. Kunden öffnen sich auch nach einem Neustart ohne Royal Server (verschlüsselter Zwischenspeicher). Rechtsklick: sortieren, neu laden, entfernen.
- **Alle Kunden durchsuchen:** Schalter neben der Suche, sobald mehrere Dokumente offen sind.
- **Symbole und Favoriten:** Symbole werden automatisch gewählt oder per `Strg+I` festgelegt; `Strg+D` markiert Verbindungen mit ★ (stehen oben, Filter „Nur ★“).
- **Kacheln** (`Strg+L`) mit Ordnernavigation, **eigene Gruppen** (`Strg+G`) per Drag & Drop – oder die Royal-Ordner einmalig als Gruppen übernehmen.
- **TOTP (2FA):** Credentials mit hinterlegtem TOTP zeigen den aktuellen Code mit Restzeit – `Strg+Umschalt+P` kopiert ihn.
- **Mehrere Konten pro Verbindung:** Knopf neben „Anmelden als“ → *Konto hinzufügen* oder *Credential aus dem Dokument übernehmen*; im Dropdown wechseln, die Wahl wird pro Verbindung gemerkt. In einer laufenden Sitzung: Sitzungsmenü → *Konto wechseln*.
- **Einstellungen** (Zahnrad, `Strg+,`) inkl. frei belegbarer Tastenkürzel; Zoom mit `Strg+Mausrad`.

## Sitzungen im Launcher

RDP-Verbindungen öffnen als **Tabs im RoyalLauncher** – ähnlich wie in Royal TS oder Remote Desktop Manager. Mehrere Sitzungen laufen parallel (*+* in der Tab-Leiste öffnet weitere), der Tab **Start** führt jederzeit zurück zur gewohnten Startseite zum Suchen und Kopieren.

- **Links – Verbindungen:** Knopf *Verbindungen* oder Maus an den linken Rand. Zeigt die Ordnerstruktur des Royal-Dokuments der Sitzung (der Ordner der aktuellen Verbindung ist aufgeklappt), mit Suche und Auswahl anderer geladener Dokumente. Klick verbindet (als neuer Tab), Rechtsklick: Konto wählen, Host/Benutzer/Passwort kopieren.
- **Rechts – Passwörter:** Knopf *Passwörter* oder Maus an den rechten Rand. Suche im Kundenordner, im ganzen Dokument oder in allen Kunden. Klick/Enter kopiert das Passwort (wird nach der eingestellten Zeit geleert), Rechtsklick/Umschalt+Enter den Benutzer. Die Zwischenablage wird in die Sitzung übertragen.
- Beide Panels legen sich über die Sitzung und verschwinden nach der Auswahl, mit Esc oder beim Klick in die Sitzung.
- Leiste oben: Neu verbinden, Vollbild (zurück über die Verbindungsleiste oder `Strg+Alt+Pause`), Trennen. Tab schließen auch per Mittelklick.
- Ohne gespeichertes Passwort fragt der Launcher Benutzer und Passwort für die Sitzung ab (nicht gespeichert).
- **Sitzungsmenü** (Knopf *…* oder Rechtsklick auf den Tab): neu verbinden, Auflösung anpassen, Bild skalieren, Strg+Alt+Entf, Sitzung duplizieren, in mstsc öffnen, trennen, andere Tabs schließen. Stimmt die Größe nicht, hilft der Knopf *Auflösung anpassen* neben *Neu verbinden*.
- **Eintippen** (Tastatur-Symbol): sendet den Text der Zwischenablage als Tastatureingabe – praktisch für Windows-Anmeldemasken, in die man nicht einfügen kann. Im Passwort-Panel tippt der Tastatur-Knopf bzw. `Strg+Enter` das Passwort direkt ein.
- **SSH als Tab:** eingebautes Terminal (256 Farben, 10 000 Zeilen Verlauf). Anmeldung mit dem Konto der Verbindung, per Keyboard-Interactive (Rückfragen wie 2FA erscheinen als Dialog) oder mit eigenen Schlüsseln aus `%USERPROFILE%\.ssh` (ohne Passphrase). Den Host-Schlüssel bestätigt man beim ersten Verbinden; ändert er sich später, warnt der Launcher. Markieren + Rechtsklick kopiert, Rechtsklick ohne Markierung fügt ein (auch `Strg+Umschalt+C/V`). *Passwort senden* schreibt das Passwort direkt in die Verbindung.
- **Webseiten als Tab:** eingebetteter Edge. HTTP-Anmeldungen (Switches, Drucker) werden einmal automatisch mit dem Konto beantwortet, Anmeldeformulare auf dem Host der Verbindung ausgefüllt (nicht abgeschickt). Bei selbst signierten Zertifikaten fragt der Launcher einmal pro Host und Zertifikat.
- Wer lieber die externen Programme nutzt: in den Einstellungen unter *Verbinden* die Haken für RDP, SSH oder Web im Launcher entfernen.

Verwendet das in Windows enthaltene Remotedesktop-Steuerelement (`mstscax.dll`); ist es nicht verfügbar, startet automatisch `mstsc`.

## Wartung

Der Knopf **Wartung** oben rechts (oder `Strg+M`) öffnet das Wartungstool in einem eigenen Fenster des Launchers.

- **Kunde ↔ Royal-Dokument:** Im Kunden-Dialog (Stift an der Kundenkarte) unter *Royal TS* das Dokument des Kunden wählen – angeboten werden Favoriten, die Dokumentliste des Royal Servers und geladene Dokumente. *Mehr → Royal-Dokumente automatisch zuordnen* erledigt das für alle Kunden mit eindeutig passendem Namen. Beim Start einer Wartung lädt der Launcher das verknüpfte Dokument automatisch und sucht nur darin.
- Für jedes Gerät der laufenden Wartung sucht der Launcher die passende Royal-Verbindung – nach Gerätename (so wie in Royal TS benannt), Hostname/IP sowie RDP-Host und Web-Link aus der Vorlage. Gesucht wird im Royal-Dokument, dessen Name zum Kunden passt; gibt es keins, in allen geladenen Dokumenten.
- Der Treffer erscheint als Chip am Gerät: **Klick** verbindet (RDP mit automatischer Anmeldung, Web mit Passwort in der Zwischenablage, SSH), **Rechtsklick** oder das Personen-Symbol daneben öffnet die Kontoauswahl: Hauptadmin, zugeordnetes Credential oder Suche in allen Credentials des Kunden. Mit dem Schalter *Konto wählen* in der Wartung wird bei jedem Verbinden gefragt. Bei mehreren Treffern öffnet der kleine Pfeil daneben die Auswahl.
- **Selbst zuweisen:** Findet der Launcher nichts Passendes (oder das Falsche), öffnet *Zuweisen* bzw. der Stift am Gerät die Auswahl: Royal-Verbindung suchen oder eigene IP/Host (RDP, SSH) bzw. Webadresse eintragen. Gespeichert wird beim Kunden pro Gerätename – beim nächsten Mal ist die Zuweisung wieder da.
- Ist das Kundendokument ein Favorit, aber noch nicht geladen, bietet die Wartung an, es zu laden.
- **Wartungs-Panel in der Sitzung:** Öffnet man eine Verbindung aus der Wartung, zeigt der Launcher die Prüfpunkte dieses Geräts rechts neben der Sitzung (Knopf *Wartung* blendet das Panel ein und aus). Eingaben dort landen sofort im Wartungsfenster und umgekehrt. *Fertig & weiter* markiert das Gerät als fertig und öffnet die Verbindung des nächsten offenen Geräts (Royal-Verbindung, RDP-Host oder Web-Link), *Überspringen* öffnet es ohne Markierung. Auf Wunsch wird der bisherige Tab dabei geschlossen. Web-Links der Geräte öffnen sich als Tab.
- Kunden, Vorlagen und laufende Wartungen bleiben in `%LOCALAPPDATA%\RoyalLauncher\WebView2` gespeichert. Daten aus der bisherigen Browser-Version übernimmt man über *Mehr → Backup exportieren* im Browser und *Backup importieren* im Wartungsfenster.

Benötigt die Microsoft Edge WebView2 Runtime (bei Windows 11 und aktuellem Windows 10 vorhanden). Für die PowerShell-Version aus dem Quellcode einmal `build\Build-Exe.ps1 -WebView2Only` ausführen.

## Neue Version veröffentlichen

1. Änderungen vornehmen (`csharp/RoyalLauncher/` – die .NET-Version; `src/` – PowerShell-Version und Wartungstool).
2. **Doppelklick** auf `GitHub-Upload.command` (Mac) bzw. `GitHub-Upload.cmd` (Windows), kurz beschreiben, was geändert wurde.
3. Auf GitHub unter **Releases → Draft a new release** einen Tag wie `v3.0.1` anlegen und veröffentlichen – oder unter **Actions → EXE bauen → Run workflow** Version eintragen und *Release veröffentlichen* anhaken (legt Tag und Release selbst an).
4. GitHub baut beide Versionen (Reiter **Actions**, ca. 3 Minuten) und hängt die ZIPs an das Release.

## Lokal bauen (Windows)

.NET-Version (benötigt das .NET SDK):

```powershell
dotnet build .\csharp\RoyalLauncher\RoyalLauncher.csproj -c Release -o dist-net
```

Danach die Royal-Module nach `dist-net\Modules` legen (`Save-Module RoyalServer.PowerShell, RoyalDocument.PowerShell -Path dist-net\Modules`).

PowerShell-Version: `powershell -ExecutionPolicy Bypass -File .\build\Build-Exe.ps1 -Version 3.0.0 -IncludeModules` oder Doppelklick auf `Build-Exe.cmd` (Ergebnis in `dist\`).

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
csharp/RoyalLauncher/          Programm (.NET Framework 4.8, WPF) – Standard ab 3.0
  Core/                        Einstellungen, Verschlüsselung, Zwischenablage, Symbole, Tastenkürzel
  Royal/                       Royal-Module (Runspace), Index, Konten, eigene Gruppen
  Sessions/                    eingebettetes RDP, Seitenpanels
  Launch/                      mstsc, SSH, Browser
  Dialogs/, Wartung/           Dialoge, Wartungsfenster (WebView2)
src/RoyalLauncher.ps1          PowerShell-Version (Rückfall)
src/wartung/Wartungstool.html  Wartungstool (läuft im Wartungsfenster oder eigenständig im Browser)
assets/RoyalLauncher.ico       Symbol
build/Build-Exe.ps1            baut die PowerShell-EXE (PS2EXE)
docs/CSHARP-PORT.md            Plan und Stand des Umbaus auf .NET
.github/workflows/build.yml    automatischer Build bei jedem Push / Release-Tag
GitHub-Upload.command / .cmd   Doppelklick-Upload nach GitHub
Start-RoyalLauncher.cmd        PowerShell-Version direkt aus dem Quellcode starten
```

## Voraussetzungen

- Windows 10/11 (.NET Framework 4.8 und Windows PowerShell 5.1 sind vorinstalliert)
- für Wartungsfenster, SSH- und Web-Tabs: Microsoft Edge WebView2 Runtime (bei Windows 11 und aktuellem Windows 10 vorhanden)
- Royal-Module `RoyalServer.PowerShell` und `RoyalDocument.PowerShell` – im Release-ZIP enthalten
