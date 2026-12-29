using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Lumen.Arch;
using Lumen.Arch.Tests;

// check                      → Selbsttest
// check render datei out.svg [layoutNr] [hell]   → Zeichnung als SVG
// check pdf datei.pdf out.dxf seite massstab
if (args.Length >= 3 && args[0] == "render")
{
    var sw = Stopwatch.StartNew();
    var f = CadFile.Read(args[1]); long t1 = sw.ElapsedMilliseconds;
    int li = args.Length > 3 ? int.Parse(args[3]) : 0;
    var s = SceneBuilder.Build(f.Doc, li > 0 ? f.Layouts[li - 1] : null); long t2 = sw.ElapsedMilliseconds;
    SvgPainter.Save(s, args[2], 1400, 1000, args.Length <= 4 || args[4] != "hell", args.Length > 8 ? new Box { X0 = double.Parse(args[5]), Y0 = double.Parse(args[6]), X1 = double.Parse(args[7]), Y1 = double.Parse(args[8]) } : null);
    if (args.Length > 4) Console.WriteLine($"{s.Extents.X0} {s.Extents.Y0} {s.Extents.X1} {s.Extents.Y1}");
    Console.WriteLine($"{Path.GetFileName(args[1])}: {f.Version}, lesen {t1} ms, aufbauen {t2 - t1} ms, {s.Prims.Count} Elemente, {s.Layers.Count} Ebenen, {f.Layouts.Count} Layouts, mm/E {s.MmPerUnit}, Warnungen {f.Warnings}");
    Console.WriteLine($"  Ausdehnung {s.Extents.W:0.##} × {s.Extents.H:0.##}; nicht dargestellt: {string.Join(", ", s.Skipped.Select(k => k.Key + "×" + k.Value))}");
    return 0;
}
if (args.Length >= 5 && args[0] == "pdf")
{
    int pg = int.Parse(args[3]);
    var i = PdfImport.Inspect(args[1], pg);
    Console.WriteLine($"{i.Sheet} {i.WidthMm:0.#}×{i.HeightMm:0.#}, Seiten {i.Pages}, Pfade {i.Paths}, Buchstaben {i.Letters}, Bilder {i.Images}, Scan {i.Scan}, Massstäbe {string.Join(",", i.Scales)}");
    CadFile.WriteDxf(PdfImport.Convert(args[1], pg, double.Parse(args[4])), args[2]);
    return 0;
}
if (args.Length == 3 && args[0] == "dxf") // Umwandlung DWG → DXF, mit Vergleich der Objektarten
{
    var f = CadFile.Read(args[1]); var a = SceneBuilder.Build(f.Doc); f.ExportDxf(args[2]);
    var b = SceneBuilder.Build(CadFile.Read(args[2]).Doc);
    foreach (var g in a.Prims.Concat(b.Prims).Select(p => p.Name).Distinct()) { int x = a.Prims.Count(p => p.Name == g), y = b.Prims.Count(p => p.Name == g); if (x != y) Console.WriteLine($"  {g}: {x} → {y}"); }
    return 0;
}
if (args.Length == 2 && args[0] == "demo") { CadFile.WriteDxf(Demo.Create(), args[1]); return 0; }
if (args.Length == 2 && args[0] == "testpdf") { File.WriteAllBytes(args[1], SelfTest.MakePdf(0)); return 0; }
return SelfTest.Run(args.Length > 0 ? args[0] : null);
