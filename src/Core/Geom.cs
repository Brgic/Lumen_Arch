using System;
using System.Collections.Generic;

namespace Lumen.Arch;

public readonly struct P2
{
    public readonly double X, Y;
    public P2(double x, double y) { X = x; Y = y; }
    public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);
    public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);
    public static P2 operator *(P2 a, double k) => new(a.X * k, a.Y * k);
    public double Len => Math.Sqrt(X * X + Y * Y);
    public double Dist(P2 o) => (this - o).Len;
    public static double Dot(P2 a, P2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(P2 a, P2 b) => a.X * b.Y - a.Y * b.X;
    public bool Ok => double.IsFinite(X) && double.IsFinite(Y);
    public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Y:0.###})");
}

public struct Box
{
    public double X0, Y0, X1, Y1;
    public static Box Empty => new() { X0 = double.MaxValue, Y0 = double.MaxValue, X1 = double.MinValue, Y1 = double.MinValue };
    public bool IsEmpty => X0 > X1 || Y0 > Y1;
    public double W => X1 - X0;
    public double H => Y1 - Y0;
    public P2 Center => new((X0 + X1) / 2, (Y0 + Y1) / 2);
    public void Add(P2 p)
    {
        if (p.X < X0) X0 = p.X; if (p.X > X1) X1 = p.X;
        if (p.Y < Y0) Y0 = p.Y; if (p.Y > Y1) Y1 = p.Y;
    }
    public void Add(Box b)
    {
        if (b.IsEmpty) return;
        Add(new P2(b.X0, b.Y0)); Add(new P2(b.X1, b.Y1));
    }
    public bool Hits(in Box b) => X0 <= b.X1 && X1 >= b.X0 && Y0 <= b.Y1 && Y1 >= b.Y0;
    public bool Has(P2 p) => p.X >= X0 && p.X <= X1 && p.Y >= Y0 && p.Y <= Y1;
    public Box Grow(double d) => new() { X0 = X0 - d, Y0 = Y0 - d, X1 = X1 + d, Y1 = Y1 + d };
    public static Box Of(params P2[] pts) { var b = Empty; foreach (var p in pts) b.Add(p); return b; }
}

/// <summary>Räumliche affine Abbildung; gezeichnet wird immer die Draufsicht (x, y).</summary>
public struct M3
{
    public double A, B, C, D, E, F, G, H, I, X, Y, Z; // Spaltenvektoren (A,D,G) (B,E,H) (C,F,I) + Verschiebung

    public static M3 Id => new() { A = 1, E = 1, I = 1 };
    public static M3 Move(double x, double y, double z) { var m = Id; m.X = x; m.Y = y; m.Z = z; return m; }
    public static M3 Scale(double x, double y, double z) => new() { A = x, E = y, I = z };
    public static M3 RotZ(double r)
    {
        double c = Math.Cos(r), s = Math.Sin(r);
        return new M3 { A = c, B = -s, D = s, E = c, I = 1 };
    }

    /// <summary>Objektkoordinaten (OCS) nach Welt, Achsenregel von AutoCAD.</summary>
    public static M3 Ocs(double nx, double ny, double nz)
    {
        double l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (l < 1e-12) return Id;
        nx /= l; ny /= l; nz /= l;
        if (nz > 1 - 1e-12) return Id;
        double ax, ay, az;
        if (Math.Abs(nx) < 1.0 / 64 && Math.Abs(ny) < 1.0 / 64) { ax = nz; ay = 0; az = -nx; } // Y × N
        else { ax = -ny; ay = nx; az = 0; }                                                   // Z × N
        double al = Math.Sqrt(ax * ax + ay * ay + az * az);
        ax /= al; ay /= al; az /= al;
        double bx = ny * az - nz * ay, by = nz * ax - nx * az, bz = nx * ay - ny * ax;
        return new M3 { A = ax, D = ay, G = az, B = bx, E = by, H = bz, C = nx, F = ny, I = nz };
    }

    public static M3 operator *(M3 l, M3 r)
    {
        M3 m;
        m.A = l.A * r.A + l.B * r.D + l.C * r.G; m.B = l.A * r.B + l.B * r.E + l.C * r.H; m.C = l.A * r.C + l.B * r.F + l.C * r.I;
        m.D = l.D * r.A + l.E * r.D + l.F * r.G; m.E = l.D * r.B + l.E * r.E + l.F * r.H; m.F = l.D * r.C + l.E * r.F + l.F * r.I;
        m.G = l.G * r.A + l.H * r.D + l.I * r.G; m.H = l.G * r.B + l.H * r.E + l.I * r.H; m.I = l.G * r.C + l.H * r.F + l.I * r.I;
        m.X = l.A * r.X + l.B * r.Y + l.C * r.Z + l.X;
        m.Y = l.D * r.X + l.E * r.Y + l.F * r.Z + l.Y;
        m.Z = l.G * r.X + l.H * r.Y + l.I * r.Z + l.Z;
        return m;
    }

    public P2 Apply(double x, double y, double z = 0) => new(A * x + B * y + C * z + X, D * x + E * y + F * z + Y);
    public P2 Vec(double x, double y, double z = 0) => new(A * x + B * y + C * z, D * x + E * y + F * z);
    /// <summary>Mittlerer Längenfaktor in der Ebene.</summary>
    public double Size => Math.Sqrt(Math.Abs(A * E - B * D));
}

