# Korrekturen an ACadSharp

Diese zwei Dateien ersetzen beim Bauen die gleichnamigen aus `third_party/ACadSharp`; das Submodul selbst bleibt unverändert.
Lizenz wie das Original (MIT, © DomCR).

- `DxfStreamWriterBase.cs`, `WriteCmColor`: „wie Ebene“ wurde als C1 (wie Block) geschrieben. Richtig, wie AutoCAD: C0 = wie Ebene, C1 = wie Block, C3 = Farbnummer.
- `DxfPropertyBase.cs`: Beim Lesen wurden diese Kennungen als RGB-Wert verstanden, Texte von Multi-Führungslinien waren deshalb schwarz. Zusätzlich werden die Farben der Codes 91 bis 94 gelesen.

Ändert ein Update von ACadSharp eine der Originaldateien, bricht der Bau auf GitHub ab. Dann die Korrektur in die neue Fassung übernehmen (oder streichen, falls sie dort behoben ist) und die Prüfsumme in `ACadSharp.Build.csproj` anpassen.
