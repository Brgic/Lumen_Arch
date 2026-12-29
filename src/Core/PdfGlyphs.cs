using System;
using System.Collections.Generic;
using System.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Parser;
using UglyToad.PdfPig.PdfFonts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace Lumen.Arch;

/// <summary>Umriss eines Buchstabens und ob das PDF sagt, welches Zeichen er ist.</summary>
sealed class PdfGlyph
{
    public bool Known;
    public IReadOnlyList<PdfSubpath> Path; // null: Schrift liefert keinen Umriss
}

/// <summary>
/// Zweiter Durchgang durch den Seiteninhalt nur für die Schrift. PdfPig rät bei Zeichen ohne Unicode-Angabe
/// und gibt Umrisse nicht heraus; hier kommt beides direkt aus der eingebetteten Schrift.
/// </summary>
sealed class PdfGlyphs
{
    readonly Dictionary<(int seq, long x, long y), PdfGlyph> all = new();

    static (int, long, long) Key(int seq, PdfPoint p) => (seq, (long)Math.Round(p.X * 100), (long)Math.Round(p.Y * 100));

    public PdfGlyph Of(Letter l) => all.TryGetValue(Key(l.TextSequence, l.StartBaseLine), out var g) ? g : null;

    public static PdfGlyphs Read(PdfDocument pdf, Page page)
    {
        if (page.Letters.Count == 0) return new PdfGlyphs();
        try { pdf.AddPageFactory<PdfGlyphs, Factory>(); } catch (InvalidOperationException) { } // schon angemeldet
        try { return pdf.GetPage<PdfGlyphs>(page.Number); }
        catch (Exception x) when (x is not OutOfMemoryException) { return new PdfGlyphs(); } // dann entscheidet nur der Text
    }

    /// <summary>Lesbarer Text? Steuerzeichen und private Bereiche stehen für „unbekannt“.</summary>
    public static bool Readable(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char c in s) if ((char.IsControl(c) && !char.IsWhiteSpace(c)) || c is >= '\uE000' and <= '\uF8FF' or >= '\uFFF0') return false;
        return true;
    }

    public sealed class Factory : BasePageFactory<PdfGlyphs>
    {
        public Factory(IPdfTokenScanner scanner, IResourceStore store, ILookupFilterProvider filters, IPageContentParser parser, ParsingOptions options)
            : base(scanner, store, filters, parser, options) { }

        protected override PdfGlyphs ProcessPage(int number, DictionaryToken dictionary, NamedDestinations destinations, MediaBox media, CropBox crop,
            UserSpaceUnit unit, PageRotationDegrees rotation, TransformationMatrix initial, IReadOnlyList<IGraphicsStateOperation> operations) =>
            operations == null || operations.Count == 0 ? new PdfGlyphs()
                : new Processor(number, ResourceStore, PdfScanner, PageContentParser, FilterProvider, crop, unit, rotation, initial, ParsingOptions).Process(number, operations);
    }

    sealed class Processor : BaseStreamProcessor<PdfGlyphs>
    {
        readonly PdfGlyphs result = new();
        readonly Dictionary<(IFont, int), (bool known, IReadOnlyList<PdfSubpath> path)> cache = new();

        public Processor(int number, IResourceStore store, IPdfTokenScanner scanner, IPageContentParser parser, ILookupFilterProvider filters, CropBox crop,
            UserSpaceUnit unit, PageRotationDegrees rotation, TransformationMatrix initial, ParsingOptions options)
            : base(number, store, scanner, parser, filters, crop, unit, rotation, initial, options) { }

        public override PdfGlyphs Process(int number, IReadOnlyList<IGraphicsStateOperation> operations)
        {
            PageNumber = number; CloneAllStates(); ProcessOperations(operations);
            return result;
        }

        public override void RenderGlyph(IFont font, CurrentGraphicsState state, double fontSize, double pointSize, int code, string unicode, long offset,
            in TransformationMatrix rendering, in TransformationMatrix text, in TransformationMatrix transformation, CharacterBoundingBox box)
        {
            if (!cache.TryGetValue((font, code), out var g))
            {
                g.known = font.TryGetUnicode(code, out string u) && Readable(u);
                try { if (font.TryGetNormalisedPath(code, out var path)) g.path = path; } catch (Exception x) when (x is not OutOfMemoryException) { }
                if (g.path != null && Wild(g.path)) g.path = null;
                cache[(font, code)] = g;
            }
            var (r, t, m) = (rendering, text, transformation);
            var start = m.Transform(t.Transform(r.Transform(new PdfPoint(0, 0))));
            result.all.TryAdd(Key(TextSequence, start), new PdfGlyph { Known = g.known, Path = g.path?.Select(p => m.Transform(t.Transform(r.Transform(p)))).ToList() });
        }

        /// <summary>Umriss nicht in Schriftgrösse 1 angegeben? Dann ist er unbrauchbar.</summary>
        static bool Wild(IReadOnlyList<PdfSubpath> path) => path.Any(p => p.GetBoundingRectangle() is PdfRectangle b && (b.Width > 8 || b.Height > 8));

        // Linien, Bilder und Ebenen kommen aus dem normalen Durchgang
        protected override void RenderXObjectImage(XObjectContentRecord x) { }
        protected override void RenderInlineImage(InlineImage x) { }
        protected override void ClipToRectangle(PdfRectangle r, FillingRule f) { }
        public override void BeginSubpath() { }
        public override PdfPoint? CloseSubpath() => null;
        public override void StrokePath(bool close) { }
        public override void FillPath(FillingRule f, bool close) { }
        public override void FillStrokePath(FillingRule f, bool close) { }
        public override void MoveTo(double x, double y) { }
        public override void BezierCurveTo(double x2, double y2, double x3, double y3) { }
        public override void BezierCurveTo(double x1, double y1, double x2, double y2, double x3, double y3) { }
        public override void LineTo(double x, double y) { }
        public override void Rectangle(double x, double y, double w, double h) { }
        public override void EndPath() { }
        public override void ClosePath() { }
        public override void ModifyClippingIntersect(FillingRule f) { }
        public override void BeginMarkedContent(NameToken name, NameToken dictionary, DictionaryToken properties) { }
        public override void EndMarkedContent() { }
        public override void PaintShading(NameToken name) { }
    }
}
