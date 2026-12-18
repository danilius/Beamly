using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Beamly.Phone;

/// <summary>The desktop app's industrial look: gunmetal panels, amber accents, hazard marks and slanted tabs.</summary>
static class Look
{
    public static readonly Color Page = Color.ParseColor("#0D1014"), Bar = Color.ParseColor("#12161B"),
        Panel = Color.ParseColor("#1E2329"), PanelEdge = Color.ParseColor("#3E4852"), Notch = Color.ParseColor("#2E353D"),
        Amber = Color.ParseColor("#FF941F"), AmberEdge = Color.ParseColor("#FFB347"), AmberText = Color.ParseColor("#FFA43F"),
        Steel = Color.ParseColor("#161B21"), SteelEdge = Color.ParseColor("#BDC7CE"), Divider = Color.ParseColor("#3A424B"),
        Fore = Color.ParseColor("#D3DBE4"), Bright = Color.White, Muted = Color.ParseColor("#B6C1CD"),
        Label = Color.ParseColor("#97A3AE"), Dim = Color.ParseColor("#7D8792"), RowA = Color.ParseColor("#20262D"),
        RowB = Color.ParseColor("#282F37"), Header = Color.ParseColor("#363E47"), Tab = Color.ParseColor("#2A3038"),
        Good = Color.ParseColor("#7CD67C"), Coral = Color.Coral, Fault = Color.ParseColor("#E5484D"), Idle = Color.LightSlateGray, ReadoutLabel = Color.ParseColor("#B0C4DE"),
        Ink = Color.ParseColor("#121418");

    // Android has no Bahnschrift; its built-in condensed face carries the same industrial lettering.
    public static readonly Typeface Heading = Typeface.Create("sans-serif-condensed", TypefaceStyle.Bold)!;
    public static readonly Typeface Body = Typeface.Create("sans-serif", TypefaceStyle.Normal)!;

    public static int Dp(this Context context, double dp) => (int)Math.Round(dp * context.Resources!.DisplayMetrics!.Density);

    public static TextView Text(Context c, string text, float size = 13, Color? color = null, bool heading = false)
    {
        var view = new TextView(c) { Text = text, TextSize = size };
        view.SetTextColor(color ?? Fore);
        view.SetTypeface(heading ? Heading : Body, TypefaceStyle.Normal);
        return view;
    }

    /// <summary>Upper-case condensed caption, such as ARCHIVE DESTINATION or CAMERA BODY.</summary>
    public static TextView Caption(Context c, string text, Color? color = null)
    {
        var view = Text(c, text.ToUpperInvariant(), 11, color ?? Label, heading: true);
        view.LetterSpacing = .08f;
        return view;
    }

    public static TextView Hazard(Context c, int marks = 3, Color? color = null)
    {
        var view = Text(c, new string('/', marks), 13, color ?? Amber, heading: true);
        return view;
    }

    static Drawable Box(Color fill, Color edge, float radius, int stroke)
    {
        var shape = new GradientDrawable();
        shape.SetColor(fill);
        shape.SetStroke(stroke, edge);
        shape.SetCornerRadius(radius);
        return shape;
    }

    /// <summary>The large amber Download/Cancel button.</summary>
    public static Button Primary(Context c, string text)
    {
        var button = new Button(c) { Text = text, TextSize = 19, Background = Box(Amber, AmberEdge, c.Dp(3), c.Dp(1)) };
        button.SetTextColor(Ink);
        button.SetTypeface(Heading, TypefaceStyle.Normal);
        button.SetAllCaps(false);
        button.StateListAnimator = null;
        return button;
    }

    /// <summary>Dark steel button: Info, Change, Refresh camera and the rest.</summary>
    public static Button Secondary(Context c, string text, float size = 15, Color? edge = null)
    {
        var button = new Button(c) { Text = text, TextSize = size, Background = Box(Steel, edge ?? SteelEdge, c.Dp(3), c.Dp(1)) };
        button.SetTextColor(Color.ParseColor("#E8EDF1"));
        button.SetAllCaps(false);
        button.StateListAnimator = null;
        button.SetMinHeight(0);
        button.SetMinimumHeight(0);
        return button;
    }

