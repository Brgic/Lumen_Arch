using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

namespace Lumen.Arch.Tests;

static class SelfTest
{
    static int bad, good;
    static void Ok(bool c, string what) { if (c) good++; else { bad++; Console.WriteLine("FEHLER  " + what); } }
    static void Near(double a, double b, double tol, string what) => Ok(Math.Abs(a - b) <= tol, $"{what}: {a.ToString("R", CultureInfo.InvariantCulture)} statt {b.ToString(CultureInfo.InvariantCulture)}");

    public static int Run(string samples)
    {
        Geometry(); Texts(); Rulers(); Plan(); Blocks(); Layouts(); Pdf(); Render(); Curves();
        if (samples != null) Samples(samples);
        Console.WriteLine($"{good} bestanden, {bad} Fehler");
        return bad == 0 ? 0 : 1;
    }

    static string Tmp(string n) => Path.Combine(Path.GetTempPath(), "lumenarch-" + n);

    static Scene Round(CadDocument d, string n, bool dwg = false, int layout = 0)
    {
        string f = Tmp(n);
        if (dwg) { using var s = File.Create(f); DwgWriter.Write(s, d); } else CadFile.WriteDxf(d, f);
        var c = CadFile.Read(f);
        return SceneBuilder.Build(c.Doc, layout > 0 ? c.Layouts[layout - 1] : null);
    }

    static void Geometry()
    {
        var sq = new[] { new P2(2600000, 1200000), new P2(2600004, 1200000), new P2(2600004, 1200003), new P2(2600000, 1200003) };
        Near(Geo.Area(sq), 12, 1e-9, "Fläche mit Landeskoordinaten");
        Near(Geo.Length(sq, true), 14, 1e-9, "Umfang");
        Geo.Bulge(new P2(0, 0), new P2(2, 0), 1, out var c, out var r, out _, out var w);
        Near(c.X, 1, 1e-12, "Bulge Mitte"); Near(r, 1, 1e-12, "Bulge Radius"); Near(w, Math.PI, 1e-12, "Bulge Winkel");
        var l = new List<P2>(); Geo.AddBulge(l, new P2(0, 0), new P2(2, 0), 1);
        Ok(l.Min(p => p.Y) < -.99, "positive Ausbuchtung läuft gegen den Uhrzeigersinn (unten herum)");
        Near(new Measurement { Kind = MeasureKind.Angle, Pts = { new P2(1, 0), new P2(0, 0), new P2(0, 5) } }.Angle, Math.PI / 2, 1e-12, "Winkel");
        double x0 = -10, y0 = 5, x1 = 20, y1 = 5;
        Ok(Geo.Clip(new Box { X0 = 0, Y0 = 0, X1 = 10, Y1 = 10 }, ref x0, ref y0, ref x1, ref y1, out _, out _) && x0 == 0 && x1 == 10, "Zuschneiden");
    }

    static void Texts()
    {
        Ok(CadText.Plain("%%c50 %%p0.5 45%%d") == "Ø50 ±0.5 45°", "%%-Codes");
        Ok(CadText.Plain(@"\U+0160umi\U+0107") == "Šumić", "Unicode-Codes");
        var r = CadText.Rows(@"{\fArial|b1;\H2x;Titel}\PZeile \C1;rot\P\pxqc;mitte", 100, 0, 1);
        Ok(r.Count == 3 && r[0].Runs[0].Text == "Titel" && r[0].H == 200 && r[1].Runs[1].Aci == 1 && r[2].Align == 1, "MTEXT-Formate");
        Ok(CadText.Rows("ein langer Text der umbricht", 10, 80, 1).Count > 1, "Umbruch");
        Ok(string.Concat(CadText.Rows(@"A%%dB", 1, 0, 1)[0].Runs.Select(x => x.Text)) == "A°B", "%% in MTEXT");
    }

