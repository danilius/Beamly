using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace CardCheck;

// Orthographic projection of a solid DSLR with the section lines drawn on its surfaces.
public sealed class CameraView : FrameworkElement
{
    record Part(Point3D[][] Rings, int Stride, Point3D Centre);
    readonly List<Part> parts = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly Stopwatch clock = new();
    bool active;
    double angle = -.67;
    static readonly Brush Surface = new SolidColorBrush(Color.FromRgb(30,36,42));
    static readonly Pen Wire = new(new SolidColorBrush(Color.FromRgb(207,219,230)), 1.04);
    static readonly Pen Fine = new(new SolidColorBrush(Color.FromRgb(140,156,170)), .61);

    public bool Active { set { active = value; Animate(); } }

    void Animate()
    {
        if (IsVisible && (active || IsMouseOver) && SystemParameters.ClientAreaAnimation) {
            clock.Start();
            timer.Start();
        } else {
            timer.Stop();
            clock.Reset();
            angle = -.67;
            InvalidateVisual();
        }
    }

    public CameraView()
    {
        IsVisibleChanged += (_, _) => Animate();
        MouseEnter += (_, _) => Animate();
        MouseLeave += (_, _) => Animate();
        timer.Tick += (_, _) => {
            angle = -.67 + clock.Elapsed.TotalSeconds * .83;
            InvalidateVisual();
        };

        // Body, rubber grip, shutter button and rear display.
        Box(-6, 0, -19, 143, 85, 45, 10);
        Box(-57, -2, 8, 42, 84, 41, 12);
        Box(-57, 32, 10, 37, 22, 38, 8);
        Drum(-56, 43, 12, true, 6, (0,10),(2,10),(3,8),(5,8));
        Box(-11, -3, -44, 87, 62, 6, 4);
        Box(-11, -3, -48, 78, 52, 2, 2);
        Drum(48,-8,-46,false,4,(-3,14),(1,14),(2,10),(2,6));
        for(int i=0;i<4;i++) Drum(-67,22-16*i,-44,false,12,(-2,4),(0,4));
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

    void Add(Point3D[][] rings, int stride)
    {
        var pts = rings.SelectMany(x => x).ToArray();
        parts.Add(new(rings, stride, new(pts.Average(p=>p.X), pts.Average(p=>p.Y), pts.Average(p=>p.Z))));
    }

    static Point3D[] Rect(double x,double y,double z,double w,double h,double r,bool horizontal=false)
    {
        var points = new Point3D[20];
        for(int i=0;i<20;i++) {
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
            return top ? new Point3D(x+u,y+section.d,z+v) : new Point3D(x+u,y+v,z+section.d);
        }).ToArray()).ToArray(), stride);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        double scale = Math.Min(ActualWidth/202,ActualHeight/149);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        double Depth(Point3D p) => (p.Z*c-p.X*s)*.966+p.Y*.259;
        Point Project(Point3D p) => new(ActualWidth/2 + scale*((p.X+5)*c+(p.Z-6)*s),
            ActualHeight/2 + scale*((p.Z*c-p.X*s)*.259-(p.Y-8)*.966));
        // Rear controls are flush to the back and invisible from the front.
        foreach(var part in parts.Where(p => c < 0 || p.Centre.Z > -40).OrderBy(p=>Depth(p.Centre))) {
            var rings = part.Rings;
            bool forward = Depth(rings[0][0])+Depth(rings[0][rings[0].Length/2]) <
                           Depth(rings[^1][0])+Depth(rings[^1][rings[^1].Length/2]);
            Point[]? prev = null;
            foreach(var ring in forward ? rings.AsEnumerable() : rings.Reverse()) {
                var pts = ring.Select(Project).ToArray();
                // Silhouette between two sections hides the parts behind it.
                if (prev != null) {
                    var sides = new StreamGeometry { FillRule = FillRule.Nonzero };
                    using (var ctx = sides.Open()) {
                        for(int i=0;i<pts.Length;i++) {
                            int j=(i+1)%pts.Length;
                            ctx.BeginFigure(prev[i],true,true);
                            ctx.LineTo(prev[j],false,false);
                            ctx.LineTo(pts[j],false,false);
                            ctx.LineTo(pts[i],false,false);
                        }
                    }
                    dc.DrawGeometry(Surface,null,sides);
                    for(int i=0;i<pts.Length;i+=part.Stride) dc.DrawLine(Fine,prev[i],pts[i]);
                }
                var face = new StreamGeometry();
                using (var ctx = face.Open()) {
                    ctx.BeginFigure(pts[^1],true,true);
                    ctx.PolyLineTo(pts,true,true);
                }
                dc.DrawGeometry(Surface,Wire,face);
                prev = pts;
            }
        }
    }
}
