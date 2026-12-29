using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Colors;

namespace Lumen.Arch;

public sealed class PdfInfo
{
    public int Page, Pages;
    public double WidthMm, HeightMm;
    public int Paths, Letters, Images;
    /// <summary>Im Plan gefundene Massstäbe (Nenner), wahrscheinlichster zuerst.</summary>
    public List<double> Scales = new();
    /// <summary>Kaum Vektoren, aber Bilder: vermutlich ein Scan.</summary>
    public bool Scan => Images > 0 && Paths < 25;
    public string Sheet
    {
        get
        {
            double a = Math.Min(WidthMm, HeightMm), b = Math.Max(WidthMm, HeightMm);
            string[] n = { "A0", "A1", "A2", "A3", "A4", "A5" };
            double[] s = { 841, 594, 420, 297, 210, 148 }, l = { 1189, 841, 594, 420, 297, 210 };
            for (int i = 0; i < n.Length; i++) if (Math.Abs(a - s[i]) < 4 && Math.Abs(b - l[i]) < 4) return n[i] + (WidthMm > HeightMm ? " quer" : " hoch");
            return $"{WidthMm:0} × {HeightMm:0} mm";
        }
    }
}

/// <summary>Wandelt die Vektoren und Texte einer PDF-Seite in eine CAD-Zeichnung um (Einheit: Millimeter in echter Grösse).</summary>
public static class PdfImport
{
    const double Mm = 25.4 / 72;

    static ParsingOptions Options(string pw) => new() { UseLenientParsing = true, SkipMissingFonts = true, ClipPaths = false, Password = pw ?? "" };

    public static PdfInfo Inspect(string path, int page, string password = null)
    {
        using var pdf = PdfDocument.Open(path, Options(password));
        page = Math.Clamp(page, 1, pdf.NumberOfPages);
        var p = pdf.GetPage(page);
        var i = new PdfInfo { Page = page, Pages = pdf.NumberOfPages, WidthMm = p.Width * Mm, HeightMm = p.Height * Mm, Letters = p.Letters.Count, Images = p.NumberOfImages };
        i.Paths = p.Paths.Count(x => !x.IsClipping && (x.IsStroked || x.IsFilled));
        i.Scales = FindScales(Lines(p, PdfGlyphs.Read(pdf, p)));
        return i;
    }

    public static CadDocument Convert(string path, int page, double scale, string password = null, Func<bool> cancel = null)
    {
        using var pdf = PdfDocument.Open(path, Options(password));
        var p = pdf.GetPage(Math.Clamp(page, 1, pdf.NumberOfPages));
        return Convert(p, PdfGlyphs.Read(pdf, p), scale, cancel);
    }

    // ------------------------------------------------------------------ Umwandlung

    sealed class Out
    {
        public CadDocument Doc = new(ACadVersion.AC1027);
        public double K;                      // Punkt → mm in echter Grösse
        public double PageW, PageH;
        public Dictionary<string, Layer> Layers = new();
        public Dictionary<string, LineType> Types = new();
        public Layer Layer(string name)
        {
            foreach (char c in "<>/\\\":;?*|=`,") name = name.Replace(c, '_');
            name = name.Trim(); if (name.Length == 0) name = "PDF"; if (name.Length > 200) name = name[..200];
            if (Layers.TryGetValue(name.ToLowerInvariant(), out var l)) return l;
            if (Doc.Layers.TryGetValue(name, out l)) { Layers[name.ToLowerInvariant()] = l; return l; }
            l = new Layer(name) { Color = new Color(7) };
            Doc.Layers.Add(l); Layers[name.ToLowerInvariant()] = l;
            return l;
        }
    }

