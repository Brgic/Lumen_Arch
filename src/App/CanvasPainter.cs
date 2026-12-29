using System;
using System.Collections.Generic;
using Android.Graphics;

namespace Lumen.Arch.App;

/// <summary>Gibt die Zeichenbefehle des Kerns auf eine Android-Leinwand aus.</summary>
sealed class CanvasPainter : IPainter
{
    public Canvas G;
    readonly Paint line = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Round };
    readonly Paint fill = new(PaintFlags.AntiAlias);
    readonly Paint text = new(PaintFlags.AntiAlias | PaintFlags.LinearText) { TextSize = 100 };
    readonly Path path = new();
    readonly Matrix m = new();
    readonly float[] mv = new float[9];

    public CanvasPainter()
    {
        line.SetStyle(Paint.Style.Stroke); fill.SetStyle(Paint.Style.Fill);
        text.SetTypeface(Ui.Regular);
        path.SetFillType(Path.FillType.EvenOdd);
    }

    public void Segments(float[] xy, int count, int argb, float width)
    {
        line.Color = new Color(argb); line.StrokeWidth = width;
        // Das Feld wird bei jedem Aufruf ganz nach Java kopiert: kleine Stapel vorher zuschneiden
        if (count * 2 < xy.Length) xy = xy.AsSpan(0, count).ToArray();
        G.DrawLines(xy, 0, count, line);
    }

    public void Fill(List<List<P2>> contours, int argb)
    {
        path.Rewind(); path.SetFillType(Path.FillType.EvenOdd);
        foreach (var c in contours)
        {
            path.MoveTo((float)c[0].X, (float)c[0].Y);
            for (int i = 1; i < c.Count; i++) path.LineTo((float)c[i].X, (float)c[i].Y);
            path.Close();
        }
        fill.Color = new Color(argb);
        G.DrawPath(path, fill);
    }

    public void Text(string s, P2 at, P2 u, P2 v, float ha, VAlign va, int argb)
    {
        const float k = 1 / Ui.Cap;
        mv[0] = (float)u.X * k; mv[1] = (float)-v.X * k; mv[2] = (float)at.X;
        mv[3] = (float)u.Y * k; mv[4] = (float)-v.Y * k; mv[5] = (float)at.Y;
        mv[6] = 0; mv[7] = 0; mv[8] = 1;
        m.SetValues(mv);
        text.Color = new Color(argb);
        float x = ha == 0 ? 0 : -ha * text.MeasureText(s), y = va == VAlign.Middle ? Ui.Cap / 2 : va == VAlign.Top ? Ui.Cap : 0;
        G.Save(); G.Concat(m); G.DrawText(s, x, y, text); G.Restore();
    }

    public void PushClip(float x0, float y0, float x1, float y1) { G.Save(); G.ClipRect(x0, y0, x1, y1); }
    public void PopClip() => G.Restore();
}
