using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Objects;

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
        r.Version = Year(r.Doc.Header?.Version ?? ACadVersion.Unknown);
        r.Layouts = SceneBuilder.Layouts(r.Doc);
        return r;
    }

    static string Year(ACadVersion v) => v.ToString() switch
    {
        "AC1006" => "R10", "AC1009" => "R11/R12", "AC1012" => "R13", "AC1014" => "R14", "AC1015" => "2000–2002", "AC1018" => "2004–2006",
        "AC1021" => "2007–2009", "AC1024" => "2010–2012", "AC1027" => "2013–2017", "AC1032" => "2018 und neuer", var s => s
    };

    /// <summary>Schreibt die Zeichnung als DXF; ältere Formate werden auf 2013 angehoben, weil sonst Tabellen verloren gehen.</summary>
    public void ExportDxf(string path)
    {
        var v = Doc.Header.Version;
        if (v < ACadVersion.AC1027) Doc.Header.Version = ACadVersion.AC1027;
        try { WriteDxf(Doc, path); }
        finally { Doc.Header.Version = v; }
    }

    public static void WriteDxf(CadDocument doc, string path)
    {
        string tmp = path + ".tmp";
        using (var f = File.Create(tmp)) DxfWriter.Write(f, doc, false);
        File.Move(tmp, path, true);
    }
}
