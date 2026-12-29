using System;
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace Lumen.Arch.App;

/// <summary>Farben, Schrift und Bausteine im Lumen-Look (Akzent #4CC3E0, immer dunkel).</summary>
static class Ui
{
    public static readonly Color Primary = C(0x62D5F3), OnPrimary = C(0x003641), PrimaryC = C(0x064E5C), OnPrimaryC = C(0xC0F0FF), Tertiary = C(0xC0CAFB),
        Bg = C(0x081315), Card = C(0x171F21), CardHi = C(0x232B2E), CardHighest = C(0x30383B), Text = C(0xE0EAED), Dim = C(0xB2C4CA), Faint = C(0x7D8E94), Warn = C(0xFFB870);

    static Color C(int rgb) => new(unchecked((int)0xFF000000 | rgb));
    public static float Density = 1;
    /// <summary>Höhe der Navigationsleiste, von der Activity gemeldet.</summary>
    public static int NavBottom;
    public static int Dp(float v) => (int)Math.Round(v * Density);

    static Typeface regular, medium, wide;
    public static Typeface Regular => regular ?? Typeface.Default;
    public static Typeface Medium => medium ?? Typeface.DefaultBold;
    public static Typeface Wide => wide ?? Typeface.DefaultBold;

    static readonly Paint measure = new(PaintFlags.AntiAlias | PaintFlags.LinearText) { TextSize = 100 };
    /// <summary>Versalhöhe der Schrift bei Grösse 100.</summary>
    public const float Cap = 71.1f;

    public static void Setup(Context c)
    {
        Density = c.Resources.DisplayMetrics.Density;
        if (regular != null) return;
        Typeface Flex(int w, int wd) => new Typeface.Builder(c.Assets, "RobotoFlex.ttf").SetFontVariationSettings($"'wght' {w}, 'wdth' {wd}").Build();
        try { regular = Flex(400, 100); medium = Flex(550, 100); wide = Flex(700, 115); } catch { regular = Typeface.Default; }
        measure.SetTypeface(Regular);
        Scene.TextWidth = s => { if (string.IsNullOrEmpty(s)) return 0; lock (measure) return measure.MeasureText(s) / Cap; };
    }

    public static Drawable Round(Color fill, float radius, Color? stroke = null)
    {
        var d = new GradientDrawable(); d.SetColor(fill); d.SetCornerRadius(Dp(radius));
        if (stroke is Color s) d.SetStroke(Dp(1), s);
        return d;
    }

    public static Drawable Press(Color fill, float radius, Color? stroke = null) =>
        new RippleDrawable(ColorStateList.ValueOf(new Color(255, 255, 255, 40)), Round(fill, radius, stroke), Round(Color.White, radius));

    public static TextView Label(Context c, string s, float sp, Color col, Typeface t = null)
    {
        var v = new TextView(c) { Text = s };
        v.SetTextSize(Android.Util.ComplexUnitType.Sp, sp); v.SetTextColor(col); v.SetTypeface(t ?? Regular, TypefaceStyle.Normal);
        return v;
    }

    public static ImageView Icon(Context c, int res, Color tint, int size = 24)
    {
        var v = new ImageView(c); v.SetImageResource(res); v.ImageTintList = ColorStateList.ValueOf(tint);
        v.LayoutParameters = new LinearLayout.LayoutParams(Dp(size), Dp(size));
        return v;
    }

    public static ImageButton IconButton(Context c, int res, string label, Action click, int size = 48)
    {
        var b = new ImageButton(c) { ContentDescription = label };
        b.SetImageResource(res); b.ImageTintList = ColorStateList.ValueOf(Text); b.Background = Press(Color.Transparent, size / 2f);
        int p = Dp((size - 24) / 2f); b.SetPadding(p, p, p, p);
        b.LayoutParameters = new LinearLayout.LayoutParams(Dp(size), Dp(size));
        b.Click += (_, _) => click();
        return b;
    }

    public static TextView Button(Context c, string s, bool strong, Action click)
    {
        var b = Label(c, s, 16, strong ? OnPrimary : Text, Medium);
        b.Gravity = GravityFlags.Center; b.SetMinHeight(Dp(52)); b.SetPadding(Dp(20), Dp(8), Dp(20), Dp(8));
        b.Background = Press(strong ? Primary : CardHi, 26); b.Clickable = true; b.Focusable = true;
        b.Click += (_, _) => click();
        return b;
    }

    public static LinearLayout Box(Context c, bool vertical, params View[] kids)
    {
        var l = new LinearLayout(c) { Orientation = vertical ? Android.Widget.Orientation.Vertical : Android.Widget.Orientation.Horizontal };
        if (!vertical) l.SetGravity(GravityFlags.CenterVertical);
        foreach (var k in kids) l.AddView(k);
        return l;
    }

    public static T At<T>(this T v, int w, int h, float weight = 0, int l = 0, int t = 0, int r = 0, int b = 0) where T : View
    {
        var p = new LinearLayout.LayoutParams(w > 0 ? Dp(w) : w, h > 0 ? Dp(h) : h, weight);
        p.SetMargins(Dp(l), Dp(t), Dp(r), Dp(b)); v.LayoutParameters = p;
        return v;
    }

    public static LinearLayout Row(Context c, int icon, string title, string sub, Action click, View end = null)
    {
        var texts = Box(c, true, Label(c, title, 16, Text));
        if (!string.IsNullOrEmpty(sub)) texts.AddView(Label(c, sub, 13, Faint));
        var r = Box(c, false);
        if (icon != 0) { var i = Icon(c, icon, Dim); r.AddView(i); }
        r.AddView(texts.At(0, ViewGroup.LayoutParams.WrapContent, 1, icon != 0 ? 16 : 0, 0, 8));
        if (end != null) r.AddView(end);
        r.SetMinimumHeight(Dp(56)); r.SetPadding(Dp(12), Dp(8), Dp(12), Dp(8));
        r.Background = Press(Color.Transparent, 16);
        if (click != null) { r.Clickable = true; r.Focusable = true; r.Click += (_, _) => click(); }
        return r;
    }

