using System.Buffers;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.Intro;

/// <summary>开场专用画布。屏幕坐标、裁剪与像素粒子都用设备像素，停播后随独立窗口销毁。</summary>
internal sealed partial class IntroCanvas : FrameworkElement
{
    internal const double Rest = 560, Charge = 190, Flight = 250, Landing = Charge + Flight, End = Landing + 904;
    internal const double HitStop = 40;
    private readonly IntroStyle _style;
    private static readonly Color Amber = Color.FromRgb(255,185,53);
    private static readonly Color Cream = Color.FromRgb(255,245,174);
    private static readonly Color Mint = Color.FromRgb(117,255,218);
    private static readonly Color Violet = Color.FromRgb(183,106,255);
    private static readonly Brush Halo = Glow(Color.FromRgb(255,218,110),Color.FromRgb(158,75,255));
    private static readonly Brush Flash = Glow(Color.FromRgb(255,255,231),Color.FromRgb(255,182,24));
    private readonly (int X,int Y,int Length,Brush Brush)[] _texels;
    private BitmapSource? _slot;
    private readonly Dictionary<Color, Brush> _inks = new();
    private readonly List<(IntroSlice Slice,BitmapSource Texture)> _layers = [];
    private readonly List<(IntroDetail Detail,BitmapSource Texture)> _pieces = [];
    private IntroScene? _scene;
    private readonly Point _start;
    private Point _origin;
    private double _density;
    private double _elapsed;
    private double _ready = double.PositiveInfinity;
    private BitmapSource? _title, _caption;
    private RectangleGeometry? _frameClip, _navClip;
    private RectangleGeometry? _pixelBounds;
    private ImageBrush? _pixelBase;
    private readonly Dictionary<(int W,int H),BitmapSource> _smallFruit=new();

