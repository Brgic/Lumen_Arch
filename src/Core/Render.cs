using System;
using System.Collections.Generic;

namespace Lumen.Arch;

/// <summary>Bildschirmausschnitt: Welt → Pixel, y nach unten.</summary>
public struct Camera
{
    public double X, Y, K; // Weltpunkt in der Bildmitte, Pixel pro Einheit
    public double W, H;
    public readonly double Px(double x) => (x - X) * K + W / 2;
    public readonly double Py(double y) => H / 2 - (y - Y) * K;
    public readonly P2 World(double px, double py) => new(X + (px - W / 2) / K, Y + (H / 2 - py) / K);
    public readonly P2 Screen(P2 p) => new(Px(p.X), Py(p.Y));
    public static Camera Fit(Box b, double w, double h, double pad)
    {
        double bw = Math.Max(b.W, 1e-9), bh = Math.Max(b.H, 1e-9);
        double k = Math.Min(Math.Max(1, w - 2 * pad) / bw, Math.Max(1, h - 2 * pad) / bh);
        if (b.W < 1e-9 && b.H < 1e-9) k = 1;
        return new Camera { X = b.Center.X, Y = b.Center.Y, K = k, W = w, H = h };
    }
}

public interface IPainter
{
    /// <summary>Unabhängige Strecken x0,y0,x1,y1,… mit runden Enden.</summary>
    void Segments(float[] xy, int count, int argb, float width);
    void Fill(List<List<P2>> contours, int argb);
    /// <summary>u, v: Pixelvektoren für eine Texthöhe in Schreibrichtung (mit Breitenfaktor) und nach oben.</summary>
    void Text(string s, P2 at, P2 u, P2 v, float ha, VAlign va, int argb);
    void PushClip(float x0, float y0, float x1, float y1);
    void PopClip();
}

public sealed class RenderStyle
{
    public bool Dark = true;
    public int Background => Dark ? unchecked((int)0xFF0B0E10) : unchecked((int)0xFFFFFFFF);
    public bool Weights = true;
    public float Dp = 1;
}

public sealed class Renderer
{
    readonly float[] buf = new float[8192];
    int n;
    int col; float wid;
    IPainter g;
    Box vis;

    public static int Resolve(int c, bool dark)
    {
        if (c == Scene.Fg) return dark ? unchecked((int)0xFFE9EDEF) : unchecked((int)0xFF111315);
        if (c == Scene.Bg) return dark ? unchecked((int)0xFF0B0E10) : -1;
        int r = (c >> 16) & 255, gr = (c >> 8) & 255, b = c & 255, a = (c >> 24) & 255;
        double l = (.2126 * r + .7152 * gr + .0722 * b) / 255;
        if (dark && l < .22) // dunkle Farben auf dunklem Grund aufhellen, Farbton behalten
        {
            double t = (.22 - l) / .22 * .55 + .12;
            r = (int)(r + (235 - r) * t); gr = (int)(gr + (238 - gr) * t); b = (int)(b + (240 - b) * t);
        }
        else if (!dark && l > .72) // Gelb, Cyan, Weiss auf Papier abdunkeln
        {
            double t = l > .93 && Math.Max(r, Math.Max(gr, b)) - Math.Min(r, Math.Min(gr, b)) < 24 ? .12 : .62;
            r = (int)(r * t); gr = (int)(gr * t); b = (int)(b * t);
        }
        return (a << 24) | (r << 16) | (gr << 8) | b;
    }