    static void Rulers()
    {
        var r = new Ruler { MmPerUnit = 1 };
        Ok(r.Len(12345.6) == "12.346 m" && r.Len(999.94) == "999.9 mm", "Längen: " + r.Len(12345.6) + " " + r.Len(999.94));
        r.MmPerUnit = 1000; Ok(r.Len(2.5) == "2.500 m" && r.Area(12.345) == "12.345 m²", "Meterzeichnung " + r.Area(12.345));
        r.Factor = 2; Ok(r.Len(1) == "2.000 m" && r.Area(1) == "4.00 m²", "Kalibrierfaktor quadratisch bei Flächen");
        Ok(Ruler.TryParse("2,5 m", Unit.Mm, out double v) && v == 2500 && Ruler.TryParse("350cm", Unit.Mm, out v) && v == 3500 && Ruler.TryParse("90", Unit.Cm, out v) && v == 900 && !Ruler.TryParse("abc", Unit.M, out _) && !Ruler.TryParse("0", Unit.M, out _), "Eingabe");
        var m = new Measurement { Kind = MeasureKind.Area, Scale = .02, Pts = { new P2(1.1, 2.2), new P2(3, 4), new P2(5.5, 0) } };
        var n = Measurement.Load(m.Save()); Ok(n != null && n.AreaRaw == m.AreaRaw && n.Kind == m.Kind, "Messung speichern und laden");
        Ok(Measurement.Load("Unsinn;x") == null, "kaputte Messung wird verworfen");
    }

    static void Plan()
    {
        foreach (bool dwg in new[] { false, true })
        {
            var s = Round(Demo.Create(), dwg ? "plan.dwg" : "plan.dxf", dwg); string t = dwg ? " (DWG)" : " (DXF)";
            Near(s.MmPerUnit, 1, 0, "Einheit mm" + t);
            // Raumbreite Zimmer: 300 → 5000
            var a = Snapper.Find(s, new P2(330, 340), 120); var b = Snapper.Find(s, new P2(4960, 330), 120);
            Ok(a.Type is SnapType.End or SnapType.Cross && b.Type is SnapType.End or SnapType.Cross, "Ecken gefangen" + t + $" {a.Type} {b.Type}");
            Near(a.P.Dist(b.P), 4700, 1e-6, "Raumbreite" + t);
            var m = Snapper.Find(s, new P2(2630, 2020), 60); Ok(m.Type == SnapType.Center, "Kreiszentrum" + t); Near(m.P.X, 2600, 1e-6, "Zentrum X" + t);
            var tisch = Snapper.Pick(s, new P2(2600, 2610), 60); Ok(tisch?.Kind == PrimKind.Arc, "Tisch antippen" + t);
            if (tisch != null) Near(tisch.Pts[1].Len, 600, 1e-6, "Tischradius" + t);
            var tuer = s.Prims.Where(p => p.Kind == PrimKind.Arc && !p.FullArc).ToList();
            Ok(tuer.Count == 3 && tuer.All(p => s.Layers[p.Layer].Name == "Türen"), "Türbögen erben die Ebene des Blocks" + t);
            Near(tuer.Max(p => p.Pts[1].Len), 1000, 1e-3, "skalierte Tür" + t);
            Ok(s.Prims.Any(p => p.Kind == PrimKind.Text && p.Text == "10000"), "Masszahl" + t);
            Ok(s.Prims.Any(p => p.Kind == PrimKind.Text && p.Text == "Küche / Wohnen"), "Umlaute" + t);
            int tile = s.Prims.Count(p => s.Layers[p.Layer].Name == "Platten"); Ok(tile is >= 23 and <= 26, "Plattenraster " + tile + t);
            Ok(s.Prims.Any(p => p.Dash != null && s.Layers[p.Layer].Name == "Achsen"), "Strichpunktlinie" + t);
        }
    }

