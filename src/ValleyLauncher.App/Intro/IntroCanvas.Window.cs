using System.Windows;
using System.Windows.Media;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.Intro;

internal sealed partial class IntroCanvas
{
    // 首页以原分辨率显示，文字和按钮不随动画缩放。
    private void GrowWindow(DrawingContext dc, IntroScene scene, double age)
    {
        if (age <= HitStop) return;
        double burst=age-HitStop;
        Rect frame = new(0, 0, scene.Width, scene.Height);
        double d = scene.Density;
        bool pixels=_style==IntroStyle.Pixel;
        bool circle=_style==IntroStyle.Circle;
        if (age >= (SmoothHandoff ? Settle-Landing : End-Landing-1))
        {
            dc.PushClip(_frameClip!);
            dc.DrawImage(scene.Complete,frame);
            dc.Pop();
            return;
        }
        double edge = 0, turn = 0;
        bool clipping = burst < (circle ? CircleDuration : 267);
        if(pixels && clipping)
        {
            PrepareFront(scene,burst);
            clipping=_front[Rows-1]<scene.Width;
        }
        _edge=pixels && clipping ? PixelEdge(scene) : null;
        dc.PushClip(pixels && burst<596 ? _pixelBounds! : _frameClip!);
        if(!pixels && clipping)
            dc.PushClip(circle ? OpenCircle(scene,burst) : OpenPaper(scene,burst,out edge,out turn));
        if(_edge!=null)dc.PushClip(_edge);
        if(pixels && burst<596)dc.DrawGeometry(_pixelBase,null,_frameClip!);
        else dc.DrawImage(scene.Empty,frame);
        // 波纹通常在最初几十毫秒后就完全落在台阶内，此时无需再裁剪。
        bool trimWave=_edge!=null && CrossesEdge(
            scene.Target.X+scene.Width*burst/SweepTime*1.11+8*d,
            scene.Target.Y+scene.Height*burst/(VerticalWeight*SweepTime)*1.11+8*d);
        if(_edge!=null && !trimWave)dc.Pop();
        if(!circle)DrawPressure(dc,scene,burst);
        if(trimWave)dc.Pop();
        double title = Unit((burst-14)/274);
        bool trimTitle=CrossesEdge(scene.Title.Right+21*d,scene.Title.Bottom);
        if(trimTitle)dc.PushClip(_edge!);
        DrawSlice(dc,_title!,scene.Title,21*d*Spring(title),0,Out(Unit(3.7*title)));
        if(trimTitle)dc.Pop();
        double buttons = Unit((burst-273)/242);
        DrawSlice(dc,_caption!,scene.Caption,0,-8*d*Spring(buttons),Out(Unit(3*buttons)));
        DrawComponents(dc,scene,age);
        if (!pixels && clipping)
        {
            if(!circle)DrawFold(dc,scene,edge,turn,burst);
            dc.Pop();
        }
        // 交接前用同尺寸首页补齐滚动条和边缘阴影。
        double finish=SmoothHandoff ? Smooth(Unit((age-(Settle-Landing-55))/55)) : Smooth(Unit((age-841)/57));
        if (finish>0)
        {
            dc.PushOpacity(finish);
            dc.DrawImage(scene.Complete,frame);
            dc.Pop();
        }
        if(pixels && burst<267)DrawStitches(dc,scene);
        dc.Pop();
        _edge=null;
    }

    // 第一版的外沿半径和速度曲线。只保留一个圆形裁剪，不绘制光环、回波或第二层色带。
    private const double CircleDuration=391;
    private static Geometry OpenCircle(IntroScene scene,double age)
    {
        var center=scene.Target;
        double reach=(new Point(scene.Width,scene.Height)-center).Length+5*scene.Density;
        double t=Unit(age/CircleDuration);
        double radius=reach*(1-Math.Pow(1-t,2.45)*(1+.42*t));
        return new EllipseGeometry(center,radius,radius);
    }