    /// <summary>Zeichnet alles Sichtbare. Bricht ab und liefert false, sobald cancel wahr wird.</summary>
    public bool Draw(Scene s, in Camera v, IPainter painter, RenderStyle st, Func<bool> cancel = null)
    {
        g = painter; n = 0;
        P2 a = v.World(0, v.H), b = v.World(v.W, 0);
        var world = new Box { X0 = a.X, Y0 = a.Y, X1 = b.X, Y1 = b.Y };
        double maxW = 12 * st.Dp;
        vis = new Box { X0 = -maxW, Y0 = -maxW, X1 = v.W + maxW, Y1 = v.H + maxW };
        int clip = -1, tick = 0;
        float hair = 1.1f * st.Dp;
        var pts = new List<P2>();
        foreach (var p in s.Prims)
        {
            if ((++tick & 1023) == 0 && cancel != null && cancel()) { if (clip >= 0) g.PopClip(); return false; }
            if (!p.Box.Hits(world) || !s.Layers[p.Layer].Visible) continue;
            if (p.Clip != clip)
            {
                Flush();
                if (clip >= 0) g.PopClip();
                clip = p.Clip;
                if (clip >= 0)
                {
                    var c = s.Clips[clip].Box;
                    g.PushClip((float)Lim(v.Px(c.X0), v.W), (float)Lim(v.Py(c.Y1), v.H), (float)Lim(v.Px(c.X1), v.W), (float)Lim(v.Py(c.Y0), v.H));
                }
            }
            int argb = Resolve(p.Color, st.Dark);
            float w = hair;
            if (st.Weights && p.Weight > .27f) w = hair * Math.Min(4.5f, .45f + p.Weight / .45f);
            double sizePx = Math.Max(p.Box.W, p.Box.H) * v.K;
            switch (p.Kind)
            {
                case PrimKind.Line:
                    if (p.Width > 0) w = Math.Max(w, (float)Math.Min(p.Width * v.K, 4000));
                    Pen(argb, w);
                    if (sizePx < 1) { Dot(v, p.Box.Center); break; }
                    pts.Clear();
                    foreach (var q in p.Pts) pts.Add(v.Screen(q));
                    if (p.Closed && pts.Count > 2) pts.Add(pts[0]);
                    Stroke(pts, p.Dash, v.K, sizePx);
                    break;
                case PrimKind.Arc:
                    Pen(argb, w);
                    if (sizePx < 1) { Dot(v, p.Box.Center); break; }
                    double rpx = Math.Max(p.Pts[1].Len, p.Pts[2].Len) * v.K;
                    // Abweichung höchstens ein Fünftel Pixel
                    int seg = (int)Math.Clamp(Math.Abs(p.Sweep) / (2 * Math.Acos(1 - Math.Min(.5, .2 / Math.Max(rpx, .4)))), 6, 6000);
                    pts.Clear();
                    for (int i = 0; i <= seg; i++) pts.Add(v.Screen(p.ArcAt(p.A0 + p.Sweep * i / seg)));
                    Stroke(pts, p.Dash, v.K, sizePx);
                    break;
                case PrimKind.Fill:
                    Flush();
                    if (sizePx < .7) break;
                    var cs = new List<List<P2>>(p.Starts?.Length ?? 1);
                    bool far = sizePx > 8000;
                    for (int i = 0; i < (p.Starts?.Length ?? 1); i++)
                    {
                        int from = p.Starts?[i] ?? 0, to = p.Starts != null && i + 1 < p.Starts.Length ? p.Starts[i + 1] : p.Pts.Length;
                        var c = new List<P2>(to - from);
                        for (int k = from; k < to; k++) c.Add(v.Screen(p.Pts[k]));
                        if (far) c = Geo.ClipPoly(c, vis);
                        if (c.Count > 2) cs.Add(c);
                    }
                    if (cs.Count > 0) g.Fill(cs, argb);
                    break;
                case PrimKind.Text:
                    P2 u = new(p.Pts[1].X * v.K, -p.Pts[1].Y * v.K), up = new(p.Pts[2].X * v.K, -p.Pts[2].Y * v.K);
                    double h = up.Len;
                    if (h < 1.2) break;
                    Flush();
                    if (h < 3.2) // zu klein zum Lesen: nur eine zarte Linie
                    {
                        double tw = Scene.TextWidth(p.Text);
                        P2 l = v.Screen(p.Pts[0]) + u * (-p.HA * tw) + up * (p.VA == VAlign.Top ? -.5 : p.VA == VAlign.Middle ? 0 : .5);
                        Pen((argb & 0xFFFFFF) | 0x60000000, (float)h * .6f);
                        Seg(l.X, l.Y, l.X + u.X * tw, l.Y + u.Y * tw);
                        break;
                    }
                    g.Text(p.Text, v.Screen(p.Pts[0]), u, up, p.HA, p.VA, argb);
                    break;
                case PrimKind.Point:
                    Pen(argb, w);
                    P2 o = v.Screen(p.Pts[0]); double d = 3 * st.Dp;
                    Seg(o.X - d, o.Y, o.X + d, o.Y); Seg(o.X, o.Y - d, o.X, o.Y + d);
                    break;
            }
        }
        Flush();
        if (clip >= 0) g.PopClip();
        return true;
    }

