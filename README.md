<p align="center"><img src="docs/bilder/banner.png" alt="Lumen Arch: Pläne öffnen und messen, DWG, DXF und PDF"></p>

<p align="center">
  <a href="https://github.com/Brgic/Lumen_Arch/releases/latest"><img alt="Neuste Version" src="https://img.shields.io/github/v/release/Brgic/Lumen_Arch?label=Version&color=4CC3E0"></a>
  <a href="https://github.com/Brgic/Lumen_Arch/actions/workflows/check.yml"><img alt="Prüfung" src="https://github.com/Brgic/Lumen_Arch/actions/workflows/check.yml/badge.svg?branch=main"></a>
  <img alt="Ab Android 8" src="https://img.shields.io/badge/Android-ab%208-4CC3E0">
  <img alt="Keine Internet-Berechtigung" src="https://img.shields.io/badge/Internet-keine%20Berechtigung-4CC3E0">
</p>

Lumen Arch öffnet Baupläne auf dem Handy und misst darin: ohne Konto, ohne Cloud, ohne Internet. Ein PDF wird in eine echte DXF-Zeichnung umgewandelt und gleich geöffnet.

<p align="center"><b><a href="https://github.com/Brgic/Lumen_Arch/releases/latest/download/LumenArch.apk">APK herunterladen</a></b></p>

## Messen

| Distanz | Fläche | Lupe und Punktfang | Objekt antippen |
|:---:|:---:|:---:|:---:|
| <img src="docs/bilder/distanz.png" width="200" alt="Raumbreite 4.700 m gemessen"> | <img src="docs/bilder/flaeche.png" width="200" alt="Raumfläche 30.08 m² mit Umfang"> | <img src="docs/bilder/lupe.png" width="200" alt="Lupe zeigt den gefangenen Endpunkt"> | <img src="docs/bilder/objekt.png" width="200" alt="Kreis mit Radius, Umfang und Fläche"> |

- **Distanz, Kette, Fläche** mit Umfang und **Winkel**
- **Punktfang** auf Ecken, Mitten, Zentren, Quadranten und Schnittpunkte. Finger auflegen, mit der Lupe zielen, loslassen. Auf Wunsch nur waagrecht oder senkrecht.
- **Objekt antippen** zeigt Länge, Radius, Fläche und Ebene
- **Kalibrieren** an einer bekannten Strecke, falls der Massstab nicht stimmt
- Messungen bleiben beim Plan gespeichert und lassen sich als Text teilen

## Pläne öffnen

| PDF umwandeln | Ebenen | Heller Hintergrund | Zuletzt geöffnet |
|:---:|:---:|:---:|:---:|
| <img src="docs/bilder/pdf.png" width="200" alt="PDF in DXF umwandeln, Massstab 1:50 erkannt"> | <img src="docs/bilder/ebenen.png" width="200" alt="Ebenen ein- und ausblenden"> | <img src="docs/bilder/hell.png" width="200" alt="Plan auf hellem Hintergrund"> | <img src="docs/bilder/start.png" width="200" alt="Startseite mit zuletzt geöffneten Plänen"> |

- **DWG und DXF** von R10 bis AutoCAD 2018 und neuer: Blöcke, Bemassungen, Schraffuren, Texte, Tabellen, Führungslinien und Layouts mit Ansichtsfenstern
- **PDF in DXF:** Kreise und Bögen werden zu echten CAD-Objekten, Texte bleiben Texte, CAD-Ebenen werden übernommen. Steht im Plan „M 1:50“, schlägt die App diesen Massstab vor.
- **Als DXF speichern**, auch aus DWG und PDF

## Installieren

1. [LumenArch.apk](https://github.com/Brgic/Lumen_Arch/releases/latest/download/LumenArch.apk) auf dem Handy herunterladen und öffnen.
2. Fragt Android nach, dem Browser oder Dateimanager das Installieren erlauben.
3. In der App auf **Plan öffnen** tippen, oder mit dem **Beispielplan** ausprobieren.

Neue Versionen lassen sich einfach darüber installieren, Pläne und Messungen bleiben erhalten. Voraussetzung: Android 8 oder neuer, 64-Bit-Prozessor (arm64).

## Privatsphäre

Die App verlangt keine Berechtigung, die Android abfragt, und hat keinen Internetzugriff. Das wird bei jedem Push automatisch geprüft. Geöffnete Pläne liegen als Kopie im privaten Speicher der App; es bleiben die letzten 30.

## Grenzen

- **Gescannte PDFs** enthalten keine Linien. Sie werden als Bild hinterlegt: Messen geht, Punkte fangen nicht.
- **3D-Körper**, eingebettete Bilder und externe Referenzen zeichnet die App nicht. Was fehlt, steht unter „Über diese Datei“.
- **Fehlt die Einheit** in der Datei, wird sie aus der Plangrösse geschätzt und orange angezeigt. Dann zuerst ein bekanntes Mass prüfen.
- **Schriften** werden durch Roboto Flex ersetzt.
- **PDF-Buchstaben ohne Zeichenangabe:** Das betroffene Wort kommt als Umriss statt als Text.
- **Wände, Türen und Fenster aus AutoCAD Architecture** werden beim Speichern als DXF zu einfachen Linien und Texten.

<details>
<summary><b>Für Entwickler</b></summary>

C# mit .NET für Android. Der Rechenkern kommt ohne Android aus und ist einzeln testbar.

| Ordner | Inhalt |
|---|---|
| `src/Core` | Lesen, Umwandeln, Zeichnen, Fang und Messen |
| `src/App` | Oberfläche |
| `src/ACadSharp.Build` | baut ACadSharp, mit zwei [Korrekturen](src/ACadSharp.Build/Korrektur) |
| `third_party/ACadSharp` | ACadSharp als Submodul |
| `tests/Check` | Selbsttest und Werkzeug, das Zeichnungen als SVG ausgibt |
| `tests/emulator` | bedient die App auf einem Emulator, Bilder im Zweig [`pruefbilder`](https://github.com/Brgic/Lumen_Arch/tree/pruefbilder) |

```sh
git clone --recursive https://github.com/Brgic/Lumen_Arch
cd Lumen_Arch
dotnet run --project tests/Check -c Release -- third_party/ACadSharp/samples
dotnet workload install android
dotnet build src/App -c Release
```

Ein Release entsteht unter Actions mit „APK bauen“.

</details>

## Lizenz

[MIT](LICENSE): Der Code darf frei verwendet, geändert und weitergegeben werden, auch kommerziell. Der Lizenztext mit dem Copyright-Hinweis muss dabei bleiben. Es gibt keine Gewährleistung.

Die verwendeten Teile behalten ihre eigenen Lizenzen:

[ACadSharp](https://github.com/DomCR/ACadSharp) (MIT) · [PdfPig](https://github.com/UglyToad/PdfPig) (Apache 2.0) · Roboto Flex ([SIL Open Font License](src/App/Assets/RobotoFlex-OFL.txt))

Für Windows gibt es [Lumen Arch für Windows](https://github.com/Brgic/Lumen_Arch_Windows).
