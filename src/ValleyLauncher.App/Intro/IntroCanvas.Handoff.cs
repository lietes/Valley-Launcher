using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValleyLauncher.App.Intro;

internal sealed partial class IntroCanvas
{
    // 时间均为动画时间，慢放时仍共用同一时钟。先交接非客户区，再让真实控件透出来。
    internal const double RequestReveal = End - 202;
    internal const double Settle = End - 116;
    internal const double FadeEnd = End - 8;
    internal bool SmoothHandoff { get; set; } = true;
    internal bool NativeFrameVisible { get; set; }
    private FrameShadow? _shadow;

    // 不给整个透明窗口添加模糊滤镜。首次布局时生成一次四角和四条边，
    // 每个边条只取一行或一列像素，中央完全留空，正文不参与合成。
    private sealed class FrameShadow
    {
        private readonly DrawingGroup _strips = new();
        private readonly Rect _edge;
        private readonly double _radius;
        private readonly Pen _line;

        private FrameShadow(IntroScene scene, double radius)
        {
            double d = scene.Density;
            int half = (int)Math.Ceiling(radius) + 2;
            int pad = (int)Math.Ceiling(72 * d);
            int tile = half + pad;
            int side = tile * 2 + 1;
            var mask = new byte[side * side * 4];
            double Delta(double pos) => Math.Max(0, Math.Abs(pos) - (half + .5 - radius));
            for (int y = 0; y < side; y++)
            {
                double dy = Delta(y - tile);
                for (int x = 0; x < side; x++)
                {
                    double dx = Delta(x - tile);
                    double radial = Math.Sqrt(dx * dx + dy * dy);
                    double gap = radial - radius;
                    if (gap < 0) continue;
                    double distance = gap / d;
                    // 贴近正常窗口的 DWM 外沿。向下的投影更长，圆角按法线连续混合三条曲线。
                    double alongY = dy / Math.Max(1, radial);
                    double sideShade = .108 * Math.Exp(-distance / 9.1);
                    double vertical = y < tile
                        ? .068 * Math.Exp(-distance / 6.7)
                        : .201 * Math.Exp(-distance / 30);
                    double shade = sideShade + (vertical-sideShade)*alongY*alongY;
                    double trim = 1 - Smooth(Unit((distance - 42) / 29));
                    mask[(y * side + x) * 4 + 3] = (byte)Math.Round(255 * shade * trim);
                }
            }
            var stamp = BitmapSource.Create(side,side,96,96,PixelFormats.Pbgra32,null,mask,side*4);
            stamp.Freeze();
            double w = scene.Width, h = scene.Height;
            int[] at = [0, tile, tile+1], length = [tile,1,tile];
            double[] xs = [-pad, half, w-half, w+pad], ys = [-pad, half, h-half, h+pad];
            using (var context = _strips.Open())
            {
                for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++)
                {
                    if (i == 1 && j == 1) continue;
                    var cut = new CroppedBitmap(stamp, new Int32Rect(at[i], at[j], length[i], length[j]));
                    cut.Freeze();
                    context.DrawImage(cut, new Rect(xs[i],ys[j],xs[i+1]-xs[i],ys[j+1]-ys[j]));
                }
            }
            _strips.Freeze();
            _edge = new Rect(.5,.5,w-1,h-1);
            _radius = Math.Max(0,radius-.5);
            var ink = IsDark(scene) ? Color.FromArgb(28,255,255,255) : Color.FromArgb(74,0,0,0);
            _line = new Pen(new SolidColorBrush(ink),1);
            _line.Freeze();
        }

        public static FrameShadow Create(IntroScene scene, double radius) => new(scene,radius);

        public void Draw(DrawingContext dc, double amount)
        {
            if (amount <= 0) return;
            if (amount < 1) dc.PushOpacity(amount);
            dc.DrawDrawing(_strips);
            if (amount < 1) dc.Pop();
        }

        public void DrawEdge(DrawingContext dc, double amount)
        {
            if (amount <= 0) return;
            if (amount < 1) dc.PushOpacity(amount);
            dc.DrawRoundedRectangle(null,_line,_edge,_radius,_radius);
            if (amount < 1) dc.Pop();
        }
    }
}
