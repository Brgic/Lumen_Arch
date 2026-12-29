using System;
using System.Globalization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace Lumen.Arch.App;

[Activity(Name = "ch.lumen.arch.HomeActivity", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class HomeActivity : Activity
{
    LinearLayout list; ScrollView scroll;

    protected override void OnCreate(Bundle b)
    {
        base.OnCreate(b);
        Ui.Setup(this); Store.Setup(this);
        list = Ui.Box(this, true); list.SetPadding(Ui.Dp(20), Ui.Dp(24), Ui.Dp(20), Ui.Dp(24));
        scroll = new ScrollView(this) { VerticalScrollBarEnabled = false }; scroll.SetClipToPadding(false); scroll.AddView(list);
        scroll.SetBackgroundColor(Ui.Bg);
        scroll.SetOnApplyWindowInsetsListener(new Insets((l, t, r, bo) => scroll.SetPadding(l, t, r, bo)));
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) Window.SetDecorFitsSystemWindows(false);
        SetContentView(scroll);
    }

    protected override void OnResume() { base.OnResume(); Fill(); }

    void Fill()
    {
        list.RemoveAllViews();
        var logo = new ImageView(this); logo.SetImageResource(Resource.Drawable.logo);
        var head = Ui.Box(this, false, logo.At(56, 56), Ui.Box(this, true, Ui.Label(this, "Lumen Arch", 28, Ui.Text, Ui.Wide), Ui.Label(this, "Pläne öffnen und messen", 15, Ui.Faint)).At(0, -2, 1, 16));
        list.AddView(head.At(-1, -2, 0, 0, 8, 0, 28));
        list.AddView(Ui.Button(this, "Plan öffnen", true, () => Pick("*/*")).At(-1, -2));
        var hint = Ui.Label(this, "DWG, DXF oder PDF. Ein PDF wird in DXF umgewandelt und gleich geöffnet.", 14, Ui.Faint);
        hint.SetPadding(Ui.Dp(12), Ui.Dp(10), Ui.Dp(12), Ui.Dp(24)); list.AddView(hint);

        var plans = Store.List();
        if (plans.Count > 0)
        {
            var t = Ui.Label(this, "Zuletzt geöffnet", 14, Ui.Dim, Ui.Medium); t.SetPadding(Ui.Dp(12), 0, 0, Ui.Dp(8)); list.AddView(t);
            var card = Ui.Box(this, true); card.Background = Ui.Round(Ui.Card, 24); card.SetPadding(Ui.Dp(6), Ui.Dp(6), Ui.Dp(6), Ui.Dp(6));
            foreach (var e in plans)
            {
                var row = Ui.Row(this, 0, e.Title, e.Kind + "  ·  " + Day(e.When), () => Open(e.Id));
                var tag = Ui.Label(this, e.Kind.StartsWith("PDF") ? "PDF" : e.Kind, 12, Ui.OnPrimaryC, Ui.Medium); tag.Gravity = GravityFlags.Center; tag.Background = Ui.Round(Ui.PrimaryC, 12);
                row.AddView(tag.At(44, 44, 0, 0, 0, 14), 0);
                row.LongClickable = true;
                row.LongClick += (_, _) => Sheet.Ask(this, "Aus der Liste entfernen?", e.Title + "\nKopie und Messungen in der App werden gelöscht. Deine Originaldatei bleibt.", "Entfernen", () => { Store.Remove(e.Id); Fill(); });
                card.AddView(row);
            }
            list.AddView(card);
        }
        var demo = Ui.Row(this, Resource.Drawable.i_sheet, "Beispielplan", "Kleine Wohnung zum Ausprobieren", () => StartActivity(new Intent(this, typeof(ViewerActivity)).PutExtra("demo", true)));
        demo.Background = Ui.Press(Ui.Card, 24);
        list.AddView(demo.At(-1, -2, 0, 0, plans.Count > 0 ? 16 : 0));
    }

    static string Day(DateTime d) => d.Date == DateTime.Today ? "heute " + d.ToString("HH:mm", CultureInfo.InvariantCulture) : d.Date == DateTime.Today.AddDays(-1) ? "gestern" : d.ToString("d.M.yyyy", CultureInfo.InvariantCulture);

    void Open(string id) => StartActivity(new Intent(this, typeof(ViewerActivity)).PutExtra("id", id));

    void Pick(string type)
    {
        var i = new Intent(Intent.ActionOpenDocument); i.AddCategory(Intent.CategoryOpenable); i.SetType(type);
        try { StartActivityForResult(i, 1); } catch (ActivityNotFoundException) { Ui.Toast(this, "Keine Dateiauswahl gefunden"); }
    }

    protected override void OnActivityResult(int req, Result res, Intent data)
    {
        base.OnActivityResult(req, res, data);
        if (req != 1 || res != Result.Ok || data?.Data == null) return;
        var i = new Intent(this, typeof(ViewerActivity)); i.SetData(data.Data); i.AddFlags(ActivityFlags.GrantReadUriPermission);
        StartActivity(i);
    }
}
