using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Lumen.Arch;

/// <summary>Zerlegt AutoCAD-Textcodes in einfache Zeilen.</summary>
public static class CadText
{
    public sealed class Run { public string Text; public double H; public int? Aci; public int? Rgb; }
    public sealed class Row { public readonly List<Run> Runs = new(); public double H; public int? Align; } // Align 0 links 1 Mitte 2 rechts

    /// <summary>%%-Codes und \U+XXXX in einzeiligen Texten.</summary>
    public static string Plain(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.IndexOf("%%", StringComparison.Ordinal) < 0 && s.IndexOf('\\') < 0) return s;
        var b = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length && s[i + 1] == '%')
            {
                char c = char.ToLowerInvariant(s[i + 2]);
                if (c == 'd') { b.Append('°'); i += 2; continue; }
                if (c == 'c') { b.Append('Ø'); i += 2; continue; }
                if (c == 'p') { b.Append('±'); i += 2; continue; }
                if (c is 'u' or 'o' or 'k') { i += 2; continue; }
                if (c == '%') { b.Append('%'); i += 2; continue; }
                if (i + 4 < s.Length && int.TryParse(s.AsSpan(i + 2, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is > 31 and < 256) { b.Append((char)n); i += 4; continue; }
            }
            if (Uni(s, i, out char u)) { b.Append(u); i += 6; continue; }
            b.Append(s[i]);
        }
        return b.ToString();
    }

    static bool Uni(string s, int i, out char c)
    {
        c = '\0';
        if (i + 6 < s.Length && s[i] == '\\' && (s[i + 1] == 'U' || s[i + 1] == 'u') && s[i + 2] == '+' &&
            int.TryParse(s.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int n)) { c = (char)n; return true; }
        return false;
    }

    struct St { public double H; public int? Aci, Rgb; }

    /// <summary>Formatierter Absatztext (MTEXT) → Zeilen mit Teilstücken, umbrochen auf width (0 = kein Umbruch).</summary>
    public static List<Row> Rows(string s, double height, double width, double wf)
    {
        var rows = new List<Row>();
        var row = new Row(); int? align = null; rows.Add(row);
        var st = new St { H = height }; var stack = new Stack<St>();
        var b = new StringBuilder();
        s ??= "";

        void End() { if (b.Length > 0) { row.Runs.Add(new Run { Text = b.ToString(), H = st.H, Aci = st.Aci, Rgb = st.Rgb }); b.Clear(); } }
        void Break() { End(); if (row.H <= 0) row.H = st.H; row = new Row { Align = align }; rows.Add(row); }

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '{') { End(); stack.Push(st); continue; }
            if (c == '}') { End(); if (stack.Count > 0) st = stack.Pop(); continue; }
            if (c == '\r') { if (i + 1 < s.Length && s[i + 1] == '\n') i++; Break(); continue; }
            if (c == '\n') { Break(); continue; }
            if (c == '\t') { b.Append("    "); continue; }
            if (c == '^' && i + 1 < s.Length)
            {
                if (s[i + 1] == 'I') { b.Append("    "); i++; continue; }
                if (s[i + 1] == 'J') { Break(); i++; continue; }
                if (s[i + 1] == 'M') { i++; continue; }
            }
            if (c == '%' && i + 2 < s.Length && s[i + 1] == '%') { string q = Plain(s.Substring(i, Math.Min(5, s.Length - i))); int used = s.Length > i + 2 && char.IsDigit(s[i + 2]) ? 5 : 3; if (q.Length > 0) b.Append(Plain(s.Substring(i, Math.Min(used, s.Length - i)))); i += used - 1; continue; }
            if (c != '\\' || i + 1 >= s.Length) { b.Append(c); continue; }
            if (Uni(s, i, out char u)) { b.Append(u); i += 6; continue; }
            char k = s[i + 1];
            switch (k)
            {
                case 'P': case 'X': case 'n': Break(); i++; break;
                case 'N': Break(); i++; break; // Spaltenwechsel: untereinander
                case '~': b.Append('\u00A0'); i++; break;
                case '\\': case '{': case '}': b.Append(k); i++; break;
                case 'L': case 'l': case 'O': case 'o': case 'K': case 'k': i++; break;
                default:
                    if ("ACcFfHhpQTWS".IndexOf(k) < 0) { b.Append(c); break; } // unbekannt: Backslash stehen lassen
                    int e = s.IndexOf(';', i);
                    if (e < 0) { i++; break; }
                    string a = s.Substring(i + 2, e - i - 2);
                    i = e;
                    if (k is 'H' or 'h')
                    {
                        End();
                        bool rel = a.EndsWith("x", StringComparison.OrdinalIgnoreCase);
                        if (double.TryParse(a.TrimEnd('x', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out double h) && h > 0) st.H = rel ? st.H * h : h;
                    }
                    else if (k == 'C') { End(); if (int.TryParse(a, out int n)) { st.Aci = n; st.Rgb = null; } }
                    else if (k == 'c') { End(); if (int.TryParse(a, out int n)) st.Rgb = ((n & 255) << 16) | (n & 0xFF00) | ((n >> 16) & 255); }
                    else if (k == 'p')
                    {
                        int q = a.IndexOf('q');
                        if (q >= 0 && q + 1 < a.Length) { align = a[q + 1] switch { 'c' => 1, 'r' => 2, 'l' or 'j' or 'd' => 0, _ => null }; row.Align = align; }
                    }
                    else if (k == 'S') b.Append(a.Replace("^ ", "").Replace('#', '/').Replace('^', '/').Trim());
                    break;
            }
        }
        End();
        foreach (var r in rows) { foreach (var x in r.Runs) r.H = Math.Max(r.H, x.H); if (r.H <= 0) r.H = height; }
        while (rows.Count > 1 && rows[^1].Runs.Count == 0) rows.RemoveAt(rows.Count - 1);
        return width > 0 ? Wrap(rows, width, wf) : rows;
    }

    static List<Row> Wrap(List<Row> src, double width, double wf)
    {
        var dst = new List<Row>();
        foreach (var r in src)
        {
            double x = 0;
            var cur = new Row { Align = r.Align, H = r.H }; dst.Add(cur);
            foreach (var run in r.Runs)
            {
                var b = new StringBuilder();
                foreach (string word in Words(run.Text))
                {
                    double w = Scene.TextWidth(word) * run.H * wf, vis = Scene.TextWidth(word.TrimEnd(' ')) * run.H * wf;
                    if (x > 0 && x + vis > width * 1.02)
                    {
                        if (b.Length > 0) { cur.Runs.Add(Same(run, b.ToString().TrimEnd(' '))); b.Clear(); }
                        cur = new Row { Align = r.Align, H = r.H }; dst.Add(cur); x = 0;
                    }
                    b.Append(word); x += w;
                }
                if (b.Length > 0) cur.Runs.Add(Same(run, b.ToString()));
            }
        }
        return dst;
    }

    static Run Same(Run r, string t) => new() { Text = t, H = r.H, Aci = r.Aci, Rgb = r.Rgb };

    static IEnumerable<string> Words(string s)
    {
        int from = 0;
        for (int i = 1; i < s.Length; i++)
            if (s[i - 1] == ' ' && s[i] != ' ') { yield return s[from..i]; from = i; }
        if (from < s.Length) yield return s[from..];
    }
}
