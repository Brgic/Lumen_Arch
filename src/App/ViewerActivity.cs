using System;
using System.Collections.Generic;
using System.IO;
using Path = System.IO.Path;
using File = System.IO.File;
using System.Linq;
using System.Text;
using System.Threading;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using ACadSharp.Objects;

namespace Lumen.Arch.App;

[Activity(Name = "ch.lumen.arch.ViewerActivity", Exported = true, WindowSoftInputMode = SoftInput.AdjustNothing,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable }, DataSchemes = new[] { "content" }, Label = "Mit Lumen Arch öffnen",
    DataMimeTypes = new[] { "application/pdf", "application/dxf", "application/x-dxf", "image/vnd.dxf", "image/x-dxf", "application/acad", "application/x-acad", "application/autocad_dwg", "application/dwg", "application/x-dwg", "image/vnd.dwg", "image/x-dwg", "drawing/dwg", "drawing/x-dwf", "application/octet-stream" })]
[IntentFilter(new[] { Intent.ActionSend }, Categories = new[] { Intent.CategoryDefault }, Label = "In Lumen Arch öffnen",
    DataMimeTypes = new[] { "application/pdf", "application/dxf", "image/vnd.dxf", "application/acad", "image/vnd.dwg", "image/x-dwg", "application/octet-stream" })]
public sealed class ViewerActivity : Activity
{
    PlanView plan; TextView title, sub, big, detail, busyText; LinearLayout top, tools, side, status, busy; FrameLayout root;
    TextView finish; ImageButton undo, snap, ortho;
    readonly Dictionary<Tool, LinearLayout> toolViews = new();
    string id, name = "Plan", kind = ""; CadFile file; PlanState state = new(); string space = "";
    bool alive = true; string exportFrom, exportLost = "";

    // ------------------------------------------------------------------ Aufbau
    protected override void OnCreate(Bundle b)
    {
        base.OnCreate(b);
        Ui.Setup(this); Store.Setup(this);
        root = new FrameLayout(this); root.SetBackgroundColor(Ui.Bg);
        plan = new PlanView(this) { Changed = Status, Done = Measured, Pick = Picked };
        root.AddView(plan, new FrameLayout.LayoutParams(-1, -1));

        title = Ui.Label(this, "", 16, Ui.Text, Ui.Medium); title.SetSingleLine(true); title.Ellipsize = Android.Text.TextUtils.TruncateAt.Middle;
        sub = Ui.Label(this, "", 12.5f, Ui.Faint); sub.SetSingleLine(true); sub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        var names = Ui.Box(this, true, title, sub).At(0, -2, 1, 4, 0, 4); names.Clickable = true; names.Click += (_, _) => LayoutSheet();
        top = Ui.Box(this, false, Ui.IconButton(this, Resource.Drawable.i_back, "Zurück", Finish), names,
            Ui.IconButton(this, Resource.Drawable.i_layers, "Ebenen", LayerSheet), Ui.IconButton(this, Resource.Drawable.i_more, "Menü", MenuSheet));
        top.Background = Ui.Round(Ui.Card, 28); top.SetPadding(Ui.Dp(4), Ui.Dp(4), Ui.Dp(4), Ui.Dp(4)); top.Elevation = Ui.Dp(3);
        root.AddView(top, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Top));

