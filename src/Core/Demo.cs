using System;
using System.Collections.Generic;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Lumen.Arch;

/// <summary>Beispielplan: kleine Wohnung, Einheit Millimeter.</summary>
public static class Demo
{
    public static CadDocument Create()
    {
        var d = new CadDocument(ACadVersion.AC1027);
        d.Header.InsUnits = UnitsType.Millimeters;
        Layer L(string n, short c, LineWeightType w = LineWeightType.Default) { var l = new Layer(n) { Color = new Color(c), LineWeight = w }; d.Layers.Add(l); return l; }
        Layer wall = L("Wände", 7, LineWeightType.W50), fill = L("Wände Füllung", 8), door = L("Türen", 30), win = L("Fenster", 4), furn = L("Möbel", 252),
              dim = L("Masse", 3), txt = L("Text", 2), axis = L("Achsen", 1), tile = L("Platten", 251);
        var dash = new LineType("Strichpunkt"); foreach (double s in new[] { 400.0, -100, 0, -100 }) dash.AddSegment(new LineType.Segment { Length = s });
        d.LineTypes.Add(dash); axis.LineType = dash;
        var e = d.ModelSpace.Entities;

        void Box(Layer l, double x0, double y0, double x1, double y1)
        {
            e.Add(new LwPolyline(new[] { new XY(x0, y0), new XY(x1, y0), new XY(x1, y1), new XY(x0, y1) }.ConvertAll()) { IsClosed = true, Layer = l });
        }
        void Wall(double x0, double y0, double x1, double y1)
        {
            var h = new Hatch { IsSolid = true, Pattern = HatchPattern.Solid, Layer = fill };
            var b = new Hatch.BoundaryPath { Flags = BoundaryPathFlags.External | BoundaryPathFlags.Polyline };
            b.Edges.Add(new Hatch.BoundaryPath.Polyline(new[] { new XYZ(x0, y0, 0), new XYZ(x1, y0, 0), new XYZ(x1, y1, 0), new XYZ(x0, y1, 0) }, true));
            h.Paths.Add(b); e.Add(h);
            Box(wall, x0, y0, x1, y1);
        }
        void Txt(string s, double x, double y, double h, Layer l) => e.Add(new TextEntity(s) { InsertPoint = new XYZ(x, y, 0), AlignmentPoint = new XYZ(x, y, 0), HorizontalAlignment = TextHorizontalAlignment.Center, Height = h, Layer = l });

        // Aussenwände 300, Innenwände 120; innen 9400 × 6400
        Wall(0, 0, 1500, 300); Wall(3300, 0, 6300, 300); Wall(8100, 0, 10000, 300);
        Wall(0, 6700, 1800, 7000); Wall(3000, 6700, 6900, 7000); Wall(8100, 6700, 10000, 7000);
        Wall(0, 300, 300, 6700); Wall(9700, 300, 10000, 1200); Wall(9700, 2200, 10000, 6700);
        Wall(5000, 300, 5120, 2600); Wall(5000, 3500, 5120, 6700);
        Wall(5120, 4000, 6000, 4120); Wall(6900, 4000, 9700, 4120);
        void Win(double x0, double y0, double x1, double y1) { Box(win, x0, y0, x1, y1); e.Add(new Line(new XYZ(x0, (y0 + y1) / 2, 0), new XYZ(x1, (y0 + y1) / 2, 0)) { Layer = win }); }
        Win(1500, 90, 3300, 210); Win(6300, 90, 8100, 210); Win(1800, 6790, 3000, 6910); Win(6900, 6790, 8100, 6910);

        // Türblock 900 breit
        var db = new BlockRecord("Tür 90"); d.BlockRecords.Add(db);
        db.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(0, 900, 0)) { LineWeight = LineWeightType.W35 });
        db.Entities.Add(new Arc(new XYZ(0, 0, 0), 900, 0, Math.PI / 2));
        void Door(double x, double y, double rot, double sx = 1, double sy = 1) => e.Add(new Insert(db) { InsertPoint = new XYZ(x, y, 0), Rotation = rot, XScale = sx, YScale = sy, Layer = door });
        Door(5120, 2600, Math.PI / 2, 1, -1); Door(6000, 4000, 0, 1, -1); Door(9700, 1200, Math.PI / 2, 1.1111111, 1.1111111);

        // Möbel
        Box(furn, 500, 4500, 2500, 6500); Box(furn, 600, 5900, 1400, 6400); Box(furn, 1600, 5900, 2400, 6400);
        e.Add(new Circle(new XYZ(2600, 2000, 0), 600) { Layer = furn });
        for (int i = 0; i < 4; i++) e.Add(new Circle(new XYZ(2600 + 850 * Math.Cos(i * Math.PI / 2), 2000 + 850 * Math.Sin(i * Math.PI / 2), 0), 210) { Layer = furn });
        Box(furn, 5120, 300, 5720, 2400); e.Add(new Circle(new XYZ(5420, 800, 0), 180) { Layer = furn }); e.Add(new Circle(new XYZ(5420, 1300, 0), 180) { Layer = furn });
        e.Add(new Ellipse { Center = new XYZ(8900, 6250, 0), MajorAxisEndPoint = new XYZ(300, 0, 0), RadiusRatio = .7, Layer = furn });
        Box(furn, 8500, 5950, 9300, 6550); Box(furn, 5220, 5700, 6120, 6600);
        e.Add(new Circle(new XYZ(5670, 6150, 0), 45) { Layer = furn });

        // Plattenboden im Bad
        var tiles = new Hatch { Pattern = new HatchPattern("PLATTEN"), PatternType = HatchPatternType.Custom, Layer = tile };
        tiles.Pattern.Lines.Add(new HatchPattern.Line { Angle = 0, BasePoint = new XY(5120, 4120), Offset = new XY(0, 300) });
        tiles.Pattern.Lines.Add(new HatchPattern.Line { Angle = Math.PI / 2, BasePoint = new XY(5120, 4120), Offset = new XY(-300, 0) });
        var tb = new Hatch.BoundaryPath { Flags = BoundaryPathFlags.External | BoundaryPathFlags.Polyline };
        tb.Edges.Add(new Hatch.BoundaryPath.Polyline(new[] { new XYZ(5120, 4120, 0), new XYZ(9700, 4120, 0), new XYZ(9700, 6700, 0), new XYZ(5120, 6700, 0) }, true));
        tiles.Paths.Add(tb); e.Add(tiles);

        Txt("Zimmer", 3700, 4300, 220, txt); Txt("30.1 m²", 3700, 3950, 160, txt);
        Txt("Küche / Wohnen", 7700, 2300, 220, txt); Txt("16.9 m²", 7700, 1950, 160, txt);
        Txt("Bad", 7500, 5300, 220, txt); Txt("11.8 m²", 7500, 4950, 160, txt);
        Txt("Lumen Arch · Beispielplan · M 1:50", 5000, -2300, 260, txt);

        // Achsen und Masse
        foreach (double x in new[] { 150.0, 5060, 9850 }) e.Add(new Line(new XYZ(x, -900, 0), new XYZ(x, 7900, 0)) { Layer = axis });
        var ds = new DimensionStyle("Lumen") { TextHeight = 180, ArrowSize = 150, DecimalPlaces = 0 };
        d.DimensionStyles.Add(ds);
        void Dim(double x0, double y0, double x1, double y1, double px, double py)
        {
            bool v = x0 == x1; double len = Math.Abs(v ? y1 - y0 : x1 - x0);
            var b = new BlockRecord("*D" + (dimNo++));
            void Ln(double a, double c, double f, double g) => b.Entities.Add(new Line(new XYZ(a, c, 0), new XYZ(f, g, 0)));
            void Tick(double a, double c) => b.Entities.Add(new Line(new XYZ(a - 80, c - 80, 0), new XYZ(a + 80, c + 80, 0)) { LineWeight = LineWeightType.W50 });
            if (v) { Ln(px, y0 - 100, px, y1 + 100); Ln(x0, y0, px - 100, y0); Ln(x1, y1, px - 100, y1); Tick(px, y0); Tick(px, y1); }
            else { Ln(x0 - 100, py, x1 + 100, py); Ln(x0, y0, x0, py - 100); Ln(x1, y1, x1, py - 100); Tick(x0, py); Tick(x1, py); }
            b.Entities.Add(new MText(((int)len).ToString()) { InsertPoint = v ? new XYZ(px - 70, (y0 + y1) / 2, 0) : new XYZ((x0 + x1) / 2, py + 70, 0), AttachmentPoint = AttachmentPointType.BottomCenter, Height = 180, AlignmentPoint = v ? new XYZ(0, 1, 0) : new XYZ(1, 0, 0) });
            d.BlockRecords.Add(b);
            e.Add(new DimensionLinear { FirstPoint = new XYZ(x0, y0, 0), SecondPoint = new XYZ(x1, y1, 0), DefinitionPoint = v ? new XYZ(px, y1, 0) : new XYZ(x1, py, 0), Rotation = v ? Math.PI / 2 : 0, Style = ds, Block = b, Layer = dim });
        }
        Dim(0, 0, 10000, 0, 0, -1500); Dim(0, 0, 1500, 0, 0, -900); Dim(1500, 0, 3300, 0, 0, -900); Dim(3300, 0, 6300, 0, 0, -900); Dim(6300, 0, 8100, 0, 0, -900); Dim(8100, 0, 10000, 0, 0, -900);
        Dim(0, 0, 0, 7000, -900, 0);
        return d;
    }

    static int dimNo = 1;
    static IVector[] ConvertAll(this XY[] a) => Array.ConvertAll(a, x => (IVector)x);
}
