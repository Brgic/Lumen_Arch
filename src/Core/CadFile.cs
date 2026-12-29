using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Entities.AecEntities;
using ACadSharp.Entities.Mechanical;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.XData;
using CSMath;

namespace Lumen.Arch;

public enum FileKind { Dwg, Dxf, Pdf, Unknown }

public sealed class CadFile
{
    public CadDocument Doc;
    public string Version = "";
    public int Warnings;
    public List<Layout> Layouts = new();

    /// <summary>Erkennt das Format am Inhalt, nicht am Dateinamen.</summary>
    public static FileKind Detect(byte[] head)
    {
        string a = Encoding.Latin1.GetString(head, 0, Math.Min(head.Length, 4096));
        if (a.StartsWith("AC10") || a.StartsWith("AC1.") || a.StartsWith("AC2.")) return FileKind.Dwg;
        if (a.IndexOf("%PDF-", 0, Math.Min(a.Length, 1024), StringComparison.Ordinal) >= 0) return FileKind.Pdf;
        if (a.StartsWith("AutoCAD Binary DXF")) return FileKind.Dxf;
        string t = a.TrimStart('\u00EF', '\u00BB', '\u00BF', ' ', '\r', '\n', '\t');
        if ((t.StartsWith("0") || t.StartsWith("999")) && (a.Contains("SECTION") || t.StartsWith("999"))) return FileKind.Dxf;
        return FileKind.Unknown;
    }

    public static CadFile Read(string path)
    {
        var head = new byte[4096];
        int n; using (var f = File.OpenRead(path)) n = f.ReadAtLeast(head, head.Length, false);
        Array.Resize(ref head, n);
        var r = new CadFile();
        void Note(object s, NotificationEventArgs e) { if (e.NotificationType is NotificationType.Warning or NotificationType.Error) r.Warnings++; }
        switch (Detect(head))
        {
            case FileKind.Dwg:
                r.Doc = DwgReader.Read(path, new DwgReaderConfiguration { Failsafe = true, KeepUnknownEntities = true }, Note);
                break;
            case FileKind.Dxf:
                r.Doc = DxfReader.Read(path, new DxfReaderConfiguration { Failsafe = true, KeepUnknownEntities = true, CreateDefaults = true }, Note);
                break;
            default: throw new InvalidDataException("Die Datei ist weder DWG noch DXF.");
        }
        foreach (var b in r.Doc.BlockRecords) foreach (var v in b.Viewports) OldView(v);
        r.Version = Year(r.Doc.Header?.Version ?? ACadVersion.Unknown);
        r.Layouts = SceneBuilder.Layouts(r.Doc);
        return r;
    }

    /// <summary>
    /// Bis R14 steht der Ausschnitt eines Ansichtsfensters nicht im Objekt, sondern in den Zusatzdaten „ACAD / MVIEW“:
    /// 16, Ziel, Blickrichtung, Drehung, Höhe, Mitte x, Mitte y, Brennweite, …, { gefrorene Ebenen }.
    /// </summary>
    static void OldView(Viewport v)
    {
        if (v.ViewHeight > 0 || !v.ExtendedData.TryGet("ACAD", out var data)) return;
        var r = data.Records;
        int i = r.FindIndex(x => x is ExtendedDataString { Value: "MVIEW" });
        if (i < 0) return;
        var tail = r.Skip(i).ToList();
        var pts = tail.OfType<ExtendedDataCoordinate>().Select(x => x.Value).ToList();
        var num = tail.OfType<ExtendedDataReal>().Select(x => x.Value).ToList();
        if (pts.Count < 2 || num.Count < 4 || !(num[1] > 0)) return;
        v.ViewTarget = pts[0]; v.ViewDirection = pts[1];
        v.TwistAngle = num[0]; v.ViewHeight = num[1]; v.ViewCenter = new XY(num[2], num[3]);
        if (num.Count > 4 && num[4] > 0) v.LensLength = num[4];
        foreach (var l in tail.OfType<ExtendedDataLayer>())
            if (l.ResolveReference(v.Document) is { } layer && !v.FrozenLayers.Contains(layer)) v.FrozenLayers.Add(layer);
    }

    static string Year(ACadVersion v) => v.ToString() switch
    {
        "AC1006" => "R10", "AC1009" => "R11/R12", "AC1012" => "R13", "AC1014" => "R14", "AC1015" => "2000–2002", "AC1018" => "2004–2006",
        "AC1021" => "2007–2009", "AC1024" => "2010–2012", "AC1027" => "2013–2017", "AC1032" => "2018 und neuer", var s => s
    };

    /// <summary>
    /// Schreibt die Zeichnung als DXF; ältere Formate werden auf 2013 angehoben, weil sonst Tabellen verloren gehen.
    /// Fachobjekte gehen als einfache Linien und Texte mit. Liefert, was sich gar nicht schreiben liess (Art → Anzahl).
    /// </summary>
    public Dictionary<string, int> ExportDxf(string path)
    {
        var lost = new Dictionary<string, int>();
        var added = new List<(BlockRecord block, Entity e)>();
        var v = Doc.Header.Version;
        try
        {
            var explode = SceneBuilder.Exploder(Doc);
            foreach (var b in Doc.BlockRecords.ToList())
                foreach (var e in b.Entities.Where(Unwritable).ToList())
                {
                    if (e.IsInvisible) continue;
                    var plain = e.HasProxyGeometries ? explode(e) : new List<Entity>();
                    if (plain.Count == 0) { lost.TryGetValue(e.ObjectName, out int n); lost[e.ObjectName] = n + 1; }
                    foreach (var x in plain) { b.Entities.Add(x); added.Add((b, x)); }
                }
            if (v < ACadVersion.AC1027) Doc.Header.Version = ACadVersion.AC1027;
            WriteDxf(Doc, path);
        }
        finally
        {
            Doc.Header.Version = v;
            foreach (var (b, e) in added) b.Entities.Remove(e); // die offene Zeichnung bleibt, wie sie war
        }
        return lost;
    }

    /// <summary>Objektarten, die ACadSharp beim Schreiben von DXF auslässt.</summary>
    static bool Unwritable(Entity e) => e is UnknownEntity or AecEntity or MechanicalEntity or NurbSurface or Shape;

    public static void WriteDxf(CadDocument doc, string path)
    {
        string tmp = path + ".tmp";
        using (var f = File.Create(tmp)) DxfWriter.Write(f, doc, false);
        File.Move(tmp, path, true);
    }
}
