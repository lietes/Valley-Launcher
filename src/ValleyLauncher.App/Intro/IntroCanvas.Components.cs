using System.Windows;
using System.Windows.Media;

namespace ValleyLauncher.App.Intro;

internal sealed partial class IntroCanvas
{
    // 欠阻尼弹簧的位移解。首个峰值约为初始位移的 33%，二次回落约 11%，尾段收至零。
    private static double Spring(double u)
    {
        if(u<=0)return 1;
        if(u>=1)return 0;
        const double decay=4.12, omega=11.7;
        double x=Math.Exp(-decay*u)*(Math.Cos(omega*u)+decay/omega*Math.Sin(omega*u));
        return x*(1-Smooth(Unit((u-.68)/.32)));
    }

    private void DrawComponents(DrawingContext dc,IntroScene scene,double age)
    {
        // 所有正文、数字和按钮都保持原分辨率，只让位置在整像素上运动。
        foreach(var (row,texture) in _layers)
        {
            double start=Trigger(scene,row);
            var u=Unit((age-start)/row.Span);
            if(u<=0)continue;
            double shift=Spring(u);
            if(row.Part==IntroPart.Normal) shift=.52*shift+.48*(1-Out(u));
            // 波峰把靠近左上角的组件向右下方推，惯性回弹后再回到各自的整像素位置。
            double shove=row.Part switch
            {
                IntroPart.Hero => 25,
                IntroPart.Action => 12,
                IntroPart.Stat => 8,
                _ => 0
            };
            double x=Math.Round((row.Dx+shove*scene.Density)*shift), y=Math.Round(row.Dy*shift);
            double alpha=Out(Unit(u*4.4));
            bool nav=row.Part is IntroPart.Navigation or IntroPart.Brand;
            bool trim=CrossesEdge(row.Bounds.Right+x,row.Bounds.Bottom+y);
            if(trim)dc.PushClip(_edge!);
            if(nav && x!=0)
                dc.PushClip(_navClip!);
            DrawSlice(dc,texture,row.Bounds,x,y,alpha);
            if(row.Part==IntroPart.Brand)
                DrawChicken(dc,scene,age,x,y,alpha);
            else if(row.Part==IntroPart.Hero)
                DrawHero(dc,scene,row,age-start,x,y,alpha);
            if(nav && x!=0)dc.Pop();
            if(trim)dc.Pop();
        }
    }

    private void DrawChicken(DrawingContext dc,IntroScene scene,double age,double x,double y,double alpha)
    {
        foreach(var (part,texture) in _pieces)
        {
            if(part.Part!=IntroPart.Chicken) continue;
            // 小鸡在品牌条第一次刹车时跳一下，落地再小跳一次。
            double d=scene.Density;
            double jump=Unit((age-132)/215), hop=Unit((age-347)/118);
            double dy=-(14*Math.Sin(Math.PI*jump)+4*Math.Sin(Math.PI*hop))*d;
            DrawSlice(dc,texture,part.Bounds,x,y+dy,alpha);
            if(jump>0 && jump<1)
            {
                var pt=new Point(part.Bounds.Left+x-3*d,part.Bounds.Top+dy+7*d);
                Spark(dc,pt,d*1.5,Amber,Math.Sin(Math.PI*jump));
            }
        }
    }

    private void DrawHero(DrawingContext dc,IntroScene scene,IntroSlice hero,double sinceArrival,
        double x,double y,double alpha)
    {
        if(_pieces.Count==0)return;
        double d=scene.Density;
        dc.PushTransform(new TranslateTransform(x,y));
        dc.PushClip(new RectangleGeometry(hero.Bounds));
        foreach(var (piece,texture) in _pieces)
        {
            if(piece.Part==IntroPart.Chicken)continue;
            var box=piece.Bounds;
            if(piece.Part==IntroPart.Landscape)
            {
                // 从主卡片下沿升起，保留下方山脊与纸边的连接。
                double up=Unit((sinceArrival-55)/285);
                if(up<=0)continue;
                dc.PushClip(new RectangleGeometry(box));
                DrawSlice(dc,texture,box,0,box.Height*.54*(1-Out(up)),alpha*Out(Unit(up*2)));
                dc.Pop();
                continue;
            }

            bool primary=piece.Part==IntroPart.Launch;
            double t=Unit((sinceArrival-(primary?92:141))/354);
            if(t<=0)continue;
            double offset=Math.Round((primary?15:13)*d*Spring(t));
            var a=alpha*Out(Unit(t*4));
            DrawSlice(dc,texture,box,0,offset,a);
            if(primary && t>.23 && t<.88)
            {
                // 木牌压下去再弹起时，高光沿着上沿跑过，在右上角收成一个十字星。
                double h=Unit((t-.23)/.65);
                double tip=box.X+box.Width*(.06+.90*Smooth(h));
                double top=box.Y+offset+4*d;
                double strength=Math.Sin(h*Math.PI);
                dc.PushOpacity(.74*strength);
                dc.DrawRectangle(Ink(Cream),null,new Rect(tip-17*d*strength,top,18*d*strength,2*d));
                dc.Pop();
                Spark(dc,new Point(tip,top),d*(1+1.2*strength),Cream,strength);
            }
        }
        dc.Pop();
        dc.Pop();
    }
}
