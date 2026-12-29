using System;
using System.Collections.Generic;

namespace Lumen.Arch;

public enum PrimKind : byte { Line, Fill, Arc, Text, Point }
public enum VAlign : byte { Baseline, Bottom, Middle, Top }

/// <summary>Ein gezeichnetes Element in Weltkoordinaten (Zeichnungseinheiten).</summary>
public sealed class Prim
{
    public PrimKind Kind;
    public bool Closed;
    public VAlign VA;
    public short Clip = -1;     // Index in Scene.Clips
    public int Layer;
    public int Color;           // ARGB oder Scene.Fg / Scene.Bg
    public float Weight;        // Linienstärke in mm auf Papier, 0 = Standard
    public float Width;         // echte Breite in Zeichnungseinheiten (breite Polylinien)
    public float HA;            // 0 links, 0.5 Mitte, 1 rechts
    public double A0, Sweep;    // Arc: P(t) = Pts[0] + Pts[1]·cos t + Pts[2]·sin t
    public P2[] Pts;            // Text: Einfügepunkt, Richtung (Texthöhe × Breitenfaktor), Aufwärtsvektor (Texthöhe)
    public int[] Starts;        // Fill: Beginn jeder Kontur
    public double[] Dash;       // Strichmuster in Zeichnungseinheiten, + Strich, − Lücke, 0 Punkt
    public string Text;
    public string Name;         // Objektart für die Auskunft
    public bool Free;           // Konstruktionslinie ohne Ende, zählt nicht für die Ausdehnung
    public Box Box;

    public P2 ArcAt(double t)
    {
        double c = Math.Cos(t), s = Math.Sin(t);
        return new P2(Pts[0].X + Pts[1].X * c + Pts[2].X * s, Pts[0].Y + Pts[1].Y * c + Pts[2].Y * s);
    }
    public bool FullArc => Math.Abs(Sweep) >= Geo.Tau - 1e-7;
    /// <summary>Echter Kreisbogen (nicht elliptisch verzerrt)?</summary>
    public bool Round
    {
        get
        {
            double u = Pts[1].Len, v = Pts[2].Len;
            return Math.Abs(u - v) < 1e-6 * u && Math.Abs(P2.Dot(Pts[1], Pts[2])) < 1e-6 * u * u;
        }
    }

    public List<P2> Flatten(int perTurn = 180)
    {
        var l = new List<P2>();
        if (Kind == PrimKind.Arc)
        {
            int n = Math.Max(4, (int)Math.Ceiling(Math.Abs(Sweep) / Geo.Tau * perTurn));
            for (int i = 0; i <= n; i++) l.Add(ArcAt(A0 + Sweep * i / n));
        }
        else l.AddRange(Pts);
        return l;
    }
}

public sealed class LayerInfo
{
    public string Name;
    public int Color;
    public bool Visible = true;
    public int Count;
}

/// <summary>Ansichtsfenster im Layout: Ausschnitt des Modells mit eigenem Massstab.</summary>
public sealed class ClipRect
{
    public Box Box;
    public double Scale = 1;    // Papiereinheiten pro Modelleinheit
}

public sealed class Scene
{
    public const int Fg = 1, Bg = 2; // Alpha 0: Sonderwerte für „Vordergrund“ und „Hintergrund“

    public string Name = "";
    public bool Paper;
    public readonly List<Prim> Prims = new();
    public readonly List<LayerInfo> Layers = new();
    public readonly List<ClipRect> Clips = new();
    public readonly Dictionary<string, int> Skipped = new();
    /// <summary>Millimeter pro Zeichnungseinheit, 0 = Datei sagt nichts dazu.</summary>
    public double MmPerUnit;
    /// <summary>Die Einheit wurde aus der Plangrösse geschätzt.</summary>
    public bool Guessed;
    /// <summary>Millimeter pro Papiereinheit im Layout.</summary>
    public double PaperMm = 1;
    /// <summary>Lage eines hinterlegten Seitenbilds (gescanntes PDF).</summary>
    public Box? ImageBox;
    public Box Extents = Box.Empty;

