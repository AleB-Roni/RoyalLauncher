# Änderungen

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