    public static EditText Input(Context c, string hint, string value, Android.Text.InputTypes type)
    {
        var e = new EditText(c) { Hint = hint, Text = value ?? "", InputType = type };
        e.SetSingleLine(true); e.SetTextColor(Text); e.SetHintTextColor(Faint); e.SetTypeface(Regular, TypefaceStyle.Normal);
        e.SetTextSize(Android.Util.ComplexUnitType.Sp, 18); e.Background = Round(CardHi, 16); e.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        return e;
    }

    public static void Toast(Context c, string s) => Android.Widget.Toast.MakeText(c, s, ToastLength.Long).Show();
}

/// <summary>Blatt, das von unten hereinkommt.</summary>
sealed class Sheet : Dialog
{
    public readonly LinearLayout Body;

    public Sheet(Context c, string title, string sub = null) : base(c, Android.Resource.Style.ThemeMaterialDialog)
    {
        RequestWindowFeature((int)WindowFeatures.NoTitle);
        Body = Ui.Box(c, true); Body.SetPadding(Ui.Dp(16), Ui.Dp(8), Ui.Dp(16), Ui.Dp(18));
        var grip = new View(c) { Background = Ui.Round(Ui.CardHighest, 2) };
        var gp = new LinearLayout.LayoutParams(Ui.Dp(36), Ui.Dp(4)) { Gravity = GravityFlags.CenterHorizontal }; gp.SetMargins(0, Ui.Dp(6), 0, Ui.Dp(14)); grip.LayoutParameters = gp;
        Body.AddView(grip);
        if (title != null) { var t = Ui.Label(c, title, 22, Ui.Text, Ui.Wide); t.SetPadding(Ui.Dp(12), 0, Ui.Dp(12), Ui.Dp(sub == null ? 10 : 2)); Body.AddView(t); }
        if (sub != null) { var t = Ui.Label(c, sub, 14, Ui.Faint); t.SetPadding(Ui.Dp(12), 0, Ui.Dp(12), Ui.Dp(12)); Body.AddView(t); }
        var scroll = new Capped(c) { VerticalScrollBarEnabled = false }; scroll.AddView(Body);
        var outer = Ui.Box(c, true, scroll.At(-1, -2, 1)); foot = Ui.Box(c, true); outer.AddView(foot);
        SetContentView(outer);
        var w = Window;
        var bg = new GradientDrawable(); bg.SetColor(Ui.Card); float r = Ui.Dp(28); bg.SetCornerRadii(new[] { r, r, r, r, 0, 0, 0, 0 });
        w.SetBackgroundDrawable(bg); w.SetGravity(GravityFlags.Bottom);
        w.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        w.DecorView.SetPadding(0, 0, 0, 0); w.SetDimAmount(.45f); w.SetWindowAnimations(Android.Resource.Style.AnimationInputMethod);
        w.SetSoftInputMode(SoftInput.AdjustResize);
        w.SetNavigationBarColor(Ui.Card);
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) // bis hinter die Navigationsleiste, aber immer über der Tastatur
        {
            w.SetDecorFitsSystemWindows(false);
            var a = w.Attributes; a.FitInsetsTypes = WindowInsets.Type.Ime(); w.Attributes = a;
            outer.SetPadding(0, 0, 0, Ui.NavBottom);
        }
    }

    readonly LinearLayout foot;
    /// <summary>Hauptknopf, der beim Scrollen immer sichtbar bleibt.</summary>
    public Sheet Pin(View v) { foot.SetPadding(Ui.Dp(16), Ui.Dp(4), Ui.Dp(16), Ui.Dp(14)); Body.SetPadding(Ui.Dp(16), Ui.Dp(8), Ui.Dp(16), Ui.Dp(8)); foot.AddView(v); return this; }

    public Sheet Add(View v) { Body.AddView(v); return this; }

    sealed class Capped : ScrollView
    {
        public Capped(Context c) : base(c) { }
        protected override void OnMeasure(int w, int h)
        {
            int max = (int)(Resources.DisplayMetrics.HeightPixels * .7);
            int have = MeasureSpec.GetMode(h) == MeasureSpecMode.Unspecified ? max : Math.Min(max, MeasureSpec.GetSize(h));
            base.OnMeasure(w, MeasureSpec.MakeMeasureSpec(have, MeasureSpecMode.AtMost));
        }
    }

    public static void Ask(Context c, string title, string sub, string yes, Action ok)
    {
        var s = new Sheet(c, title, sub);
        var row = Ui.Box(c, false, Ui.Button(c, "Abbrechen", false, s.Dismiss).At(0, -2, 1, 0, 8, 6), Ui.Button(c, yes, true, () => { s.Dismiss(); ok(); }).At(0, -2, 1, 6, 8));
        s.Add(row).Show();
    }
}

sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
{
    readonly Action<int, int, int, int> set;
    public Insets(Action<int, int, int, int> a) { set = a; }
    public WindowInsets OnApplyWindowInsets(View v, WindowInsets i)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            int t = WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout();
            var x = i.GetInsets(t); Ui.NavBottom = x.Bottom; set(x.Left, x.Top, x.Right, x.Bottom);
        }
        else set(i.SystemWindowInsetLeft, i.SystemWindowInsetTop, i.SystemWindowInsetRight, i.SystemWindowInsetBottom);
        return i;
    }
}
