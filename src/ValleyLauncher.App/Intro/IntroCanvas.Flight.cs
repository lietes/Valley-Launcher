using System.Windows;
using System.Windows.Media;

namespace ValleyLauncher.App.Intro;

internal sealed partial class IntroCanvas
{
    // 起飞那一帧，原地留一道短十字光。粒子向后飞，和果实之间拉开距离。
    private void LaunchSparks(DrawingContext dc,double t,Point p,double charge)
    {
        if (t<=0 || t>Charge+208) return;
        double d=_density;
        if (t<Charge)
        {
            double power=Smooth(charge);
            for(int i=0;i<7;i++)
            {
                double a=i*Math.Tau/7 + .25 + power*.38;
                double r=d*(113-72*power+i%3*5);
                var b=new Point(p.X+Math.Cos(a)*r,p.Y+Math.Sin(a)*r);
                Spark(dc,b,(1.1+i%3*.5)*d, i%3==0?Mint:Cream, Math.Sin(power*Math.PI)*.88);
            }
        }
        double u=Unit((t-Charge)/208);
        double pulse=Smooth(Unit((t-Charge+49)/68))*(1-Out(Unit(u*1.2)));
        Point pin=t<Charge?p:Position(Charge);
        if (pulse>0) Cross(dc,pin,d*112*pulse,d*1.7, .84*pulse);
        if(u<=0)return;
        for(int i=0;i<10;i++)
        {
            double a=.38+i*.215, r=d*((i%3)*12+26+(i%4*15+50)*Out(u));
            double x=pin.X+r*Math.Cos(a), y=pin.Y+r*Math.Sin(a);
            if(i%3==0) Spark(dc,new Point(x,y),2*d,i%2==0?Mint:Cream,1-u);
            else Dot(dc,new Point(x,y),(3+i%3)*d,i%2==0?Violet:Amber,1-u);
        }
    }

    // 从同一条轨迹向后取样。轨迹越快，形成的彗尾越长，不受显示器刷新率影响。
    private void Trail(DrawingContext dc, double t)
    {
        const int count=25;
        // 触点急停，拖尾只停留一帧再迅速收回。
        if(t<=Charge || t>=Landing+121)return;
        double d=_density;
        double fade=Smooth(Unit((t-Charge)/54))*(1-Smooth(Unit((t-Landing-10)/111)));
        double tailTime=Math.Min(Landing,t)+Math.Max(0,t-Landing-15)*1.32;
        double drive=Smooth(Unit((t-Charge-85)/149));
        double width=1+.55*drive;
        double dt=4.80;
        if(fade<.02)return;
        Span<Point> heads = stackalloc Point[count];
        Span<Vector> normals = stackalloc Vector[count];
        for(int i=0; i<count;i++)
        {
            double at=Math.Clamp(tailTime-i*dt,Charge,Landing);
            heads[i]=Position(at);
            Vector v = Position(Math.Min(Landing,at+3))-Position(Math.Max(Charge,at-3));
            if(v.LengthSquared>.0001)v.Normalize();
            normals[i]=new Vector(-v.Y,v.X);
        }
        Ribbon(dc,heads,normals,11*d*width,0,Violet,fade*.36);
        Ribbon(dc,heads,normals,6*d*width,-2*d,Amber,fade*.81);
        Ribbon(dc,heads,normals,2*d*width,-1*d,Cream,fade*.99);
        Ribbon(dc,heads,normals,1.6*d,13*d*width,Mint,fade*.76);
        if(drive>.12) Ribbon(dc,heads,normals,1.2*d,-21*d*width,Cream,.81*drive*fade);
        for(int i=3;i<count;i++)
        {
            double then=tailTime-dt*i;
            if(then<=Charge+2 || then>=Landing-1)continue;
            double k=1-i/(double)count;
            double drift=d*(6+(i%4)*4+(1-k)*17)*Math.Sin(i*2.39+then*.022);
            var pt=heads[i]+normals[i]*drift;
            if(i%4==0)Spark(dc,pt,(1+1.6*k)*d,i%8==0?Mint:Cream,fade*(.35+.65*k));
            else Dot(dc,pt,(2+3*k)*d,i%2==0?Amber:Violet,fade*(.38+.62*k));
        }
    }

