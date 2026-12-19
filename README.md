# PC-Aufräumer

Ein kleines Windows-Programm, das zeigt, was Platz belegt, und erst nach Bestätigung löscht.

- **Speicherplatz:** Ordnergrößen scannen und durchklicken, Kachelansicht, Dateitypen, CSV-Export
- **Datenmüll:** temporäre Dateien, Absturzberichte, Zwischenspeicher, Papierkorb
- **Große Dateien** und **Duplikate** finden und in den Papierkorb verschieben
- **Autostart:** Programme beim Windows-Start ein- und ausschalten
- **Selbst-Update:** sucht beim Start nach einer neuen Version und installiert sie auf Knopfdruck

## Installieren

[PC-Aufraeumer.exe](https://github.com/EnergyPlayYT/pc-aufraeumer/releases/latest/download/PC-Aufraeumer.exe) laden und starten. Benötigt Windows 10 oder 11 (64 Bit). Die Datei ist nicht signiert, Windows kann deshalb beim ersten Start warnen.

## Selbst bauen

`bauen.bat` ausführen. Es nutzt den in Windows enthaltenen C#-Compiler.

## Neue Version veröffentlichen

Versionsnummer in `Update.cs` (`Current`) erhöhen, Änderungen committen und pushen, dann `veroeffentlichen.ps1` ausführen.