    // 撞击同时推开纸页的上下边，右上折角在末端回折。
    private static Geometry OpenPaper(IntroScene s,double age,out double edge,out double turn)
    {
        double d=s.Density, tab=Out(Unit(age/53)), down=Unit(age/181);
        double open=Unit((age-10)/250);
        double width=s.Paper.X*tab+(s.Width-s.Paper.X)*Sweep(open);
        double height=s.Paper.Top+(s.Height-s.Paper.Top)*Sweep(down);
        double ax=s.Target.X*(1-tab), ay=s.Target.Y*(1-tab);
        double w=Math.Min(s.Width,Math.Max(1,Math.Round(width)));
        double h=Math.Max(1,Math.Round(height));
        edge=ax+w;
        turn=d*(62*Smooth(Unit(open/.19))*(1-Smooth(Unit((open-.37)/.6))));
        if(turn<.5)
            return new RectangleGeometry(new Rect(ax,ay,w,h),Math.Min(w/2,8*d), Math.Min(h/2,8*d));
        var geometry=new StreamGeometry();
        using(var g=geometry.Open())
        {
            g.BeginFigure(new Point(0,0),true,true);
            g.LineTo(new Point(edge-turn,0),true,false);
            g.LineTo(new Point(edge,turn),true,false);
            g.LineTo(new Point(edge,h),true,false);
            g.LineTo(new Point(0,h),true,false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static readonly Brush FoldShadow=Strip(Color.FromArgb(0,55,26,13),Color.FromArgb(46,55,26,13));
    private static readonly Brush FoldLight=Strip(Color.FromArgb(0,255,247,202),Color.FromArgb(156,255,247,202));
    private static Brush Strip(Color first,Color last)
    {
        var brush=new LinearGradientBrush(first,last,0);
        brush.Freeze();
        return brush;
    }
    private void DrawFold(DrawingContext dc,IntroScene s,double edge,double turn,double age)
    {
        if(turn<.5)return;
        double d=s.Density;
        bool dark=IsDark(s);
        dc.PushOpacity(Math.Min(1,turn/(18*d))*(dark ? .60 : 1));
        dc.DrawRectangle(FoldLight,null,new Rect(edge-turn,0,turn,s.Height));
        dc.DrawRectangle(FoldShadow,null,new Rect(edge-turn*.21,0,turn*.21,s.Height));
        dc.DrawRectangle(Ink(dark ? Color.FromRgb(186,133,68):Color.FromRgb(217,157,78)),null,
            new Rect(edge-1.5*d,0,1.5*d,s.Height));
        var corner=new StreamGeometry();
        using(var g=corner.Open())
        {
            g.BeginFigure(new Point(edge-turn,0),true,true);
            g.LineTo(new Point(edge,turn),true,false);
            g.LineTo(new Point(edge-turn,turn),true,false);
        }
        corner.Freeze();
        dc.DrawGeometry(Ink(dark ? Color.FromRgb(152,115,63):Color.FromRgb(254,220,144)),null,corner);
        // 折角后面留下两缕将散的金色像素，经过的页面仍然清楚可读。
        for(int i=0;i<9;i++)
        {
            double u=Unit((age-10)/250);
            double lag=turn*(.52+(i%4)*.64);
            double y=s.Height*(.07+i*.105)+d*12*Math.Sin(3.6*u+i);
            var point=new Point(edge-lag,y);
            double strength=Math.Sin(Math.PI*u)*.83;
            if(i%2==0)Spark(dc,point,1.9*d,dark?Cream:Amber,strength);
            else Dot(dc,point,3.8*d,Amber,strength);
        }
        dc.Pop();
    }

    private static bool IsDark(IntroScene s)=>s.FrameColor.R+s.FrameColor.G+s.FrameColor.B<375;
    private static double Sweep(double u)=>1-Math.Pow(1-u,3.15);
}
