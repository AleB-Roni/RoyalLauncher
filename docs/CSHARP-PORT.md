# Umbau auf C# (.NET)

Ziel: RoyalLauncher als native .NET-Anwendung – deutlich schneller als PowerShell, weiterhin **portabel** (ZIP entpacken, starten, nichts installieren).

## Technik

| Thema | Lösung |
|---|---|
| Laufzeit | .NET Framework 4.8 (in Windows 10/11 enthalten) – keine Installation, kleine EXE |
| Oberfläche | WPF, Farben/Stile aus der PowerShell-Version (`Themes/Theme.xaml`) |
| Royal-Dokumente & Royal Server | vorerst über die offiziellen Royal-PowerShell-Module, aber **in-process** aus C# (eigener Runspace im Hintergrund). Index, Suche und Oberfläche laufen nativ. Später ggf. direkter Zugriff auf die Royal-.NET-Bibliotheken. |
| Einstellungen | dieselbe `%APPDATA%\RoyalLauncher\settings.json` – PowerShell- und .NET-Version können parallel genutzt werden |
| Sicherheit | wie bisher: EFS-Arbeitsordner, Überschreiben vor dem Löschen, Zwischenablage wird geleert, keine Passwörter im Protokoll |
| Build | GitHub Actions baut beide Versionen; Release-Tags hängen `RoyalLauncher-<Version>.zip` (.NET) und `RoyalLauncher-PowerShell-<Version>.zip` an |

Projekt: `csharp/RoyalLauncher/RoyalLauncher.csproj`

## Phasen

- [x] **Phase 1 – Grundgerüst:** Royal-Server-Anmeldung (inkl. MFA), Dokumentliste, Server-/lokale Dokumente öffnen, Index (Verbindungen, Credentials, Inline, Vererbung, "verwendet in"), Suche, Details, Benutzer/Passwort/Host kopieren, Links öffnen, Hell/Dunkel, Tastenkürzel
- [x] **Phase 2 – Verbinden:** RDP als Tabs (eingebettet) inkl. Seitenpanels, Sitzungsmenü, Eintippen, Strg+Alt+Entf, Auflösung anpassen; mstsc als Rückfall; SSH/Web; Hauptadmin (gleiche Speicherung wie die PowerShell-Version) & Kontoauswahl
- [x] **Phase 3 – Komfort:** Kundenliste (Favoriten) mit verschlüsseltem Zwischenspeicher (gleiche Dateien wie die PowerShell-Version), alle Kunden durchsuchen, Kachelansicht mit Ordnernavigation, Symbole (automatisch + wählbar), Favoriten-Verbindungen (★), Einstellungsdialog, Zoom
- [x] **Phase 3b – Eigene Gruppen:** Verbindungen per Drag & Drop in eigene Gruppen sortieren (settings.Layouts), Royal-Ordner als Gruppen übernehmen; frei belegbare Tastenkürzel
- [x] **Phase 4 – Wartung:** Wartungsfenster (WebView2) mit Geräte-Zuordnung – gleicher Profilordner wie die PowerShell-Version
- [x] **Phase 5 – Umstieg (3.0):** .NET-Version ist das Standard-Release (`RoyalLauncher-<Version>.zip`), PowerShell-Version liegt als `RoyalLauncher-PowerShell-<Version>.zip` bei
