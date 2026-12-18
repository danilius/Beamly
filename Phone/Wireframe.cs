using Android.Content;
using Android.Graphics;
using Android.Views;
using Color = Android.Graphics.Color;

namespace Beamly.Phone;

/// <summary>
/// The desktop's wireframe DSLR (Desktop/CameraView.cs), drawn on an Android canvas with the same geometry,
/// projection and depth sorting. It turns while the app talks to the camera.
/// </summary>
sealed class Wireframe : View
{
    readonly record struct P3(double X, double Y, double Z);
    record Part(P3[][] Rings, int Stride, P3 Centre);
    readonly List<Part> parts = [];
    readonly Paint surface = new(PaintFlags.AntiAlias) { Color = Color.ParseColor("#1E242A") },
        wire = new(PaintFlags.AntiAlias) { Color = Color.ParseColor("#CFDBE6") },
        fine = new(PaintFlags.AntiAlias) { Color = Color.ParseColor("#8C9CAA") },
        frame = new(PaintFlags.AntiAlias) { Color = Color.ParseColor("#5E6873") },
        grid = new() { Color = Color.ParseColor("#262D34") },
        accent = new() { Color = Look.Amber },
        caption = new(PaintFlags.AntiAlias) { Color = Look.Muted };
    double angle = -.67;
    bool active;
    long started;
    string model = "EOS camera";

    public string Model { set { model = value; Invalidate(); } }

    public bool Active
    {
        set {
            // Screens set this on every progress update; only a change of state may restart the spin.
            if (value == active) return;
            active = value;
            if (active) { started = Java.Lang.JavaSystem.CurrentTimeMillis(); PostInvalidateOnAnimation(); }
            else { angle = -.67; Invalidate(); }
        }
    }

    public Wireframe(Context context) : base(context)
    {
        wire.SetStyle(Paint.Style.Stroke); wire.StrokeWidth = context.Dp(.9);
        fine.SetStyle(Paint.Style.Stroke); fine.StrokeWidth = context.Dp(.5);
        frame.SetStyle(Paint.Style.Stroke); frame.StrokeWidth = context.Dp(1.5);
        grid.StrokeWidth = context.Dp(1);
        caption.TextSize = context.Dp(12);
        // Body, rubber grip, shutter button and rear display.
        Box(-6, 0, -19, 143, 85, 45, 10);
        Box(-57, -2, 8, 42, 84, 41, 12);
        Box(-57, 32, 10, 37, 22, 38, 8);
        Drum(-56, 43, 12, true, 6, (0,10),(2,10),(3,8),(5,8));
        Box(-11, -3, -44, 87, 62, 6, 4);
        Box(-11, -3, -48, 78, 52, 2, 2);
        Drum(48,-8,-46,false,4,(-3,14),(1,14),(2,10),(2,6));
        for (int i=0;i<4;i++) Drum(-67,22-16*i,-44,false,12,(-2,4),(0,4));
        // Raised prism housing built from tapering horizontal sections.
        Add([Rect(0,33,-14,63,49,6,true),Rect(0,44,-14,60,52,6,true),
             Rect(0,61,-15,39,42,5,true),Rect(0,66,-15,30,36,4,true)], 4);
        Box(0,68,-20,23,4,22,1);
        Box(0,51,-41,38,24,12,5);
        Box(0,51,-49,26,16,4,3);
        Drum(45,42,-18,true,1,(0,15),(4,16),(12,16),(13,14),(13,11));
        Drum(-48,42,-19,true,2,(0,12),(7,12),(8,9));
        for (int i=0;i<3;i++) Drum(-33-11*i,42,-3,true,8,(0,3),(3,3));
        Box(49,14,5,15,12,5,3);
        Drum(44,-10,6,false,8,(0,6),(3,6));
        // Bayonet, zoom and focus collars, filter threads and recessed front glass.
        Drum(0,0,4,false,8,(-4,41),(2,41),(4,39),(6,39),(7,36));
        Drum(0,0,11,false,6,(0,36),(5,36),(7,39),(9,39),(10,40));
        Drum(0,0,21,false,1,(0,40),(2,41),(21,41),(23,40));
        Drum(0,0,45,false,8,(-1,40),(0,40),(4,40),(6,41));
        Drum(0,0,51,false,2,(0,41),(2,42),(13,42),(14,41));
        Drum(0,0,65,false,8,(0,41),(4,41),(6,40),(6,37),(5,36),(5,31),(3,30),(3,26));
    }

    void Add(P3[][] rings, int stride)
    {
        var pts = rings.SelectMany(x => x).ToArray();
        parts.Add(new(rings, stride, new(pts.Average(p=>p.X), pts.Average(p=>p.Y), pts.Average(p=>p.Z))));
    }

