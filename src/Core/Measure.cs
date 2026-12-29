using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Lumen.Arch;

public enum MeasureKind { Distance, Chain, Area, Angle }
public enum Unit { Auto, Mm, Cm, M }

/// <summary>Rechnet Zeichnungseinheiten in lesbare Masse um.</summary>
public sealed class Ruler
{
    public double MmPerUnit = 1;    // aus der Datei oder von Hand gewählt
    public double Factor = 1;       // aus dem Kalibrieren
    public Unit Unit = Unit.Auto;
    static readonly CultureInfo Ci = Make();

    static CultureInfo Make()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.NumberFormat.NumberDecimalSeparator = "."; c.NumberFormat.NumberGroupSeparator = "’";
        return c;
    }

    public double Mm(double raw) => raw * MmPerUnit * Factor;

    public string Len(double raw)
    {
        double mm = Mm(raw);
        return (Unit == Unit.Auto ? (Math.Abs(mm) >= 1000 ? Unit.M : Unit.Mm) : Unit) switch
        {
            Unit.M => (mm / 1000).ToString("#,##0.000", Ci) + " m",
            Unit.Cm => (mm / 10).ToString("#,##0.0#", Ci) + " cm",
            _ => mm.ToString("#,##0.#", Ci) + " mm"
        };
    }

    public string Area(double raw)
    {
        double f = MmPerUnit * Factor, mm2 = raw * f * f;
        return (Unit == Unit.Auto ? (mm2 >= 1e4 ? Unit.M : Unit.Mm) : Unit) switch
        {
            Unit.M => (mm2 / 1e6).ToString("#,##0.00#", Ci) + " m²",
            Unit.Cm => (mm2 / 100).ToString("#,##0.0#", Ci) + " cm²",
            _ => mm2.ToString("#,##0.#", Ci) + " mm²"
        };
    }

    public static string Deg(double rad) => (rad * 180 / Math.PI).ToString("0.0#", Ci) + "°";

    /// <summary>„2.50“, „2,5 m“, „350cm“ oder „1200“ (Standard: fallback) nach Millimeter.</summary>
    public static bool TryParse(string s, Unit fallback, out double mm)
    {
        mm = 0;
        s = (s ?? "").Trim().ToLowerInvariant().Replace("’", "").Replace("'", "").Replace(" ", "");
        double k = fallback == Unit.M ? 1000 : fallback == Unit.Cm ? 10 : 1;
        if (s.EndsWith("mm")) { k = 1; s = s[..^2]; }
        else if (s.EndsWith("cm")) { k = 10; s = s[..^2]; }
        else if (s.EndsWith("m")) { k = 1000; s = s[..^1]; }
        if (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !(v > 0) || !double.IsFinite(v)) return false;
        mm = v * k;
        return true;
    }
}

public sealed class Measurement
{
    public MeasureKind Kind;
    public List<P2> Pts = new();
    /// <summary>Papier pro Modell (Ansichtsfenster im Layout), sonst 1.</summary>
    public double Scale = 1;

    public int Need => Kind switch { MeasureKind.Distance => 2, MeasureKind.Angle => 3, _ => int.MaxValue };
    public bool Valid => Pts.Count >= (Kind is MeasureKind.Area or MeasureKind.Angle ? 3 : 2);

    public double Length => Geo.Length(Pts, false) / Scale;
    public double Perimeter => Geo.Length(Pts, true) / Scale;
    public double AreaRaw => Geo.Area(Pts) / (Scale * Scale);
    /// <summary>Winkel am zweiten Punkt.</summary>
    public double Angle
    {
        get
        {
            P2 a = Pts[0] - Pts[1], b = Pts[2] - Pts[1];
            return Math.Abs(Math.Atan2(P2.Cross(a, b), P2.Dot(a, b)));
        }
    }

    public string Main(Ruler r) => !Valid ? "" : Kind switch
    {
        MeasureKind.Area => r.Area(AreaRaw),
        MeasureKind.Angle => Ruler.Deg(Angle),
        _ => r.Len(Length)
    };