    static void Blocks()
    {
        var d = new CadDocument(ACadVersion.AC1027);
        var b = new BlockRecord("B"); d.BlockRecords.Add(b); b.BlockEntity.BasePoint = new XYZ(10, 0, 0);
        b.Entities.Add(new Line(new XYZ(10, 0, 0), new XYZ(20, 0, 0)));
        var outer = new BlockRecord("A"); d.BlockRecords.Add(outer); outer.Entities.Add(new Insert(b) { InsertPoint = new XYZ(1, 0, 0), Rotation = Math.PI / 2 });
        d.ModelSpace.Entities.Add(new Insert(b) { InsertPoint = new XYZ(100, 50, 0), XScale = 3, YScale = 3, ZScale = 3 });
        d.ModelSpace.Entities.Add(new Insert(outer) { InsertPoint = new XYZ(0, 0, 0), XScale = 2, YScale = 2, ZScale = 2 });
        d.ModelSpace.Entities.Add(new Insert(b) { InsertPoint = new XYZ(5, 5, 0), Normal = new XYZ(0, 0, -1) });
        d.ModelSpace.Entities.Add(new Insert(b) { InsertPoint = new XYZ(0, 200, 0), ColumnCount = 3, ColumnSpacing = 40, RowCount = 2, RowSpacing = 10 });
        var s = Round(d, "block.dxf");
        Ok(s.Prims.Count == 9, "Anzahl Blockobjekte " + s.Prims.Count);
        var p = s.Prims[0].Pts; Near(p[0].X, 100, 1e-9, "Basispunkt mit Skalierung"); Near(p[1].X, 130, 1e-9, "skaliertes Ende");
        p = s.Prims[1].Pts; Near(p[0].X, 2, 1e-9, "verschachtelt X"); Near(p[1].Y, 20, 1e-9, "verschachtelt Y");
        p = s.Prims[2].Pts; Near(p[0].X, -5, 1e-9, "gespiegelt Start"); Near(p[1].X, -15, 1e-9, "gespiegelt Ende");
        p = s.Prims[8].Pts; Near(p[0].X, 80, 1e-9, "Mehrfacheinfügung X"); Near(p[0].Y, 210, 1e-9, "Mehrfacheinfügung Y");
    }

    static void Layouts()
    {
        var d = new CadDocument(ACadVersion.AC1027);
        d.ModelSpace.Entities.Add(new Line(new XYZ(1000, 1000, 0), new XYZ(6000, 1000, 0)));
        d.ModelSpace.Entities.Add(new Line(new XYZ(90000, 1000, 0), new XYZ(95000, 1000, 0)));
        var ps = d.PaperSpace.Entities;
        ps.Add(new Viewport { Center = new XYZ(100, 100, 0), Width = 160, Height = 100, ViewHeight = 5000, ViewCenter = new XY(3500, 1000) }); // 1:50
        ps.Add(new Line(new XYZ(0, 0, 0), new XYZ(297, 0, 0)));
        var s = Round(d, "layout.dxf", false, 1);
        Ok(s.Paper && s.Clips.Count == 1, "Ansichtsfenster " + s.Clips.Count);
        var l = s.Prims.Where(p => p.Clip >= 0).ToList(); Ok(l.Count == 1, "nur Sichtbares im Fenster " + l.Count);
        if (l.Count == 1 && s.Clips.Count == 1)
        {
            Near(l[0].Pts[0].X, 50, 1e-9, "Papierlage"); Near(l[0].Pts[1].X, 150, 1e-9, "Papierlage Ende");
            Near(l[0].Pts[0].Dist(l[0].Pts[1]) / s.ScaleAt(l[0].Pts), 5000, 1e-6, "wahre Länge im Ansichtsfenster");
            Near(new Ruler { MmPerUnit = s.MmPerUnit }.Mm(4 / s.ScaleAt(new[] { new P2(1, 1), new P2(5, 1) })), 4, 1e-9, "ausserhalb gilt Papier");
        }
    }