public static class Geo
{
    public const double Tau = Math.PI * 2;

    /// <summary>Mittelpunkt, Radius und Winkel eines Bogens aus Sehne und Ausbuchtung (bulge).</summary>
    public static bool Bulge(P2 a, P2 b, double bulge, out P2 c, out double r, out double start, out double sweep)
    {
        c = default; r = start = sweep = 0;
        double chord = a.Dist(b);
        if (Math.Abs(bulge) < 1e-9 || chord < 1e-12) return false;
        sweep = 4 * Math.Atan(bulge);
        double h = (1 - bulge * bulge) / (4 * bulge); // Abstand Mitte–Zentrum in Sehnenlängen
        P2 d = b - a;
        c = new P2((a.X + b.X) / 2 - d.Y * h, (a.Y + b.Y) / 2 + d.X * h);
        r = c.Dist(a);
        start = Math.Atan2(a.Y - c.Y, a.X - c.X);
        return true;
    }

    /// <summary>Hängt den Bogen a→b als Punkte an (ohne a, mit b).</summary>
    public static void AddBulge(List<P2> to, P2 a, P2 b, double bulge)
    {
        if (Bulge(a, b, bulge, out var c, out var r, out var s, out var w))
        {
            int n = Math.Max(4, (int)Math.Ceiling(Math.Abs(w) / (Math.PI / 48)));
            for (int i = 1; i < n; i++)
            {
                double t = s + w * i / n;
                to.Add(new P2(c.X + r * Math.Cos(t), c.Y + r * Math.Sin(t)));
            }
        }
        to.Add(b);
    }

    public static P2 OnSegment(P2 p, P2 a, P2 b, out double t)
    {
        P2 d = b - a;
        double l = P2.Dot(d, d);
        t = l < 1e-24 ? 0 : Math.Clamp(P2.Dot(p - a, d) / l, 0, 1);
        return a + d * t;
    }

    public static bool Cross(P2 a, P2 b, P2 c, P2 d, out P2 p)
    {
        P2 r = b - a, s = d - c;
        double k = P2.Cross(r, s);
        p = default;
        if (Math.Abs(k) < 1e-12 * (r.Len * s.Len + 1e-300)) return false;
        double t = P2.Cross(c - a, s) / k, u = P2.Cross(c - a, r) / k;
        if (t < -1e-9 || t > 1 + 1e-9 || u < -1e-9 || u > 1 + 1e-9) return false;
        p = a + r * t;
        return true;
    }

    public static double Area(IReadOnlyList<P2> p)
    {
        double s = 0;
        for (int i = 0; i < p.Count; i++) // relativ zum ersten Punkt, damit Landeskoordinaten keine Stellen kosten
            s += P2.Cross(p[i] - p[0], p[(i + 1) % p.Count] - p[0]);
        return Math.Abs(s) / 2;
    }

    public static double Length(IReadOnlyList<P2> p, bool closed)
    {
        double s = 0;
        for (int i = 1; i < p.Count; i++) s += p[i].Dist(p[i - 1]);
        if (closed && p.Count > 2) s += p[0].Dist(p[^1]);
        return s;
    }

    /// <summary>Schneidet die Strecke auf das Rechteck zu.</summary>
    public static bool Clip(in Box v, ref double x0, ref double y0, ref double x1, ref double y1, out double t0, out double t1)
    {
        double dx = x1 - x0, dy = y1 - y0;
        t0 = 0; t1 = 1;
        if (!Edge(-dx, x0 - v.X0, ref t0, ref t1) || !Edge(dx, v.X1 - x0, ref t0, ref t1) ||
            !Edge(-dy, y0 - v.Y0, ref t0, ref t1) || !Edge(dy, v.Y1 - y0, ref t0, ref t1)) return false;
        double ax = x0, ay = y0;
        if (t1 < 1) { x1 = ax + dx * t1; y1 = ay + dy * t1; }
        if (t0 > 0) { x0 = ax + dx * t0; y0 = ay + dy * t0; }
        return true;
    }

    static bool Edge(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0) return q >= 0;
        double r = q / p;
        if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
        else { if (r < t0) return false; if (r < t1) t1 = r; }
        return true;
    }

    /// <summary>Schneidet ein Polygon auf das Rechteck zu (Sutherland–Hodgman).</summary>
    public static List<P2> ClipPoly(List<P2> src, in Box v)
    {
        for (int side = 0; side < 4 && src.Count > 0; side++)
        {
            var dst = new List<P2>(src.Count + 4);
            for (int i = 0; i < src.Count; i++)
            {
                P2 a = src[i], b = src[(i + 1) % src.Count];
                double da = Side(a, v, side), db = Side(b, v, side);
                if (da >= 0) dst.Add(a);
                if ((da >= 0) != (db >= 0)) dst.Add(a + (b - a) * (da / (da - db)));
            }
            src = dst;
        }
        return src;
    }

    static double Side(P2 p, in Box v, int s) => s switch { 0 => p.X - v.X0, 1 => v.X1 - p.X, 2 => p.Y - v.Y0, _ => v.Y1 - p.Y };
}