    private void Ribbon(DrawingContext dc,Span<Point> heads,Span<Vector> normals,
        double radius,double offset,Color color,double alpha)
    {
        var path=new StreamGeometry();
        using(var g=path.Open())
        {
            g.BeginFigure(heads[0],true,true);
            for(int side=1;side>=-1;side-=2)
            for(int j=0;j<heads.Length;j++)
            {
                int i=side>0?j:heads.Length-1-j;
                double u=i/(double)(heads.Length-1);
                double bend=Math.Sin(Math.PI*u);
                double dist=offset*bend*1.5+side*radius*(1-u)*(1-u);
                g.LineTo(heads[i]+normals[i]*dist,false,false);
            }
        }
        path.Freeze();
        dc.PushOpacity(alpha);
        dc.DrawGeometry(Ink(color),null,path);
        dc.Pop();
    }

    private void Impact(DrawingContext dc,double age)
    {
        if(age>325 || _scene==null)return;
        var shift=Recoil(age);
        var target=_scene.Target;
        target.Offset(_origin.X+shift.X,_origin.Y+shift.Y);
        double d=_density;
        // 压缩、停帧、放开。只在碰撞点局部发光，绝不闪白整个屏幕。
        double flash=1-Smooth(Unit((age-12)/115));
        if(flash>0)
        {
            double radius=d*(68+9*Out(Unit(age/16))+46*Out(Unit((age-HitStop)/85)));
            dc.PushOpacity(.89*flash);
            dc.DrawEllipse(Flash,null,target,radius*1.61,radius*.86);
            dc.Pop();
            Cross(dc,target,radius*1.35,2.8*d,flash);
            for(int j=0;j<8;j++)
            {
                double a=j*Math.PI*.25+.03;
                double len=radius*(j%2==0?1.44:.75);
                Shard(dc,target,a,9*d,len,d*(j%2==0?9.5:5.4),j%2==0?Cream:Amber,.96*flash);
            }
        }
        // 落点朝右下溅出棱形火花，随后收成短促的像素星屑。
        double release=Math.Max(0,age-HitStop);
        for(int i=0;i<17;i++)
        {
            double u=Unit((release+i%4*3)/(146+33*(i%5)));
            if(u>=1)continue;
            double a=-.10+i*.106+.047*Math.Sin(i*5.38);
            double dist=d*(12+Out(u)*(65+31*(i%6)));
            double len=d*(1-u)*(1-u)*(i%3==0?99:46);
            double lum=1-u*u;
            Color paint=i%5==3?Mint:i%3==0?Cream:Amber;
            if(len>3)Shard(dc,target,a,dist,dist+len,(2.7+i%3)*d*(1-u),paint,.92*lum);
            var pos=new Point(target.X+(dist+len)*Math.Cos(a),target.Y+(dist+len)*Math.Sin(a));
            if(i%2==0)Spark(dc,pos,(2.2-.9*u)*d,paint,.88*lum);
            else Dot(dc,pos,(4.7-2*u)*d,paint,lum);
        }
    }

    private void Shard(DrawingContext dc,Point p,double a,double inner,double outer,
        double radius,Color color,double alpha)
    {
        if(alpha<.02||radius<.25)return;
        Vector line=new(Math.Cos(a),Math.Sin(a));
        Vector normal=new(-line.Y*radius,line.X*radius);
        Point middle=p+line*(inner+.29*(outer-inner));
        var g=new StreamGeometry();
        using(var path=g.Open())
        {
            path.BeginFigure(p+line*inner,true,true);
            path.LineTo(middle+normal,false,false);
            path.LineTo(p+line*outer,false,false);
            path.LineTo(middle-normal,false,false);
        }
        g.Freeze();
        dc.PushOpacity(alpha);
        dc.DrawGeometry(Ink(color),null,g);
        dc.Pop();
    }

    private void Cross(DrawingContext dc,Point p,double length,double weight,double alpha)
    {
        if(length<1 || alpha<.015)return;
        double x=Math.Round(p.X),y=Math.Round(p.Y), r=Math.Round(length),w=Math.Max(1,Math.Round(weight));
        dc.PushOpacity(Unit(alpha));
        dc.DrawRectangle(Ink(Cream),null,new Rect(x-r,y-w,2*r,2*w));
        dc.DrawRectangle(Ink(Cream),null,new Rect(x-w,y-r*.67,2*w,1.34*r));
        dc.DrawRectangle(Brushes.White,null,new Rect(x-r*.56,y-w*2,1.12*r,w*4));
        dc.Pop();
    }
}