    /// <summary>Kleines PDF von Hand: A4 quer, Plan 1:50, CAD-Ebenen, Bögen als Bézierkurven, gedrehter Text.</summary>
    public static byte[] MakePdf(int rotate)
    {
        string F(double mm) => (mm * 72 / 25.4).ToString("0.######", CultureInfo.InvariantCulture);
        var c = new StringBuilder();
        c.Append("/OC /MC0 BDC 1.417 w 0 0 0 RG ");
        c.Append($"{F(20)} {F(50)} m {F(220)} {F(50)} l S ");                                        // 200 mm = 10 m
        c.Append($"{F(20)} {F(60)} {F(94)} {F(80)} re S EMC ");                                      // 4700 × 4000
        double k = .5522847498; double x = 150, y = 100, r = 12;
        c.Append($"1 0 0 RG 0.5 w {F(x + r)} {F(y)} m {F(x + r)} {F(y + k * r)} {F(x + k * r)} {F(y + r)} {F(x)} {F(y + r)} c {F(x - k * r)} {F(y + r)} {F(x - r)} {F(y + k * r)} {F(x - r)} {F(y)} c ");
        c.Append($"{F(x - r)} {F(y - k * r)} {F(x - k * r)} {F(y - r)} {F(x)} {F(y - r)} c {F(x + k * r)} {F(y - r)} {F(x + r)} {F(y - k * r)} {F(x + r)} {F(y)} c h S ");
        double q = 18; // Türbogen 900 mm
        c.Append($"{F(200 + q)} {F(100)} m {F(200 + q)} {F(100 + k * q)} {F(200 + k * q)} {F(100 + q)} {F(200)} {F(100 + q)} c S ");
        c.Append($"[8 4] 0 d {F(20)} {F(150)} m {F(120)} {F(150)} l S [] 0 d ");
        c.Append($"0.5 g {F(20)} {F(160)} {F(10)} {F(5)} re f 1 g {F(40)} {F(160)} {F(10)} {F(5)} re f 0 g ");
        c.Append($"BT /F1 12 Tf {F(30)} {F(20)} Td (Grundriss EG, Massstab 1:50) Tj ET BT /F1 10 Tf 0 1 -1 0 {F(15)} {F(60)} Tm (4000) Tj ET ");
        string body = c.ToString();
        var o = new List<string>
        {
            "<</Type/Catalog/Pages 2 0 R/OCProperties<</OCGs[6 0 R]/D<</Order[6 0 R]>>>>>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            $"<</Type/Page/Parent 2 0 R/Rotate {rotate}/MediaBox[0 0 {F(297)} {F(210)}]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>/Properties<</MC0 6 0 R>>>>>>",
            $"<</Length {body.Length}>>\nstream\n{body}\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            "<</Type/OCG/Name(A-WAND)>>"
        };
        var b = new StringBuilder("%PDF-1.6\n"); var at = new List<int>();
        for (int i = 0; i < o.Count; i++) { at.Add(b.Length); b.Append($"{i + 1} 0 obj\n{o[i]}\nendobj\n"); }
        int xr = b.Length; b.Append($"xref\n0 {o.Count + 1}\n0000000000 65535 f \n"); foreach (int a in at) b.Append($"{a:0000000000} 00000 n \n");
        b.Append($"trailer\n<</Size {o.Count + 1}/Root 1 0 R>>\nstartxref\n{xr}\n%%EOF");
        return Encoding.Latin1.GetBytes(b.ToString());
    }