    public static void Enable(View view, bool enabled)
    {
        view.Enabled = enabled;
        view.Alpha = enabled ? 1 : .45f;
    }

    public static View Rule(Context c, Color color, int heightDp, int widthDp = -1)
    {
        var line = new View(c);
        line.SetBackgroundColor(color);
        line.LayoutParameters = new LinearLayout.LayoutParams(widthDp < 0 ? -1 : c.Dp(widthDp), c.Dp(heightDp));
        return line;
    }

    public static LinearLayout Column(Context c) => new(c) { Orientation = Orientation.Vertical };
    public static LinearLayout Row(Context c) => new(c) { Orientation = Orientation.Horizontal };

    public static LinearLayout.LayoutParams Weight(float weight = 1, int height = -2) => new(0, height, weight);

    /// <summary>Empty view that pushes the rest of a row to the right. A plain View set to wrap_content takes the full height.</summary>
    public static View Spacer(Context c) => new(c) { LayoutParameters = new LinearLayout.LayoutParams(0, 0, 1) };

    public static T Pad<T>(this T view, int l, int t, int r, int b) where T : View
    {
        var d = view.Context!;
        view.SetPadding(d.Dp(l), d.Dp(t), d.Dp(r), d.Dp(b));
        return view;
    }

    /// <summary>Sets margins; a view without layout yet fills the width, or wraps its content inside a row (wrap).</summary>
    public static T Margins<T>(this T view, int l, int t, int r, int b, bool wrap = false) where T : View
    {
        var d = view.Context!;
        var layout = view.LayoutParameters as ViewGroup.MarginLayoutParams ?? new LinearLayout.LayoutParams(wrap ? -2 : -1, -2);
        layout.SetMargins(d.Dp(l), d.Dp(t), d.Dp(r), d.Dp(b));
        view.LayoutParameters = layout;
        return view;
    }
}

/// <summary>Gunmetal panel with a notched top edge and a rivet in each corner, as on the desktop.</summary>
sealed class PanelDrawable(Context context) : Drawable
{
    readonly Paint fill = new() { Color = Look.Panel }, edge = new(PaintFlags.AntiAlias) { Color = Look.PanelEdge },
        notch = new() { Color = Look.Notch }, rivet = new(PaintFlags.AntiAlias) { Color = Look.Page },
        rivetEdge = new(PaintFlags.AntiAlias) { Color = Color.ParseColor("#4B5660") };

    public override void Draw(Canvas canvas)
    {
        var b = Bounds;
        float r = context.Dp(4), unit = context.Dp(1);
        edge.SetStyle(Paint.Style.Stroke);
        edge.StrokeWidth = unit;
        rivetEdge.SetStyle(Paint.Style.Stroke);
        rivetEdge.StrokeWidth = unit;
        var rect = new RectF(b.Left + unit / 2, b.Top + unit / 2, b.Right - unit / 2, b.Bottom - unit / 2);
        canvas.DrawRoundRect(rect, r, r, fill);
        canvas.DrawRoundRect(rect, r, r, edge);
        using (var path = new Android.Graphics.Path()) {
            float w = b.Width(), h = context.Dp(6), x0 = b.Left + w * .25f, x1 = b.Left + w * .75f;
            path.MoveTo(x0, b.Top);
            path.LineTo(x1, b.Top);
            path.LineTo(x1 - w * .03f, b.Top + h);
            path.LineTo(x0 + w * .03f, b.Top + h);
            path.Close();
            canvas.DrawPath(path, notch);
        }
        float inset = context.Dp(7), radius = context.Dp(2.5);
        foreach (var (x, y) in new[] { (b.Left + inset, b.Top + inset), (b.Right - inset, b.Top + inset),
                                        (b.Left + inset, b.Bottom - inset), (b.Right - inset, b.Bottom - inset) }) {
            canvas.DrawCircle(x, y, radius, rivet);
            canvas.DrawCircle(x, y, radius, rivetEdge);
        }
    }

    public override void SetAlpha(int alpha) { }
    public override void SetColorFilter(ColorFilter? filter) { }
    public override int Opacity => (int)Format.Opaque;
}

