"""Bedient die App auf einem Emulator und macht von jedem Schritt ein Bild."""
import os, re, subprocess, sys, time

apk, pdf, dwg, scan, r14, aec, letters, out = sys.argv[1:9]
os.makedirs(out, exist_ok=True)
PKG = "ch.lumen.arch"
step = 0


def adb(*a, check=True):
    r = subprocess.run(["adb", *a], capture_output=True, timeout=180)
    if check and r.returncode:
        raise RuntimeError(f"adb {a}: {r.stdout.decode(errors='replace')} {r.stderr.decode(errors='replace')}")
    return r.stdout


def shot(name):
    global step
    step += 1
    open(f"{out}/{step:02d}-{name}.png", "wb").write(adb("exec-out", "screencap", "-p"))


def nodes():
    for _ in range(5):
        adb("shell", "uiautomator", "dump", "/sdcard/ui.xml", check=False)
        x = adb("shell", "cat", "/sdcard/ui.xml", check=False).decode(errors="replace")
        if "<node" in x:
            return re.findall(r"<node [^>]*>", x)
        time.sleep(1)
    return []


def find(what, wait=30):
    """Sucht nach Text oder Beschreibung; Ergebnis ist die Mitte des Elements."""
    end = time.time() + wait
    while True:
        for n in nodes():
            t = re.search(r' text="([^"]*)"', n).group(1)
            d = re.search(r'content-desc="([^"]*)"', n).group(1)
            if re.search(what, t) or re.search(what, d):
                a = list(map(int, re.search(r'bounds="\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]"', n).groups()))
                return (a[0] + a[2]) // 2, (a[1] + a[3]) // 2, t
        if time.time() > end:
            shot("nicht-gefunden")
            raise RuntimeError("nicht gefunden: " + what)
        time.sleep(1)


def tap(x, y):
    adb("shell", "input", "tap", str(int(x)), str(int(y)))
    time.sleep(0.8)


def press(what, wait=30):
    x, y, _ = find(what, wait)
    tap(x, y)


def back():
    adb("shell", "input", "keyevent", "4")
    time.sleep(1)


def alive():
    if not adb("shell", "pidof", PKG, check=False).strip():
        raise RuntimeError("App ist abgestürzt")


def pick(name):
    press("Plan öffnen")
    time.sleep(3)
    shot("dateiauswahl")
    for _ in range(2):
        try:
            press("^" + re.escape(name) + "$", 6)
            return
        except RuntimeError:
            press("Show roots|Zeige Stammverzeichnisse")
            press("^Downloads?$")
            time.sleep(2)
    raise RuntimeError("Datei nicht gefunden")


