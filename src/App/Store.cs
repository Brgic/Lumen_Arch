using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Android.Content;

namespace Lumen.Arch.App;

sealed class PlanEntry
{
    public string Id, Title, Kind; public DateTime When;
}

/// <summary>Was man sich zu einem Plan merkt: Kalibrierung, Einheit, Darstellung.</summary>
sealed class PlanState
{
    public double Factor = 1, MmPerUnit; public Unit Unit = Unit.Auto; public bool Light, Weights = true;
    public List<(string space, Measurement m)> Marks = new();
}

/// <summary>Arbeitskopien im privaten Speicher der App, damit „Zuletzt geöffnet“ immer funktioniert.</summary>
static class Store
{
    const int Keep = 30;
    static string dir;
    public static string Dir => dir;
    public static void Setup(Context c) { dir ??= Path.Combine(c.FilesDir.AbsolutePath, "plans"); Directory.CreateDirectory(dir); }

    static string Index => Path.Combine(dir, "index.txt");
    public static string File(string id, string ext) => Path.Combine(dir, id + ext);
    /// <summary>Pfad der Zeichnung selbst; der Inhalt entscheidet über das Format.</summary>
    public static string Cad(string id) => File(id, ".cad");

    public static string Hash(string path)
    {
        using var s = System.IO.File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s))[..20].ToLowerInvariant();
    }

    public static List<PlanEntry> List()
    {
        var l = new List<PlanEntry>();
        try
        {
            foreach (var line in System.IO.File.ReadAllLines(Index))
            {
                var f = line.Split('\t');
                if (f.Length == 4 && System.IO.File.Exists(Cad(f[0]))) l.Add(new PlanEntry { Id = f[0], Kind = f[1], Title = f[2], When = new DateTime(long.Parse(f[3], CultureInfo.InvariantCulture)) });
            }
        }
        catch (Exception e) when (e is IOException or FormatException) { }
        return l;
    }

    static void Write(IEnumerable<PlanEntry> l) => Safe(Index, string.Join("\n", l.Select(e => $"{e.Id}\t{e.Kind}\t{e.Title}\t{e.When.Ticks.ToString(CultureInfo.InvariantCulture)}")));

    static void Safe(string path, string text)
    {
        System.IO.File.WriteAllText(path + ".tmp", text); System.IO.File.Move(path + ".tmp", path, true);
    }

    public static void Touch(string id, string title, string kind)
    {
        var l = List(); l.RemoveAll(e => e.Id == id);
        l.Insert(0, new PlanEntry { Id = id, Kind = kind, Title = title.Replace('\t', ' ').Replace('\n', ' '), When = DateTime.Now });
        Write(l.Take(Keep));
        foreach (var e in l.Skip(Keep)) Erase(e.Id);
    }

    public static void Remove(string id) { Write(List().Where(e => e.Id != id)); Erase(id); }

    static void Erase(string id) { foreach (var f in Directory.GetFiles(dir, id + ".*")) System.IO.File.Delete(f); }

    public static PlanState Load(string id)
    {
        var s = new PlanState();
        try
        {
            foreach (var line in System.IO.File.ReadAllLines(File(id, ".txt")))
            {
                int i = line.IndexOf('='); if (i < 0) continue;
                string k = line[..i], v = line[(i + 1)..];
                switch (k)
                {
                    case "factor": if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f > 0) s.Factor = f; break;
                    case "mm": if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double m) && m > 0) s.MmPerUnit = m; break;
                    case "unit": Enum.TryParse(v, out s.Unit); break;
                    case "light": s.Light = v == "1"; break;
                    case "weights": s.Weights = v == "1"; break;
                    case "m": int t = v.IndexOf('\t'); if (t >= 0 && Measurement.Load(v[(t + 1)..]) is { } x) s.Marks.Add((v[..t], x)); break;
                }
            }
        }
        catch (IOException) { }
        return s;
    }

    public static void Save(string id, PlanState s)
    {
        var l = new List<string> { "factor=" + s.Factor.ToString("R", CultureInfo.InvariantCulture), "mm=" + s.MmPerUnit.ToString("R", CultureInfo.InvariantCulture), "unit=" + s.Unit, "light=" + (s.Light ? 1 : 0), "weights=" + (s.Weights ? 1 : 0) };
        l.AddRange(s.Marks.Select(x => "m=" + x.space.Replace('\t', ' ') + "\t" + x.m.Save()));
        try { Safe(File(id, ".txt"), string.Join("\n", l)); } catch (IOException) { }
    }
}