    public string Detail(Ruler r)
    {
        if (!Valid) return "";
        switch (Kind)
        {
            case MeasureKind.Distance:
                P2 d = Pts[1] - Pts[0];
                double w = Math.Atan2(d.Y, d.X);
                return $"Δx {r.Len(Math.Abs(d.X) / Scale)}   Δy {r.Len(Math.Abs(d.Y) / Scale)}   {Ruler.Deg(w < 0 ? w + Geo.Tau : w)}";
            case MeasureKind.Chain:
                return $"{Pts.Count - 1} Abschnitte, letzter {r.Len(Pts[^1].Dist(Pts[^2]) / Scale)}";
            case MeasureKind.Area:
                return $"Umfang {r.Len(Perimeter)}";
            default:
                return $"Schenkel {r.Len(Pts[0].Dist(Pts[1]) / Scale)} und {r.Len(Pts[2].Dist(Pts[1]) / Scale)}";
        }
    }

    public string Save() => Kind + ";" + Scale.ToString("R", CultureInfo.InvariantCulture) + ";" +
        string.Join(";", Pts.Select(p => p.X.ToString("R", CultureInfo.InvariantCulture) + "," + p.Y.ToString("R", CultureInfo.InvariantCulture)));

    public static Measurement Load(string line)
    {
        try
        {
            var f = line.Split(';');
            var m = new Measurement { Kind = Enum.Parse<MeasureKind>(f[0]), Scale = double.Parse(f[1], CultureInfo.InvariantCulture) };
            foreach (var s in f.Skip(2))
            {
                var c = s.Split(',');
                m.Pts.Add(new P2(double.Parse(c[0], CultureInfo.InvariantCulture), double.Parse(c[1], CultureInfo.InvariantCulture)));
            }
            return m.Valid && m.Scale > 0 ? m : null;
        }
        catch { return null; }
    }
}

/// <summary>Auskunft zu einem angetippten Objekt.</summary>
public static class Inspect
{
    public static List<(string k, string v)> Describe(Scene s, Prim p, Ruler r)
    {
        double k = 1 / (p.Clip >= 0 ? s.Clips[p.Clip].Scale : s.Paper ? s.ScaleAt(System.Array.Empty<P2>()) : 1);
        var l = new List<(string, string)> { ("Ebene", s.Layers[p.Layer].Name) };
        switch (p.Kind)
        {
            case PrimKind.Arc:
                if (p.Round)
                {
                    double rad = p.Pts[1].Len * k;
                    l.Add(("Radius", r.Len(rad))); l.Add(("Durchmesser", r.Len(rad * 2)));
                    if (p.FullArc) { l.Add(("Umfang", r.Len(Geo.Tau * rad))); l.Add(("Fläche", r.Area(Math.PI * rad * rad))); }
                    else { l.Add(("Bogenlänge", r.Len(rad * Math.Abs(p.Sweep)))); l.Add(("Winkel", Ruler.Deg(Math.Abs(p.Sweep)))); }
                }
                else l.Add(("Länge", r.Len(Geo.Length(p.Flatten(720), false) * k)));
                break;
            case PrimKind.Line:
                l.Add((p.Closed ? "Umfang" : "Länge", r.Len(Geo.Length(p.Pts, p.Closed) * k)));
                if (p.Closed && p.Pts.Length > 2) l.Add(("Fläche", r.Area(Geo.Area(p.Pts) * k * k)));
                if (p.Pts.Length > 2) l.Add(("Punkte", p.Pts.Length.ToString()));
                break;
            case PrimKind.Fill:
                double a = 0; int parts = p.Starts?.Length ?? 1;
                var rings = new List<List<P2>>();
                for (int c = 0; c < parts; c++)
                {
                    int from = p.Starts?[c] ?? 0, to = p.Starts != null && c + 1 < parts ? p.Starts[c + 1] : p.Pts.Length;
                    rings.Add(p.Pts.Skip(from).Take(to - from).ToList());
                }
                for (int i = 0; i < rings.Count; i++) // Löcher abziehen: Verschachtelungstiefe zählen
                {
                    int depth = 0;
                    for (int j = 0; j < rings.Count; j++)
                        if (i != j && rings[i].Count > 0 && Snapper.Inside(new Prim { Pts = rings[j].ToArray() }, rings[i][0])) depth++;
                    a += Geo.Area(rings[i]) * (depth % 2 == 0 ? 1 : -1);
                }
                l.Add(("Fläche", r.Area(Math.Abs(a) * k * k)));
                break;
            case PrimKind.Text:
                l.Add(("Text", p.Text)); l.Add(("Höhe", r.Len(p.Pts[2].Len * k)));
                break;
        }
        return l;
    }
}