def main():
    # Fehlerfenster fremder Apps (z. B. Startbildschirm des Emulators) würden die Bedienung verdecken
    adb("shell", "settings", "put", "global", "hide_error_dialogs", "1")
    adb("shell", "am", "broadcast", "-a", "android.intent.action.CLOSE_SYSTEM_DIALOGS", check=False)
    adb("install", "-r", apk)
    adb("push", pdf, "/sdcard/Download/testplan.pdf")
    adb("push", dwg, "/sdcard/Download/beispiel.dwg")
    adb("push", scan, "/sdcard/Download/scan.pdf")
    adb("push", r14, "/sdcard/Download/plan-r14.dwg")
    adb("push", aec, "/sdcard/Download/architektur.dwg")
    adb("push", letters, "/sdcard/Download/buchstaben.pdf")
    size = adb("shell", "wm", "size").decode()
    w, h = map(int, re.findall(r"(\d+)x(\d+)", size)[-1])
    adb("shell", "am", "start", "-W", "-n", PKG + "/.HomeActivity")
    find("Lumen Arch"); shot("start")

    press("Beispielplan"); find("Distanz"); time.sleep(3); shot("beispielplan")

    # Raumbreite messen: zwei Ecken grob antippen, der Fang muss die genauen Punkte finden
    press("^Distanz$")
    # Lage der Plangrenzen wie in PlanView.FitAll: Breite bestimmt den Massstab
    d = float(re.findall(r"(\d+)", adb("shell", "wm", "density").decode())[-1]) / 160
    k = (w - 2 * 18 * d) / 11286.0
    cx = -1186 + 11286 / 2
    corner = nodes_plan(k, cx, w)
    x0, y0 = corner(300, 300); x1, y1 = corner(5000, 300)
    tap(x0 + 14, y0 - 12); shot("ein-punkt"); tap(x1 - 12, y1 - 14); time.sleep(1); shot("distanz")
    text = find(r"^4\.700 m$", 10)[2]
    print("Distanz:", text)

    # Zwei Finger: vergrössern, dann mit einem Finger schieben, dann wieder alles zeigen
    bild = bar(); u = pinch(); shot("gezoomt")
    if bar() == bild: raise RuntimeError("Zwei-Finger-Zoom ohne Wirkung")
    u.stop_uiautomator()
    press("^Ansicht$"); adb("shell", "input", "swipe", str(w // 2), str(h // 2), str(w // 4), str(h // 3), "300"); time.sleep(1); shot("verschoben")
    press("Ganzen Plan zeigen"); time.sleep(1)

    press("^Fläche$")
    for p in ((300, 300), (5000, 300), (5000, 6700), (300, 6700)):
        a = corner(*p); tap(a[0] + (4 if p[0] < 1000 else -4), a[1] + (-4 if p[1] < 1000 else 4))
    shot("flaeche"); press("^Fertig$"); print("Fläche:", find(r"^30\.08", 10)[2])

    press("^Winkel$")
    for p in ((300, 6700), (300, 300), (5000, 300)):
        a = corner(*p); tap(a[0] + 4, a[1] - 4 if p[1] < 1000 else a[1] + 4)
    print("Winkel:", find(r"^90\.0", 10)[2]); shot("winkel")

    # Lupe: Finger liegen lassen
    press("^Distanz$")
    a = corner(5000, 2600)
    p = subprocess.Popen(["adb", "shell", "input", "swipe", str(int(a[0] - 40)), str(int(a[1] + 60)), str(int(a[0] - 8)), str(int(a[1] + 6)), "6000"])
    time.sleep(4.5); shot("lupe"); p.wait(); press("Letzten Punkt")

    press("^Objekt$"); a = corner(2600, 2600); tap(*a); shot("objekt"); find("Kreis", 5); find("Radius 600", 5)
    press("^Ebenen$"); time.sleep(1); shot("ebenen"); back()
    press("^Menü$"); time.sleep(1); shot("menue"); press("Heller Hintergrund"); back(); time.sleep(2); shot("hell")
    press("^Menü$"); press("Messungen"); time.sleep(1); shot("messungen"); back()
    press("^Menü$"); press("Einheit und Massstab"); time.sleep(1); shot("einheit"); press("Bekannte Strecke")
    a, b = corner(300, 300), corner(5000, 300); tap(a[0] + 8, a[1] - 8); tap(b[0] - 8, b[1] - 8)
    find("Wie lang"); adb("shell", "input", "text", "9.4"); time.sleep(1); shot("kalibrieren"); press("Übernehmen"); find("kalibriert"); shot("kalibriert")
    back(); alive()

    # PDF → DXF
    pick("testplan.pdf"); find("PDF in DXF umwandeln", 60); time.sleep(1); shot("pdf-optionen")
    find("Im Plan steht 1:50"); press("Umwandeln und öffnen"); find("Distanz", 90); time.sleep(3); shot("pdf-als-dxf")
    press("^Ebenen$"); find("A-WAND"); shot("pdf-ebenen"); back(); back()

    # PDF, in dem bei manchen Buchstaben die Zeichenangabe fehlt: 22 Umrisse, 2 Texte, 1 Linie
    pick("buchstaben.pdf"); find("Im Plan steht 1:100", 60); press("Umwandeln und öffnen"); find("Distanz", 90); time.sleep(3); shot("buchstaben")
    press("^Menü$"); press("Über diese Datei"); find("^25$", 5); back(); back()

    # Gescanntes PDF ohne Linien: wird als Bild hinterlegt
    pick("scan.pdf"); find("ist ein Scan", 60); time.sleep(1); shot("scan-optionen"); press("Umwandeln und öffnen"); find("Distanz", 90); time.sleep(3); shot("scan"); back()

    # Echte DWG-Datei
    pick("beispiel.dwg"); find("Distanz", 90); time.sleep(4); shot("dwg")
    press("Modell"); time.sleep(1); shot("layouts"); back()
    press("^Menü$"); press("Über diese Datei"); time.sleep(1); shot("dateiinfo"); back(); back()

    # R14: Planblatt mit Ansichtsfenster
    pick("plan-r14.dwg"); find("Distanz", 90); time.sleep(3); press("Modell"); press("^Layout1$"); find("^Layout1 · ", 30); time.sleep(3); shot("r14-layout")
    press("^Menü$"); press("Über diese Datei"); find("^16$", 5); back(); back()

    # Wände, Türen und Fenster aus AutoCAD Architecture: als DXF speichern und die gespeicherte Datei wieder öffnen
    pick("architektur.dwg"); find("Distanz", 90); time.sleep(3); shot("architektur-dwg")
    press("^Menü$"); press("Als DXF speichern"); press("(?i)^save$|^Speichern$", 60); time.sleep(4); shot("dxf-gespeichert"); back()
    names = adb("shell", "ls", "/sdcard/Download").decode(); print("Downloads:", names.split())
    saved = next(n for n in names.split() if n.startswith("architektur") and n != "architektur.dwg")
    pick(saved); find("Distanz", 90); time.sleep(3); shot("architektur-dxf")
    press("^Menü$"); press("Über diese Datei"); find("^13$", 5); back(); back()
    find("Zuletzt geöffnet"); shot("startseite-voll"); alive()
    print("ALLES GUT")


def pinch():
    import uiautomator2 as u2
    d = u2.connect()
    d(description="Plan").pinch_out(percent=40, steps=20)
    time.sleep(1.5)
    return d


def bar(): return adb("exec-out", "screencap", "-p")


def nodes_plan(k, cx, w):
    """Weltpunkt → Bildschirm, aus der gemessenen Lage der Werkzeugleiste."""
    d = float(re.findall(r"(\d+)", adb("shell", "wm", "density").decode())[-1]) / 160
    top = plan_top(d); bottom = plan_bottom(d); H = screen_h()
    cyw = -2352 + 10252 / 2
    # Ausdehnung in y; Mitte liegt in der freien Fläche zwischen den Leisten
    mid = top + (H - top - bottom) / 2
    return lambda x, y: (w / 2 + (x - cx) * k, mid - (y - cyw) * k)


def bounds(desc):
    for n in nodes():
        if f'content-desc="{desc}"' in n:
            return list(map(int, re.search(r'bounds="\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]"', n).groups()))
    raise RuntimeError(desc)


def plan_top(d): return bounds("Zurück")[1] - 4 * d + 56 * d
def plan_bottom(d): return screen_h() - (bounds("Distanz")[1] - 4 * d) 
def screen_h(): return int(re.findall(r"x(\d+)", adb("shell", "wm", "size").decode())[-1])


try:
    main()
except Exception as e:
    print("FEHLER:", e)
    shot("fehler")
    raise
finally:
    log = adb("logcat", "-d", "-v", "brief", check=False).decode(errors="replace")
    open(f"{out}/log.txt", "w").write("\n".join(l for l in log.splitlines() if re.search(r"LumenArch|mono|DOTNET|AndroidRuntime|lumen|FATAL|libc ", l))[-200000:])
