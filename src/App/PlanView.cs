using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.Content;
using Android.Graphics;
using Android.Views;

namespace Lumen.Arch.App;

enum Tool { Pan, Distance, Chain, Area, Angle, Info, Calibrate }

/// <summary>Planansicht: zeichnet im Hintergrund, verschiebt und zoomt flüssig, fängt Punkte und misst.</summary>
sealed class PlanView : View
{
    // ------------------------------------------------------------ Zustand
    Scene scene; Bitmap image; Camera v; bool fitted;
    public readonly RenderStyle Style = new();
    public Ruler Ruler = new();
    public List<Measurement> Marks = new();
    public Measurement Current; public Prim Picked;
    public bool Snap = true, Ortho;
    public int PadTop, PadBottom, Lift; // Lift: Platz für die Messkarte über der Werkzeugleiste
    public Action Changed; public Action<Measurement> Done; public Action<Prim, P2> Pick;
    Tool tool;

    public Tool Tool
    {
        get => tool;
        set { tool = value; Current = null; Picked = null; cursor = null; Invalidate(); Changed?.Invoke(); }
    }

    public Scene Scene => scene;

    public void Show(Scene s, Bitmap img)
    {
        lock (gate) { scene = s; image = img; ready = -1; }
        Current = null; Picked = null; fitted = false; FitAll();
    }

    public PlanView(Context c) : base(c)
    {
        Style.Dp = Ui.Density;
        slop = ViewConfiguration.Get(c).ScaledTouchSlop;
        stroke.SetStyle(Paint.Style.Stroke); stroke.StrokeCap = Paint.Cap.Round; stroke.StrokeJoin = Paint.Join.Round;
        label.SetTypeface(Ui.Medium); label.TextSize = 14 * Resources.DisplayMetrics.Density * Math.Min(1.3f, Resources.Configuration.FontScale);
        ContentDescription = "Plan";
        worker = new Thread(Loop, 8 << 20) { IsBackground = true, Name = "Zeichnen" }; worker.Start();
    }

    // ------------------------------------------------------------ Zeichnen im Hintergrund
    readonly object gate = new();
    readonly Thread worker;
    readonly Bitmap[] buf = new Bitmap[3]; // eines sichtbar, eines evtl. noch auf dem Weg zur GPU, eines in Arbeit
    readonly Camera[] bufView = new Camera[3];
    int ready = -1, next; bool dirty, stop; volatile bool abort;
    const float Margin = .12f;

    void Redraw() { lock (gate) { dirty = true; Monitor.Pulse(gate); } Invalidate(); }
    public void Refresh() { lock (gate) { abort = true; } Redraw(); }

    public void Stop()
    {
        lock (gate) { stop = true; abort = true; Monitor.Pulse(gate); }
        if (worker.Join(3000)) foreach (var b in buf) b?.Recycle();
    }

    void Loop()
    {
        var r = new Renderer(); var p = new CanvasPainter(); var canvas = new Canvas(); var smooth = new Paint(PaintFlags.FilterBitmap);
        while (true)
        {
            Scene s; Bitmap img; Camera w; int slot;
            lock (gate)
            {
                while (!dirty && !stop) Monitor.Wait(gate);
                if (stop) return;
                dirty = false; abort = false; s = scene; img = image; w = v; slot = next;
            }
            if (s == null || w.W < 1 || w.H < 1) continue;
            try
            {
                w.W = Math.Ceiling(w.W * (1 + 2 * Margin)); w.H = Math.Ceiling(w.H * (1 + 2 * Margin));
                var b = buf[slot];
                if (b == null || b.Width != (int)w.W || b.Height != (int)w.H) { b?.Recycle(); buf[slot] = b = Bitmap.CreateBitmap((int)w.W, (int)w.H, Bitmap.Config.Argb8888); }
                canvas.SetBitmap(b); canvas.DrawColor(new Color(Style.Background), PorterDuff.Mode.Src);
                if (img != null && s.ImageBox is Box ib)
                    using (var dst = new RectF((float)w.Px(ib.X0), (float)w.Py(ib.Y1), (float)w.Px(ib.X1), (float)w.Py(ib.Y0))) canvas.DrawBitmap(img, null, dst, smooth);
                p.G = canvas;
                bool ok = r.Draw(s, w, p, Style, () => abort);
                canvas.SetBitmap(null);
                lock (gate)
                {
                    if (!ok) { dirty = true; continue; }
                    if (s != scene) continue;
                    bufView[slot] = w; ready = slot; next = (slot + 1) % 3;
                }
                PostInvalidate();
            }
            catch (Java.Lang.OutOfMemoryError) { Thread.Sleep(500); }
        }
    }