    static CadDocument Convert(Page page, PdfGlyphs glyphs, double scale, Func<bool> cancel)
    {
        var o = new Out { K = Mm * scale, PageW = page.Width, PageH = page.Height };
        o.Doc.Header.InsUnits = UnitsType.Millimeters;
        o.Doc.Header.MeasurementUnits = ACadSharp.Header.MeasurementUnits.Metric;
        var ents = o.Doc.ModelSpace.Entities;

        // CAD-Programme legen ihre Ebenen als „optionale Inhalte“ im PDF ab
        var named = new Dictionary<PdfPath, string>(ReferenceEqualityComparer.Instance);
        var namedText = new Dictionary<Letter, string>(ReferenceEqualityComparer.Instance);
        try
        {
            foreach (var kv in page.GetOptionalContents())
                foreach (var e in kv.Value) Mark(e.MarkedContent, string.IsNullOrWhiteSpace(e.Name) ? kv.Key : e.Name, named, namedText);
        }
        catch { }

        int tick = 0;
        foreach (var p in page.Paths)
        {
            if ((++tick & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
            if (p.IsClipping && !p.IsFilled && !p.IsStroked) continue;
            if (!p.IsFilled && !p.IsStroked) continue;
            named.TryGetValue(p, out string layer);
            var subs = new List<Shape>();
            foreach (var sp in p) { var s = Outline(sp); if (s != null && s.Touches(page.Width, page.Height)) subs.Add(s); }
            if (subs.Count == 0) continue;
            bool white = p.IsFilled && Rgb(p.FillColor, out int fc) && ((fc >> 16) & 255) > 249 && ((fc >> 8) & 255) > 249 && (fc & 255) > 249;
            if (p.IsFilled && !white) Fill(o, p.FillColor, subs, layer ?? "PDF Flächen");
            if (p.IsStroked) foreach (var s in subs) Stroke(o, p, s, layer);
        }
        foreach (var l in Lines(page, glyphs))
        {
            namedText.TryGetValue(l.First, out string layer);
            if (l.Outlines == null) Text(o, l, layer);
            else foreach (var g in l.Outlines)
                Fill(o, l.Color, g.Select(Outline).Where(x => x != null && x.Touches(page.Width, page.Height)).ToList(), layer ?? "PDF Text");
        }
        return o.Doc;
    }

    static void Mark(MarkedContentElement m, string name, Dictionary<PdfPath, string> paths, Dictionary<Letter, string> text)
    {
        foreach (var p in m.Paths) paths[p] = name;
        foreach (var l in m.Letters) text[l] = name;
        foreach (var c in m.Children) Mark(c, name, paths, text);
    }

    static bool Rgb(IColor c, out int rgb)
    {
        rgb = 0;
        if (c == null) return true; // Standard: Schwarz
        try
        {
            var (r, g, b) = c.ToRGBValues();
            rgb = ((int)Math.Round(Math.Clamp((double)r, 0, 1) * 255) << 16) | ((int)Math.Round(Math.Clamp((double)g, 0, 1) * 255) << 8) | (int)Math.Round(Math.Clamp((double)b, 0, 1) * 255);
            return true;
        }
        catch { rgb = 0x808080; return false; } // Muster: Grau
    }

    static Color Col(IColor c)
    {
        Rgb(c, out int v);
        int r = (v >> 16) & 255, g = (v >> 8) & 255, b = v & 255;
        return r < 24 && g < 24 && b < 24 ? Color.ByLayer : new Color((byte)r, (byte)g, (byte)b);
    }

    static readonly int[] Weights = { 0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211 };

    static LineWeightType Weight(double mm) => (LineWeightType)Weights.OrderBy(w => Math.Abs(w - mm * 100)).First();

    static void Stroke(Out o, PdfPath p, Shape s, string layer)
    {
        double mm = p.LineWidth * Mm;
        var w = Weight(mm);
        var e = s.ToEntity(o.K);
        if (e == null) return;
        e.Layer = o.Layer(layer ?? "PDF Linien " + ((int)w / 100.0).ToString("0.00", CultureInfo.InvariantCulture));
        e.Color = Col(p.StrokeColor);
        e.LineWeight = w;
        if (p.LineDashPattern is { } d && d.Array.Count > 0 && d.Array.Sum() > 0) e.LineType = Dash(o, d.Array.Select(x => (double)x).ToList());
        o.Doc.ModelSpace.Entities.Add(e);
    }

    static LineType Dash(Out o, List<double> a)
    {
        if (a.Count % 2 == 1) a.AddRange(a.ToList());
        string key = string.Join("_", a.Select(x => (x * Mm).ToString("0.##", CultureInfo.InvariantCulture)));
        if (o.Types.TryGetValue(key, out var t)) return t;
        t = new LineType("PDF_" + (o.Types.Count + 1)) { Description = key };
        for (int i = 0; i < a.Count; i++) t.AddSegment(new LineType.Segment { Length = (i % 2 == 0 ? 1 : -1) * a[i] * o.K });
        o.Doc.LineTypes.Add(t); o.Types[key] = t;
        return t;
    }

    static void Fill(Out o, IColor color, List<Shape> subs, string layer)
    {
        var h = new Hatch { IsSolid = true, Pattern = HatchPattern.Solid, Layer = o.Layer(layer), Color = Col(color) };
        foreach (var s in subs)
        {
            var v = s.Vertices(o.K);
            if (v.Count < 3 && !(v.Count == 2 && v.Any(q => q.Z != 0))) continue;
            var b = new Hatch.BoundaryPath { Flags = BoundaryPathFlags.External | BoundaryPathFlags.Polyline };
            b.Edges.Add(new Hatch.BoundaryPath.Polyline(v, true));
            h.Paths.Add(b);
        }
        if (h.Paths.Count > 0) o.Doc.ModelSpace.Entities.Add(h);
    }

    static void Text(Out o, TextLine l, string layer)
    {
        double hgt = l.Size * .716 * o.K; // Versalhöhe
        if (hgt <= 0 || string.IsNullOrWhiteSpace(l.Text)) return;
        double w = Scene.TextWidth(l.Text) * hgt, len = l.Start.Dist(l.End) * o.K;
        var t = new TextEntity(l.Text)
        {
            InsertPoint = new XYZ(l.Start.X * o.K, l.Start.Y * o.K, 0), Height = hgt, Rotation = l.Angle,
            WidthFactor = w > 0 && len > 0 ? Math.Clamp(len / w, .35, 2.5) : 1,
            Layer = o.Layer(layer ?? "PDF Text"), Color = Col(l.Color)
        };
        o.Doc.ModelSpace.Entities.Add(t);
    }

    // ------------------------------------------------------------------ Linienzüge und Bögen

    /// <summary>Linienzug mit Ausbuchtungen; erkennt Kreisbögen in Bézierkurven.</summary>
    sealed class Shape
    {
        public readonly List<P2> P = new();
        public readonly List<double> B = new(); // B[i]: Bogen von P[i] zu P[i+1]
        public bool Closed;

        public bool Touches(double w, double h)
        {
            var b = Box.Empty; foreach (var p in P) b.Add(p);
            return b.X1 >= -1 && b.Y1 >= -1 && b.X0 <= w + 1 && b.Y0 <= h + 1;
        }

        public List<XYZ> Vertices(double k)
        {
            var l = new List<XYZ>();
            for (int i = 0; i < P.Count; i++) l.Add(new XYZ(P[i].X * k, P[i].Y * k, i < B.Count ? B[i] : 0));
            return l;
        }

        public Entity ToEntity(double k)
        {
            if (P.Count == 0) return null;
            if (P.Count == 1) return new Point(new XYZ(P[0].X * k, P[0].Y * k, 0));
            // ganzer Kreis oder einzelner Bogen → echtes Kreis-/Bogenobjekt mit fangbarem Zentrum
            int segs = Closed ? P.Count : P.Count - 1;
            if (B.Take(segs).All(b => Math.Abs(b) > 1e-9))
            {
                Geo.Bulge(P[0], P[1 % P.Count], B[0], out var c, out var r, out var a0, out _);
                double sum = 0; bool one = true;
                for (int i = 0; i < segs && one; i++)
                {
                    if (!Geo.Bulge(P[i], P[(i + 1) % P.Count], B[i], out var ci, out var ri, out _, out var wi) || ci.Dist(c) > r * .01 + .02 || Math.Abs(ri - r) > r * .01 + .02 || Math.Sign(wi) != Math.Sign(B[0])) one = false;
                    sum += wi;
                }
                if (one && Math.Abs(sum) > Geo.Tau * .995) return new Circle(new XYZ(c.X * k, c.Y * k, 0), r * k);
                if (one && !Closed)
                {
                    double a1 = a0 + sum; if (sum < 0) (a0, a1) = (a1, a0);
                    return new Arc(new XYZ(c.X * k, c.Y * k, 0), r * k, Norm(a0), Norm(a1));
                }
            }
            if (P.Count == 2 && Math.Abs(B[0]) < 1e-9) return new Line(new XYZ(P[0].X * k, P[0].Y * k, 0), new XYZ(P[1].X * k, P[1].Y * k, 0));
            var pl = new LwPolyline { IsClosed = Closed };
            for (int i = 0; i < P.Count; i++) pl.Vertices.Add(new LwPolyline.Vertex(P[i].X * k, P[i].Y * k) { Bulge = i < segs ? B[i] : 0 });
            return pl;
        }

        static double Norm(double a) { a %= Geo.Tau; return a < 0 ? a + Geo.Tau : a; }

        public void To(P2 p, double bulge)
        {
            if (P[^1].Dist(p) < 1e-6) return;
            B.Add(bulge); P.Add(p);
        }
    }

    static P2 V(PdfPoint p) => new(p.X, p.Y);

    static Shape Outline(PdfSubpath sp)
    {
        Shape s = null; bool close = false;
        void Start(P2 p) { if (s == null) { s = new Shape(); s.P.Add(p); } }
        foreach (var c in sp.Commands)
            switch (c)
            {
                case PdfSubpath.Move m: if (s == null) Start(V(m.Location)); break;
                case PdfSubpath.Line l: Start(V(l.From)); s.To(V(l.To), 0); break;
                case PdfSubpath.CubicBezierCurve b: Start(V(b.StartPoint)); Bezier(s, V(b.StartPoint), V(b.FirstControlPoint), V(b.SecondControlPoint), V(b.EndPoint)); break;
                case PdfSubpath.QuadraticBezierCurve q:
                    P2 a = V(q.StartPoint), k = V(q.ControlPoint), e = V(q.EndPoint);
                    Start(a); Bezier(s, a, a + (k - a) * (2 / 3.0), e + (k - e) * (2 / 3.0), e); break;
                case PdfSubpath.Close: close = true; break;
            }
        if (s == null) return null;
        s.Closed = close || (s.P.Count > 3 && s.P[0].Dist(s.P[^1]) < 1e-3);
        if (s.Closed && s.P.Count > 2 && s.P[0].Dist(s.P[^1]) < 1e-3) s.P.RemoveAt(s.P.Count - 1);
        else if (s.Closed) s.B.Add(0);
        while (s.B.Count < s.P.Count) s.B.Add(0);
        return s;
    }

    static void Bezier(Shape s, P2 a, P2 b, P2 c, P2 d)
    {
        if (TryArc(a, b, c, d, out double bulge)) { s.To(d, bulge); return; }
        double poly = a.Dist(b) + b.Dist(c) + c.Dist(d);
        int n = Math.Clamp((int)(Math.Sqrt(poly) * 3), 6, 96);
        for (int i = 1; i <= n; i++) s.To(At(a, b, c, d, (double)i / n), 0);
    }

    static P2 At(P2 a, P2 b, P2 c, P2 d, double t)
    {
        double u = 1 - t;
        return a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);
    }

    static bool TryArc(P2 a, P2 b, P2 c, P2 d, out double bulge)
    {
        bulge = 0;
        P2 ta = b - a, td = d - c;
        double chord = a.Dist(d);
        if (ta.Len < 1e-9 || td.Len < 1e-9 || chord < 1e-6) return false;
        P2 m = At(a, b, c, d, .5), ch = d - a;
        double sag = -P2.Cross(ch, m - (a + d) * .5) / chord; // + = Bogen gegen den Uhrzeigersinn
        if (Math.Abs(sag) < chord * 1e-4) { return b.Dist(Geo.OnSegment(b, a, d, out _)) < 1e-3 && c.Dist(Geo.OnSegment(c, a, d, out _)) < 1e-3; }
        double bu = 2 * sag / chord;
        if (Math.Abs(bu) > 1.05) return false;
        if (!Geo.Bulge(a, d, bu, out var o, out double r, out _, out _)) return false;
        double tol = Math.Max(r * 1.5e-3, 5e-3);
        foreach (double t in new[] { .15, .3, .5, .7, .85 }) if (Math.Abs(At(a, b, c, d, t).Dist(o) - r) > tol) return false;
        if (Math.Abs(P2.Dot(ta, a - o)) > .03 * ta.Len * r || Math.Abs(P2.Dot(td, d - o)) > .03 * td.Len * r) return false;
        bulge = bu;
        return true;
    }

    // ------------------------------------------------------------------ Text

    public sealed class TextLine
    {
        public string Text; public P2 Start, End; public double Size, Angle; public IColor Color; public Letter First;
        /// <summary>Wort mit unbekannten Zeichen: Umrisse je Buchstabe, statt Text.</summary>
        public List<IReadOnlyList<PdfSubpath>> Outlines;
    }

    readonly record struct Char(Letter L, string Text, P2 S, P2 E, IReadOnlyList<PdfSubpath> Path, bool Unknown);

    /// <summary>
    /// Fügt einzelne Buchstaben zu Textzeilen zusammen, auch gedrehte. Sagt das PDF bei einem Buchstaben nicht, welches Zeichen er ist,
    /// kommt sein ganzes Wort als Umriss zurück; der Rest der Zeile bleibt Text.
    /// </summary>
    static List<TextLine> Lines(Page page, PdfGlyphs glyphs)
    {
        var res = new List<TextLine>(); List<Char> cur = null; double size = 0, angle = 0; P2 end = default;
        void End() { if (cur != null) Split(res, cur, size, angle); cur = null; }
        foreach (var l in page.Letters)
        {
            if (l.RenderingMode == TextRenderingMode.Neither) continue;
            P2 s = V(l.StartBaseLine), e = V(l.EndBaseLine);
            double sz = l.PointSize > 0 ? l.PointSize : l.FontSize; if (sz <= 0 || !s.Ok || !e.Ok) continue;
            var g = glyphs.Of(l);
            bool unknown = g != null ? !g.Known : !PdfGlyphs.Readable(l.Value);
            // Ein unbekanntes Zeichen ohne sichtbare Form ist ein Leerzeichen
            bool blank = unknown ? g?.Path != null && g.Path.Count == 0 : string.IsNullOrWhiteSpace(l.Value);
            if (blank) unknown = false;
            double ang = s.Dist(e) > 1e-6 ? Math.Atan2(e.Y - s.Y, e.X - s.X) : cur != null ? angle : 0;
            if (cur != null)
            {
                P2 dir = new(Math.Cos(angle), Math.Sin(angle)), gap = s - end;
                double along = P2.Dot(gap, dir), off = Math.Abs(P2.Cross(gap, dir)), turn = Math.Abs(Math.IEEERemainder(ang - angle, Geo.Tau));
                bool same = Math.Abs(sz - size) < sz * .15 && off < sz * .2 && turn < .05 && along > -sz * .35 && along < sz * 1.1;
                if (!same) End();
                else if (along > sz * .18 && !blank && cur[^1].Text != " ") cur.Add(new Char(l, " ", end, end, null, false));
            }
            if (cur == null)
            {
                if (blank) continue;
                cur = new List<Char>(); size = sz; angle = ang; end = e;
            }
            cur.Add(new Char(l, blank ? " " : unknown ? "□" : l.Value, s, e, g?.Path, unknown));
            if (!blank || end.Dist(e) < sz * 1.5) end = e;
        }
        End();
        return res;
    }

    static void Split(List<TextLine> res, List<Char> line, double size, double angle)
    {
        void Out(int from, int to, bool drawn)
        {
            while (from < to && string.IsNullOrWhiteSpace(line[from].Text) && !line[from].Unknown) from++;
            while (to > from && string.IsNullOrWhiteSpace(line[to - 1].Text) && !line[to - 1].Unknown) to--;
            if (from >= to) return;
            var part = line.GetRange(from, to - from);
            res.Add(new TextLine
            {
                // □ steht für ein Zeichen, das weder benannt ist noch einen Umriss hat: sichtbar statt still verschluckt
                Text = string.Concat(part.Select(c => c.Text)), Start = part[0].S, End = part[^1].E, Size = size, Angle = angle,
                Color = part[0].L.Color, First = part[0].L, Outlines = drawn ? part.Select(c => c.Path).ToList() : null
            });
        }
        int text = 0;
        for (int i = 0; i < line.Count;)
        {
            int j = i; while (j < line.Count && line[j].Text != " ") j++;
            var word = line.GetRange(i, j - i);
            if (word.Any(c => c.Unknown) && word.All(c => c.Path != null)) { Out(text, i, false); Out(i, j, true); text = j; }
            i = j + 1;
        }
        Out(text, line.Count, false);
    }

    // Nach dem Wort darf ein Doppelpunkt direkt vor der Eins stehen („Massstab:1:50“), ohne Wort wäre es eine Uhrzeit.
    // Die Zahl wird immer ganz gelesen: entweder mit Tausendertrenner („1’000“) oder am Stück („2500“).
    static readonly Regex ScaleRx = new(@"(?<k>(?<![a-zäöüß])(?:m(?:a|a?ß|a?ss)?(?:ss)?s?tab|mst\.?|mjerilo|mj\.?|scale|m\.?)\s*[=:]?\s*)?(?(k)|(?<![\d.,:]))1\s*[:/]\s*(?<n>\d{1,3}[’'. ]\d{3}(?!\d)|\d+)(?![.,:]?\d)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static List<double> FindScales(IEnumerable<TextLine> lines)
    {
        var score = new Dictionary<double, double>();
        double[] usual = { 1, 2, 5, 10, 20, 25, 50, 75, 100, 125, 150, 200, 250, 500, 1000, 2000, 2500, 5000 };
        foreach (var l in lines)
            foreach (Match m in ScaleRx.Matches(l.Text))
            {
                if (!double.TryParse(Regex.Replace(m.Groups["n"].Value, @"[^\d]", ""), out double n) || !usual.Contains(n)) continue;
                score.TryGetValue(n, out double v);
                score[n] = v + (m.Groups["k"].Success ? 5 : 1) + Math.Min(l.Size, 40) / 40;
            }
        return score.OrderByDescending(x => x.Value).Select(x => x.Key).ToList();
    }
}
