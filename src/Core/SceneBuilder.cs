using System;
using System.Collections.Generic;
using System.Linq;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Entities.ProxyGraphics;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using CSMath.Extensions;

namespace Lumen.Arch;

/// <summary>Löst eine CAD-Datei (Blöcke, Bemassungen, Schraffuren, Texte, Layouts) in einfache Zeichenelemente auf.</summary>
public sealed class SceneBuilder
{
    const int MaxPrims = 3_000_000;

    sealed class Ctx
    {
        public M3 M;
        public Layer Layer0;        // Ebene, die Objekte auf Ebene „0“ im Block erben
        public int Color;           // für VonBlock
        public float Weight;
        public double[] Dash;
        public short Clip = -1;
        public Box? Keep;           // nur was diesen Bereich berührt (Ansichtsfenster)
        public HashSet<string> Frozen;
        public int Depth;
        public bool InDim;
    }

    readonly CadDocument doc;
    readonly Scene s = new();
    readonly Dictionary<string, int> layerIdx = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<LineType, double[]> dashes = new();
    readonly List<(P2 o, P2 d, bool both, Prim style)> rays = new();
    readonly double ltScale;

    SceneBuilder(CadDocument d)
    {
        doc = d;
        ltScale = d.Header?.LineTypeScale is double v and > 0 ? v : 1;
        foreach (var l in d.Layers) LayerIndex(l);
    }

    /// <summary>Modell (null) oder ein Layout.</summary>
    public static Scene Build(CadDocument doc, Layout layout = null)
    {
        var b = new SceneBuilder(doc);
        double mm = MmPer(doc.Header?.InsUnits ?? ACadSharp.Types.Units.UnitsType.Unitless);
        b.s.MmPerUnit = mm;
        if (layout == null || !layout.IsPaperSpace)
        {
            b.s.Name = "Modell";
            b.Block(doc.ModelSpace, b.Root());
        }
        else
        {
            b.s.Name = layout.Name; b.s.Paper = true;
            if (layout.PaperUnits == PlotPaperUnits.Inches) b.s.PaperMm = 25.4;
            foreach (var e in b.Ordered(layout.AssociatedBlock))
            {
                if (e is Viewport vp) b.ViewOf(vp);
                else b.Entity(e, b.Root());
            }
        }
        b.Rays();
        b.s.Extents = b.s.Fit();
        // Viele metrische Zeichnungen tragen aus der Vorlage noch „Zoll“ oder gar keine Einheit
        bool metric = doc.Header?.MeasurementUnits == ACadSharp.Header.MeasurementUnits.Metric;
        if (mm == 0 || (mm == 25.4 && metric))
        {
            b.s.Guessed = true;
            b.s.MmPerUnit = Scene.GuessMm(b.s.Paper ? ModelSize(doc) : b.s.Extents);
        }
        return b.s;
    }

    public static List<Layout> Layouts(CadDocument doc)
    {
        var l = new List<Layout>();
        try
        {
            foreach (var x in doc.Layouts)
                if (x.IsPaperSpace && x.AssociatedBlock != null &&
                    x.AssociatedBlock.Entities.Any(e => e is not Viewport v || !v.RepresentsPaper)) l.Add(x);
        }
        catch { }
        return l.OrderBy(x => x.TabOrder).ToList();
    }

    public static double MmPer(ACadSharp.Types.Units.UnitsType u) => u.ToString() switch
    {
        "Inches" => 25.4, "Feet" => 304.8, "USSurveyFeet" => 304.8006096, "Millimeters" => 1, "Centimeters" => 10, "Meters" => 1000,
        "Kilometers" => 1e6, "Decimeters" => 100, "Yards" => 914.4, "Microns" => .001, "Miles" => 1609344, "Mils" => .0254,
        "Decameters" => 1e4, "Hectometers" => 1e5, _ => 0
    };

    static Box ModelSize(CadDocument doc)
    {
        var a = doc.Header.ModelSpaceExtMin; var b = doc.Header.ModelSpaceExtMax;
        if (b.X > a.X && b.X - a.X < 1e12) return new Box { X0 = a.X, Y0 = a.Y, X1 = b.X, Y1 = b.Y };
        var s = new SceneBuilder(doc); s.Block(doc.ModelSpace, s.Root());
        return s.s.Fit();
    }

    Ctx Root() => new() { M = M3.Id, Color = Scene.Fg };

    // ------------------------------------------------------------------ Stil

    int LayerIndex(Layer l)
    {
        string n = l?.Name ?? "0";
        if (layerIdx.TryGetValue(n, out int i)) return i;
        layerIdx[n] = i = s.Layers.Count;
        s.Layers.Add(new LayerInfo { Name = n, Color = l == null ? Scene.Fg : Argb(l.Color), Visible = l == null || (l.IsOn && !l.Flags.HasFlag(LayerFlags.Frozen)) });
        return i;
    }

    static int Argb(Color c)
    {
        if (!c.IsTrueColor && (c.Index == 7 || c.Index == 0 || c.Index >= 256 || c.Index < 0)) return Scene.Fg;
        int v = unchecked((int)0xFF000000) | (c.R << 16) | (c.G << 8) | c.B;
        return v;
    }

    Layer LayerOf(Entity e, Ctx c)
    {
        var l = e.Layer;
        return c.Layer0 != null && (l == null || l.Name == "0") ? c.Layer0 : l;
    }

    /// <summary>Farbe des Objekts; eine Farbbuch-Farbe (z. B. RAL) steht in DWG-Dateien separat und geht vor.</summary>
    static Color Own(Entity e) => e.BookColor?.Color ?? e.Color;

    int ColorOf(Color col, Layer l, Ctx c) => col.IsByLayer ? (l == null ? Scene.Fg : Argb(l.Color)) : col.IsByBlock ? c.Color : Argb(col);

    float WeightOf(LineWeightType w, Layer l, Ctx c)
    {
        if (w == LineWeightType.ByBlock) return c.Weight;
        if (w == LineWeightType.ByLayer) w = l?.LineWeight ?? LineWeightType.Default;
        return (int)w < 0 ? 0 : (int)w / 100f;
    }

    double[] DashOf(Entity e, Layer l, Ctx c)
    {
        var t = e.LineType;
        if (t == null || t.Name.Equals(LineType.ByLayerName, StringComparison.OrdinalIgnoreCase)) t = l?.LineType;
        else if (t.Name.Equals(LineType.ByBlockName, StringComparison.OrdinalIgnoreCase)) return c.Dash;
        if (t == null) return null;
        if (!dashes.TryGetValue(t, out var d))
        {
            d = t.Segments.Select(x => x.Length).ToArray();
            if (d.Length < 2 || !d.Any(x => x < 0) || d.Sum(Math.Abs) <= 0) d = null;
            dashes[t] = d;
        }
        if (d == null) return null;
        double k = ltScale * (e.LineTypeScale > 0 ? e.LineTypeScale : 1) * (c.M.Size > 0 ? c.M.Size : 1);
        return Math.Abs(k - 1) < 1e-9 ? d : d.Select(x => x * k).ToArray();
    }

    Prim Style(Entity e, Ctx c, string name, bool dash = true)
    {
        var l = LayerOf(e, c);
        return new Prim
        {
            Layer = LayerIndex(l), Color = ColorOf(Own(e), l, c), Weight = WeightOf(e.LineWeight, l, c),
            Dash = dash ? DashOf(e, l, c) : null, Clip = c.Clip, Name = name
        };
    }

    static Prim Copy(Prim p) => new() { Layer = p.Layer, Color = p.Color, Weight = p.Weight, Dash = p.Dash, Clip = p.Clip, Name = p.Name };