    static void Pdf()
    {
        foreach (int rot in new[] { 0, 90 })
        {
            string f = Tmp($"plan{rot}.pdf"), t = $" (PDF, {rot}° gedreht)"; File.WriteAllBytes(f, MakePdf(rot));
            Ok(CadFile.Detect(File.ReadAllBytes(f)) == FileKind.Pdf, "PDF erkannt");
            var i = PdfImport.Inspect(f, 1);
            Ok(i.Sheet == (rot == 0 ? "A4 quer" : "A4 hoch"), "Blattgrösse " + i.Sheet + t); Ok(i.Scales.FirstOrDefault() == 50, "Massstab erkannt" + t); Ok(!i.Scan, "kein Scan" + t);
            var s = Round(PdfImport.Convert(f, 1, 50), $"pdf{rot}.dxf");
            Near(s.MmPerUnit, 1, 0, "Einheit" + t);
            var ln = s.Prims.Where(p => p.Kind == PrimKind.Line && p.Pts.Length == 2).ToList();
            Near(ln.Max(p => p.Pts[0].Dist(p.Pts[1])), 10000, .5, "10 m im Plan" + t);
            Ok(ln.Any(p => s.Layers[p.Layer].Name == "A-WAND"), "CAD-Ebene aus dem PDF" + t);
            Ok(ln.Any(p => p.Dash != null), "gestrichelt" + t);
            var room = s.Prims.FirstOrDefault(p => p.Kind == PrimKind.Line && p.Closed && p.Pts.Length == 4);
            Ok(room != null, "Rechteck" + t); if (room != null) Near(Geo.Area(room.Pts) / 1e6, 18.8, .005, "Raumfläche m²" + t);
            var k = s.Prims.FirstOrDefault(p => p.Kind == PrimKind.Arc && p.FullArc); Ok(k != null, "Kreis erkannt" + t); if (k != null) Near(k.Pts[1].Len, 600, .5, "Kreisradius" + t);
            var a = s.Prims.FirstOrDefault(p => p.Kind == PrimKind.Arc && !p.FullArc); Ok(a != null, "Bogen erkannt" + t);
            if (a != null) { Near(a.Pts[1].Len, 900, .8, "Bogenradius" + t); Near(a.Sweep, Math.PI / 2, .002, "Bogenwinkel" + t); }
            Ok(s.Prims.Count(p => p.Kind == PrimKind.Fill) == 1, "graue Fläche ja, weisse nein" + t);
            Ok(s.Prims.Any(p => p.Text == "Grundriss EG, Massstab 1:50"), "Textzeile zusammengefügt" + t);
            var v = s.Prims.FirstOrDefault(p => p.Text == "4000"); Ok(v != null, "gedrehter Text" + t);
            if (v != null) Near(Math.Abs(rot == 0 ? v.Pts[1].X : v.Pts[1].Y) / v.Pts[1].Len, 0, 1e-3, "Textrichtung" + t);
        }
        Unnamed();
        PdfImport.TextLine L(string x) => new() { Text = x, Size = 10 };
        Ok(PdfImport.FindScales(new[] { L("MJERILO 1:100"), L("1:50"), L("Neigung 1:12"), L("Zeit 11:20") }).SequenceEqual(new double[] { 100, 50 }), "Massstab-Auswahl: " + string.Join(",", PdfImport.FindScales(new[] { L("MJERILO 1:100"), L("1:50"), L("Neigung 1:12"), L("Zeit 11:20") })));
        foreach (var (text, want) in new (string, double[])[]
        {
            ("1:1000", new double[] { 1000 }), ("1:2500", new double[] { 2500 }), ("M 1:5000", new double[] { 5000 }), ("Massstab:1:50", new double[] { 50 }), ("Maßstab: 1:20", new double[] { 20 }),
            ("M 1:50", new double[] { 50 }), ("M1:50", new double[] { 50 }), ("Massstab 1/100", new double[] { 100 }), ("MJERILO 1:1'000", new double[] { 1000 }), ("1:1 000", new double[] { 1000 }), ("1:100.", new double[] { 100 }),
            ("1:10000", new double[0]), ("11:20", new double[0]), ("08:1:50", new double[0]), ("1:50:30", new double[0]), ("1:50.5", new double[0])
        })
            Ok(PdfImport.FindScales(new[] { L(text) }).SequenceEqual(want), $"Massstab „{text}“: {string.Join(",", PdfImport.FindScales(new[] { L(text) }))} statt {string.Join(",", want)}");
        Ok(PdfImport.FindScales(new[] { L("M 1:1’000"), L("M=1/25") }).Count == 2, "Schreibweisen");
    }

    /// <summary>
    /// Im PDF fehlt bei R V K H D N P C die Angabe, welches Zeichen es ist. Früher wurde aus BORAVAK still „BO A A“.
    /// Datei aus Lumen_Arch_Windows (crates/core/tests).
    /// </summary>
    static void Unnamed()
    {
        string f = Path.Combine(AppContext.BaseDirectory, "buchstaben.pdf");
        var s = Round(PdfImport.Convert(f, 1, 100), "buchstaben.dxf");
        string Texts(Scene x) => string.Join("|", x.Prims.Where(p => p.Kind == PrimKind.Text).Select(p => p.Text).OrderBy(t => t, StringComparer.Ordinal));
        List<Prim> Shapes(Scene x) => x.Prims.Where(p => p.Kind == PrimKind.Fill).ToList();
        Ok(Texts(s) == "M 1:100|SOBA", "vollständig lesbare Wörter bleiben Text: " + Texts(s));
        var u = Shapes(s);
        Ok(u.Count == "BORAVAKHODNIKKUPAONICA".Length, "jeder andere Buchstabe ist als Umriss da: " + u.Count);
        Ok(u.All(p => s.Layers[p.Layer].Name == "PDF Text"), "Umrisse liegen auf der Ebene PDF Text");
        if (u.Count == 22)
        {
            double k = 25.4 / 72 * 100; // B: Lage und Grösse in der Schrift gemessen, 24 pt ab (60, 700)
            Ok(u[0].Box.X0 > 60 * k && u[0].Box.X1 < 76.1 * k, "erstes B steht an seinem Platz"); Near(u[0].Box.Y0, 700 * k, .3 * k, "Grundlinie"); Near(u[0].Box.H, 16.51 * k, .1 * k, "Buchstabenhöhe");
            Ok(u[0].Starts.Length == 3, "B behält seine zwei Löcher");
        }
        Ok(PdfImport.Inspect(f, 1).Scales.SequenceEqual(new double[] { 100 }), "Massstab trotzdem gefunden");

        // „SOBA BORAVAK M 1:100“ in einer Zeile, darunter „KA“ senkrecht und jeder Buchstabe einzeln ausgegeben
        string g = Tmp("gemischt.pdf");
        File.WriteAllBytes(g, Swap(File.ReadAllBytes(f), "BT /F1 24 Tf 60 700 Td <0011000E000600050001" + "0006000E0010000500130005000B" + "0001000C000100030004000300020002> Tj ET BT /F1 24 Tf 0 1 -1 0 60 100 Tm <000B> Tj <0005> Tj ET"));
        var m = Round(PdfImport.Convert(g, 1, 100), "gemischt.dxf");
        Ok(Texts(m) == "M 1:100|SOBA", "nur das unlesbare Wort der Zeile wird Umriss: " + Texts(m));
        Ok(Shapes(m).Count == 9, "ganzes Wort über einzelne Ausgaben hinweg: " + Shapes(m).Count);
        if (Shapes(m).Count == 9) Ok(Shapes(m)[8].Box.Y0 > Shapes(m)[7].Box.Y1 - 200 && Shapes(m)[7].Box.W > 0 && Math.Abs(Shapes(m)[8].Box.X1 - Shapes(m)[7].Box.X1) < 200, "senkrechtes Wort läuft nach oben");
    }