    // ------------------------------------------------------------ Ansicht
    protected override void OnSizeChanged(int w, int h, int ow, int oh)
    {
        base.OnSizeChanged(w, h, ow, oh);
        v.W = w; v.H = h;
        if (!fitted) FitAll(); else Redraw();
    }

    public void FitAll()
    {
        if (scene == null || Width == 0) return;
        fitted = true;
        double top = PadTop, bottom = PadBottom, h = Math.Max(100, Height - top - bottom);
        var f = Camera.Fit(scene.Fit(), Width, h, Ui.Dp(18));
        v.K = f.K; v.X = f.X; v.Y = f.Y + (top - bottom) / 2 / f.K; v.W = Width; v.H = Height;
        Redraw();
    }

    void Zoom(double k, double fx, double fy)
    {
        var a = v.World(fx, fy);
        double fit = Camera.Fit(scene.Extents, Width, Height, 0).K;
        v.K = Math.Clamp(v.K * k, fit / 20, fit * 1e5);
        var b = v.World(fx, fy);
        v.X += a.X - b.X; v.Y += a.Y - b.Y;
    }

    // ------------------------------------------------------------ Berührung
    readonly int slop;
    float downX, downY, lastX, lastY, span; bool moved, multi; long downAt, tapAt; float tapX, tapY;
    P2? cursor; SnapHit hit; SnapType lastType;
    bool Measuring => tool is not (Tool.Pan or Tool.Info);