    internal IntroCanvas(BitmapSource fruit, Point start, double density, IntroStyle style)
    {
        _style=style;
        _texels=ReadPixelRuns(fruit);
        _start=start;
        _density=density;
        IsHitTestVisible=false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    // 部分 WPF 软件合成路径仍会过滤 DrawImage。合并每行同色段并让边缘落在设备像素上。
    private (int,int,int,Brush)[] ReadPixelRuns(BitmapSource raw)
    {
        var src = new FormatConvertedBitmap(raw, PixelFormats.Bgra32, null, 0);
        int[] pixels = new int[16 * 16];
        if (src.PixelWidth != 16 || src.PixelHeight != 16) throw new InvalidDataException("开场图标必须为 16×16。");
        src.CopyPixels(pixels, 16*4, 0);
        var segments = new List<(int,int,int,Brush)>();
        for(int y=0;y<16;y++)
        for(int x=0;x<16;)
        {
            int value=pixels[y*16+x], start=x++;
            while(x<16 && pixels[y*16+x]==value)x++;
            if ((uint)value>>24 == 0)continue;
            segments.Add((start,y,x-start,Ink(Color.FromArgb((byte)(value>>24),
                (byte)(value>>16),(byte)(value>>8),(byte)value))));
        }
        return segments.ToArray();
    }

    private void DrawPixels(DrawingContext dc,Rect r)
    {
        double n=r.Width/16, m=r.Height/16;
        foreach (var a in _texels)
        {
            double x=Math.Round(n*a.X),y=Math.Round(m*a.Y);
            double w=Math.Round(n*(a.X+a.Length))-x, h=Math.Round(m*(a.Y+1))-y;
            if (w>0 && h>0) dc.DrawRectangle(a.Brush,null,new Rect(r.X+x,r.Y+y,w,h));
        }
    }

    internal void Compose(IntroScene scene, Point topLeft)
    {
        _scene=scene;
        _origin=new Point(Math.Round(topLeft.X),Math.Round(topLeft.Y));
        _density=scene.Density;
        double radius=scene.Maximized ? 0 : Math.Round(8*_density);
        _frameClip=new RectangleGeometry(new Rect(0,0,scene.Width,scene.Height),radius,radius);
        _frameClip.Freeze();
        if (scene.ShowShadow && SmoothHandoff) _shadow=FrameShadow.Create(scene, radius);
        _navClip=new RectangleGeometry(new Rect(0,0,scene.Paper.X,scene.Height));
        _navClip.Freeze();
        if (_style==IntroStyle.Pixel)
        {
            _pixelBounds=new RectangleGeometry(_frameClip.Rect);
            _pixelBounds.Freeze();
            _pixelBase=new ImageBrush(scene.Empty){Stretch=Stretch.Fill};
            _pixelBase.Freeze();
            PreparePixels(scene);
        }
        _layers.Clear();
        _pieces.Clear();
        foreach (var slice in scene.Slices)
        {
            var src = slice.Part is IntroPart.Hero or IntroPart.Brand ? scene.Plate ?? scene.Complete : scene.Complete;
            var texture=Cutout(src,scene.Empty,slice.Bounds,out bool hasInk);
            if(hasInk || slice.Part is IntroPart.Brand or IntroPart.Hero) _layers.Add((slice,texture));
        }
        if (scene.Plate != null)
            foreach (var piece in scene.Details)
                _pieces.Add((piece,piece.Part==IntroPart.Chicken
                    ? Cutout(scene.Complete,scene.Empty,piece.Bounds)
                    : Crop(scene.Complete,piece.Bounds)));
        _slot=Crop(scene.Complete,scene.Icon);
        _title=Cutout(scene.Complete,scene.Empty,scene.Title);
        _caption=Cutout(scene.Complete,scene.Empty,scene.Caption);
    }

    private static BitmapSource Crop(BitmapSource src, Rect rect)
    {
        var pixels=new Int32Rect((int)rect.X,(int)rect.Y,(int)rect.Width,(int)rect.Height);
        var crop=new CroppedBitmap(src,pixels);
        crop.Freeze();
        return crop;
    }

    // 只在开场准备时剔除与静止底图一致的像素，避免导航和统计文字的矩形底色截断波纹。
    private static BitmapSource Cutout(BitmapSource src, BitmapSource background, Rect bounds)
        => Cutout(src,background,bounds,out _);

    private static BitmapSource Cutout(BitmapSource src, BitmapSource background, Rect bounds,out bool hasInk)
    {
        var r=new Int32Rect((int)bounds.X,(int)bounds.Y,(int)bounds.Width,(int)bounds.Height);
        int count=r.Width*r.Height, stride=r.Width*4;
        var pixels=ArrayPool<int>.Shared.Rent(count);
        var backdrop=ArrayPool<int>.Shared.Rent(count);
        try
        {
            src.CopyPixels(r,pixels,stride,0);
            background.CopyPixels(r,backdrop,stride,0);
            hasInk=false;
            for(int i=0;i<count;i++)
                if(pixels[i]==backdrop[i])pixels[i]=0;
                else hasInk=true;
            if (!hasInk) return BlankTile;
            var piece=BitmapSource.Create(r.Width,r.Height,src.DpiX,src.DpiY,
                PixelFormats.Pbgra32,null,pixels,stride);
            piece.Freeze();
            return piece;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(pixels);
            ArrayPool<int>.Shared.Return(backdrop);
        }
    }

    private static readonly BitmapSource BlankTile=CreateBlankTile();
    private static BitmapSource CreateBlankTile()
    {
        var tile=BitmapSource.Create(1,1,96,96,PixelFormats.Pbgra32,null,new int[1],4);
        tile.Freeze();
        return tile;
    }

    public void SetTime(double ms, double ready)
    {
        _elapsed=ms; _ready=ready;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var scale=VisualTreeHelper.GetDpi(this);
        dc.PushTransform(new ScaleTransform(1/scale.DpiScaleX,1/scale.DpiScaleY));
        Paint(dc,_elapsed,_ready);
        dc.Pop();
    }

    internal void Paint(DrawingContext dc,double elapsed,double ready)
    {
        double time=elapsed-ready;
        if (_scene is { } s && time >= Landing)
        {
            var offset=Recoil(time-Landing);
            dc.PushTransform(new TranslateTransform(_origin.X+offset.X,_origin.Y+offset.Y));
            if (_shadow is not null && !NativeFrameVisible)
                _shadow.Draw(dc, Smooth(Unit((time - Landing - 465) / 219)));
            GrowWindow(dc,s,time-Landing);
            if (_shadow is not null)
                _shadow.DrawEdge(dc, Smooth(Unit((time - Landing - 465) / 219)));
            dc.Pop();
        }
        if(time < End && (!SmoothHandoff || time < Settle)) DrawFruit(dc,elapsed,time);
    }

    private static void DrawSlice(DrawingContext dc,BitmapSource texture, Rect box,double x,double y,double alpha)
    {
        if(alpha<=0) return;
        if(alpha<1)dc.PushOpacity(alpha);
        box.Offset(Math.Round(x),Math.Round(y));
        dc.DrawImage(texture,box);
        if(alpha<1)dc.Pop();
    }

    // 持续加速至接触帧。上一版曲线末段会刹车，让果实像滑入图标。
    private static double Progress(double t)=>t*(.13+t*(1.035-.165*t));

    // 冲量仅移动开场画布。保留主窗真实位置，停顿时果实和着力点相对静止。
    private Vector Recoil(double age)
    {
        if(age<HitStop || age>=HitStop+250) return default;
        double u=(age-HitStop)/250;
        double kick=Math.Sin(u*3.65*Math.PI)*Math.Exp(-3.1*u)*(1-Smooth(Unit((u-.62)/.38)));
        return new Vector(Math.Round(18*_density*kick),Math.Round(9*_density*kick));
    }

    private Point Position(double time)
    {
        if (_scene is null || time<=0) return _start;
        Point to=_scene.Target;
        to.Offset(_origin.X,_origin.Y);
        Vector path=to-_start;
        double len=path.Length;
        if(len<1)return to;
        Vector direction=path/len;
        Vector pull=new Vector(-direction.X*.94,-direction.Y*1.39)*Math.Min(len*.091,64*_density);
        if(time<Charge)return _start+pull*Smooth(Unit(time/(Charge-34)));
        if(time>=Landing)
        {
            double age=time-Landing;
            double u=Unit((age-HitStop)/181);
            double bounce=Math.Sin(2.45*Math.PI*u)*11*_density*Math.Pow(1-u,2);
            return to+Recoil(age)-direction*bounce;
        }
        Point from=_start+pull;
        Vector delta=to-from;
        double k=Progress((time-Charge)/Flight), q=1-k;
        Vector cp1=new(delta.X*.146,delta.Y*.67);
        Vector cp2=new(delta.X*.61,delta.Y*.786);
        return from + cp1*(3*q*q*k) + cp2*(3*q*k*k) + delta*(k*k*k);
    }

    private void DrawFruit(DrawingContext dc,double elapsed,double t)
    {
        double d=_density;
        var p=Position(t);
        double charge=Unit(t/(Charge-25));
        double travel=Unit((t-Charge)/Flight);
        double impact=t-Landing;
        double appear=Unit(elapsed/202);
        double pulse=(Math.Sin(Math.Min(elapsed,_ready)*Math.PI/410-.9)+1)*.5;
        double size=(84+6*pulse)*d*(.62+.38*Back(appear))*(1-.30*Smooth(charge));
        double focus=Smooth(charge)*(1-Smooth(Unit(travel/.38)));
        double finalSize=_scene?.Icon.Width ?? 16*d;
        // 撞击前仍保留近两倍图标宽度。短暂压缩后回弹进图标位。
        double hitSize=finalSize*1.86;
        size*=1+.39*Out(Unit(travel/.23));
        size+=(hitSize-size)*Smooth(Unit((travel-.32)/.68));
        LaunchSparks(dc,t,p,charge);
        Trail(dc,t);
        if(impact>=0)
        {
            double u=Unit((impact-HitStop)/209);
            size=finalSize+(hitSize-finalSize)*Spring(u);
            Impact(dc,impact);
        }
        double light=impact<0?1:1-Unit((impact-HitStop)/200);
        double halo=(size*(1.24+pulse*.23+focus*.37)+d*15)*light;
        if(halo>0)
        {
            dc.PushOpacity(Unit(appear)*(.58+.26*pulse+.14*focus));
            dc.DrawEllipse(Halo,null,p,halo,halo);
            dc.Pop();
            dc.PushOpacity(Unit(appear)*Unit(.1+.87*focus+(impact>=0?light*.75:0)));
            dc.DrawEllipse(Flash,null,p,halo*.68,halo*.68);
            dc.Pop();
        }
        if (travel<.55)
        {
            double garden=Out(appear)*(1-Unit(travel/.55));
            var center=travel>0 ? Position(Charge) : p;
            for(int i=0;i<17;i++)
            {
                double a=i*2.39996+elapsed*.00033;
                double cycle=(elapsed/812+i*.382)%1;
                double twinkle=.32+.68*Math.Pow(Math.Sin(Math.PI*cycle),2);
                double r=d*(48+(i%4)*10+17*cycle)*(1-.58*Smooth(charge));
                var q=new Point(center.X+Math.Cos(a)*r,center.Y+Math.Sin(a)*r-14*d*cycle);
                var color=i%5==0?Mint:i%3==0?Cream:Amber;
                if(i%3!=1)Spark(dc,q,(1.35+(i%4)*.5)*d*twinkle,color,garden*twinkle);
                else Dot(dc,q,(1.4+twinkle*1.8)*d,color,garden*twinkle);
            }
        }
        if(appear<=0)return;
        // 末段横向拉伸，接触时横向压扁。按设备像素重新绘制色块，避免图标变模糊。
        double strain=travel==0 ? -.10*Smooth(charge) :
            .16*Math.Sin(Math.PI*travel*1.73)-.10*(1-Out(Unit(travel/.15)))-.14*Smooth(Unit((travel-.67)/.33));
        if(impact>=0)strain=.31*Spring(Unit((impact-HitStop)/156));
        double width=Math.Max(2,Math.Round(size*(1-strain*.64)/2)*2);
        double height=Math.Max(2,Math.Round(size*(1+strain)/2)*2);
        var rect=new Rect(Math.Round(p.X-width/2),Math.Round(p.Y-height/2),width,height);
        if(impact>=290 && _scene is not null)
        {
            rect=_scene.Icon; rect.Offset(_origin.X,_origin.Y);
        }
        if(appear<1)dc.PushOpacity(Out(appear));
        if(impact>=290 && _slot!=null)dc.DrawImage(_slot,rect);
        else if(impact>=0 && _style==IntroStyle.Pixel)DrawSmallFruit(dc,rect);
        else DrawPixels(dc,rect);
        if(impact<0 && travel==0)
            Spark(dc,new Point(rect.X+rect.Width*.70,rect.Y+rect.Height*.39),
                d*(1.10+1.05*pulse+1.9*focus),Cream,Unit(.48+pulse*.48+focus));
        if(appear<1)dc.Pop();
    }

    // 回弹期间果实尺寸会重复。每种尺寸按原先的像素边界生成一次，保留锐利像素。
    private void DrawSmallFruit(DrawingContext dc,Rect rect)
    {
        int w=(int)rect.Width,h=(int)rect.Height;
        if(!_smallFruit.TryGetValue((w,h),out var stamp))
        {
            // 本方法处于 OnRender 内，不能再用 RenderTargetBitmap 触发嵌套渲染。
            var buffer=ArrayPool<int>.Shared.Rent(w*h);
            try
            {
                Array.Clear(buffer,0,w*h);
                foreach (var run in _texels)
                {
                    int x=(int)Math.Round(w*run.X/16d),right=(int)Math.Round(w*(run.X+run.Length)/16d);
                    int y=(int)Math.Round(h*run.Y/16d),bottom=(int)Math.Round(h*(run.Y+1)/16d);
                    var c=((SolidColorBrush)run.Brush).Color;
                    int pixel=c.A<<24|c.R<<16|c.G<<8|c.B;
                    for(;y<bottom;y++)buffer.AsSpan(y*w+x,right-x).Fill(pixel);
                }
                stamp=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,buffer,w*4);
                stamp.Freeze();
            }
            finally {ArrayPool<int>.Shared.Return(buffer);}
            _smallFruit.Add((w,h),stamp);
        }
        dc.DrawImage(stamp,rect);
    }

