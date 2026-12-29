using System;
using System.Collections.Generic;

namespace Lumen.Arch;

public enum SnapType { None, End, Mid, Center, Quadrant, Cross, Near }

public readonly struct SnapHit
{
    public readonly P2 P; public readonly SnapType Type;
    public SnapHit(P2 p, SnapType t) { P = p; Type = t; }
}

public static class Snapper
{
    public static string Label(SnapType t) => t switch
    {
        SnapType.End => "Endpunkt", SnapType.Mid => "Mittelpunkt", SnapType.Center => "Zentrum",
        SnapType.Quadrant => "Quadrant", SnapType.Cross => "Schnittpunkt", SnapType.Near => "auf Linie", _ => "frei"
    };

    /// <summary>Sucht den besten Fangpunkt im Umkreis r (Zeichnungseinheiten).</summary>
    public static SnapHit Find(Scene s, P2 at, double r, IEnumerable<P2> extra = null)
    {
        double best = double.MaxValue, nearD = r;
        P2 bp = at, np = at; var bt = SnapType.None;
        var zone = new Box { X0 = at.X - r, X1 = at.X + r, Y0 = at.Y - r, Y1 = at.Y + r };
        var segs = new List<(P2 a, P2 b, Prim of)>();
        Prim current = null;

        void Try(P2 p, SnapType t, double handicap)
        {
            double d = p.Dist(at);
            if (d > r) return;
            d += handicap * r;
            if (d < best) { best = d; bp = p; bt = t; }
        }
        void Curve(P2 a, P2 b)
        {
            P2 q = Geo.OnSegment(at, a, b, out _);
            double d = q.Dist(at);
            if (d > r) return;
            if (d < nearD) { nearD = d; np = q; }
            if (segs.Count < 400) segs.Add((a, b, current));
        }

        if (extra != null) foreach (var p in extra) Try(p, SnapType.End, 0);
        foreach (var p in s.Prims)
        {
            if (!s.Layers[p.Layer].Visible || p.Color == Scene.Bg) continue;
            if (p.Clip >= 0 && !s.Clips[p.Clip].Box.Has(at)) continue;
            // Das Zentrum eines Teilbogens liegt oft ausserhalb seiner Box
            if (p.Kind == PrimKind.Arc) Try(p.Pts[0], SnapType.Center, .12);
            if (!p.Box.Hits(zone)) continue;
            current = p;
            switch (p.Kind)
            {
                case PrimKind.Point: Try(p.Pts[0], SnapType.End, 0); break;
                case PrimKind.Arc:
                    if (!p.FullArc) { Try(p.ArcAt(p.A0), SnapType.End, 0); Try(p.ArcAt(p.A0 + p.Sweep), SnapType.End, 0); Try(p.ArcAt(p.A0 + p.Sweep / 2), SnapType.Mid, .15); }
                    else for (int i = 0; i < 4; i++) Try(p.ArcAt(i * Math.PI / 2), SnapType.Quadrant, .15);
                    // Feine Teilung nur im Bereich um den Finger
                    var f = p.Flatten(360);
                    for (int i = 1; i < f.Count; i++) if (Box.Of(f[i - 1], f[i]).Hits(zone)) Curve(f[i - 1], f[i]);
                    break;
                case PrimKind.Line:
                case PrimKind.Fill:
                    int parts = p.Starts?.Length ?? 1;
                    for (int c = 0; c < parts; c++)
                    {
                        int from = p.Starts?[c] ?? 0, to = p.Starts != null && c + 1 < parts ? p.Starts[c + 1] : p.Pts.Length;
                        bool closed = p.Kind == PrimKind.Fill || p.Closed;
                        for (int i = from; i < to; i++)
                        {
                            if (i + 1 >= to && !closed) { if (to - from == 1) Try(p.Pts[i], SnapType.End, 0); break; }
                            P2 a = p.Pts[i], b = p.Pts[i + 1 < to ? i + 1 : from];
                            if (Math.Max(a.X, b.X) < zone.X0 || Math.Min(a.X, b.X) > zone.X1 || Math.Max(a.Y, b.Y) < zone.Y0 || Math.Min(a.Y, b.Y) > zone.Y1) continue;
                            // Zwischenpunkte geglätteter Bögen sind keine echten Ecken
                            if (Corner(p, i, from, to, closed)) Try(a, SnapType.End, 0);
                            int j = i + 1 < to ? i + 1 : from;
                            if (Corner(p, j, from, to, closed)) Try(b, SnapType.End, 0);
                            if (Corner(p, i, from, to, closed) || Corner(p, j, from, to, closed)) Try((a + b) * .5, SnapType.Mid, .15);
                            Curve(a, b);
                        }
                    }
                    break;
            }
        }
        for (int i = 0; i < segs.Count; i++)
            for (int j = i + 1; j < segs.Count; j++)
                if (!SameCurve(segs[i], segs[j]) && Geo.Cross(segs[i].a, segs[i].b, segs[j].a, segs[j].b, out var x)) Try(x, SnapType.Cross, .02);

        if (bt != SnapType.None) return new SnapHit(bp, bt);
        return nearD < r ? new SnapHit(np, SnapType.Near) : new SnapHit(at, SnapType.None);
    }