    /// <summary>Ersetzt den Seiteninhalt (Objekt 4) und schreibt das Verzeichnis der Objekte neu.</summary>
    static byte[] Swap(byte[] pdf, string content)
    {
        string t = Encoding.Latin1.GetString(pdf); int a = t.IndexOf("4 0 obj"), b = t.IndexOf("5 0 obj", a), x = t.LastIndexOf("\nxref") + 1;
        t = t[..a] + $"4 0 obj\n<</Length {content.Length}>>\nstream\n{content}\nendstream\nendobj\n" + t[b..x];
        var o = new StringBuilder(t).Append("xref\n0 10\n0000000000 65535 f \n");
        for (int i = 1; i < 10; i++) o.Append($"{(i == 1 ? t.IndexOf("1 0 obj") : t.IndexOf($"\n{i} 0 obj") + 1):0000000000} 00000 n \n");
        return Encoding.Latin1.GetBytes(o.Append($"trailer\n<</Size 10/Root 1 0 R>>\nstartxref\n{t.Length}\n%%EOF").ToString());
    }

    /// <summary>Auf einer Kurve gibt es zwischen den Teilstücken keine Schnittpunkte, an echten Kreuzungen schon.</summary>
    static void Curves()
    {
        Scene New(params Prim[] ps) { var s = new Scene(); s.Layers.Add(new LayerInfo { Name = "0" }); foreach (var p in ps) { p.Color = Scene.Fg; s.Add(p); } return s; }
        Prim Ring(double sweep) => new() { Kind = PrimKind.Arc, Pts = new[] { new P2(0, 0), new P2(1000, 0), new P2(0, 1000) }, Sweep = sweep };
        foreach (double sweep in new[] { Geo.Tau, 3.0 })
        {
            var p = Ring(sweep); var s = New(p);
            foreach (int i in new[] { 31, 47, 100 }) // Zwischenpunkte der feinen Teilung
                Ok(Snapper.Find(s, p.Flatten(360)[i], 15).Type == SnapType.Near, $"Bogen {sweep:0.#}: falscher Fang {Snapper.Find(s, p.Flatten(360)[i], 15).Type} an Teilpunkt {i}");
        }
        var wave = new P2[60]; for (int i = 0; i < wave.Length; i++) wave[i] = new P2(i * 100, 400 * Math.Sin(i * .1));
        var w = New(new Prim { Kind = PrimKind.Line, Pts = wave });
        Ok(Snapper.Find(w, wave[25], 15).Type == SnapType.Near, "geglättete Linie: falscher Fang " + Snapper.Find(w, wave[25], 15).Type);
        var eight = New(new Prim { Kind = PrimKind.Line, Closed = true, Pts = new[] { new P2(0, 0), new P2(100, 90), new P2(100, 0), new P2(0, 90) } });
        var x = Snapper.Find(eight, new P2(51, 46), 4);
        Ok(x.Type == SnapType.Cross && x.P.Dist(new P2(50, 45)) < 1e-9, "Selbstschnitt einer Polylinie bleibt " + x.Type);
        var c = Snapper.Find(New(Ring(Geo.Tau), new Prim { Kind = PrimKind.Line, Pts = new[] { new P2(0, 0), new P2(1500, 1500) } }), new P2(705, 709), 15);
        Ok(c.Type == SnapType.Cross && Math.Abs(c.P.Len - 1000) < .1, "Linie schneidet Kreis " + c.Type);
    }