    public override bool OnTouchEvent(MotionEvent e)
    {
        if (scene == null) return true;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                downX = lastX = e.GetX(); downY = lastY = e.GetY(); moved = multi = false; downAt = e.EventTime;
                if (Measuring) Track(e.GetX(), e.GetY());
                break;
            case MotionEventActions.PointerDown:
                multi = true; cursor = null; Focus(e, -1, out lastX, out lastY, out span); Invalidate();
                break;
            case MotionEventActions.PointerUp:
                Focus(e, e.ActionIndex, out lastX, out lastY, out span);
                break;
            case MotionEventActions.Move:
                if (multi)
                {
                    Focus(e, -1, out float fx, out float fy, out float sp);
                    v.X -= (fx - lastX) / v.K; v.Y += (fy - lastY) / v.K;
                    if (span > 0 && sp > 0 && e.PointerCount > 1) Zoom(sp / span, fx, fy);
                    lastX = fx; lastY = fy; span = sp; Redraw();
                }
                else if (Measuring) { if (Far(e)) moved = true; Track(e.GetX(), e.GetY()); }
                else
                {
                    if (!moved && Far(e)) { moved = true; lastX = e.GetX(); lastY = e.GetY(); }
                    if (moved) { v.X -= (e.GetX() - lastX) / v.K; v.Y += (e.GetY() - lastY) / v.K; lastX = e.GetX(); lastY = e.GetY(); Redraw(); }
                }
                break;
            case MotionEventActions.Up:
                if (!multi && Measuring) { Track(e.GetX(), e.GetY()); cursor = null; Commit(); }
                else if (!multi && !moved) Tap(e);
                cursor = null; Invalidate();
                break;
            case MotionEventActions.Cancel: cursor = null; Invalidate(); break;
        }
        return true;
    }

    bool Far(MotionEvent e) => Math.Abs(e.GetX() - downX) + Math.Abs(e.GetY() - downY) > slop;

    static void Focus(MotionEvent e, int skip, out float x, out float y, out float span)
    {
        x = y = span = 0; int n = 0;
        for (int i = 0; i < e.PointerCount; i++) if (i != skip) { x += e.GetX(i); y += e.GetY(i); n++; }
        x /= n; y /= n;
        for (int i = 0; i < e.PointerCount; i++) if (i != skip) span += (float)Math.Sqrt((e.GetX(i) - x) * (e.GetX(i) - x) + (e.GetY(i) - y) * (e.GetY(i) - y));
        span = n > 1 ? span / n : 0;
    }

    void Tap(MotionEvent e)
    {
        float x = e.GetX(), y = e.GetY();
        if (tool == Tool.Info)
        {
            var at = v.World(x, y);
            Picked = Snapper.Pick(scene, at, Ui.Dp(20) / v.K); Pick?.Invoke(Picked, at);
            return;
        }
        if (e.EventTime - tapAt < 320 && Math.Abs(x - tapX) + Math.Abs(y - tapY) < Ui.Dp(48)) { Zoom(2.5, x, y); Redraw(); tapAt = 0; return; }
        tapAt = e.EventTime; tapX = x; tapY = y;
    }

    void Track(float x, float y)
    {
        var raw = v.World(x, y); cursor = raw;
        P2? from = Current?.Pts.Count > 0 ? Current.Pts[^1] : null;
        var own = Marks.SelectMany(m => m.Pts).Concat(Current?.Pts ?? Enumerable.Empty<P2>());
        hit = Snap ? Snapper.Find(scene, raw, Ui.Dp(24) / v.K, own) : new SnapHit(raw, SnapType.None);
        if (Ortho && from is P2 f) // nur waagrecht oder senkrecht zum letzten Punkt
        {
            P2 p = hit.P; bool h = Math.Abs(raw.X - f.X) >= Math.Abs(raw.Y - f.Y);
            hit = new SnapHit(h ? new P2(p.X, f.Y) : new P2(f.X, p.Y), hit.Type);
        }
        if (hit.Type != lastType && hit.Type is not (SnapType.None or SnapType.Near)) PerformHapticFeedback(FeedbackConstants.ClockTick);
        lastType = hit.Type;
        Changed?.Invoke(); Invalidate();
    }

    void Commit()
    {
        Current ??= new Measurement { Kind = tool switch { Tool.Chain => MeasureKind.Chain, Tool.Area => MeasureKind.Area, Tool.Angle => MeasureKind.Angle, _ => MeasureKind.Distance } };
        if (Current.Pts.Count > 0 && Current.Pts[^1].Dist(hit.P) < 1 / v.K) { Changed?.Invoke(); return; } // zweimal derselbe Punkt
        // Auf den ersten Punkt getippt: Fläche schliessen
        if (Current.Kind == MeasureKind.Area && Current.Pts.Count > 2 && Current.Pts[0].Dist(hit.P) < Ui.Dp(16) / v.K) { Finish(); return; }
        Current.Pts.Add(hit.P);
        if (Current.Pts.Count >= Current.Need) Finish(); else Changed?.Invoke();
    }

    public void Finish()
    {
        var m = Current; Current = null;
        if (m != null && m.Valid)
        {
            m.Scale = scene.ScaleAt(m.Pts);
            if (tool != Tool.Calibrate) Marks.Add(m);
            Done?.Invoke(m);
        }
        Changed?.Invoke(); Invalidate();
    }

    public void Undo()
    {
        if (Current != null) { Current.Pts.RemoveAt(Current.Pts.Count - 1); if (Current.Pts.Count == 0) Current = null; }
        else if (Marks.Count > 0) Marks.RemoveAt(Marks.Count - 1);
        Changed?.Invoke(); Invalidate();
    }

    /// <summary>Laufende Messung samt Fingerposition.</summary>
    public Measurement Preview()
    {
        if (cursor == null) return Current;
        var m = new Measurement { Kind = Current?.Kind ?? MeasureKind.Distance };
        if (Current != null) m.Pts.AddRange(Current.Pts);
        if (m.Pts.Count < m.Need) m.Pts.Add(hit.P);
        m.Scale = scene.ScaleAt(m.Pts);
        return m;
    }

    public string SnapText => cursor != null && Snap ? Snapper.Label(hit.Type) : null;

    // ------------------------------------------------------------ Oberfläche
    readonly Paint stroke = new(PaintFlags.AntiAlias), fill = new(PaintFlags.AntiAlias), label = new(PaintFlags.AntiAlias), bmp = new(PaintFlags.FilterBitmap);
    readonly Path path = new(); readonly Matrix mx = new(); readonly RectF rc = new(); CanvasPainter loupePainter; Renderer loupeRender;

    protected override void OnDraw(Canvas g)
    {
        base.OnDraw(g);
        g.DrawColor(new Color(Style.Background));
        if (scene == null) return;
        lock (gate)
            if (ready >= 0)
            {
                var f = bufView[ready]; var o = v.Screen(f.World(0, 0)); float k = (float)(v.K / f.K);
                mx.SetScale(k, k); mx.PostTranslate((float)o.X, (float)o.Y);
                g.DrawBitmap(buf[ready], mx, bmp);
            }
        DrawMarks(g, v, true);
        ScaleBar(g);
        if (cursor is P2 c) Loupe(g, c);
    }

    Color Accent => Style.Dark ? Ui.Primary : new Color(unchecked((int)0xFF00718A));

    void DrawMarks(Canvas g, in Camera w, bool labels)
    {
        if (Picked != null) Highlight(g, w, Picked);
        foreach (var m in Marks) Mark(g, w, m, false, labels);
        var p = Preview(); if (p != null && p.Pts.Count > 0) Mark(g, w, p, true, labels);
        foreach (var (at, text, col) in pills) Pill(g, at, text, col); // Zahlen immer zuoberst
        pills.Clear();
    }

    readonly List<(P2 at, string text, Color col)> pills = new();

    void Mark(Canvas g, in Camera w, Measurement m, bool live, bool labels)
    {
        var col = live ? Ui.Warn : Accent; if (live && !Style.Dark) col = new Color(unchecked((int)0xFFB35A00));
        var pts = new List<P2>(); foreach (var q in m.Pts) pts.Add(w.Screen(q));
        path.Rewind(); for (int i = 0; i < pts.Count; i++) if (i == 0) path.MoveTo((float)pts[i].X, (float)pts[i].Y); else path.LineTo((float)pts[i].X, (float)pts[i].Y);
        if (m.Kind == MeasureKind.Area && pts.Count > 2)
        {
            path.Close(); fill.Color = new Color(col.R, col.G, col.B, (byte)46); g.DrawPath(path, fill);
        }
        stroke.Color = col; stroke.StrokeWidth = Ui.Dp(2); g.DrawPath(path, stroke);
        fill.Color = col; foreach (var q in pts) g.DrawCircle((float)q.X, (float)q.Y, Ui.Dp(3.5f), fill);
        if (!labels) return;
        if (m.Kind == MeasureKind.Angle && pts.Count == 3)
        {
            double a = Math.Atan2(pts[0].Y - pts[1].Y, pts[0].X - pts[1].X), b = Math.Atan2(pts[2].Y - pts[1].Y, pts[2].X - pts[1].X), d = Math.IEEERemainder(b - a, Geo.Tau);
            float r = (float)Math.Min(Ui.Dp(36), Math.Min(pts[0].Dist(pts[1]), pts[2].Dist(pts[1])) * .8);
            rc.Set((float)pts[1].X - r, (float)pts[1].Y - r, (float)pts[1].X + r, (float)pts[1].Y + r);
            g.DrawArc(rc, (float)(a * 180 / Math.PI), (float)(d * 180 / Math.PI), false, stroke);
            pills.Add((pts[1] + new P2(Math.Cos(a + d / 2), Math.Sin(a + d / 2)) * (r + Ui.Dp(28)), m.Main(Ruler), col));
        }
        else if (m.Valid)
        {
            P2 at = m.Kind switch { MeasureKind.Distance => (pts[0] + pts[1]) * .5, MeasureKind.Chain => pts[^1] + new P2(0, -Ui.Dp(22)), _ => new P2(pts.Average(q => q.X), pts.Average(q => q.Y)) };
            if (m.Kind == MeasureKind.Distance && pts[0].Dist(pts[1]) < Ui.Dp(90)) at += new P2(0, -Ui.Dp(24)); // kurzes Mass nicht verdecken
            pills.Add((at, m.Main(Ruler), col));
        }
    }

    void Pill(Canvas g, P2 at, string s, Color col)
    {
        float w = label.MeasureText(s) / 2 + Ui.Dp(8), h = label.TextSize * .85f, x = (float)at.X, y = (float)at.Y;
        if (x < -w || y < -h || x > Width + w || y > Height + h) return;
        rc.Set(x - w, y - h, x + w, y + h);
        fill.Color = Ui.Card; g.DrawRoundRect(rc, h, h, fill);
        stroke.Color = col; stroke.StrokeWidth = Ui.Dp(1); g.DrawRoundRect(rc, h, h, stroke);
        label.Color = Ui.Text; label.TextAlign = Paint.Align.Center; g.DrawText(s, x, y + label.TextSize * .36f, label);
    }

    void Highlight(Canvas g, in Camera w, Prim p)
    {
        stroke.Color = Ui.Warn; stroke.StrokeWidth = Ui.Dp(3.5f); path.Rewind();
        if (p.Kind == PrimKind.Text)
        {
            P2 a = w.Screen(new P2(p.Box.X0, p.Box.Y1)), b = w.Screen(new P2(p.Box.X1, p.Box.Y0));
            path.AddRect((float)a.X, (float)a.Y, (float)b.X, (float)b.Y, Path.Direction.Cw);
        }
        else
        {
            var l = p.Flatten(360); int parts = p.Starts?.Length ?? 1;
            for (int c = 0; c < parts; c++)
            {
                int from = p.Starts?[c] ?? 0, to = p.Starts != null && c + 1 < parts ? p.Starts[c + 1] : l.Count;
                for (int i = from; i < to; i++) { var q = w.Screen(l[i]); if (i == from) path.MoveTo((float)q.X, (float)q.Y); else path.LineTo((float)q.X, (float)q.Y); }
                if (p.Closed || p.Kind == PrimKind.Fill) path.Close();
            }
        }
        g.DrawPath(path, stroke);
    }

    void Loupe(Canvas g, P2 c)
    {
        float r = Ui.Dp(68), x = Ui.Dp(16) + r, y = PadTop + Ui.Dp(12) + r; var f = v.Screen(c);
        if (f.X < x + r + Ui.Dp(40) && f.Y < y + r + Ui.Dp(60)) x = Width - x; // nie unter dem Finger
        // Marke auf dem Plan
        Marker(g, v.Screen(hit.P), hit.Type);
        g.Save();
        path.Rewind(); path.AddCircle(x, y, r, Path.Direction.Cw); g.ClipPath(path);
        g.DrawColor(new Color(Style.Background));
        g.Translate(x - r, y - r);
        var w = new Camera { X = c.X, Y = c.Y, K = v.K * 3, W = 2 * r, H = 2 * r };
        if (image != null && scene.ImageBox is Box ib) { rc.Set((float)w.Px(ib.X0), (float)w.Py(ib.Y1), (float)w.Px(ib.X1), (float)w.Py(ib.Y0)); g.DrawBitmap(image, null, rc, bmp); }
        loupePainter ??= new CanvasPainter(); loupeRender ??= new Renderer(); loupePainter.G = g;
        loupeRender.Draw(scene, w, loupePainter, Style);
        DrawMarks(g, w, false);
        stroke.Color = Accent; stroke.StrokeWidth = Ui.Dp(1); float t = Ui.Dp(9);
        g.DrawLine(r - t, r, r + t, r, stroke); g.DrawLine(r, r - t, r, r + t, stroke);
        Marker(g, w.Screen(hit.P), hit.Type);
        g.Restore();
        stroke.Color = Accent; stroke.StrokeWidth = Ui.Dp(2); g.DrawCircle(x, y, r, stroke);
    }

    /// <summary>Fangsymbole wie in CAD: Quadrat = Endpunkt, Dreieck = Mitte, Kreis = Zentrum, Kreuz = Schnittpunkt.</summary>
    void Marker(Canvas g, P2 p, SnapType t)
    {
        float x = (float)p.X, y = (float)p.Y, s = Ui.Dp(7);
        stroke.Color = Style.Dark ? Ui.Warn : new Color(unchecked((int)0xFFB35A00)); stroke.StrokeWidth = Ui.Dp(2.2f);
        path.Rewind();
        switch (t)
        {
            case SnapType.End: path.AddRect(x - s, y - s, x + s, y + s, Path.Direction.Cw); break;
            case SnapType.Mid: path.MoveTo(x, y - s); path.LineTo(x + s, y + s * .8f); path.LineTo(x - s, y + s * .8f); path.Close(); break;
            case SnapType.Center: path.AddCircle(x, y, s, Path.Direction.Cw); break;
            case SnapType.Quadrant: path.MoveTo(x, y - s); path.LineTo(x + s, y); path.LineTo(x, y + s); path.LineTo(x - s, y); path.Close(); break;
            case SnapType.Cross: path.MoveTo(x - s, y - s); path.LineTo(x + s, y + s); path.MoveTo(x + s, y - s); path.LineTo(x - s, y + s); break;
            case SnapType.Near: path.MoveTo(x - s, y - s); path.LineTo(x + s, y - s); path.LineTo(x - s, y + s); path.LineTo(x + s, y + s); path.Close(); break;
            default: path.AddCircle(x, y, Ui.Dp(2), Path.Direction.Cw); break;
        }
        g.DrawPath(path, stroke);
    }

    void ScaleBar(Canvas g)
    {
        double k = scene.Paper ? scene.ScaleAt(new[] { v.World(Width / 2.0, Height / 2.0) }) : 1;
        double mmPx = Ruler.Mm(1 / k) / v.K; if (!(mmPx > 0) || !double.IsFinite(mmPx)) return;
        double want = mmPx * Ui.Dp(84), p = Math.Pow(10, Math.Floor(Math.Log10(want))), n = want / p, len = (n >= 5 ? 5 : n >= 2 ? 2 : 1) * p;
        float w = (float)(len / mmPx), x = Ui.Dp(18), y = Height - PadBottom - Lift - Ui.Dp(14), t = Ui.Dp(5);
        stroke.Color = Style.Dark ? Ui.Dim : new Color(unchecked((int)0xFF455A60)); stroke.StrokeWidth = Ui.Dp(1.5f);
        g.DrawLine(x, y, x + w, y, stroke); g.DrawLine(x, y - t, x, y, stroke); g.DrawLine(x + w, y - t, x + w, y, stroke);
        label.Color = stroke.Color; label.TextAlign = Paint.Align.Left; float ts = label.TextSize; label.TextSize = ts * .82f;
        g.DrawText(len >= 1000 ? $"{len / 1000:0.###} m" : len >= 10 ? $"{len / 10:0.##} cm" : $"{len:0.####} mm", x + Ui.Dp(5), y - Ui.Dp(5), label); label.TextSize = ts;
    }
}