    static double Lim(double x, double size) => Math.Clamp(x, -50, size + 50);

    void Pen(int argb, float w)
    {
        if (argb == col && w == wid) return;
        Flush(); col = argb; wid = w;
    }

    void Flush() { if (n > 0) g.Segments(buf, n, col, wid); n = 0; }

    void Dot(in Camera v, P2 c) { P2 o = v.Screen(c); Seg(o.X - .4, o.Y, o.X + .4, o.Y); }

    void Seg(double x0, double y0, double x1, double y1)
    {
        var box = wid > 12 ? vis.Grow(wid) : vis;
        if (!Geo.Clip(box, ref x0, ref y0, ref x1, ref y1, out _, out _)) return;
        Put(x0, y0, x1, y1);
    }

    void Put(double x0, double y0, double x1, double y1)
    {
        if (n + 4 > buf.Length) Flush();
        buf[n++] = (float)x0; buf[n++] = (float)y0; buf[n++] = (float)x1; buf[n++] = (float)y1;
    }

    void Stroke(List<P2> p, double[] dash, double k, double sizePx)
    {
        double total = 0;
        if (dash != null) foreach (double d in dash) total += Math.Abs(d) * k;
        if (dash == null || total < 5 * Math.Max(1, wid * .8) || sizePx < total * .5)
        {
            for (int i = 1; i < p.Count; i++) Seg(p[i - 1].X, p[i - 1].Y, p[i].X, p[i].Y);
            return;
        }
        double run = 0;
        for (int i = 1; i < p.Count; i++)
        {
            double x0 = p[i - 1].X, y0 = p[i - 1].Y, x1 = p[i].X, y1 = p[i].Y, len = p[i].Dist(p[i - 1]);
            double cx0 = x0, cy0 = y0, cx1 = x1, cy1 = y1;
            if (len > 1e-9 && Geo.Clip(vis, ref cx0, ref cy0, ref cx1, ref cy1, out double t0, out double t1))
            {
                double pos = t0 * len, end = t1 * len, dx = (x1 - x0) / len, dy = (y1 - y0) / len;
                double ph = (run + pos) % total;
                int j = 0;
                while (j < dash.Length - 1 && ph >= Math.Abs(dash[j]) * k) { ph -= Math.Abs(dash[j]) * k; j++; }
                while (pos < end)
                {
                    double left = Math.Abs(dash[j]) * k - ph, to = Math.Min(end, pos + Math.Max(left, 0));
                    if (dash[j] > 0) Put(x0 + dx * pos, y0 + dy * pos, x0 + dx * to, y0 + dy * to);
                    else if (dash[j] == 0) Put(x0 + dx * pos, y0 + dy * pos, x0 + dx * (pos + .5), y0 + dy * (pos + .5));
                    pos = to; ph = 0; j = (j + 1) % dash.Length;
                }
            }
            run += len;
        }
    }
}
