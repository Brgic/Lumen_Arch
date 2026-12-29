using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Lumen.Arch.Tests;

/// <summary>Zeichnet mit demselben Renderer wie die App, nur in eine SVG-Datei – zur Sichtkontrolle.</summary>
sealed class SvgPainter : IPainter
{
    readonly StringBuilder b = new(); int clip;
    static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    static string C(int argb) => $"rgb({(argb >> 16) & 255},{(argb >> 8) & 255},{argb & 255})\" {{0}}-opacity=\"{F(((argb >> 24) & 255) / 255.0)}";
    public int Count;

    public void Segments(float[] xy, int count, int argb, float width)
    {
        Count += count / 4;
        b.Append("<path fill=\"none\" stroke-linecap=\"round\" stroke=\"").Append(C(argb).Replace("{0}", "stroke")).Append("\" stroke-width=\"").Append(F(width)).Append("\" d=\"");
        for (int i = 0; i < count; i += 4) b.Append('M').Append(F(xy[i])).Append(' ').Append(F(xy[i + 1])).Append('L').Append(F(xy[i + 2])).Append(' ').Append(F(xy[i + 3]));
        b.Append("\"/>\n");
    }

    public void Fill(List<List<P2>> contours, int argb)
    {
        b.Append("<path fill-rule=\"evenodd\" fill=\"").Append(C(argb).Replace("{0}", "fill")).Append("\" d=\"");
        foreach (var c in contours) { for (int i = 0; i < c.Count; i++) b.Append(i == 0 ? 'M' : 'L').Append(F(c[i].X)).Append(' ').Append(F(c[i].Y)); b.Append('Z'); }
        b.Append("\"/>\n");
    }

    public void Text(string s, P2 at, P2 u, P2 v, float ha, VAlign va, int argb)
    {
        double dy = va switch { VAlign.Middle => -.5, VAlign.Top => -1, _ => 0 }; const double e = .711;
        P2 o = at + v * dy;
        b.Append($"<text xml:space=\"preserve\" font-family=\"Roboto, Arial\" font-size=\"10\" text-anchor=\"{(ha == 0 ? "start" : ha == 1 ? "end" : "middle")}\" fill=\"{C(argb).Replace("{0}", "fill")}\" transform=\"matrix({F6(u.X * e / 7.11)} {F6(u.Y * e / 7.11)} {F6(-v.X * e / 7.11)} {F6(-v.Y * e / 7.11)} {F(o.X)} {F(o.Y)}) scale({F6(1 / e)})\">{System.Security.SecurityElement.Escape(s)}</text>\n");
    }
    static string F6(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    public void PushClip(float x0, float y0, float x1, float y1) => b.Append($"<clipPath id=\"c{++clip}\"><rect x=\"{F(x0)}\" y=\"{F(y0)}\" width=\"{F(x1 - x0)}\" height=\"{F(y1 - y0)}\"/></clipPath><g clip-path=\"url(#c{clip})\">\n");
    public void PopClip() => b.Append("</g>\n");

    public static void Save(Scene s, string file, int w, int h, bool dark, Box? area = null)
    {
        var p = new SvgPainter(); var st = new RenderStyle { Dark = dark };
        new Renderer().Draw(s, Camera.Fit(area ?? s.Extents, w, h, 20), p, st);
        string bg = "#" + (st.Background & 0xFFFFFF).ToString("X6");
        File.WriteAllText(file, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{w}\" height=\"{h}\" style=\"background:{bg}\">\n{p.b}</svg>");
    }
}