    void Add(Prim p, Ctx c)
    {
        foreach (var q in p.Pts) if (!q.Ok) return;
        if (s.Prims.Count >= MaxPrims) { Skip("weitere Objekte (Datei zu gross)"); return; }
        int layerCount = s.Layers[p.Layer].Count;
        if (s.Add(p) != null && c.Keep is Box k && !p.Box.Hits(k)) { s.Prims.RemoveAt(s.Prims.Count - 1); s.Layers[p.Layer].Count = layerCount; }
    }

    void Line(Prim style, IEnumerable<P2> pts, bool closed, Ctx c, float width = 0)
    {
        var p = Copy(style);
        p.Kind = PrimKind.Line; p.Pts = pts as P2[] ?? pts.ToArray(); p.Closed = closed; p.Width = width;
        if (p.Pts.Length > 0) Add(p, c);
    }

    void Skip(string what) { s.Skipped.TryGetValue(what, out int n); s.Skipped[what] = n + 1; }

    // ------------------------------------------------------------------ Struktur

    IEnumerable<Entity> Ordered(BlockRecord b)
    {
        if (b == null) return Array.Empty<Entity>();
        try
        {
            var t = b.SortEntitiesTable;
            if (t != null && t.Any())
            {
                var map = new Dictionary<ulong, ulong>();
                foreach (var x in t) if (x.Entity != null) map[x.Entity.Handle] = x.SortHandle;
                if (map.Count > 0) return b.Entities.OrderBy(e => map.TryGetValue(e.Handle, out var h) ? h : e.Handle).ToList();
            }
        }
        catch { }
        return b.Entities;
    }

    void Block(BlockRecord b, Ctx c)
    {
        foreach (var e in Ordered(b)) Entity(e, c);
    }

    void Entity(Entity e, Ctx c)
    {
        if (e == null || e.IsInvisible) return;
        if (c.Frozen != null && LayerOf(e, c) is Layer fl && c.Frozen.Contains(fl.Name)) return;
        try { Convert(e, c); }
        catch (Exception x) when (x is not OutOfMemoryException) { Skip(Nice(e)); }
    }

    static string Nice(Entity e) => e switch
    {
        Solid3D or Region or CadBody => "3D-Körper (" + e.ObjectName + ")",
        RasterImage => "Bild (nur Rahmen)",
        PdfUnderlay => "PDF-Hintergrund",
        Ole2Frame => "OLE-Objekt",
        _ => e.ObjectName
    };

    static M3 Ocs(XYZ n) => M3.Ocs(n.X, n.Y, n.Z);
    static P2 At(in M3 m, XYZ p) => m.Apply(p.X, p.Y, p.Z);

