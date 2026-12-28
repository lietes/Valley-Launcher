using System.Windows;
using System.Windows.Media;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.Intro;

// 纸页与像素展开时，波纹只照亮已展开的区域。圆形只使用距离计算来安排组件入场。
internal sealed partial class IntroCanvas
{
    private const double SweepTime = 445;
    private const double VerticalWeight = .89;

    // 所有传播放在同一坐标系。窗口宽高变化时按实际布局重新计算到达时间。
    private static double Arrival(IntroScene s,Point contact)
    {
        Vector v=contact-s.Target;
        double dx=v.X/s.Width,dy=VerticalWeight*v.Y/s.Height;
        return SweepTime*Math.Sqrt(dx*dx+dy*dy);
    }

    private static double Trigger(IntroScene s,IntroSlice row)
    {
        var b=row.Bounds;
        double d=s.Density;
        if(row.Part==IntroPart.Normal)return row.At;
        bool nav=row.Part is IntroPart.Navigation or IntroPart.Brand;
        Point contact=nav ? new Point(s.Target.X,b.Top+Math.Min(30*d,b.Height/2))
            : new Point(b.Left+Math.Min(38*d,b.Width/3),b.Top+Math.Min(37*d,b.Height/2));
        double arrives=HitStop+Arrival(s,contact);
        // 底部说明和最后一项仍需在交接前完整回稳。
        return row.Part switch
        {
            IntroPart.Hero => Math.Clamp(arrives,136,196),
            IntroPart.Stat => Math.Clamp(arrives,240,408),
            IntroPart.Action => Math.Clamp(arrives+11,318,477),
            IntroPart.Brand => Math.Clamp(arrives,63,108),
            IntroPart.Navigation => Math.Clamp(arrives,90,397),
            _=>row.At
        };
    }

    private static RadialGradientBrush PressureBrush(bool dark)
    {
        var g=new RadialGradientBrush{Center=new Point(.5,.5),GradientOrigin=new Point(.5,.5),
            RadiusX=.5,RadiusY=.5};
        void Band(double pos,byte alpha,byte r,byte green,byte b)
        {
            g.GradientStops.Add(new GradientStop(Color.FromArgb(alpha,r,green,b),pos));
        }
        if(dark)
        {
            Band(0,0,219,144,69);
            Band(.47,0,219,144,69);
            Band(.60,16,207,130,66);
            Band(.65,3,207,130,66);
            Band(.82,1,244,151,55);
            Band(.89,43,224,116,57);
            Band(.926,88,247,178,79);
            Band(.937,54,255,213,137);
            Band(.96,14,236,171,90);
            Band(1,0,232,152,62);
        }
        else
        {
            Band(0,0,247,185,43);
            Band(.48,0,247,185,43);
            Band(.605,35,255,203,79);
            Band(.67,0,251,193,75);
            Band(.78,0,240,128,39);
            Band(.86,40,247,179,44);
            Band(.91,93,255,182,51);
            Band(.931,101,249,170,55);
            Band(.95,33,235,143,31);
            Band(1,0,236,150,64);
        }
        g.Freeze();
        return g;
    }

    private static readonly Brush DayWave=PressureBrush(false),NightWave=PressureBrush(true);

    private void DrawPressure(DrawingContext dc,IntroScene s,double t)
    {
        if(t<=0 || t>=596)return;
        double d=s.Density;
        bool dark=IsDark(s);
        double strength=Out(Unit(t/46))*(1-Smooth(Unit((t-244)/352)));
        if(strength<.012)return;
        double rx=s.Width*t/SweepTime, ry=s.Height*t/(VerticalWeight*SweepTime);
        Point origin=s.Target;
        if(strength<1)dc.PushOpacity(strength);
        bool pixel=_style==IntroStyle.Pixel;
        Color hot=dark?Color.FromRgb(255,222,147):Color.FromRgb(255,253,232);
        Color edge=dark?Color.FromRgb(255,174,65):Color.FromRgb(227,123,30);
        if(pixel && _pulse!=null)
        {
            double sx=rx/WaveX,sy=ry/WaveY;
            dc.DrawImage(_pulse,new Rect(origin.X-MarginX*sx,origin.Y-MarginY*sy,
                _pulse.PixelWidth*sx,_pulse.PixelHeight*sy));
        }
        else
        {
            var wash=new Rect(origin.X-rx/.93,origin.Y-ry/.93,2*rx/.93,2*ry/.93);
            dc.DrawRectangle(dark?NightWave:DayWave,null,wash);
            WaveLine(dc,origin,rx,ry,edge,5*d,.45);
            WaveLine(dc,origin,rx-1.4*d,ry-1.4*d,hot,2.5*d,.96);
            double echo=(t-45)*.83/t;
            if(echo>.08)
            {
                WaveLine(dc,origin,rx*echo,ry*echo,edge,1.35*d,.32,.06,.44);
                WaveLine(dc,origin,rx*echo,ry*echo,edge,1.35*d,.29,.54,1.26);
                WaveLine(dc,origin,rx*echo,ry*echo,edge,1.35*d,.32,1.33,1.59);
            }
        }
        // 粒子按各自到达时间短暂加亮，不保留全屏常驻特效。
        for(int i=0;i<26;i++)
        {
            double angle=.027+i*.0602+.018*Math.Sin(i*61);
            double phase=(t/152+i*.618034)%1;
            double lag=(5+phase*(25+9*(i%5)))*d;
            var p=new Point(origin.X+(rx-lag)*Math.Cos(angle),origin.Y+(ry-lag)*Math.Sin(angle));
            if(p.X<0||p.Y<0||p.X>s.Width||p.Y>s.Height||lag>Math.Min(rx,ry))continue;
            double flicker=Math.Sin(Math.PI*phase);
            if(i%3==0) Spark(dc,p,(1.1+flicker*1.24)*d,dark?Cream:edge,.77*flicker);
            else Dot(dc,p,d*(1.5+3*flicker),i%2==0?hot:edge,.84*flicker);
        }
        if(strength<1)dc.Pop();
    }

    private void WaveLine(DrawingContext dc,Point c,double rx,double ry,Color color,
        double thickness,double alpha,double a0=-.32,double a1=1.90)
    {
        if(rx<=1||ry<=1)return;
        var path=new StreamGeometry();
        using(var g=path.Open())
        {
            const int segments=52;
            for(int i=0;i<=segments;i++)
            {
                double a=a0+(a1-a0)*i/segments;
                var p=new Point(c.X+rx*Math.Cos(a),c.Y+ry*Math.Sin(a));
                if(i==0)g.BeginFigure(p,false,false);
                else g.LineTo(p,true,false);
            }
        }
        path.Freeze();
        var pen=new Pen(Ink(color),thickness){LineJoin=PenLineJoin.Bevel};
        pen.Freeze();
        dc.PushOpacity(alpha);
        dc.DrawGeometry(null,pen,path);
        dc.Pop();
    }
}