    public Prim Add(Prim p)
    {
        var b = Box.Empty;
        switch (p.Kind)
        {
            case PrimKind.Arc:
                if (p.FullArc)
                {
                    double ex = Math.Sqrt(p.Pts[1].X * p.Pts[1].X + p.Pts[2].X * p.Pts[2].X);
                    double ey = Math.Sqrt(p.Pts[1].Y * p.Pts[1].Y + p.Pts[2].Y * p.Pts[2].Y);
                    b = new Box { X0 = p.Pts[0].X - ex, X1 = p.Pts[0].X + ex, Y0 = p.Pts[0].Y - ey, Y1 = p.Pts[0].Y + ey };
                }
                else foreach (var q in p.Flatten(64)) b.Add(q);
                break;
            case PrimKind.Text:
                double w = TextWidth(p.Text), x0 = -p.HA * w;
                double y0 = p.VA switch { VAlign.Middle => -.5, VAlign.Top => -1, _ => 0 };
                for (int i = 0; i < 4; i++)
                    b.Add(p.Pts[0] + p.Pts[1] * (x0 + (i & 1) * w) + p.Pts[2] * (y0 + ((i >> 1) * 1.4 - .2)));
                break;
            default:
                foreach (var q in p.Pts) b.Add(q);
                if (p.Width > 0) b = b.Grow(p.Width / 2);
                break;
        }
        if (b.IsEmpty || !double.IsFinite(b.W) || !double.IsFinite(b.H)) return null;
        p.Box = b;
        Prims.Add(p);
        Layers[p.Layer].Count++;
        return p;
    }

    /// <summary>Breite eines Textes in Vielfachen der Texthöhe; die App setzt hier die echte Schriftmessung ein.</summary>
    public static Func<string, double> TextWidth = s =>
    {
        double w = 0;
        foreach (char c in s ?? "") w += "iIl.,:;|'! ".IndexOf(c) >= 0 ? .36 : "mwMW@%".IndexOf(c) >= 0 ? 1.15 : char.IsUpper(c) ? .9 : .76;
        return w;
    };

    /// <summary>Ausdehnung der sichtbaren Ebenen. Verirrte Einzelobjekte weit weg vom Plan werden ignoriert.</summary>
    public Box Fit()
    {
        var all = Box.Empty;
        var xs = new List<double>(); var ys = new List<double>();
        foreach (var p in Prims)
        {
            if (p.Free || !Layers[p.Layer].Visible) continue;
            var b = Visible(p);
            if (b.IsEmpty) continue;
            all.Add(b);
            xs.Add(b.Center.X); ys.Add(b.Center.Y);
        }
        foreach (var c in Clips) all.Add(c.Box);
        if (ImageBox is Box img) { all.Add(img); return all; }
        if (all.IsEmpty) return new Box { X0 = 0, Y0 = 0, X1 = 100, Y1 = 100 };
        if (xs.Count >= 50)
        {
            xs.Sort(); ys.Sort();
            int k = Math.Max(1, xs.Count / 50);
            double cx0 = xs[k], cx1 = xs[^(k + 1)], cy0 = ys[k], cy1 = ys[^(k + 1)];
            double m = Math.Max(cx1 - cx0, cy1 - cy0);
            if (m > 0 && Math.Max(all.W, all.H) > m * 12)
            {
                var near = new Box { X0 = cx0 - m, X1 = cx1 + m, Y0 = cy0 - m, Y1 = cy1 + m };
                var core = Box.Empty;
                foreach (var p in Prims)
                    if (!p.Free && Layers[p.Layer].Visible && near.Has(p.Box.Center) && Math.Max(p.Box.W, p.Box.H) < m * 4) core.Add(p.Box);
                if (!core.IsEmpty) all = core;
            }
        }
        return all;
    }

    Box Visible(Prim p)
    {
        if (p.Clip < 0) return p.Box;
        var c = Clips[p.Clip].Box; var b = p.Box;
        return new Box { X0 = Math.Max(b.X0, c.X0), Y0 = Math.Max(b.Y0, c.Y0), X1 = Math.Min(b.X1, c.X1), Y1 = Math.Min(b.Y1, c.Y1) };
    }

    /// <summary>Schätzt die Einheit an der Grösse: ein Gebäude misst als Zahl um 10 (m), 1000 (cm) oder 10 000 (mm).</summary>
    public static double GuessMm(Box b)
    {
        double l = Math.Max(b.W, b.H);
        return l < 150 ? 1000 : l < 5000 ? 10 : 1;
    }

    /// <summary>Papier pro Modell an dieser Stelle: 1, ausser alle Punkte liegen im selben Ansichtsfenster.</summary>
    public double ScaleAt(IReadOnlyList<P2> pts)
    {
        ClipRect best = null;
        foreach (var c in Clips)
        {
            bool all = pts.Count > 0;
            foreach (var p in pts) if (!c.Box.Has(p)) { all = false; break; }
            if (all && (best == null || c.Box.W * c.Box.H < best.Box.W * best.Box.H)) best = c;
        }
        return best?.Scale ?? (Paper && MmPerUnit > 0 ? MmPerUnit / PaperMm : 1);
    }
}