    static P3[] Rect(double x,double y,double z,double w,double h,double r,bool horizontal=false)
    {
        var points = new P3[20];
        for (int i=0;i<20;i++) {
            int corner = i/5;
            double a = (corner + i%5/4.0)*Math.PI/2;
            double u = (corner is 0 or 3 ? 1 : -1)*(w/2-r)+r*Math.Cos(a);
            double v = (corner<2 ? 1 : -1)*(h/2-r)+r*Math.Sin(a);
            points[i] = horizontal ? new(x+u,y,z+v) : new(x+u,y+v,z);
        }
        return points;
    }

    void Box(double x,double y,double z,double w,double h,double depth,double r)
    {
        var b = Math.Min(3,Math.Min(depth/3,r*.6));
        Add([Rect(x,y,z-depth/2,w-2*b,h-2*b,r-b),Rect(x,y,z-depth/2+b,w,h,r),
             Rect(x,y,z+depth/2-b,w,h,r),Rect(x,y,z+depth/2,w-2*b,h-2*b,r-b)], 2);
    }

    void Drum(double x,double y,double z,bool top,int stride,params (double d,double r)[] sections)
    {
        Add(sections.Select(section => Enumerable.Range(0,72).Select(i => {
            double a = i*Math.PI/36, u = section.r*Math.Cos(a), v = section.r*Math.Sin(a);
            return top ? new P3(x+u,y+section.d,z+v) : new P3(x+u,y+v,z+section.d);
        }).ToArray()).ToArray(), stride);
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (active) {
            angle = -.67 + (Java.Lang.JavaSystem.CurrentTimeMillis() - started) / 1000.0 * .83;
            PostInvalidateOnAnimation();
        }
        float w = Width, h = Height, corner = Context!.Dp(14), gap = Context!.Dp(5);
        float bottom = h - Context!.Dp(16);
        // Faint grid and corner brackets, as behind the desktop camera.
        for (int i = 1; i < 4; i++) canvas.DrawLine(gap, bottom * i / 4, w - gap, bottom * i / 4, grid);
        for (int i = 1; i < 4; i++) canvas.DrawLine(w * i / 4, gap, w * i / 4, bottom - gap, grid);
        foreach (var (x, y, dx, dy) in new[] { (gap, gap, 1, 1), (w - gap, gap, -1, 1), (gap, bottom, 1, -1), (w - gap, bottom, -1, -1) }) {
            canvas.DrawLine(x, y, x + dx * corner, y, frame);
            canvas.DrawLine(x, y, x, y + dy * corner, frame);
        }
        float label = caption.MeasureText(model);
        float lx = (w - label) / 2 + Context!.Dp(8);
        canvas.DrawRect(lx - Context!.Dp(16), h - Context!.Dp(6), lx - Context!.Dp(6), h - Context!.Dp(4.5), accent);
        canvas.DrawText(model, lx, h - Context!.Dp(2), caption);

        double scale = Math.Min(w/202, bottom/149);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        double Depth(P3 p) => (p.Z*c-p.X*s)*.966+p.Y*.259;
        PointF Project(P3 p) => new((float)(w/2 + scale*((p.X+5)*c+(p.Z-6)*s)),
            (float)(bottom/2 + scale*((p.Z*c-p.X*s)*.259-(p.Y-8)*.966)));
        // Rear controls are flush to the back and invisible from the front.
        foreach (var part in parts.Where(p => c < 0 || p.Centre.Z > -40).OrderBy(p => Depth(p.Centre))) {
            var rings = part.Rings;
            bool forward = Depth(rings[0][0])+Depth(rings[0][rings[0].Length/2]) <
                           Depth(rings[^1][0])+Depth(rings[^1][rings[^1].Length/2]);
            PointF[]? prev = null;
            foreach (var ring in forward ? rings.AsEnumerable() : rings.Reverse()) {
                var pts = ring.Select(Project).ToArray();
                // Silhouette between two sections hides the parts behind it.
                if (prev != null) {
                    using var sides = new Android.Graphics.Path();
                    for (int i = 0; i < pts.Length; i++) {
                        int j = (i + 1) % pts.Length;
                        sides.MoveTo(prev[i].X, prev[i].Y); sides.LineTo(prev[j].X, prev[j].Y);
                        sides.LineTo(pts[j].X, pts[j].Y); sides.LineTo(pts[i].X, pts[i].Y); sides.Close();
                    }
                    canvas.DrawPath(sides, surface);
                    for (int i = 0; i < pts.Length; i += part.Stride) canvas.DrawLine(prev[i].X, prev[i].Y, pts[i].X, pts[i].Y, fine);
                }
                using var face = new Android.Graphics.Path();
                face.MoveTo(pts[^1].X, pts[^1].Y);
                foreach (var p in pts) face.LineTo(p.X, p.Y);
                face.Close();
                canvas.DrawPath(face, surface);
                canvas.DrawPath(face, wire);
                prev = pts;
            }
        }
    }
}