        side = Ui.Box(this, true); side.SetGravity(GravityFlags.CenterHorizontal);
        ImageButton Side(int icon, string l, Action a) { var x = Ui.IconButton(this, icon, l, a, 46); x.Background = Ui.Press(Ui.Card, 23); x.Elevation = Ui.Dp(3); side.AddView(x.At(46, 46, 0, 0, 0, 0, 10)); return x; }
        Side(Resource.Drawable.i_fit, "Ganzen Plan zeigen", () => plan.FitAll());
        snap = Side(Resource.Drawable.i_snap, "Punkte fangen", () => { plan.Snap = !plan.Snap; Ui.Toast(this, plan.Snap ? "Fang ein: Ecken, Mitten, Zentren, Schnittpunkte" : "Fang aus"); Toggles(); });
        ortho = Side(Resource.Drawable.i_ortho, "Nur waagrecht oder senkrecht", () => { plan.Ortho = !plan.Ortho; Ui.Toast(this, plan.Ortho ? "Nur waagrecht oder senkrecht messen" : "In jede Richtung messen"); Toggles(); });
        root.AddView(side, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Bottom | GravityFlags.Right));

        big = Ui.Label(this, "", 24, Ui.Text, Ui.Wide); detail = Ui.Label(this, "", 13.5f, Ui.Dim);
        undo = Ui.IconButton(this, Resource.Drawable.i_undo, "Letzten Punkt zurück", () => plan.Undo(), 44);
        finish = Ui.Button(this, "Fertig", true, () => plan.Finish()); finish.SetMinHeight(Ui.Dp(44)); finish.SetPadding(Ui.Dp(18), 0, Ui.Dp(18), 0);
        status = Ui.Box(this, false, Ui.Box(this, true, big, detail).At(0, -2, 1), undo.At(44, 44), finish.At(-2, 44, 0, 6));
        status.SetPadding(Ui.Dp(18), Ui.Dp(10), Ui.Dp(10), Ui.Dp(10)); status.Background = Ui.Round(Ui.Card, 24); status.Elevation = Ui.Dp(3); status.Visibility = ViewStates.Gone;
        status.LayoutChange += (_, e) => { if (e.Bottom - e.Top != e.OldBottom - e.OldTop) status.Post(() => { LiftUp(); plan.Invalidate(); }); };
        root.AddView(status, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Bottom));

        tools = Ui.Box(this, false); tools.Background = Ui.Round(Ui.Card, 28); tools.SetPadding(Ui.Dp(4), Ui.Dp(4), Ui.Dp(4), Ui.Dp(4)); tools.Elevation = Ui.Dp(3);
        void T(Tool t, int icon, string l)
        {
            var i = Ui.Icon(this, icon, Ui.Dim); var x = Ui.Label(this, l, 11.5f, Ui.Dim); x.Gravity = GravityFlags.Center; x.SetSingleLine(true);
            var v = Ui.Box(this, true, i, x); v.SetGravity(GravityFlags.Center); v.SetPadding(0, Ui.Dp(8), 0, Ui.Dp(8)); v.Clickable = true; v.ContentDescription = l;
            v.Click += (_, _) => Use(t); toolViews[t] = v; tools.AddView(v.At(0, -2, 1));
        }
        T(Tool.Pan, Resource.Drawable.i_pan, "Ansicht"); T(Tool.Distance, Resource.Drawable.i_distance, "Distanz"); T(Tool.Chain, Resource.Drawable.i_chain, "Kette");
        T(Tool.Area, Resource.Drawable.i_area, "Fläche"); T(Tool.Angle, Resource.Drawable.i_angle, "Winkel"); T(Tool.Info, Resource.Drawable.i_info, "Objekt");
        root.AddView(tools, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Bottom));

        busyText = Ui.Label(this, "", 16, Ui.Dim); busyText.Gravity = GravityFlags.Center;
        var spin = new ProgressBar(this); spin.IndeterminateTintList = ColorStateList.ValueOf(Ui.Primary);
        busy = Ui.Box(this, true, spin.At(48, 48), busyText.At(-2, -2, 0, 32, 18, 32)); busy.SetGravity(GravityFlags.Center); busy.SetBackgroundColor(Ui.Bg); busy.Clickable = true;
        root.AddView(busy, new FrameLayout.LayoutParams(-1, -1));

        root.SetOnApplyWindowInsetsListener(new Insets(Place));
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) Window.SetDecorFitsSystemWindows(false);
        SetContentView(root);
        Place(0, 0, 0, 0); Toggles(); Use(Tool.Pan);
        Start(Intent);
    }

    int inL, inT, inR, inB;
    void Place(int l, int t, int r, int b)
    {
        inL = l; inT = t; inR = r; inB = b; int m = Ui.Dp(12);
        void M(View v, int le, int to, int ri, int bo) { var p = (FrameLayout.LayoutParams)v.LayoutParameters; p.SetMargins(le, to, ri, bo); v.LayoutParameters = p; }
        M(top, l + m, t + Ui.Dp(8), r + m, 0); M(tools, l + m, 0, r + m, b + Ui.Dp(10));
        M(status, l + m, 0, r + m, b + Ui.Dp(10 + 66 + 10)); LiftUp();
        plan.PadTop = t + Ui.Dp(8 + 56); plan.PadBottom = b + Ui.Dp(10 + 66);
    }

    void LiftUp()
    {
        int lift = status.Visibility == ViewStates.Visible ? Math.Max(status.Height, Ui.Dp(64)) + Ui.Dp(10) : 0, up = Ui.Dp(10 + 66 + 14) + lift;
        plan.Lift = lift;
        var p = (FrameLayout.LayoutParams)side.LayoutParameters; if (p.BottomMargin == inB + up && p.RightMargin == inR + Ui.Dp(14)) return;
        p.SetMargins(0, 0, inR + Ui.Dp(14), inB + up); side.LayoutParameters = p;
    }

    /// <summary>Uhr und Akku dunkel auf hellem Plan.</summary>
    void Bars()
    {
        var f = SystemUiFlags.LightStatusBar | SystemUiFlags.LightNavigationBar;
        Window.DecorView.SystemUiVisibility = plan.Style.Dark ? 0 : (StatusBarVisibility)f;
    }

    void Toggles()
    {
        void S(ImageButton b, bool on) { b.ImageTintList = ColorStateList.ValueOf(on ? Ui.OnPrimaryC : Ui.Faint); b.Background = Ui.Press(on ? Ui.PrimaryC : Ui.Card, 23); }
        S(snap, plan.Snap); S(ortho, plan.Ortho);
    }

    void Use(Tool t)
    {
        plan.Tool = t;
        foreach (var (k, v) in toolViews)
        {
            bool on = k == t; v.Background = Ui.Press(on ? Ui.PrimaryC : Color.Transparent, 24);
            ((ImageView)v.GetChildAt(0)).ImageTintList = ColorStateList.ValueOf(on ? Ui.OnPrimaryC : Ui.Dim); ((TextView)v.GetChildAt(1)).SetTextColor(on ? Ui.OnPrimaryC : Ui.Dim);
        }
    }

    // ------------------------------------------------------------------ Statuszeile
    void Status()
    {
        var t = plan.Tool; var p = plan.Preview(); int n = plan.Current?.Pts.Count ?? 0;
        bool measuring = t is not (Tool.Pan or Tool.Info);
        status.Visibility = t == Tool.Pan ? ViewStates.Gone : ViewStates.Visible;
        finish.Visibility = t is Tool.Chain or Tool.Area && plan.Current?.Valid == true ? ViewStates.Visible : ViewStates.Gone;
        undo.Visibility = measuring && (plan.Current != null || (plan.Marks.Count > 0 && t != Tool.Calibrate)) ? ViewStates.Visible : ViewStates.Gone;
        LiftUp();
        if (t == Tool.Info) { if (plan.Picked == null) { big.Text = "Objekt antippen"; detail.Text = "Zeigt Länge, Radius, Fläche und Ebene"; } return; }
        if (!measuring) return;
        string snapText = plan.SnapText is { } s ? "Fang: " + s : null;
        if (p != null && p.Valid)
        {
            big.Text = p.Main(plan.Ruler); detail.Text = p.Detail(plan.Ruler) + (snapText != null ? "\n" + snapText : ""); return;
        }
        var last = n == 0 && t != Tool.Calibrate && plan.Marks.Count > 0 && plan.Marks[^1].Kind == KindOf(t) ? plan.Marks[^1] : null;
        if (last != null && snapText == null) { big.Text = last.Main(plan.Ruler); detail.Text = last.Detail(plan.Ruler); return; }
        big.Text = n == 0 ? "Startpunkt" : t == Tool.Angle && n == 1 ? "Scheitelpunkt" : t is Tool.Distance or Tool.Calibrate ? "Endpunkt" : "Nächster Punkt";
        if (t == Tool.Angle && n == 0) big.Text = "Erster Schenkel";
        detail.Text = snapText ?? (t == Tool.Calibrate ? "Strecke antippen, deren echte Länge du kennst" : "Finger auflegen, mit der Lupe zielen, loslassen. Zwei Finger verschieben.");
    }

    static MeasureKind KindOf(Tool t) => t switch { Tool.Chain => MeasureKind.Chain, Tool.Area => MeasureKind.Area, Tool.Angle => MeasureKind.Angle, _ => MeasureKind.Distance };

    void Measured(Measurement m) { if (plan.Tool == Tool.Calibrate) CalibrateSheet(m); }

    void Picked(Prim p, P2 at)
    {
        if (p == null) { big.Text = "Nichts getroffen"; detail.Text = "Tippe direkt auf eine Linie, einen Text oder eine Fläche"; return; }
        var d = Inspect.Describe(plan.Scene, p, plan.Ruler);
        big.Text = p.Name; detail.Text = string.Join("   ", d.Select(x => x.k + " " + x.v));
        plan.Invalidate();
    }

    // ------------------------------------------------------------------ Laden
    protected override void OnNewIntent(Intent i) { base.OnNewIntent(i); Start(i); }

    void Start(Intent i)
    {
        if (i.GetStringExtra("id") is { } s) { Open(s); return; }
        if (i.GetBooleanExtra("demo", false)) { Work("Zeichne Beispielplan …", () => { string t = Path.Combine(CacheDir.AbsolutePath, "demo.dxf"); CadFile.WriteDxf(Demo.Create(), t); Adopt(t, "demo", "Beispielplan", "DXF"); return () => Open("demo"); }); return; }
        var uri = i.Data;
        if (uri == null && i.Action == Intent.ActionSend) uri = (Android.Net.Uri)i.GetParcelableExtra(Intent.ExtraStream);
        if (uri == null) { Finish(); return; }
        Work("Lese Datei …", () =>
        {
            string n = NameOf(uri), tmp = Path.Combine(CacheDir.AbsolutePath, "import" + System.Environment.TickCount64);
            using (var src = ContentResolver.OpenInputStream(uri) ?? throw new IOException("Die Datei lässt sich nicht öffnen."))
            using (var dst = File.Create(tmp)) src.CopyTo(dst);
            var head = new byte[4096]; int len; using (var f = File.OpenRead(tmp)) len = f.ReadAtLeast(head, head.Length, false);
            Array.Resize(ref head, len);
            switch (CadFile.Detect(head))
            {
                case FileKind.Pdf: return () => PdfSheet(tmp, n, 1, null);
                case FileKind.Dwg: case FileKind.Dxf:
                    string h = Store.Hash(tmp), k = CadFile.Detect(head) == FileKind.Dwg ? "DWG" : "DXF";
                    Adopt(tmp, h, n, k); return () => Open(h);
                default: File.Delete(tmp); throw new InvalidDataException("„" + n + "“ ist keine DWG-, DXF- oder PDF-Datei.");
            }
        });
    }

    static void Adopt(string tmp, string id, string title, string kind) { File.Move(tmp, Store.Cad(id), true); Store.Touch(id, title, kind); }

    string NameOf(Android.Net.Uri u)
    {
        try
        {
            using var c = ContentResolver.Query(u, new[] { IOpenableColumns.DisplayName }, null, null, null);
            if (c != null && c.MoveToFirst() && c.GetString(0) is { Length: > 0 } s) return s;
        }
        catch (Exception) { }
        return u.LastPathSegment ?? "Plan";
    }

    /// <summary>Arbeit im Hintergrund mit grossem Stapel (tief verschachtelte Blöcke); das Ergebnis läuft in der Oberfläche.</summary>
    void Work(string text, Func<Action> job, Action failed = null)
    {
        busyText.Text = text; busy.Visibility = ViewStates.Visible;
        new Thread(() =>
        {
            Action then = null; string error = null;
            try { then = job(); }
            catch (Exception e) { Android.Util.Log.Error("LumenArch", e.ToString()); error = Explain(e); }
            RunOnUiThread(() =>
            {
                if (!alive) return;
                busy.Visibility = ViewStates.Gone;
                if (error == null) { then?.Invoke(); return; }
                var s = new Sheet(this, "Das hat nicht geklappt", error); s.Add(Ui.Button(this, "Schliessen", true, s.Dismiss).At(-1, -2, 0, 0, 8));
                s.DismissEvent += (_, _) => { if (failed != null) failed(); else if (plan.Scene == null) Finish(); };
                s.Show();
            });
        }, 64 << 20) { IsBackground = true }.Start();
    }

    static string Explain(Exception e) => e switch
    {
        OutOfMemoryException or Java.Lang.OutOfMemoryError => "Der Plan ist zu gross für den Speicher dieses Geräts.",
        InvalidDataException or IOException => e.Message,
        Java.Lang.SecurityException => "Kein Zugriff auf die Datei. Öffne sie bitte über „Plan öffnen“ in Lumen Arch.",
        _ => "Die Datei ist beschädigt oder enthält etwas, das noch nicht unterstützt wird.\n\n" + e.GetType().Name + ": " + e.Message
    };

    void Open(string planId)
    {
        var e = Store.List().FirstOrDefault(x => x.Id == planId);
        name = e?.Title ?? "Plan"; kind = e?.Kind ?? ""; title.Text = name;
        Work("Öffne " + name + " …", () =>
        {
            var f = CadFile.Read(Store.Cad(planId)); var st = Store.Load(planId);
            var s = SceneBuilder.Build(f.Doc); string sp = "";
            if (s.Prims.Count == 0 && f.Layouts.Count > 0) { s = SceneBuilder.Build(f.Doc, f.Layouts[0]); sp = f.Layouts[0].Name; }
            var img = Underlay(planId, s); if (img != null) s.Extents = s.Fit();
            return () => { if (e != null) Store.Touch(planId, name, kind); id = planId; file = f; state = st; plan.Style.Dark = !st.Light; plan.Style.Weights = st.Weights; Bars(); Show(s, img, sp); };
        });
    }

    static Bitmap Underlay(string id, Scene s)
    {
        string png = Store.File(id, ".png"), box = Store.File(id, ".box");
        if (!File.Exists(png) || !File.Exists(box) || s.Paper) return null;
        var v = File.ReadAllText(box).Split(';').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        s.ImageBox = new Box { X0 = v[0], Y0 = v[1], X1 = v[2], Y1 = v[3] };
        return BitmapFactory.DecodeFile(png);
    }

    void Show(Scene s, Bitmap img, string sp)
    {
        space = sp;
        if (state.MmPerUnit > 0) { s.MmPerUnit = state.MmPerUnit; s.Guessed = false; }
        if (s.MmPerUnit <= 0) s.MmPerUnit = 1;
        plan.Ruler = new Ruler { MmPerUnit = s.MmPerUnit, Factor = state.Factor, Unit = state.Unit };
        plan.Marks = state.Marks.Where(x => x.space == sp).Select(x => x.m).ToList();
        plan.Show(s, img); Use(plan.Tool); Subtitle();
        if (s.Prims.Count == 0 && img == null) Ui.Toast(this, "Der Plan enthält keine darstellbaren Objekte");
    }

    void Subtitle()
    {
        var s = plan.Scene; if (s == null) return;
        sub.Text = s.Name + " · Einheit " + UnitName(s.MmPerUnit) + (s.Guessed ? " (geschätzt)" : "") + (Math.Abs(plan.Ruler.Factor - 1) > 1e-9 ? " · kalibriert" : "");
        sub.SetTextColor(s.Guessed && Math.Abs(plan.Ruler.Factor - 1) < 1e-9 ? Ui.Warn : Ui.Faint);
    }

    static string UnitName(double mm) => mm switch { 1 => "mm", 10 => "cm", 1000 => "m", 25.4 => "Zoll", 304.8 => "Fuss", 100 => "dm", 1e6 => "km", _ => FormattableString.Invariant($"{mm:0.###} mm") };

    void Keep()
    {
        if (id == null || plan.Scene == null) return;
        state.Marks.RemoveAll(x => x.space == space); state.Marks.AddRange(plan.Marks.Select(m => (space, m)));
        state.Factor = plan.Ruler.Factor; state.Unit = plan.Ruler.Unit; state.Light = !plan.Style.Dark; state.Weights = plan.Style.Weights;
        Store.Save(id, state);
    }

    protected override void OnPause() { Keep(); base.OnPause(); }
    protected override void OnDestroy() { alive = false; plan.Stop(); base.OnDestroy(); }

    // ------------------------------------------------------------------ PDF
    static Bitmap RenderPdf(string path, int page, int longSide)
    {
        using var fd = ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly);
        using var r = new PdfRenderer(fd); using var p = r.OpenPage(page - 1);
        double k = longSide / (double)Math.Max(p.Width, p.Height);
        var b = Bitmap.CreateBitmap(Math.Max(1, (int)(p.Width * k)), Math.Max(1, (int)(p.Height * k)), Bitmap.Config.Argb8888);
        b.EraseColor(Color.White); p.Render(b, null, null, PdfRenderMode.ForDisplay);
        return b;
    }

    void PdfSheet(string path, string n, int page, string password)
    {
        Work("Untersuche PDF, Seite " + page + " …", () =>
        {
            PdfInfo i;
            try { i = PdfImport.Inspect(path, page, password); }
            catch (Exception e) when (e.GetType().Name.Contains("Encrypted")) { return () => PasswordSheet(path, n, password != null); }
            Bitmap pre = null; try { pre = RenderPdf(path, page, 900); } catch (Exception e) { Android.Util.Log.Warn("LumenArch", e.ToString()); }
            return () => PdfOptions(path, n, i, pre, password);
        });
    }

    void PasswordSheet(string path, string n, bool wrong)
    {
        var s = new Sheet(this, "PDF ist geschützt", wrong ? "Das Passwort stimmt nicht." : "Zum Umwandeln braucht es das Passwort.");
        var e = Ui.Input(this, "Passwort", "", Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextVariationPassword); bool go = false;
        s.Add(e.At(-1, -2, 0, 0, 4, 0, 12)).Add(Ui.Button(this, "Öffnen", true, () => { go = true; s.Dismiss(); PdfSheet(path, n, 1, e.Text); }).At(-1, -2));
        s.DismissEvent += (_, _) => { if (!go) Finish(); }; s.Show();
    }

    void PdfOptions(string path, string n, PdfInfo i, Bitmap pre, string password)
    {
        bool go = false; double scale = i.Scales.Count > 0 ? i.Scales[0] : i.Scan ? 100 : 50; bool under = i.Scan;
        var s = new Sheet(this, "PDF in DXF umwandeln", n);
        if (pre != null)
        {
            var iv = new ImageView(this) { ClipToOutline = true }; iv.SetImageBitmap(pre); iv.SetScaleType(ImageView.ScaleType.FitCenter); iv.SetAdjustViewBounds(true); iv.SetMaxHeight(Ui.Dp(190));
            iv.Background = Ui.Round(Color.White, 12); s.Add(iv.At(-1, -2, 0, 0, 0, 0, 12));
        }
        if (i.Pages > 1)
        {
            void Go(int p) { if (p < 1 || p > i.Pages) return; go = true; s.Dismiss(); PdfSheet(path, n, p, password); }
            var prev = Ui.IconButton(this, Resource.Drawable.i_back, "Vorige Seite", () => Go(i.Page - 1)); var nx = Ui.IconButton(this, Resource.Drawable.i_back, "Nächste Seite", () => Go(i.Page + 1)); nx.Rotation = 180;
            prev.Alpha = i.Page > 1 ? 1 : .3f; nx.Alpha = i.Page < i.Pages ? 1 : .3f;
            var l = Ui.Label(this, $"Seite {i.Page} von {i.Pages}", 16, Ui.Text, Ui.Medium); l.Gravity = GravityFlags.Center;
            s.Add(Ui.Box(this, false, prev, l.At(0, -2, 1), nx));
        }
        var info = Ui.Label(this, i.Scan ? $"{i.Sheet} · Diese Seite ist ein Scan ohne Linien. Sie wird als Bild hinterlegt: Messen geht, Punkte fangen nicht."
            : $"{i.Sheet} · {i.Paths} Vektorobjekte, {i.Letters} Buchstaben" + (i.Paths > 60000 ? ". Das dauert einen Moment." : ""), 14, i.Scan ? Ui.Warn : Ui.Dim);
        info.SetPadding(Ui.Dp(12), Ui.Dp(4), Ui.Dp(12), Ui.Dp(12)); s.Add(info);
        var head = Ui.Label(this, "Massstab des Plans", 14, Ui.Dim, Ui.Medium); head.SetPadding(Ui.Dp(12), Ui.Dp(4), 0, Ui.Dp(8)); s.Add(head);
        var opts = i.Scales.Take(2).Concat(new double[] { 20, 50, 100, 200, 1 }).Distinct().Take(6).ToList();
        var custom = Ui.Input(this, "Eigener Massstab, z. B. 75", "", Android.Text.InputTypes.ClassNumber);
        Chips(s, opts.Select(x => $"1:{x:0}").ToArray(), opts.IndexOf(scale), k => { scale = opts[k]; custom.Text = ""; });
        custom.TextChanged += (_, _) => { if (double.TryParse(custom.Text, out double c) && c > 0) scale = c; };
        s.Add(custom.At(-1, -2, 0, 0, 10));
        var tip = Ui.Label(this, (i.Scales.Count > 0 ? $"Im Plan steht 1:{i.Scales[0]:0}. " : "Im Plan wurde kein Massstab gefunden. ") + "Stimmt er nicht genau, kannst du nachher an einem bekannten Mass kalibrieren.", 13, Ui.Faint);
        tip.SetPadding(Ui.Dp(12), Ui.Dp(8), Ui.Dp(12), Ui.Dp(8)); s.Add(tip);
        if (!i.Scan) s.Add(Toggle("PDF als Bild hinterlegen", "Zum Vergleichen oder wenn der Plan Bilder enthält", false, on => under = on));
        s.Pin(Ui.Button(this, "Umwandeln und öffnen", true, () => { go = true; s.Dismiss(); ConvertPdf(path, n, i, scale, under, password); }).At(-1, -2));
        s.DismissEvent += (_, _) => { if (!go) { try { File.Delete(path); } catch (IOException) { } if (plan.Scene == null) Finish(); } };
        s.Show();
    }

    void ConvertPdf(string path, string n, PdfInfo i, double scale, bool under, string password)
    {
        Work("Wandle PDF in DXF um …", () =>
        {
            string pid = Store.Hash(path) + FormattableString.Invariant($"p{i.Page}s{scale:0.###}").Replace('.', '_'), tmp = path + ".dxf";
            CadFile.WriteDxf(PdfImport.Convert(path, i.Page, scale, password, () => !alive), tmp);
            if (under)
            {
                using var b = RenderPdf(path, i.Page, 4400);
                using (var f = File.Create(Store.File(pid, ".png"))) b.Compress(Bitmap.CompressFormat.Png, 100, f);
                File.WriteAllText(Store.File(pid, ".box"), FormattableString.Invariant($"0;0;{i.WidthMm * scale:R};{i.HeightMm * scale:R}")); b.Recycle();
                var st = Store.Load(pid); st.Light = true; Store.Save(pid, st);
            }
            else { File.Delete(Store.File(pid, ".png")); File.Delete(Store.File(pid, ".box")); }
            string t = Path.GetFileNameWithoutExtension(n) + (i.Pages > 1 ? " S. " + i.Page : "");
            Adopt(tmp, pid, t, $"PDF → DXF, 1:{scale:0.##}"); File.Delete(path);
            return () => Open(pid);
        });
    }

    // ------------------------------------------------------------------ Blätter
    void Chips(Sheet s, string[] names, int sel, Action<int> pick)
    {
        var all = new List<TextView>(); LinearLayout row = null; int cols = names.Length == 4 ? 4 : 3;
        void Paint() { for (int k = 0; k < all.Count; k++) { all[k].Background = Ui.Press(k == sel ? Ui.PrimaryC : Ui.CardHi, 18); all[k].SetTextColor(k == sel ? Ui.OnPrimaryC : Ui.Dim); } }
        for (int i = 0; i < names.Length; i++)
        {
            int k = i; if (i % cols == 0) { row = Ui.Box(this, false); s.Add(row.At(-1, -2, 0, 0, 0, 0, 8)); }
            var t = Ui.Label(this, names[i], 15, Ui.Dim, Ui.Medium); t.Gravity = GravityFlags.Center; t.SetSingleLine(true); t.SetMinHeight(Ui.Dp(44)); t.Clickable = true; // Mindesthöhe erst nach der Einzeiligkeit, sonst wird sie verworfen
            t.Click += (_, _) => { sel = k; Paint(); pick(k); }; all.Add(t); row.AddView(t.At(0, 44, 1, i % cols == 0 ? 0 : 8));
        }
        for (int i = names.Length; i % cols != 0; i++) row.AddView(new View(this).At(0, 1, 1, 8));
        Paint();
    }

    View Toggle(string t, string d, bool on, Action<bool> set)
    {
        var sw = new Switch(this) { Checked = on, Clickable = false };
        sw.ThumbTintList = ColorStateList.ValueOf(Ui.Primary); sw.TrackTintList = ColorStateList.ValueOf(Ui.CardHighest);
        return Ui.Row(this, 0, t, d, () => { sw.Checked = !sw.Checked; set(sw.Checked); }, sw);
    }

    void LayoutSheet()
    {
        if (file == null) return;
        var s = new Sheet(this, "Ansicht", file.Layouts.Count == 0 ? "Diese Datei hat nur das Modell." : null);
        void R(string n, Layout l, string key) => s.Add(Ui.Row(this, l == null ? Resource.Drawable.i_pan : Resource.Drawable.i_sheet, n, l == null ? "Alles in echter Grösse" : "Planblatt", () =>
        {
            s.Dismiss(); if (key == space) return; Keep();
            Work("Baue " + n + " auf …", () => { var x = SceneBuilder.Build(file.Doc, l); var img = l == null ? Underlay(id, x) : null; return () => Show(x, img, key); }, () => { });
        }, key == space ? Ui.Icon(this, Resource.Drawable.i_check, Ui.Primary) : null));
        R("Modell", null, ""); foreach (var l in file.Layouts) R(l.Name, l, l.Name);
        s.Show();
    }

    void LayerSheet()
    {
        var sc = plan.Scene; if (sc == null) return;
        var s = new Sheet(this, "Ebenen", "Antippen blendet ein und aus");
        var rows = new List<(LayerInfo l, ImageView eye, TextView n)>();
        void Paint() { foreach (var (l, eye, n) in rows) { eye.SetImageResource(l.Visible ? Resource.Drawable.i_eye : Resource.Drawable.i_eye_off); eye.ImageTintList = ColorStateList.ValueOf(l.Visible ? Ui.Primary : Ui.Faint); n.SetTextColor(l.Visible ? Ui.Text : Ui.Faint); } }
        void All(bool on) { foreach (var l in sc.Layers) l.Visible = on; Paint(); plan.Refresh(); }
        s.Add(Ui.Box(this, false, Ui.Button(this, "Alle ein", false, () => All(true)).At(0, -2, 1), Ui.Button(this, "Alle aus", false, () => All(false)).At(0, -2, 1, 8)).At(-1, -2, 0, 0, 0, 0, 8));
        foreach (var l in sc.Layers.Where(l => l.Count > 0).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var dot = new View(this) { Background = Ui.Round(new Color(Renderer.Resolve(l.Color, true)), 7) };
            var n = Ui.Label(this, l.Name, 16, Ui.Text); var c = Ui.Label(this, l.Count.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', '’'), 13, Ui.Faint); var eye = Ui.Icon(this, Resource.Drawable.i_eye, Ui.Primary);
            var r = Ui.Box(this, false, dot.At(14, 14, 0, 4), n.At(0, -2, 1, 16, 0, 12), c, eye.At(24, 24, 0, 16)); r.SetPadding(Ui.Dp(12), 0, Ui.Dp(12), 0); r.SetMinimumHeight(Ui.Dp(50)); r.Background = Ui.Press(Color.Transparent, 16); r.Clickable = true;
            r.Click += (_, _) => { l.Visible = !l.Visible; Paint(); plan.Refresh(); };
            rows.Add((l, eye, n)); s.Add(r);
        }
        Paint(); s.Show();
    }

    void MenuSheet()
    {
        if (plan.Scene == null) return;
        var s = new Sheet(this, null);
        void R(int icon, string t, string d, Action a) => s.Add(Ui.Row(this, icon, t, d, () => { s.Dismiss(); a(); }));
        R(Resource.Drawable.i_ruler, "Einheit und Massstab", plan.Scene.Name + " · " + UnitName(plan.Scene.MmPerUnit) + (Math.Abs(plan.Ruler.Factor - 1) > 1e-9 ? " · kalibriert" : ""), UnitSheet);
        R(Resource.Drawable.i_list, "Messungen", plan.Marks.Count == 0 ? "Noch keine" : plan.Marks.Count + " in dieser Ansicht", MarksSheet);
        if (file.Layouts.Count > 0) R(Resource.Drawable.i_sheet, "Modell und Layouts", file.Layouts.Count + " Planblätter", LayoutSheet);
        s.Add(Toggle("Heller Hintergrund", null, !plan.Style.Dark, on => { plan.Style.Dark = !on; Bars(); plan.Refresh(); }));
        s.Add(Toggle("Linienstärken", null, plan.Style.Weights, on => { plan.Style.Weights = on; plan.Refresh(); }));
        R(Resource.Drawable.i_save, "Als DXF speichern", "Zeichnung ohne deine Messungen", Export);
        R(Resource.Drawable.i_info, "Über diese Datei", null, InfoSheet);
        s.Show();
    }

    void UnitSheet()
    {
        var s = new Sheet(this, "Einheit und Massstab");
        void H(string t, string d) { var x = Ui.Label(this, t, 15, Ui.Text, Ui.Medium); x.SetPadding(Ui.Dp(12), Ui.Dp(8), Ui.Dp(12), 0); s.Add(x); var y = Ui.Label(this, d, 13, Ui.Faint); y.SetPadding(Ui.Dp(12), Ui.Dp(2), Ui.Dp(12), Ui.Dp(10)); s.Add(y); }
        H("Eine Einheit in der Zeichnung ist", plan.Scene.Guessed ? "Die Datei nennt keine brauchbare Einheit. Aus der Plangrösse geschätzt, bitte an einem Mass prüfen." : "Steht so in der Datei. Nur ändern, wenn die Masse nicht stimmen.");
        double[] mm = { 1, 10, 1000, 25.4 };
        Chips(s, new[] { "mm", "cm", "m", "Zoll" }, Array.IndexOf(mm, plan.Scene.MmPerUnit), k => { state.MmPerUnit = plan.Scene.MmPerUnit = plan.Ruler.MmPerUnit = mm[k]; plan.Scene.Guessed = false; Rescale(); });
        H("Masse anzeigen in", "Auto: unter einem Meter in mm, darüber in m");
        Chips(s, new[] { "Auto", "mm", "cm", "m" }, (int)plan.Ruler.Unit, k => { plan.Ruler.Unit = (Unit)k; Rescale(); });
        bool cal = Math.Abs(plan.Ruler.Factor - 1) > 1e-9;
        H("Kalibrieren", cal ? FormattableString.Invariant($"Alle Masse werden mit {plan.Ruler.Factor:0.#####} multipliziert.") : "Miss eine Strecke, deren echte Länge du kennst, und gib sie ein. Nützlich bei verkleinert gedruckten PDFs und Scans.");
        s.Add(Ui.Button(this, "Bekannte Strecke messen", true, () => { s.Dismiss(); Use(Tool.Calibrate); }).At(-1, -2));
        if (cal) s.Add(Ui.Button(this, "Kalibrierung aufheben", false, () => { s.Dismiss(); plan.Ruler.Factor = 1; Rescale(); }).At(-1, -2, 0, 0, 8));
        s.Show();
    }

    void Rescale() { Subtitle(); Status(); plan.Invalidate(); Keep(); }

    void CalibrateSheet(Measurement m)
    {
        double raw = m.Length; Use(Tool.Pan);
        var s = new Sheet(this, "Wie lang ist die Strecke wirklich?", "Gemessen: " + plan.Ruler.Len(raw));
        var fallback = plan.Ruler.Mm(raw) >= 1000 ? Unit.M : Unit.Mm;
        var e = Ui.Input(this, fallback == Unit.M ? "z. B. 4.70 m" : "z. B. 900 mm", "", Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagNoSuggestions);
        var err = Ui.Label(this, "Ohne Angabe gilt " + (fallback == Unit.M ? "Meter" : "Millimeter") + ". Auch „470 cm“ geht.", 13, Ui.Faint); err.SetPadding(Ui.Dp(12), Ui.Dp(8), Ui.Dp(12), Ui.Dp(12));
        s.Add(e.At(-1, -2)).Add(err).Add(Ui.Button(this, "Übernehmen", true, () =>
        {
            if (!Ruler.TryParse(e.Text, fallback, out double real) || raw * plan.Ruler.MmPerUnit <= 0) { err.Text = "Bitte eine Länge eingeben, z. B. 4.70 m"; err.SetTextColor(Ui.Warn); return; }
            plan.Ruler.Factor = real / (raw * plan.Ruler.MmPerUnit); s.Dismiss(); Rescale(); Ui.Toast(this, "Kalibriert. Alle Messungen sind angepasst.");
        }).At(-1, -2));
        s.Show(); e.RequestFocus(); s.Window.SetSoftInputMode(SoftInput.StateAlwaysVisible | SoftInput.AdjustResize);
    }

    string MarkName(Measurement m) => m.Kind switch { MeasureKind.Area => "Fläche", MeasureKind.Angle => "Winkel", MeasureKind.Chain => "Kette", _ => "Distanz" };

    void MarksSheet()
    {
        var s = new Sheet(this, "Messungen", plan.Marks.Count == 0 ? "Wähle unten Distanz, Kette, Fläche oder Winkel." : "Bleiben beim Plan gespeichert");
        foreach (var m in plan.Marks.ToList())
        {
            LinearLayout r = null;
            r = Ui.Row(this, m.Kind switch { MeasureKind.Area => Resource.Drawable.i_area, MeasureKind.Angle => Resource.Drawable.i_angle, MeasureKind.Chain => Resource.Drawable.i_chain, _ => Resource.Drawable.i_distance },
                m.Main(plan.Ruler), MarkName(m) + "  ·  " + m.Detail(plan.Ruler), null, Ui.IconButton(this, Resource.Drawable.i_trash, "Messung löschen", () => { plan.Marks.Remove(m); s.Body.RemoveView(r); plan.Invalidate(); Status(); }, 44));
            s.Add(r);
        }
        if (plan.Marks.Count > 0)
            s.Add(Ui.Box(this, false, Ui.Button(this, "Alle löschen", false, () => { s.Dismiss(); Sheet.Ask(this, "Alle Messungen löschen?", plan.Marks.Count + " Messungen in dieser Ansicht. Das lässt sich nicht rückgängig machen.", "Löschen", () => { plan.Marks.Clear(); plan.Invalidate(); Status(); }); }).At(0, -2, 1),
                Ui.Button(this, "Teilen", true, () => { s.Dismiss(); ShareMarks(); }).At(0, -2, 1, 8)).At(-1, -2, 0, 0, 12));
        s.Show();
    }

    void ShareMarks()
    {
        var b = new StringBuilder(name).Append('\n').Append(plan.Scene.Name).Append("\n\n"); int n = 1;
        foreach (var m in plan.Marks) b.Append(n++).Append(". ").Append(MarkName(m)).Append(": ").Append(m.Main(plan.Ruler)).Append("  (").Append(m.Detail(plan.Ruler)).Append(")\n");
        var i = new Intent(Intent.ActionSend); i.SetType("text/plain"); i.PutExtra(Intent.ExtraText, b.ToString()); i.PutExtra(Intent.ExtraSubject, "Messungen " + name);
        StartActivity(Intent.CreateChooser(i, "Messungen teilen"));
    }

    void InfoSheet()
    {
        var sc = plan.Scene; var s = new Sheet(this, name);
        void L(string k, string v) { var x = Ui.Box(this, false, Ui.Label(this, k, 15, Ui.Faint).At(120, -2), Ui.Label(this, v, 15, Ui.Text).At(0, -2, 1, 8)); x.SetPadding(Ui.Dp(12), Ui.Dp(7), Ui.Dp(12), Ui.Dp(7)); s.Add(x); }
        double k = sc.Paper ? sc.ScaleAt(Array.Empty<P2>()) : 1;
        L("Format", kind + (file.Version.Length > 0 ? " (AutoCAD " + file.Version + ")" : "")); L("Ansicht", sc.Name); L("Grösse", plan.Ruler.Len(sc.Extents.W / k) + " × " + plan.Ruler.Len(sc.Extents.H / k));
        L("Elemente", sc.Prims.Count.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', '’')); L("Ebenen", sc.Layers.Count(l => l.Count > 0).ToString());
        if (sc.Skipped.Count > 0)
        {
            var t = Ui.Label(this, "Nicht dargestellt: " + string.Join(", ", sc.Skipped.Select(x => x.Value + " × " + x.Key)), 14, Ui.Warn); t.SetPadding(Ui.Dp(12), Ui.Dp(12), Ui.Dp(12), 0); s.Add(t);
        }
        var c = Ui.Label(this, "Liest mit ACadSharp (MIT) und PdfPig (Apache 2.0). Schrift Roboto Flex (OFL).", 12.5f, Ui.Faint); c.SetPadding(Ui.Dp(12), Ui.Dp(16), Ui.Dp(12), 0); s.Add(c);
        s.Show();
    }

    // ------------------------------------------------------------------ Export
    void Export()
    {
        Work("Schreibe DXF …", () =>
        {
            string t = Path.Combine(CacheDir.AbsolutePath, "export.dxf");
            exportLost = ""; if (kind == "DWG") exportLost = string.Join(", ", file.ExportDxf(t).Select(x => x.Value + " × " + x.Key)); else File.Copy(Store.Cad(id), t, true); // DXF bleibt unverändert
            return () =>
            {
                exportFrom = t; var i = new Intent(Intent.ActionCreateDocument); i.AddCategory(Intent.CategoryOpenable); i.SetType("application/dxf");
                string n = name; foreach (var x in new[] { ".dwg", ".dxf", ".pdf" }) if (n.EndsWith(x, StringComparison.OrdinalIgnoreCase)) n = n[..^4];
                i.PutExtra(Intent.ExtraTitle, n + ".dxf");
                try { StartActivityForResult(i, 2); } catch (ActivityNotFoundException) { Ui.Toast(this, "Keine Dateiauswahl gefunden"); }
            };
        }, () => { });
    }

    protected override void OnActivityResult(int req, Result res, Intent data)
    {
        base.OnActivityResult(req, res, data);
        if (req != 2 || res != Result.Ok || data?.Data is not { } uri || exportFrom == null) return;
        Work("Speichere …", () =>
        {
            using (var o = ContentResolver.OpenOutputStream(uri, "wt") ?? throw new IOException("Der Speicherort lässt sich nicht beschreiben.")) using (var f = File.OpenRead(exportFrom)) f.CopyTo(o);
            return () => Ui.Toast(this, exportLost.Length == 0 ? "DXF gespeichert" : "DXF gespeichert. Nicht enthalten: " + exportLost);
        }, () => { });
    }
}