    void Convert(Entity e, Ctx c)
    {
        switch (e)
        {
            case Insert ins: Insert(ins, c); return;
            case Dimension d:
                var blk = d.Block;
                if (blk == null || blk.Entities.Count == 0) { try { d.UpdateBlock(); blk = d.Block; } catch { } }
                if (blk == null) { Skip("Bemassung ohne Darstellung"); return; }
                var dc = Sub(d, c, c.M); dc.InDim = true;
                Block(blk, dc);
                return;
            case Line l:
                Line(Style(l, c, "Linie"), new[] { At(c.M, l.StartPoint), At(c.M, l.EndPoint) }, false, c);
                return;
            case Arc a: Curve(Style(a, c, "Bogen"), c, c.M * Ocs(a.Normal), a.Center, a.Radius, a.StartAngle, Sweep(a.StartAngle, a.EndAngle)); return;
            case Circle k: Curve(Style(k, c, "Kreis"), c, c.M * Ocs(k.Normal), k.Center, k.Radius, 0, Geo.Tau); return;
            case Ellipse el:
            {
                var n = el.Normal; var mj = el.MajorAxisEndPoint;
                double nl = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z); if (nl == 0) { n = XYZ.AxisZ; nl = 1; }
                double nx = n.X / nl, ny = n.Y / nl, nz = n.Z / nl, r = el.RadiusRatio;
                double vx = (ny * mj.Z - nz * mj.Y) * r, vy = (nz * mj.X - nx * mj.Z) * r, vz = (nx * mj.Y - ny * mj.X) * r;
                var p = Style(el, c, "Ellipse"); p.Kind = PrimKind.Arc;
                p.Pts = new[] { At(c.M, el.Center), c.M.Vec(mj.X, mj.Y, mj.Z), c.M.Vec(vx, vy, vz) };
                p.A0 = el.StartParameter; p.Sweep = Sweep(el.StartParameter, el.EndParameter);
                Add(p, c); return;
            }
            case LwPolyline lw: Poly(lw, c); return;
            case Polyline2D p2: Poly2D(p2, c); return;
            case PolyfaceMesh pf:
            {
                var st = Style(pf, c, "Netz", false);
                var v = pf.Vertices.Select(x => At(c.M, x.Location)).ToArray();
                foreach (var f in pf.Faces)
                {
                    int[] ix = { f.Index1, f.Index2, f.Index3, f.Index4 };
                    int cnt = ix.Count(i => i != 0);
                    for (int i = 0; i < cnt; i++)
                    {
                        int a = ix[i], b = Math.Abs(ix[(i + 1) % cnt]);
                        if (a > 0 && a <= v.Length && b > 0 && b <= v.Length) Line(st, new[] { v[a - 1], v[b - 1] }, false, c);
                    }
                }
                return;
            }
            case PolygonMesh pm:
            {
                var st = Style(pm, c, "Netz", false);
                var v = pm.Vertices.Select(x => At(c.M, x.Location)).ToArray();
                int m = pm.MVertexCount, n = pm.NVertexCount;
                for (int i = 0; i < m; i++) if ((i + 1) * n <= v.Length) Line(st, v.Skip(i * n).Take(n), pm.Flags.HasFlag(PolylineFlags.ClosedPolygonMeshInN), c);
                for (int j = 0; j < n; j++) { int jj = j; Line(st, Enumerable.Range(0, m).Select(i => i * n + jj).Where(i => i < v.Length).Select(i => v[i]), pm.Flags.HasFlag(PolylineFlags.ClosedPolylineOrClosedPolygonMeshInM), c); }
                return;
            }
            case Mesh me when me.Faces.Count > 0:
            {
                var st = Style(me, c, "Netz", false);
                var v = me.Vertices.Select(x => At(c.M, x)).ToArray();
                var seen = new HashSet<(int, int)>();
                foreach (var f in me.Faces)
                    for (int i = 0; i < f.Length; i++)
                    {
                        int a = f[i], b = f[(i + 1) % f.Length];
                        if (a < 0 || b < 0 || a >= v.Length || b >= v.Length || !seen.Add((Math.Min(a, b), Math.Max(a, b)))) continue;
                        Line(st, new[] { v[a], v[b] }, false, c);
                    }
                return;
            }
            case IPolyline any:
                Line(Style(e, c, "Polylinie"), any.Vertices.Select(x => { var q = x.Location.Convert<XYZ>(); return At(c.M, q); }), any.IsClosed, c);
                return;
            case Spline sp: SplineOf(sp, c); return;
            case AttributeDefinition ad when c.Depth > 0: return; // im Block nur Platzhalter
            case AttributeBase ab when ab.MText != null && !string.IsNullOrEmpty(ab.MText.Value): MTextOf(ab.MText, c, ab); return;
            case TextEntity t: TextOf(t, c, t is AttributeDefinition d2 && string.IsNullOrEmpty(t.Value) ? d2.Tag : t.Value); return;
            case MText mt: MTextOf(mt, c, mt); return;
            case Hatch h: HatchOf(h, c); return;
            case Solid so:
            {
                var m = c.M * Ocs(so.Normal);
                var p = Style(so, c, "Fläche", false); p.Kind = PrimKind.Fill;
                p.Pts = so.ThirdCorner.Equals(so.FourthCorner)
                    ? new[] { At(m, so.FirstCorner), At(m, so.SecondCorner), At(m, so.ThirdCorner) }
                    : new[] { At(m, so.FirstCorner), At(m, so.SecondCorner), At(m, so.FourthCorner), At(m, so.ThirdCorner) };
                Add(p, c); return;
            }
            case Face3D f3:
            {
                var st = Style(f3, c, "3D-Fläche", false);
                var v = new[] { At(c.M, f3.FirstCorner), At(c.M, f3.SecondCorner), At(c.M, f3.ThirdCorner), At(c.M, f3.FourthCorner) };
                for (int i = 0; i < 4; i++) if (((int)f3.Flags & (1 << i)) == 0 && v[i].Dist(v[(i + 1) % 4]) > 0) Line(st, new[] { v[i], v[(i + 1) % 4] }, false, c);
                return;
            }
            case Point when c.InDim: return; // Definitionspunkte der Bemassung
            case Point pt:
            {
                var p = Style(pt, c, "Punkt", false); p.Kind = PrimKind.Point; p.Pts = new[] { At(c.M, pt.Location) };
                Add(p, c); return;
            }
            case Ray ry: rays.Add((At(c.M, ry.StartPoint), c.M.Vec(ry.Direction.X, ry.Direction.Y, ry.Direction.Z), false, Style(ry, c, "Strahl"))); return;
            case XLine xl: rays.Add((At(c.M, xl.FirstPoint), c.M.Vec(xl.Direction.X, xl.Direction.Y, xl.Direction.Z), true, Style(xl, c, "Konstruktionslinie"))); return;
            case Leader ld: LeaderOf(ld, c); return;
            case MultiLeader ml: MLeaderOf(ml, c); return;
            case MLine mn: MLineOf(mn, c); return;
            case Viewport: return;
            case CadWipeoutBase w: Wipe(w, c); return;
            case ModelerGeometry g when g.Wires.Count > 0:
            {
                var st = Style(g, c, "3D-Körper", false);
                foreach (var w in g.Wires)
                {
                    if (w.Points.Count < 2) continue;
                    var m = c.M;
                    if (w.ApplyTransformPresent)
                    {
                        double k = w.Scale == 0 ? 1 : w.Scale;
                        m *= new M3 { A = w.XAxis.X * k, D = w.XAxis.Y * k, G = w.XAxis.Z * k, B = w.YAxis.X * k, E = w.YAxis.Y * k, H = w.YAxis.Z * k, C = w.ZAxis.X * k, F = w.ZAxis.Y * k, I = w.ZAxis.Z * k, X = w.Translation.X, Y = w.Translation.Y, Z = w.Translation.Z };
                    }
                    Line(st, w.Points.Select(q => At(m, q)), false, c);
                }
                return;
            }
        }
        if (e.HasProxyGeometries) { Proxy(e, c); return; }
        Skip(Nice(e));
    }

    static double Sweep(double a, double b)
    {
        double w = (b - a) % Geo.Tau;
        if (w <= 1e-9) w += Geo.Tau;
        return w;
    }

    Ctx Sub(Entity e, Ctx c, M3 m)
    {
        if (c.Depth > 24) throw new InvalidOperationException("Block verschachtelt sich selbst");
        var l = LayerOf(e, c);
        return new Ctx
        {
            M = m, Layer0 = l, Color = ColorOf(Own(e), l, c), Weight = WeightOf(e.LineWeight, l, c), Dash = DashOf(e, l, c),
            Clip = c.Clip, Keep = c.Keep, Frozen = c.Frozen, Depth = c.Depth + 1
        };
    }

    void Insert(Insert ins, Ctx c)
    {
        if (ins.Block != null)
        {
            var bp = ins.Block.BlockEntity?.BasePoint ?? XYZ.Zero;
            var ocs = c.M * Ocs(ins.Normal);
            var rot = M3.RotZ(ins.Rotation);
            var inner = M3.Scale(ins.XScale, ins.YScale, ins.ZScale) * M3.Move(-bp.X, -bp.Y, -bp.Z);
            int rows = Math.Max(1, (int)ins.RowCount), cols = Math.Max(1, (int)ins.ColumnCount);
            if (ins is TableEntity) rows = cols = 1;
            for (int r = 0; r < rows; r++)
                for (int k = 0; k < cols; k++)
                {
                    var m = ocs * M3.Move(ins.InsertPoint.X, ins.InsertPoint.Y, ins.InsertPoint.Z) * rot * M3.Move(k * ins.ColumnSpacing, r * ins.RowSpacing, 0) * inner;
                    Block(ins.Block, Sub(ins, c, m));
                }
            if (ins.Block.IsUnloaded) Skip("Externe Referenz nicht geladen: " + ins.Block.Name);
        }
        foreach (var a in ins.Attributes)
        {
            if (a.Flags.HasFlag(AttributeFlags.Hidden)) continue;
            var ac = Sub(ins, c, c.M);
            Entity(a, ac);
        }
    }

    void Curve(Prim p, Ctx c, M3 m, XYZ center, double r, double a0, double sweep)
    {
        p.Kind = PrimKind.Arc;
        p.Pts = new[] { At(m, center), m.Vec(r, 0), m.Vec(0, r) };
        p.A0 = a0; p.Sweep = sweep;
        Add(p, c);
    }

    // ------------------------------------------------------------------ Polylinien

    void Poly(LwPolyline lw, Ctx c)
    {
        var v = lw.Vertices;
        if (v.Count == 0) return;
        var m = c.M * Ocs(lw.Normal);
        PolyPath(Style(lw, c, lw.IsClosed ? "Polylinie, geschlossen" : "Polylinie"), c, m, lw.Elevation, lw.IsClosed, lw.ConstantWidth,
            v.Select(x => (new P2(x.Location.X, x.Location.Y), x.Bulge, x.StartWidth, x.EndWidth)).ToList());
    }

    void Poly2D(Polyline2D p, Ctx c)
    {
        var m = c.M * Ocs(p.Normal);
        var v = p.Vertices.Where(x => !x.Flags.HasFlag(VertexFlags.SplineFrameControlPoint)).ToList();
        if (v.Count == 0) return;
        double w = p.StartWidth == p.EndWidth ? p.StartWidth : 0;
        PolyPath(Style(p, c, p.IsClosed ? "Polylinie, geschlossen" : "Polylinie"), c, m, p.Elevation, p.IsClosed, 0,
            v.Select(x => (new P2(x.Location.X, x.Location.Y), x.Bulge, x.StartWidth > 0 ? x.StartWidth : w, x.EndWidth > 0 ? x.EndWidth : x.StartWidth > 0 ? 0 : w)).ToList());
    }

    void PolyPath(Prim st, Ctx c, M3 m, double z, bool closed, double cw, List<(P2 p, double b, double w0, double w1)> v)
    {
        double size = m.Size;
        bool varies = cw <= 0 && v.Any(x => x.w0 > 0 || x.w1 > 0) && !(v.All(x => Math.Abs(x.w0 - v[0].w0) < 1e-9 && Math.Abs(x.w1 - v[0].w0) < 1e-9));
        if (cw <= 0 && !varies) cw = v[0].w0;
        int n = v.Count, segs = closed ? n : n - 1;
        if (varies) // Pfeilspitzen und Ähnliches: jedes Stück als Fläche
        {
            for (int i = 0; i < segs; i++)
            {
                var a = v[i]; var b = v[(i + 1) % n];
                var l = new List<P2> { a.p }; Geo.AddBulge(l, a.p, b.p, a.b);
                if (a.w0 <= 0 && a.w1 <= 0) { Line(st, l.Select(q => m.Apply(q.X, q.Y, z)), false, c); continue; }
                var left = new List<P2>(); var right = new List<P2>();
                for (int k = 0; k < l.Count; k++)
                {
                    P2 d = l[Math.Min(k + 1, l.Count - 1)] - l[Math.Max(k - 1, 0)];
                    double len = d.Len; if (len < 1e-12) continue;
                    double w = (a.w0 + (a.w1 - a.w0) * k / Math.Max(1, l.Count - 1)) / 2;
                    P2 no = new(-d.Y / len * w, d.X / len * w);
                    left.Add(l[k] + no); right.Add(l[k] - no);
                }
                right.Reverse(); left.AddRange(right);
                if (left.Count < 3) continue;
                var f = Copy(st); f.Kind = PrimKind.Fill; f.Dash = null; f.Pts = left.Select(q => m.Apply(q.X, q.Y, z)).ToArray();
                Add(f, c);
            }
            return;
        }
        var pts = new List<P2> { v[0].p };
        for (int i = 0; i < segs; i++) Geo.AddBulge(pts, v[i].p, v[(i + 1) % n].p, v[i].b);
        if (closed && pts.Count > 1) pts.RemoveAt(pts.Count - 1); // letzter Punkt = erster
        // Kreis aus zwei Halbbögen: als echter Kreis, damit das Zentrum fangbar ist
        if (closed && n == 2 && Math.Abs(Math.Abs(v[0].b) - 1) < 1e-6 && Math.Abs(v[0].b - v[1].b) < 1e-6)
        {
            P2 mid = (v[0].p + v[1].p) * .5; double r = v[0].p.Dist(v[1].p) / 2;
            var k = Copy(st); k.Name = "Kreis"; k.Kind = PrimKind.Arc; k.Width = (float)(cw * size); k.Sweep = Geo.Tau;
            k.Pts = new[] { m.Apply(mid.X, mid.Y, z), m.Vec(r, 0), m.Vec(0, r) };
            if (cw <= 0) { Add(k, c); return; }
        }
        Line(st, pts.Select(q => m.Apply(q.X, q.Y, z)), closed, c, (float)(cw * size));
    }

    void SplineOf(Spline sp, Ctx c)
    {
        var st = Style(sp, c, "Spline");
        if (sp.ControlPoints.Count == 0 && sp.FitPoints.Count > 1)
        {
            try { sp.UpdateFromFitPoints(); } catch { }
            if (sp.ControlPoints.Count == 0) { Line(st, sp.FitPoints.Select(q => At(c.M, q)), sp.IsClosed, c); return; }
        }
        int n = Math.Clamp(sp.ControlPoints.Count * 10, 24, 2000);
        var l = Nurbs(sp.ControlPoints, sp.Weights, sp.Knots, sp.Degree, n);
        if (l == null && sp.TryPolygonalVertexes(n, out var pts)) l = pts;
        if (l == null || l.Count < 2) l = sp.ControlPoints;
        Line(st, l.Select(q => At(c.M, q)), false, c);
    }

    /// <summary>De-Boor-Auswertung; null, wenn der Knotenvektor nicht passt.</summary>
    static List<XYZ> Nurbs(List<XYZ> cp, List<double> w, List<double> u, int p, int n)
    {
        if (p < 1 || cp.Count <= p || u.Count != cp.Count + p + 1) return null;
        bool rat = w.Count == cp.Count && w.All(x => x > 0);
        double a = u[p], b = u[cp.Count];
        if (!(b > a)) return null;
        var o = new List<XYZ>(n + 1);
        var d = new double[p + 1, 4];
        for (int i = 0; i <= n; i++)
        {
            double t = a + (b - a) * i / n;
            int k = p;
            while (k < cp.Count - 1 && t >= u[k + 1]) k++;
            for (int j = 0; j <= p; j++)
            {
                var q = cp[j + k - p]; double g = rat ? w[j + k - p] : 1;
                d[j, 0] = q.X * g; d[j, 1] = q.Y * g; d[j, 2] = q.Z * g; d[j, 3] = g;
            }
            for (int r = 1; r <= p; r++)
                for (int j = p; j >= r; j--)
                {
                    double den = u[j + 1 + k - r] - u[j + k - p], al = den == 0 ? 0 : (t - u[j + k - p]) / den;
                    for (int x = 0; x < 4; x++) d[j, x] = (1 - al) * d[j - 1, x] + al * d[j, x];
                }
            double g2 = d[p, 3]; if (g2 == 0) return null;
            o.Add(new XYZ(d[p, 0] / g2, d[p, 1] / g2, d[p, 2] / g2));
        }
        return o;
    }

    // ------------------------------------------------------------------ Text

    void Text(Prim st, Ctx c, string t, P2 at, P2 u, P2 v, float ha, VAlign va)
    {
        if (string.IsNullOrWhiteSpace(t) || v.Len <= 0 || u.Len <= 0) return;
        var p = Copy(st); p.Kind = PrimKind.Text; p.Dash = null; p.Text = t; p.Pts = new[] { at, u, v }; p.HA = ha; p.VA = va;
        Add(p, c);
    }

    void TextOf(TextEntity t, Ctx c, string value)
    {
        var m = c.M * Ocs(t.Normal);
        var h = t.HorizontalAlignment; var va = t.VerticalAlignment;
        string s0 = CadText.Plain(value);
        double wf = t.WidthFactor > 0 ? t.WidthFactor : 1, rot = t.Rotation, hgt = t.Height;
        XYZ at = t.InsertPoint; float ha = 0; VAlign v = VAlign.Baseline;
        if (h is TextHorizontalAlignment.Fit or TextHorizontalAlignment.Aligned)
        {
            double dx = t.AlignmentPoint.X - t.InsertPoint.X, dy = t.AlignmentPoint.Y - t.InsertPoint.Y, len = Math.Sqrt(dx * dx + dy * dy), w = Scene.TextWidth(s0);
            if (len > 0 && w > 0)
            {
                rot = Math.Atan2(dy, dx);
                if (h == TextHorizontalAlignment.Fit) wf = len / (w * hgt); else { hgt = len / (w * wf); }
            }
        }
        else if (h != TextHorizontalAlignment.Left || va != TextVerticalAlignmentType.Baseline)
        {
            at = t.AlignmentPoint;
            ha = h is TextHorizontalAlignment.Center or TextHorizontalAlignment.Middle ? .5f : h == TextHorizontalAlignment.Right ? 1 : 0;
            v = h == TextHorizontalAlignment.Middle ? VAlign.Middle : va switch { TextVerticalAlignmentType.Middle => VAlign.Middle, TextVerticalAlignmentType.Top => VAlign.Top, TextVerticalAlignmentType.Bottom => VAlign.Bottom, _ => VAlign.Baseline };
        }
        double cs = Math.Cos(rot), sn = Math.Sin(rot);
        double sx = t.Mirror.HasFlag(TextMirrorFlag.Backward) ? -1 : 1, sy = t.Mirror.HasFlag(TextMirrorFlag.UpsideDown) ? -1 : 1;
        double ob = Math.Tan(Math.Clamp(t.ObliqueAngle, -1.4, 1.4));
        P2 u = m.Vec(cs * hgt * wf * sx, sn * hgt * wf * sx), up = m.Vec((-sn + ob * cs) * hgt * sy, (cs + ob * sn) * hgt * sy);
        Text(Style(t, c, "Text", false), c, s0, At(m, at), u, up, ha, v);
    }

    void MTextOf(MText t, Ctx c, Entity styled)
    {
        var dir = t.AlignmentPoint;
        double rot = Math.Abs(dir.X) + Math.Abs(dir.Y) > 1e-12 ? Math.Atan2(dir.Y, dir.X) : t.Rotation;
        // InsertPoint und Richtung liegen in Weltkoordinaten; die Normale spiegelt nur den Aufwärtsvektor
        double flip = t.Normal.Z < 0 ? -1 : 1;
        var st = Style(styled, c, "Text", false);
        double wf = t.Style?.Width is double sw and > 0 ? sw : 1;
        Paragraph(st, c, t.Value, t.InsertPoint, rot, flip, t.Height, t.RectangleWidth, t.LineSpacing, (int)t.AttachmentPoint, wf);
    }

    void Paragraph(Prim st, Ctx c, string value, XYZ ins, double rot, double flip, double hgt, double width, double spacing, int attach, double wf)
    {
        var rows = CadText.Rows(value, hgt, width, wf);
        if (attach < 1 || attach > 9) attach = 1;
        int col = (attach - 1) % 3, line = (attach - 1) / 3;
        if (spacing <= 0) spacing = 1;
        // Grundlinien: erste Zeile hängt mit der Versalhöhe am oberen Rand
        double y = 0; var ys = new double[rows.Count];
        for (int i = 0; i < rows.Count; i++) { y -= i == 0 ? rows[0].H : rows[i].H * 5 / 3 * spacing; ys[i] = y; }
        double shift = line == 0 ? 0 : line == 1 ? -y / 2 : -y;
        double cs = Math.Cos(rot), sn = Math.Sin(rot);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            double w = 0; foreach (var x in r.Runs) w += Scene.TextWidth(x.Text) * x.H * wf;
            int al = r.Align ?? col;
            double left = col == 0 ? 0 : col == 1 ? -width / 2 : -width;
            double px = width > 0 ? left + (al == 0 ? 0 : al == 1 ? width / 2 - w / 2 : width - w) : col == 0 ? 0 : col == 1 ? -w / 2 : -w;
            double py = ys[i] + shift;
            foreach (var x in r.Runs)
            {
                P2 at = c.M.Apply(ins.X + cs * px - sn * py * flip, ins.Y + sn * px + cs * py * flip, ins.Z);
                var p = st;
                if (x.Rgb != null || x.Aci != null) { p = Copy(st); p.Color = x.Rgb is int g ? unchecked((int)0xFF000000) | g : x.Aci is > 0 and < 256 ? Argb(new Color((short)x.Aci.Value)) : st.Color; }
                Text(p, c, x.Text, at, c.M.Vec(cs * x.H * wf, sn * x.H * wf), c.M.Vec(-sn * x.H * flip, cs * x.H * flip), 0, VAlign.Baseline);
                px += Scene.TextWidth(x.Text) * x.H * wf;
            }
        }
    }

    // ------------------------------------------------------------------ Schraffur

    void HatchOf(Hatch h, Ctx c)
    {
        var m = c.M * Ocs(h.Normal);
        var rings = new List<List<P2>>();
        foreach (var path in h.Paths)
        {
            var r = Ring(path);
            if (r.Count > 2) rings.Add(r);
        }
        if (rings.Count == 0) return;
        var st = Style(h, c, "Schraffur", false);
        bool grad = h.GradientColor != null && h.GradientColor.Enabled;
        if (h.IsSolid || grad || h.Pattern == null || h.Pattern.Lines.Count == 0)
        {
            var f = Copy(st); f.Kind = PrimKind.Fill; f.Name = "Fläche";
            f.Starts = new int[rings.Count];
            var all = new List<P2>();
            for (int i = 0; i < rings.Count; i++) { f.Starts[i] = all.Count; foreach (var q in rings[i]) all.Add(m.Apply(q.X, q.Y, h.Elevation)); }
            f.Pts = all.ToArray();
            if (h.Transparency.Value is > 0 and <= 90 && (f.Color >> 24) != 0) f.Color = (f.Color & 0xFFFFFF) | ((255 - h.Transparency.Value * 255 / 100) << 24);
            Add(f, c);
            return;
        }
        int budget = 60000;
        foreach (var l in h.Pattern.Lines)
        {
            double len = 0; foreach (var d in l.DashLengths) len += Math.Abs(d);
            foreach (var (a, b) in Hatching(rings, l.Angle, new P2(l.BasePoint.X, l.BasePoint.Y), new P2(l.Offset.X, l.Offset.Y)))
            {
                P2 dir = b - a; double sl = dir.Len; if (sl < 1e-12) continue; dir *= 1 / sl;
                if (len <= 0 || l.DashLengths.Count == 0) { if (--budget < 0) break; Line(st, new[] { m.Apply(a.X, a.Y, h.Elevation), m.Apply(b.X, b.Y, h.Elevation) }, false, c); continue; }
                // Strichphase zählt ab dem Basispunkt der jeweiligen Reihe
                P2 o = a; double pos = 0, ph = (rowPhase % len + len) % len;
                int j = 0; while (j < l.DashLengths.Count - 1 && ph >= Math.Abs(l.DashLengths[j])) { ph -= Math.Abs(l.DashLengths[j]); j++; }
                while (pos < sl - 1e-12)
                {
                    double left = Math.Max(0, Math.Abs(l.DashLengths[j]) - ph), to = Math.Min(sl, pos + left);
                    if (l.DashLengths[j] >= 0)
                    {
                        if (--budget < 0) break;
                        P2 p = o + dir * pos, q = o + dir * (l.DashLengths[j] == 0 ? pos + len * .02 : to);
                        Line(st, new[] { m.Apply(p.X, p.Y, h.Elevation), m.Apply(q.X, q.Y, h.Elevation) }, false, c);
                    }
                    pos = to; ph = 0; j = (j + 1) % l.DashLengths.Count;
                }
            }
            if (budget < 0) { Skip("Schraffur sehr dicht, nur teilweise gezeichnet"); break; }
        }
    }

    double rowPhase; // Abstand des Stückanfangs vom Basispunkt der Reihe

    IEnumerable<(P2, P2)> Hatching(List<List<P2>> rings, double angle, P2 bp, P2 off)
    {
        P2 d = new(Math.Cos(angle), Math.Sin(angle)), n = new(-d.Y, d.X);
        double step = P2.Dot(off, n), along = P2.Dot(off, d), lo = double.MaxValue, hi = double.MinValue;
        foreach (var r in rings) foreach (var p in r) { double q = P2.Dot(p - bp, n); lo = Math.Min(lo, q); hi = Math.Max(hi, q); }
        if (Math.Abs(step) < 1e-12) yield break;
        double k0 = lo / step, k1 = hi / step; if (k0 > k1) (k0, k1) = (k1, k0);
        if (k1 - k0 > 20000) yield break;
        // Kanten nach Reihen einsortieren, statt jede Reihe gegen jede Kante zu prüfen
        int first = (int)Math.Ceiling(k0 - 1e-9), last = (int)Math.Floor(k1 + 1e-9);
        if (last < first) yield break;
        var hits = new List<double>[last - first + 1];
        foreach (var r in rings)
            for (int i = 0; i < r.Count; i++)
            {
                P2 a = r[i] - bp, b = r[(i + 1) % r.Count] - bp;
                double qa = P2.Dot(a, n) / step, qb = P2.Dot(b, n) / step;
                if (qa == qb) continue;
                double lo2 = Math.Min(qa, qb), hi2 = Math.Max(qa, qb);
                for (int k = Math.Max(first, (int)Math.Ceiling(lo2)); k <= last && k < hi2; k++) // halboffen: Ecke zählt einmal
                    (hits[k - first] ??= new()).Add(P2.Dot(a, d) + (P2.Dot(b, d) - P2.Dot(a, d)) * (k - qa) / (qb - qa));
            }
        for (int k = first; k <= last; k++)
        {
            var t = hits[k - first]; if (t == null) continue;
            t.Sort();
            P2 o = bp + n * (k * step);
            for (int i = 0; i + 1 < t.Count; i += 2)
            {
                rowPhase = t[i] - k * along;
                yield return (o + d * t[i], o + d * t[i + 1]);
            }
        }
    }

    static List<P2> Ring(Hatch.BoundaryPath path)
    {
        var parts = new List<List<P2>>();
        foreach (var e in path.Edges)
        {
            var l = new List<P2>();
            switch (e)
            {
                case Hatch.BoundaryPath.Polyline pl:
                    var v = pl.Vertices; if (v.Count == 0) break;
                    l.Add(new P2(v[0].X, v[0].Y));
                    for (int i = 0; i < v.Count; i++) { var a = v[i]; var b = v[(i + 1) % v.Count]; Geo.AddBulge(l, new P2(a.X, a.Y), new P2(b.X, b.Y), a.Z); }
                    if (l.Count > 1) l.RemoveAt(l.Count - 1);
                    return l;
                case Hatch.BoundaryPath.Line ln: l.Add(new P2(ln.Start.X, ln.Start.Y)); l.Add(new P2(ln.End.X, ln.End.Y)); break;
                case Hatch.BoundaryPath.Arc a: ArcEdge(l, a.Center, new P2(a.Radius, 0), 1, a.StartAngle, a.EndAngle, a.CounterClockWise); break;
                case Hatch.BoundaryPath.Ellipse a: ArcEdge(l, a.Center, new P2(a.MajorAxisEndPoint.X, a.MajorAxisEndPoint.Y), a.RadiusRatio, a.StartAngle, a.EndAngle, a.CounterClockWise); break;
                case Hatch.BoundaryPath.Spline sp:
                    var w = sp.IsRational ? sp.ControlPoints.Select(q => q.Z).ToList() : new List<double>();
                    var pts = Nurbs(sp.ControlPoints.Select(q => new XYZ(q.X, q.Y, 0)).ToList(), w, sp.Knots, sp.Degree, Math.Clamp(sp.ControlPoints.Count * 8, 16, 800));
                    if (pts != null) foreach (var q in pts) l.Add(new P2(q.X, q.Y));
                    else foreach (var q in sp.ControlPoints) l.Add(new P2(q.X, q.Y));
                    break;
            }
            if (l.Count > 0) parts.Add(l);
        }
        // Kanten aneinanderhängen; einzelne können verkehrt herum gespeichert sein
        var ring = new List<P2>();
        for (int i = 0; i < parts.Count; i++)
        {
            var l = parts[i];
            if (ring.Count > 0)
            {
                if (ring[^1].Dist(l[^1]) < ring[^1].Dist(l[0])) l.Reverse();
            }
            else if (parts.Count > 1)
            {
                var nx = parts[1];
                double fwd = Math.Min(l[^1].Dist(nx[0]), l[^1].Dist(nx[^1])), rev = Math.Min(l[0].Dist(nx[0]), l[0].Dist(nx[^1]));
                if (rev < fwd) l.Reverse();
            }
            foreach (var q in l) if (ring.Count == 0 || ring[^1].Dist(q) > 0) ring.Add(q);
        }
        return ring;
    }

    static void ArcEdge(List<P2> l, XY c, P2 major, double ratio, double a0, double a1, bool ccw)
    {
        // Im Uhrzeigersinn gespeicherte Bögen führen ihre Winkel gespiegelt
        double w = a1 - a0;
        while (w <= 1e-9) w += Geo.Tau; while (w > Geo.Tau + 1e-9) w -= Geo.Tau;
        P2 minor = new P2(-major.Y, major.X) * ratio;
        int n = Math.Max(4, (int)(w / Geo.Tau * 120));
        for (int i = 0; i <= n; i++)
        {
            double t = a0 + w * i / n; if (!ccw) t = -t;
            l.Add(new P2(c.X, c.Y) + major * Math.Cos(t) + minor * Math.Sin(t));
        }
    }

    // ------------------------------------------------------------------ Führungslinien, Multilinien, Sonstiges

    void Arrow(Prim st, Ctx c, P2 tip, P2 from, double size)
    {
        P2 d = from - tip; double l = d.Len;
        if (l < 1e-12 || size <= 0) return;
        d *= size / l;
        P2 n = new(-d.Y / 6, d.X / 6);
        var f = Copy(st); f.Kind = PrimKind.Fill; f.Dash = null; f.Name = "Pfeil"; f.Pts = new[] { tip, tip + d + n, tip + d - n };
        Add(f, c);
    }

    void LeaderOf(Leader ld, Ctx c)
    {
        if (ld.Vertices.Count < 2) return;
        var st = Style(ld, c, "Führungslinie");
        var p = ld.Vertices.Select(q => At(c.M, q)).ToArray();
        Line(st, p, false, c);
        double k = ld.Style?.ScaleFactor is double f and > 0 ? f : 1;
        if (ld.ArrowHeadEnabled) Arrow(st, c, p[0], p[1], Math.Min((ld.Style?.ArrowSize ?? 2.5) * k * c.M.Size, p[0].Dist(p[1])));
    }

    void MLeaderOf(MultiLeader ml, Ctx c)
    {
        var d = ml.ContextData; if (d == null) { Skip(Nice(ml)); return; }
        var st = Style(ml, c, "Führungslinie");
        var l = LayerOf(ml, c);
        var ls = Copy(st); ls.Color = ColorOf(ml.LineColor, l, c);
        double arrow = (d.ArrowheadSize > 0 ? d.ArrowheadSize : ml.ArrowheadSize) * c.M.Size;
        if (ml.PathType != MultiLeaderPathType.Invisible)
            foreach (var root in d.LeaderRoots)
                foreach (var line in root.Lines)
                {
                    var p = line.Points.Select(q => At(c.M, q)).ToList();
                    if (p.Count == 0) continue;
                    var cp = At(c.M, root.ConnectionPoint);
                    p.Add(cp);
                    if (ml.EnableDogleg && root.LandingDistance > 0) p.Add(cp + c.M.Vec(root.Direction.X, root.Direction.Y, root.Direction.Z) * root.LandingDistance);
                    Line(ls, p, false, c);
                    Arrow(ls, c, p[0], p[1], arrow);
                }
        if (d.HasTextContents && !string.IsNullOrEmpty(d.TextLabel))
        {
            var ts = Copy(st); ts.Name = "Text"; ts.Color = ColorOf(d.TextColor, l, c);
            int col = d.TextAttachmentPoint switch { TextAttachmentPointType.Center => 2, TextAttachmentPointType.Right => 3, _ => 1 };
            double rot = Math.Atan2(d.Direction.Y, d.Direction.X); if (d.Direction.X == 0 && d.Direction.Y == 0) rot = d.TextRotation;
            Paragraph(ts, c, d.TextLabel, d.TextLocation, rot, 1, d.TextHeight > 0 ? d.TextHeight : 2.5, d.BoundaryWidth, d.LineSpacingFactor, col, d.TextStyle?.Width is double w and > 0 ? w : 1);
        }
        if (d.HasContentsBlock && d.BlockContent != null)
        {
            var bp = d.BlockContent.BlockEntity?.BasePoint ?? XYZ.Zero; var at = d.BlockContentLocation; var k = d.BlockContentScale;
            var m = c.M * Ocs(d.BlockContentNormal) * M3.Move(at.X, at.Y, at.Z) * M3.RotZ(d.BlockContentRotation) * M3.Scale(k.X == 0 ? 1 : k.X, k.Y == 0 ? 1 : k.Y, k.Z == 0 ? 1 : k.Z) * M3.Move(-bp.X, -bp.Y, -bp.Z);
            Block(d.BlockContent, Sub(ml, c, m));
        }
    }

    void MLineOf(MLine mn, Ctx c)
    {
        var st = Style(mn, c, "Multilinie");
        var el = mn.Style?.Elements.ToList();
        int n = mn.Vertices.Count == 0 ? 0 : mn.Vertices.Max(v => v.Segments.Count);
        for (int i = 0; i < n; i++)
        {
            var pts = new List<P2>();
            foreach (var v in mn.Vertices)
            {
                double o = i < v.Segments.Count && v.Segments[i].Parameters.Count > 0 ? v.Segments[i].Parameters[0] : 0;
                pts.Add(c.M.Apply(v.Position.X + v.Miter.X * o, v.Position.Y + v.Miter.Y * o, v.Position.Z + v.Miter.Z * o));
            }
            var p = Copy(st);
            if (el != null && i < el.Count && mn.Color.IsByLayer) p.Color = ColorOf(el[i].Color, LayerOf(mn, c), c);
            Line(p, pts, mn.Flags.HasFlag(MLineFlags.Closed), c);
        }
    }

    void Wipe(CadWipeoutBase w, Ctx c)
    {
        var b = w.ClipBoundaryVertices; var size = w.Size;
        double sx = w is Wipeout ? 1 : size.X, sy = w is Wipeout ? 1 : size.Y;
        // Rand in Pixelkoordinaten, y nach unten, Ursprung (-0.5, -0.5) links oben
        P2 Px(double x, double y)
        {
            double u = x + .5, v = (w is Wipeout ? 1 : size.Y) - (y + .5);
            return c.M.Apply(w.InsertPoint.X + w.UVector.X * u + w.VVector.X * v, w.InsertPoint.Y + w.UVector.Y * u + w.VVector.Y * v, w.InsertPoint.Z);
        }
        List<P2> pts;
        if (b.Count == 2) pts = new() { Px(b[0].X, b[0].Y), Px(b[1].X, b[0].Y), Px(b[1].X, b[1].Y), Px(b[0].X, b[1].Y) };
        else if (b.Count > 2) pts = b.Select(q => Px(q.X, q.Y)).ToList();
        else pts = new() { Px(-.5, -.5), Px(sx - .5, -.5), Px(sx - .5, sy - .5), Px(-.5, sy - .5) };
        if (pts.Count > 3 && pts[0].Dist(pts[^1]) < 1e-9) pts.RemoveAt(pts.Count - 1); // DXF wiederholt den ersten Punkt am Schluss
        if (w is Wipeout)
        {
            var f = Style(w, c, "Abdeckung", false); f.Kind = PrimKind.Fill; f.Color = Scene.Bg; f.Pts = pts.ToArray();
            Add(f, c);
        }
        else { Line(Style(w, c, "Bildrahmen", false), pts, true, c); Skip("Bild (nur Rahmen)"); }
    }

    /// <summary>Ersatzdarstellung, die Fachaufsätze (z. B. AutoCAD Architecture: Wände, Türen) mitspeichern.</summary>
    void Proxy(Entity e, Ctx c)
    {
        var st = Style(e, c, "Fachobjekt"); int before = s.Prims.Count; bool fill = false;
        var ms = new Stack<M3>(); var m = c.M;
        void Txt(XYZ at, XYZ dir, XYZ n, double h, double wf, string t)
        {
            double r = Math.Atan2(dir.Y, dir.X); if (wf <= 0) wf = 1;
            Text(st, c, CadText.Plain(t), At(m, at), m.Vec(Math.Cos(r) * h * wf, Math.Sin(r) * h * wf), m.Vec(-Math.Sin(r) * h, Math.Cos(r) * h), 0, VAlign.Baseline);
        }
        void Poly(IEnumerable<XYZ> pts, bool closed)
        {
            var a = pts.Select(q => At(m, q)).ToArray();
            if (closed && fill && a.Length > 2) { var f = Copy(st); f.Kind = PrimKind.Fill; f.Dash = null; f.Pts = a; Add(f, c); }
            else Line(st, a, closed, c);
        }
        foreach (var g in e.ProxyGeometries)
            switch (g)
            {
                case ProxyPushModelTransform t: ms.Push(m); m *= Mat(t.TransformationMatrix); break;
                case ProxyPushModelTransform2 t: ms.Push(m); m *= Mat(t.TransformationMatrix); break;
                case ProxyPopModelTransform: if (ms.Count > 0) m = ms.Pop(); break;
                case ProxySubentColor k: st = Copy(st); st.Color = k.ColorIndex is > 0 and < 256 ? Argb(new Color((short)k.ColorIndex)) : Style(e, c, "").Color; break;
                case ProxySubentTrueColor k: st = Copy(st); st.Color = ColorOf(k.Color, LayerOf(e, c), c); break;
                case ProxySubentFillon k: fill = k.IsOn; break;
                case ProxyCircle k: Curve(Copy(st), c, m * Ocs(k.Normal), Un(k.Center, k.Normal), k.Radius, 0, Geo.Tau); break;
                case ProxyCircularArc k:
                {
                    var o = Ocs(k.Normal); // Startrichtung ins Objektsystem zurückdrehen
                    var v = Un(k.StartVectorDirection, k.Normal);
                    Curve(Copy(st), c, m * o, Un(k.Center, k.Normal), k.Radius, Math.Atan2(v.Y, v.X), k.SweepAngle);
                    break;
                }
                case ProxyCirclePt3 k: Three(k.Point1, k.Point2, k.Point3, true); break;
                case ProxyCircularArc3Pt k: Three(k.Point1, k.Point2, k.Point3, false); break;
                case ProxyLwPolyine k when k.Entity != null:
                    PolyPath(st, c, m * Ocs(k.Entity.Normal), k.Entity.Elevation, k.Entity.IsClosed, k.Entity.ConstantWidth, k.Entity.Vertices.Select(x => (new P2(x.Location.X, x.Location.Y), x.Bulge, x.StartWidth, x.EndWidth)).ToList());
                    break;
                case ProxyPolygon k: Poly(k.Points, true); break;
                case ProxyPolyline k: Poly(k.Points, false); break;
                case ProxyText k: Txt(k.StartPoint, k.TextDirection, k.Normal, k.Height, k.WidthFactor, k.Text); break;
                case ProxyText2 k: Txt(k.StartPoint, k.TextDirection, k.Normal, k.Height, k.WidthFactor, k.Text); break;
                case ProxyUnicodeText k: Txt(k.StartPoint, k.TextDirection, k.Normal, k.Height, k.WidthFactor, k.Text); break;
                case ProxyUnicodeText2 k: Txt(k.StartPoint, k.TextDirection, k.Normal, k.Height, k.WidthFactor, k.Text); break;
                case ProxyShell k:
                    foreach (var f in k.Faces) Line(st, f.Where(i => i >= 0 && i < k.Vertices.Count).Select(i => At(m, k.Vertices[i])), true, c);
                    break;
                case ProxyMesh k:
                    for (int r = 0; r < k.RowCount; r++) Line(st, k.Vertices.Skip(r * k.ColumnCount).Take(k.ColumnCount).Select(q => At(m, q)), false, c);
                    for (int q = 0; q < k.ColumnCount; q++) { int qq = q; Line(st, Enumerable.Range(0, k.RowCount).Select(r => r * k.ColumnCount + qq).Where(i => i < k.Vertices.Count).Select(i => At(m, k.Vertices[i])), false, c); }
                    break;
            }
        if (s.Prims.Count == before && c.Keep == null) Skip(Nice(e));

        void Three(XYZ a, XYZ b, XYZ z, bool full)
        {
            P2 p = At(m, a), q = At(m, b), r = At(m, z);
            double d = 2 * (p.X * (q.Y - r.Y) + q.X * (r.Y - p.Y) + r.X * (p.Y - q.Y));
            if (Math.Abs(d) < 1e-12) { Line(st, new[] { p, q, r }, false, c); return; }
            double p2 = P2.Dot(p, p), q2 = P2.Dot(q, q), r2 = P2.Dot(r, r);
            P2 ce = new((p2 * (q.Y - r.Y) + q2 * (r.Y - p.Y) + r2 * (p.Y - q.Y)) / d, (p2 * (r.X - q.X) + q2 * (p.X - r.X) + r2 * (q.X - p.X)) / d);
            double rad = ce.Dist(p), t0 = Math.Atan2(p.Y - ce.Y, p.X - ce.X), t1 = Math.Atan2(r.Y - ce.Y, r.X - ce.X);
            bool ccw = P2.Cross(q - p, r - q) > 0;
            var k = Copy(st); k.Kind = PrimKind.Arc; k.Pts = new[] { ce, new P2(rad, 0), new P2(0, rad) };
            if (full) k.Sweep = Geo.Tau; else if (ccw) { k.A0 = t0; k.Sweep = Sweep(t0, t1); } else { k.A0 = t1; k.Sweep = Sweep(t1, t0); }
            Add(k, c);
        }
    }

    /// <summary>
    /// Wandelt Fachobjekte, die sich nicht als DXF schreiben lassen (Wände, Türen, Fenster …), in gewöhnliche Linien, Bögen, Flächen und Texte um.
    /// Ebene, Farbe, Linientyp und Strichstärke bleiben. Die neuen Objekte gehören noch zu keiner Zeichnung.
    /// </summary>
    public static Func<Entity, List<Entity>> Exploder(CadDocument doc)
    {
        var b = new SceneBuilder(doc);
        return e =>
        {
            b.s.Prims.Clear();
            var c = b.Root();
            try { b.Proxy(e, c); } catch (Exception x) when (x is not OutOfMemoryException) { }
            int own = b.Style(e, c, "").Color;
            return b.s.Prims.Select(p => Plain(p, e, own)).ToList();
        };
    }

    static Entity Plain(Prim p, Entity src, int own)
    {
        static XYZ At(P2 q) => new(q.X, q.Y, 0);
        Entity e;
        switch (p.Kind)
        {
            case PrimKind.Text:
                double h = p.Pts[2].Len;
                e = new TextEntity(p.Text) { InsertPoint = At(p.Pts[0]), Height = h, Rotation = Math.Atan2(p.Pts[1].Y, p.Pts[1].X), WidthFactor = p.Pts[1].Len / h };
                break;
            case PrimKind.Fill:
                var hatch = new Hatch { IsSolid = true, Pattern = HatchPattern.Solid };
                var path = new Hatch.BoundaryPath { Flags = BoundaryPathFlags.External | BoundaryPathFlags.Polyline };
                path.Edges.Add(new Hatch.BoundaryPath.Polyline(p.Pts.Select(At), true));
                hatch.Paths.Add(path); e = hatch;
                break;
            case PrimKind.Arc when p.Round:
                double r = p.Pts[1].Len, u = Math.Atan2(p.Pts[1].Y, p.Pts[1].X);
                if (p.FullArc) { e = new Circle(At(p.Pts[0]), r); break; }
                bool ccw = (P2.Cross(p.Pts[1], p.Pts[2]) > 0) == (p.Sweep > 0);
                double a = u + (P2.Cross(p.Pts[1], p.Pts[2]) > 0 ? p.A0 : -p.A0), w = Math.Abs(p.Sweep);
                if (!ccw) a -= w;
                a = (a % Geo.Tau + Geo.Tau) % Geo.Tau;
                e = new Arc(At(p.Pts[0]), r, a, (a + w) % Geo.Tau);
                break;
            default:
                var pts = p.Kind == PrimKind.Arc ? p.Flatten() : p.Pts.ToList();
                if (pts.Count == 2 && !p.Closed) { e = new Line(At(pts[0]), At(pts[1])); break; }
                var pl = new LwPolyline { IsClosed = p.Closed, ConstantWidth = p.Width };
                foreach (var q in pts) pl.Vertices.Add(new LwPolyline.Vertex(q.X, q.Y));
                e = pl;
                break;
        }
        if (src.Layer != null) e.Layer = src.Layer;
        if (src.LineType != null) e.LineType = src.LineType;
        e.LineTypeScale = src.LineTypeScale; e.LineWeight = src.LineWeight;
        e.Color = p.Color == own ? Own(src) : p.Color == Scene.Fg ? new Color(7) : new Color((byte)(p.Color >> 16), (byte)(p.Color >> 8), (byte)p.Color);
        return e;
    }

    /// <summary>Weltpunkt → Objektkoordinaten (Umkehrung der Drehung).</summary>
    static XYZ Un(XYZ p, XYZ n)
    {
        var o = Ocs(n);
        return new XYZ(o.A * p.X + o.D * p.Y + o.G * p.Z, o.B * p.X + o.E * p.Y + o.H * p.Z, o.C * p.X + o.F * p.Y + o.I * p.Z);
    }

    static M3 Mat(Matrix4 q)
    {
        var t = new Transform(q);
        XYZ o = t.ApplyTransform(XYZ.Zero, false), x = t.ApplyTransform(XYZ.AxisX, false), y = t.ApplyTransform(XYZ.AxisY, false), z = t.ApplyTransform(XYZ.AxisZ, false);
        return new M3 { A = x.X - o.X, D = x.Y - o.Y, G = x.Z - o.Z, B = y.X - o.X, E = y.Y - o.Y, H = y.Z - o.Z, C = z.X - o.X, F = z.Y - o.Y, I = z.Z - o.Z, X = o.X, Y = o.Y, Z = o.Z };
    }

    // ------------------------------------------------------------------ Layout

    void ViewOf(Viewport vp)
    {
        if (vp.RepresentsPaper || vp.Id == 1 || vp.Width <= 0 || vp.Height <= 0 || vp.ViewHeight <= 0) return;
        if (vp.Status.HasFlag(ViewportStatusFlags.ViewportOff)) return;
        double k = vp.Height / vp.ViewHeight;
        // Blickachsen der Ansicht; bei Draufsicht die Einheitsmatrix
        var v = Ocs(vp.ViewDirection);
        var inv = new M3 { A = v.A, B = v.D, C = v.G, D = v.B, E = v.E, F = v.H, G = v.C, H = v.F, I = v.I };
        var m = M3.Move(vp.Center.X, vp.Center.Y, 0) * M3.Scale(k, k, k) * M3.Move(-vp.ViewCenter.X, -vp.ViewCenter.Y, 0) * M3.RotZ(vp.TwistAngle) * inv
              * M3.Move(-vp.ViewTarget.X, -vp.ViewTarget.Y, -vp.ViewTarget.Z);
        var box = new Box { X0 = vp.Center.X - vp.Width / 2, X1 = vp.Center.X + vp.Width / 2, Y0 = vp.Center.Y - vp.Height / 2, Y1 = vp.Center.Y + vp.Height / 2 };
        s.Clips.Add(new ClipRect { Box = box, Scale = k });
        var c = Root();
        c.M = m; c.Clip = (short)(s.Clips.Count - 1); c.Keep = box;
        if (vp.FrozenLayers.Count > 0) c.Frozen = vp.FrozenLayers.Where(l => l != null).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Block(doc.ModelSpace, c);
    }

    void Rays()
    {
        if (rays.Count == 0) return;
        var b = s.Fit(); double len = Math.Max(Math.Max(b.W, b.H), 1) * 20;
        foreach (var (o, d, both, st) in rays)
        {
            double l = d.Len; if (l < 1e-12) continue;
            var p = Copy(st); p.Kind = PrimKind.Line; p.Free = true;
            // vom planen Teil her aufspannen, auch wenn der Basispunkt weit weg liegt
            double reach = len + o.Dist(b.Center);
            p.Pts = new[] { both ? o - d * (reach / l) : o, o + d * (reach / l) };
            Add(p, new Ctx());
        }
    }
}