    static void Render()
    {
        var s = SceneBuilder.Build(Demo.Create());
        foreach (double z in new[] { 1, 40, 1e5, 1e9 })
        {
            var v = Camera.Fit(s.Extents, 1080, 2000, 40); v.K *= z; v.X = 300; v.Y = 300;
            var p = new Probe(); new Renderer().Draw(s, v, p, new RenderStyle { Dp = 3 });
            Ok(p.Max < 1e5, "Koordinaten bleiben klein bei Zoom " + z + ": " + p.Max);
        }
        Ok(!new Renderer().Draw(Big(), Camera.Fit(new Box { X1 = 100, Y1 = 100 }, 100, 100, 0), new Probe(), new RenderStyle(), () => true), "Abbruch");
    }

    static Scene Big()
    {
        var s = new Scene(); s.Layers.Add(new LayerInfo { Name = "0" });
        for (int i = 0; i < 3000; i++) s.Add(new Prim { Kind = PrimKind.Line, Pts = new[] { new P2(0, 0), new P2(100, i % 100) }, Color = Scene.Fg });
        return s;
    }

    sealed class Probe : IPainter
    {
        public double Max;
        void M(double v) => Max = Math.Max(Max, Math.Abs(v));
        public void Segments(float[] xy, int n, int c, float w) { for (int i = 0; i < n; i++) M(xy[i]); }
        public void Fill(List<List<P2>> cs, int c) { foreach (var l in cs) foreach (var p in l) { M(p.X); M(p.Y); } }
        public void Text(string s, P2 at, P2 u, P2 v, float ha, VAlign va, int c) { }
        public void PushClip(float a, float b, float c, float d) { }
        public void PopClip() { }
    }

    static string Key(Scene s, Prim p) => $"{p.Kind} {p.Text} {string.Join(" ", p.Pts.Take(3))} {p.Pts.Length} {p.Closed} {s.Layers[p.Layer].Name} {p.Color:X} {p.Weight} {p.Dash?.Length}";

    /// <summary>Wie viele Elemente aus a fehlen in b oder sehen dort anders aus?</summary>
    static int Differs(Scene a, Scene b)
    {
        var n = b.Prims.GroupBy(p => Key(b, p)).ToDictionary(g => g.Key, g => g.Count()); int bad = 0;
        foreach (var p in a.Prims) { string k = Key(a, p); if (n.TryGetValue(k, out int c) && c > 0) n[k] = c - 1; else bad++; }
        return bad;
    }

