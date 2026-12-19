# <img src="Logo.png" width="40" alt=""> PC-Aufräumer

Ein kleines Windows-Programm, das zeigt, was Platz belegt, und erst nach Bestätigung löscht.

- **Speicherplatz:** Ordnergrößen scannen und durchklicken, Kachelansicht, Dateitypen, CSV-Export
- **Datenmüll:** temporäre Dateien, Absturzberichte, Zwischenspeicher, Papierkorb
- **Große Dateien** und **Duplikate** finden und in den Papierkorb verschieben
- **Alte große Dateien:** nur die zeigen, die seit über einem Jahr unverändert sind
- **Leere Ordner** finden und entfernen
- **Programme** mit Größe anzeigen, deinstallieren und übrig gebliebene Ordner aufräumen
- **Papierkorb:** Gelöschtes an den alten Ort zurücklegen, einzeln endgültig löschen oder alles leeren
- **Verlauf:** was wurde wann frei, welche Ordner wachsen (bleibt auf dem PC)
- **Erinnerung**, wenn ein Laufwerk fast voll ist (abschaltbar, anfangs aus)
- **KI-Check:** Qwen3 4B schaut sich über [Ollama](https://ollama.com) direkt auf dem PC die größten Ordner und Dateien an und schlägt vor, was weg kann. Kostenlos, nichts geht ins Internet. Wahlweise mit eigenem API-Schlüssel über Claude, OpenAI, Gemini oder OpenRouter: Dann gehen nach Rückfrage Namen, Größen und Daten an den Anbieter, keine Inhalte. Löschen kann die KI nichts
- **Autostart:** Programme beim Windows-Start ein- und ausschalten
- **Offene Programme** auf Wunsch schließen, auch erzwungen, und das Löschen erneut versuchen
- **Selbst-Update:** sucht beim Start nach einer neuen Version und installiert sie auf Knopfdruck

## Installieren

[PC-Aufraeumer.exe](https://github.com/EnergyPlayYT/pc-aufraeumer/releases/latest/download/PC-Aufraeumer.exe) laden und starten. Benötigt Windows 10 oder 11 (64 Bit). Die Datei ist nicht signiert, Windows kann deshalb beim ersten Start warnen.

## Selbst bauen

`bauen.bat` ausführen. Es nutzt den in Windows enthaltenen C#-Compiler. `logo.ps1` zeichnet das Logo neu.

## Neue Version veröffentlichen

Versionsnummer in `Update.cs` (`Current`) erhöhen, Änderungen committen und pushen, dann `veroeffentlichen.ps1` ausführen.