    private void Spark(DrawingContext dc,Point p,double cell,Color color,double alpha)
    {
        if(alpha<.025 || cell<.5)return;
        double n=Math.Max(1,Math.Round(cell));
        double x=Math.Round(p.X-n*.5),y=Math.Round(p.Y-n*.5);
        dc.PushOpacity(Unit(alpha));
        var ink=Ink(color);
        dc.DrawRectangle(ink,null,new Rect(x-2*n,y,5*n,n));
        dc.DrawRectangle(ink,null,new Rect(x,y-2*n,n,5*n));
        dc.DrawRectangle(Brushes.White,null,new Rect(x,y,n,n));
        dc.Pop();
    }

    private void Dot(DrawingContext dc,Point p,double side,Color color,double alpha)
    {
        side=Math.Round(side);
        dc.PushOpacity(Unit(alpha));
        dc.DrawRectangle(Ink(color),null,new Rect(Math.Round(p.X),Math.Round(p.Y),side,side));
        dc.Pop();
    }

    private Brush Ink(Color c)
    {
        if(_inks.TryGetValue(c,out var ink))return ink;
        var result=new SolidColorBrush(c);
        result.Freeze();
        return _inks[c]=result;
    }

    private static Brush Glow(Color center,Color rim)
    {
        var brush=new RadialGradientBrush();
        brush.GradientStops.Add(new(center,0));
        center.A=170;
        brush.GradientStops.Add(new(center,.24));
        rim.A=77;
        brush.GradientStops.Add(new(rim,.54));
        rim.A=0;
        brush.GradientStops.Add(new(rim,1));
        brush.Freeze();
        return brush;
    }

    private static double Unit(double value)=>Math.Clamp(value,0d,1d);
    private static double Smooth(double t)=>t*t*(3-2*t);
    private static double Out(double t)=>1-Math.Pow(1-t,3);
    private static double Back(double t)=>1+2.25*Math.Pow(t-1,3)+1.25*Math.Pow(t-1,2);
}