/// <summary>Shape with cut corners (thumbnail frames), optionally filled and outlined.</summary>
sealed class ChamferDrawable(Context context, Color fill, Color edge, float cutDp = 7) : Drawable
{
    public Color Edge { get; set; } = edge;
    readonly Paint inside = new(PaintFlags.AntiAlias) { Color = fill }, line = new(PaintFlags.AntiAlias);

    public override void Draw(Canvas canvas)
    {
        var b = Bounds;
        float cut = context.Dp(cutDp), unit = context.Dp(1.2);
        using var path = new Android.Graphics.Path();
        float l = b.Left + unit, t = b.Top + unit, r = b.Right - unit, bt = b.Bottom - unit;
        path.MoveTo(l + cut, t); path.LineTo(r, t); path.LineTo(r, bt - cut);
        path.LineTo(r - cut, bt); path.LineTo(l, bt); path.LineTo(l, t + cut); path.Close();
        canvas.DrawPath(path, inside);
        line.Color = Edge;
        line.SetStyle(Paint.Style.Stroke);
        line.StrokeWidth = unit * 1.4f;
        canvas.DrawPath(path, line);
    }

    public override void SetAlpha(int alpha) { }
    public override void SetColorFilter(ColorFilter? filter) { }
    public override int Opacity => (int)Format.Translucent;
}

/// <summary>Slanted tab with a /// mark, as in the desktop Details tabs.</summary>
sealed class SlantTab : TextView
{
    bool selected;
    readonly SlantDrawable shape;

    public SlantTab(Context context, string label) : base(context)
    {
        Gravity = GravityFlags.Center;
        TextSize = 13;
        SetTypeface(Look.Heading, TypefaceStyle.Normal);
        this.Pad(2, 9, 8, 9);
        SetSingleLine();
        Background = shape = new SlantDrawable(context);
        Label = label;
        Selected = false;
    }

    string label = "";
    public string Label { get => label; set { label = value; Refresh(); } }

    public new bool Selected { get => selected; set { selected = value; Refresh(); } }

    void Refresh()
    {
        var marks = new SpannableString("/// " + label);
        marks.SetSpan(new Android.Text.Style.ForegroundColorSpan(selected ? Look.Amber : Look.Dim), 0, 3, SpanTypes.ExclusiveExclusive);
        SetText(marks, BufferType.Spannable);
        SetTextColor(selected ? Look.AmberText : Color.ParseColor("#C8D1D9"));
        shape.Fill = selected ? Look.Header : Look.Tab;
    }
}

/// <summary>Tab shape: square on the left, slanted on the right.</summary>
sealed class SlantDrawable(Context context) : Drawable
{
    readonly Paint paint = new(PaintFlags.AntiAlias);
    public Color Fill { set { paint.Color = value; InvalidateSelf(); } }

    public override void Draw(Canvas canvas)
    {
        var b = Bounds;
        float slant = context.Dp(10);
        using var path = new Android.Graphics.Path();
        path.MoveTo(b.Left, b.Top); path.LineTo(b.Right - slant, b.Top); path.LineTo(b.Right, b.Bottom);
        path.LineTo(b.Left, b.Bottom); path.Close();
        canvas.DrawPath(path, paint);
    }

    public override void SetAlpha(int alpha) { }
    public override void SetColorFilter(ColorFilter? filter) { }
    public override int Opacity => (int)Format.Translucent;
}

/// <summary>Thin amber bar on grey, used for battery, storage and transfer progress.</summary>
sealed class Meter : View
{
    double value;
    readonly Paint back = new() { Color = Look.Divider }, front = new() { Color = Look.Amber };
    public Meter(Context context, int heightDp = 3) : base(context) =>
        LayoutParameters = new LinearLayout.LayoutParams(-1, context.Dp(heightDp));
    public double Value { get => value; set { this.value = Math.Clamp(value, 0, 100); Invalidate(); } }
    public Color Track { set => back.Color = value; }
    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawRect(0, 0, Width, Height, back);
        canvas.DrawRect(0, 0, (float)(Width * value / 100), Height, front);
    }
}
