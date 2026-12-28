using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValleyLauncher.App.Intro;

internal sealed partial class IntroCanvas
{
    private const int Rows=18;
    private const double RowDelay=78, RowDuration=260-RowDelay;
    private readonly double[] _front=new double[Rows];
    private readonly int[] _top=new int[Rows+1];
    private readonly BitmapSource[] _trim=new BitmapSource[6];
    private BitmapSource? _pulse;
    private Geometry? _edge;
    private int _anchor;
    private const int WaveX=840, WaveY=584, MarginX=96, MarginY=72;

    // 只在本次开场准备时烘焙波纹和六种边饰。每帧仅移动它们，避免重建数百条阶梯边。
    private void PreparePixels(IntroScene scene)
    {
        bool dark=IsDark(scene);
        for(int i=0;i<=Rows;i++) _top[i]=(int)Math.Round(scene.Height*i/Rows);
        _anchor=(int)Math.Ceiling(64*_density);
        for(int i=0;i<_trim.Length;i++)
        {
            int height=Math.Max(1,_top[1]);
            _trim[i]=Stamp(_anchor*2,height,dc=>DrawTrim(dc,dark,i,height));
        }
        _pulse=Stamp(MarginX+WaveX+78,MarginY+WaveY+52,dc=>DrawPixelPulse(dc,dark));
    }

    private static BitmapSource Stamp(int width,int height,Action<DrawingContext> draw)
    {
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())draw(dc);
        var result=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    private void DrawTrim(DrawingContext dc,bool dark,int i,int h)
    {
        double d=_density, x=_anchor;
        double size=Math.Max(2,Math.Round((10+i%3*2)*d)), tip=Math.Round(size*.64);
        var trim=dark?Color.FromArgb(218,225,174,97):Color.FromArgb(225,250,204,106);
        var fill=dark?Color.FromArgb(205,134,104,76):Color.FromArgb(226,255,238,171);
        dc.DrawRectangle(Ink(fill),null,new Rect(x-size,0,2*size,h));
        dc.DrawRectangle(Ink(trim),null,new Rect(x+size,0,Math.Max(1,Math.Round(2*d)),h));
        dc.DrawRectangle(Ink(trim),null,new Rect(x+size*2,Math.Round((i%3)*h*.29),tip,tip));
        if(i%3!=1)Spark(dc,new Point(x+size*(3.1+i%2),h*.43),1.7*d,Cream,.92);
        Dot(dc,new Point(x-size*(1.65+i%3),h*.29),4*d,trim,.8);
        if(i%3==1)Spark(dc,new Point(x-2.2*size,h*.64),1.65*d,trim,.84);
    }

    private void DrawPixelPulse(DrawingContext dc,bool dark)
    {
        var origin=new Point(MarginX,MarginY);
        double w=WaveX/.93,h=WaveY/.93;
        dc.DrawRectangle(dark?NightWave:DayWave,null,new Rect(origin.X-w,origin.Y-h,w*2,h*2));
        var edge=dark?Color.FromRgb(255,174,65):Color.FromRgb(227,123,30);
        var hot=dark?Color.FromRgb(255,222,147):Color.FromRgb(255,253,232);
        // 台阶与波峰一起移动。亮边和暗沿共用路径，缩放中也不会跳到相邻格子。
        var crest=Steps(1);
        dc.DrawGeometry(null,new Pen(Ink(edge with { A=122 }),6),crest);
        dc.DrawGeometry(null,new Pen(Ink(hot),3),crest);
        dc.DrawGeometry(null,new Pen(Ink(edge with { A=81 }),1.6),Steps(.695));
        StreamGeometry Steps(double scale)
        {
            var result=new StreamGeometry();
            using(var path=result.Open())
            {
                const double cell=12;
                double lastY=0,lastX=0;
                for(int i=0;i<=88;i++)
                {
                    double rad=-.17+i*(Math.PI/2+.34)/88;
                    double x=origin.X+cell*Math.Round(scale*WaveX*Math.Cos(rad)/cell);
                    double y=origin.Y+cell*Math.Round(scale*WaveY*Math.Sin(rad)/cell);
                    if(i==0)path.BeginFigure(new Point(x,y),false,false);
                    else
                    {
                        if(x!=lastX)path.LineTo(new Point(x,lastY),true,false);
                        if(y!=lastY)path.LineTo(new Point(x,y),true,false);
                    }
                    lastX=x;
                    lastY=y;
                }
            }
            result.Freeze();
            return result;
        }
    }

    // 保持 260ms 总长，降低首帧瞬移距离。轮廓、装饰和火花共用同一行的位置。
    private void PrepareFront(IntroScene s,double age)
    {
        for(int i=0;i<Rows;i++)
        {
            double u=Unit((age-RowDelay*i/(Rows-1))/RowDuration);
            _front[i]=Math.Round((s.Width+40*s.Density)*u*(1.43+u*(.14-.57*u)));
        }
    }

    // 已展开的组件只在自身边界仍跨过台阶时需要复杂裁剪。
    private bool CrossesEdge(double right,double bottom)
    {
        if(_edge==null)return false;
        int row=Rows-1;
        while(row>0 && _top[row]>=bottom)row--;
        return right>_front[row];
    }

    private Geometry PixelEdge(IntroScene s)
    {
        var geometry=new StreamGeometry();
        using(var g=geometry.Open())
        {
            g.BeginFigure(new Point(0,0),true,true);
            for(int i=0;i<Rows && _front[i]>0;i++)
            {
                double x=Math.Min(_front[i],s.Width);
                if(i>0 && x==Math.Min(_front[i-1],s.Width))continue;
                if(i>0)g.LineTo(new Point(Math.Min(_front[i-1],s.Width),_top[i]),true,false);
                g.LineTo(new Point(x,_top[i]),true,false);
            }
            int end=Rows;
            while(end>0 && _front[end-1]<=0)end--;
            if(end!=0)
            {
                g.LineTo(new Point(Math.Min(_front[end-1],s.Width),_top[end]),true,false);
                g.LineTo(new Point(0,_top[end]),true,false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private void DrawStitches(DrawingContext dc,IntroScene s)
    {
        double d=s.Density;
        for(int i=0;i<Rows;i++)
        {
            double x=_front[i];
            if(x<=0 || x>=s.Width+25*d)continue;
            double alpha=Unit(x/(60*d))*Unit((s.Width+25*d-x)/(95*d));
            var box=new Rect(x-_anchor,_top[i],_anchor*2,_top[i+1]-_top[i]);
            DrawSlice(dc,_trim[i%_trim.Length],box,0,0,alpha);
        }
    }
}
