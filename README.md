# Lumen Arch

Android-App zum Öffnen und Messen von Plänen: **DWG**, **DXF** und **PDF**. Schwester von Lumen Launcher, Lumen TV, Lumen Drive und Lumen Keys.

## Was sie kann

- **DWG und DXF lesen**, von R10/R12 bis AutoCAD 2018 und neuer, samt Blöcken, Bemassungen, Schraffuren, Texten, Tabellen, Führungslinien und Layouts mit Ansichtsfenstern
- **PDF in DXF umwandeln** und sofort öffnen: Linien, Kreise und Bögen werden zu echten CAD-Objekten, Texte bleiben Texte (sagt das PDF bei einem Buchstaben nicht, welches Zeichen er ist, kommt das Wort als Umriss), CAD-Ebenen im PDF werden übernommen. Der Massstab wird im Plan gesucht („M 1:50“) und vorgeschlagen.
- **Messen**: Distanz, Kette, Fläche mit Umfang, Winkel; Objekt antippen zeigt Länge, Radius, Fläche und Ebene
- **Punktfang** auf Ecken, Mitten, Zentren, Quadranten und Schnittpunkte, mit Lupe über dem Finger; auf Wunsch nur waagrecht/senkrecht
- **Kalibrieren** an einer bekannten Strecke, falls der Massstab nicht stimmt
- Ebenen ein- und ausblenden, heller oder dunkler Hintergrund, Messungen bleiben beim Plan gespeichert und lassen sich als Text teilen
- Als DXF speichern. Wände, Türen und Fenster aus AutoCAD Architecture werden dabei zu einfachen Linien und Texten.

## Grenzen

- Gescannte PDFs enthalten keine Linien. Sie werden als Bild hinterlegt: messen geht, Punkte fangen nicht.
- 3D-Körper (ACIS), eingebettete Bilder und externe Referenzen zeichnet die App nicht. Was fehlt, steht unter „Über diese Datei“.
- Schriften werden durch Roboto Flex ersetzt.
- Fehlt in der Datei die Einheit, wird sie aus der Plangrösse geschätzt und orange angezeigt.

## Privatsphäre

Keine Internet-Berechtigung und auch sonst keine einzige, die Android abfragt. Bei jedem Push wird geprüft, dass das so bleibt. Geöffnete Pläne liegen als Kopie im privaten Speicher der App; es bleiben die letzten 30.

## Technik

- C# mit .NET für Android, ab Android 8
- `src/Core`: Lesen, Umwandeln, Zeichnen, Fang und Messen, ohne Android und einzeln testbar
- `src/App`: Oberfläche
- `third_party/ACadSharp`: [ACadSharp](https://github.com/DomCR/ACadSharp) (MIT) als Submodul, mit zwei Korrekturen in `src/ACadSharp.Build/Korrektur`; PDF über [PdfPig](https://github.com/UglyToad/PdfPig) (Apache 2.0)
- `tests/Check`: Selbsttest und Werkzeug, das Zeichnungen als SVG ausgibt
- `tests/emulator`: bedient die App auf einem Emulator, Bilder im Zweig `pruefbilder`

```
git clone --recursive https://github.com/Brgic/Lumen_Arch
dotnet run --project tests/Check -c Release -- third_party/ACadSharp/samples
dotnet build src/App -c Release      # braucht: dotnet workload install android
```

Schrift: Roboto Flex (SIL Open Font License, siehe `src/App/Assets`).