    /// <summary>Nachbarstücke desselben Objekts berühren sich nur; ein Bogen kreuzt sich nie. Selbstschnitte einer Polylinie zählen.</summary>
    static bool SameCurve((P2 a, P2 b, Prim of) s, (P2 a, P2 b, Prim of) t) => ReferenceEquals(s.of, t.of) &&
        (s.of.Kind == PrimKind.Arc || Same(s.a, t.a) || Same(s.a, t.b) || Same(s.b, t.a) || Same(s.b, t.b));

    static bool Same(P2 a, P2 b) => a.X == b.X && a.Y == b.Y;

    static bool Corner(Prim p, int i, int from, int to, bool closed)
    {
        int n = to - from;
        if (n < 12) return true;
        if (!closed && (i == from || i == to - 1)) return true;
        P2 a = p.Pts[from + (i - from - 1 + n) % n], b = p.Pts[i], c = p.Pts[from + (i - from + 1) % n];
        P2 u = b - a, v = c - b;
        double l = u.Len * v.Len;
        return l < 1e-300 || P2.Dot(u, v) / l < .985; // mehr als rund 10°
    }

    /// <summary>Nächstes Objekt zum Antippen.</summary>
    public static Prim Pick(Scene s, P2 at, double r)
    {
        Prim best = null; double bd = r;
        var zone = new Box { X0 = at.X - r, X1 = at.X + r, Y0 = at.Y - r, Y1 = at.Y + r };
        foreach (var p in s.Prims)
        {
            if (!s.Layers[p.Layer].Visible || !p.Box.Hits(zone) || p.Color == Scene.Bg) continue;
            if (p.Clip >= 0 && !s.Clips[p.Clip].Box.Has(at)) continue;
            double d = double.MaxValue;
            if (p.Kind == PrimKind.Text) d = p.Box.Has(at) ? r * .5 : double.MaxValue;
            else if (p.Kind == PrimKind.Point) d = p.Pts[0].Dist(at);
            else
            {
                int parts = p.Starts?.Length ?? 1;
                var f = p.Kind == PrimKind.Arc ? p.Flatten(360) : null;
                for (int c = 0; c < parts; c++)
                {
                    IReadOnlyList<P2> l = f != null ? f : p.Pts;
                    int from = p.Starts?[c] ?? 0, to = p.Starts != null && c + 1 < parts ? p.Starts[c + 1] : l.Count;
                    bool closed = p.Kind == PrimKind.Fill || p.Closed;
                    for (int i = from; i < to; i++)
                    {
                        if (i + 1 >= to && !closed) break;
                        d = Math.Min(d, Geo.OnSegment(at, l[i], l[i + 1 < to ? i + 1 : from], out _).Dist(at));
                    }
                }
                if (p.Kind == PrimKind.Fill && d > r * .6 && Inside(p, at)) d = r * .8; // Fläche nur, wenn keine Linie näher liegt
            }
            if (d < bd) { bd = d; best = p; }
        }
        return best;
    }

    public static bool Inside(Prim p, P2 at)
    {
        bool inside = false;
        int parts = p.Starts?.Length ?? 1;
        for (int c = 0; c < parts; c++)
        {
            int from = p.Starts?[c] ?? 0, to = p.Starts != null && c + 1 < parts ? p.Starts[c + 1] : p.Pts.Length;
            for (int i = from, j = to - 1; i < to; j = i++)
            {
                P2 a = p.Pts[i], b = p.Pts[j];
                if ((a.Y > at.Y) != (b.Y > at.Y) && at.X < (b.X - a.X) * (at.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
        }
        return inside;
    }
}