    /// <summary>DWG laden, als DXF speichern, wieder laden: nichts fehlt, nichts ändert Farbe oder Lage.</summary>
    static void Export(string dir)
    {
        foreach (var f in Directory.GetFiles(dir, "sample_AC*.dwg").Append(Path.Combine(dir, "aec_objects", "AecObjects.dwg")))
        {
            string n = Path.GetFileName(f), t = Tmp(n + ".export.dxf");
            var c = CadFile.Read(f); var a = SceneBuilder.Build(c.Doc); int count = c.Doc.ModelSpace.Entities.Count;
            c.ExportDxf(t); var d = CadFile.Read(t); var b = SceneBuilder.Build(d.Doc);
            Ok(a.Prims.Count > 0 && a.Prims.Count == b.Prims.Count, $"{n} → DXF: {b.Prims.Count} statt {a.Prims.Count} Elemente");
            Ok(Differs(a, b) == 0, $"{n} → DXF: {Differs(a, b)} Elemente anders");
            Ok(c.Doc.ModelSpace.Entities.Count == count && SceneBuilder.Build(c.Doc).Prims.Count == a.Prims.Count, n + ": offene Zeichnung unverändert");
            foreach (var l in c.Layouts) Ok(Differs(SceneBuilder.Build(c.Doc, l), SceneBuilder.Build(d.Doc, d.Layouts.First(x => x.Name == l.Name))) == 0, $"{n} → DXF: Layout {l.Name}");
        }
        // AutoCAD selbst schreibt „wie Ebene“ für den Text und „wie Block“ für die Linie
        var m = CadFile.Read(Path.Combine(dir, "sample_AC1032_ascii.dxf")).Doc.ModelSpace.Entities.OfType<MultiLeader>().ToList();
        Ok(m.Count == 15 && m.All(x => x.ContextData.TextColor.IsByLayer && x.LineColor.IsByBlock), "Farben der Multi-Führungslinien aus einer AutoCAD-DXF");
        foreach (var col in new[] { Color.ByLayer, Color.ByBlock, new Color(1), new Color(200), new Color(10, 20, 30) })
        {
            var c = CadFile.Read(Path.Combine(dir, "sample_AC1032.dwg")); var x = c.Doc.ModelSpace.Entities.OfType<MultiLeader>().First(); x.ContextData.TextColor = col; x.LineColor = col;
            string t = Tmp("farbe.dxf"); c.ExportDxf(t); var y = CadFile.Read(t).Doc.ModelSpace.Entities.OfType<MultiLeader>().First(z => z.Handle == x.Handle);
            Ok(y.ContextData.TextColor.Equals(col) && y.LineColor.Equals(col), $"Farbe {col} bleibt: {y.ContextData.TextColor} / {y.LineColor}");
        }
    }

    static void Samples(string dir)
    {
        // R14 speichert die Lage der Ansichtsfenster anders als R2000; beide Dateien zeigen dieselben Planblätter
        var r14 = CadFile.Read(Path.Combine(dir, "sample_AC1014.dwg")); var r15 = CadFile.Read(Path.Combine(dir, "sample_AC1015.dwg"));
        Ok(r14.Layouts.Count == 3 && r15.Layouts.Count == 3, "drei Planblätter in R14 und R2000");
        foreach (var (l, m) in r14.Layouts.Zip(r15.Layouts))
        {
            var a = SceneBuilder.Build(r14.Doc, l); var b = SceneBuilder.Build(r15.Doc, m);
            Ok(a.Prims.Count == b.Prims.Count && a.Prims.Count == 16 && a.Clips.Count == 1, $"R14 {l.Name}: {a.Prims.Count} Elemente, {a.Clips.Count} Fenster statt {b.Prims.Count}");
            if (a.Clips.Count != 1 || a.Prims.Count != b.Prims.Count) continue;
            Near(a.Clips[0].Scale, b.Clips[0].Scale, 1e-9, "R14 Massstab im Fenster " + l.Name);
            Ok(a.Prims.Zip(b.Prims).All(x => x.First.Pts[0].Dist(x.Second.Pts[0]) < 1e-6), "R14 Lage der Elemente " + l.Name);
        }
        Export(dir);

        // Farbe aus einem Farbbuch (Orange) steht in der DWG neben der eigentlichen Farbe
        var buch = SceneBuilder.Build(CadFile.Read(Path.Combine(dir, "sample_AC1032.dwg")).Doc).Prims.First(p => p.Kind == PrimKind.Arc && p.Pts[0].Dist(new P2(30.204, -119.967)) < .01);
        Ok(buch.Color == unchecked((int)0xFFE29000), "Farbbuch-Farbe " + buch.Color.ToString("X"));

        foreach (var f in Directory.GetFiles(dir, "sample_AC*.*"))
            try
            {
                var c = CadFile.Read(f); var s = SceneBuilder.Build(c.Doc);
                Ok(s.Prims.Count > 1000, Path.GetFileName(f) + ": nur " + s.Prims.Count + " Elemente");
                foreach (var l in c.Layouts) SceneBuilder.Build(c.Doc, l);
                if (f.EndsWith(".dwg")) // „Als DXF speichern“ darf nichts verlieren
                {
                    string t = Tmp(Path.GetFileName(f) + ".dxf"); c.ExportDxf(t);
                    var r = SceneBuilder.Build(CadFile.Read(t).Doc);
                    Ok(r.Prims.Count > s.Prims.Count * .97, $"{Path.GetFileName(f)} → DXF: {r.Prims.Count} von {s.Prims.Count}");
                }
            }
            catch (Exception e) { Ok(false, Path.GetFileName(f) + ": " + e.Message); }
    }
}
