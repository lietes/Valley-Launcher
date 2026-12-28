using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.Views;

namespace ValleyLauncher.App.Intro;

// 所有坐标均为设备像素。只把冻结的位图和数值交给开场窗，不跨线程访问主窗口控件。
internal sealed record IntroScene(
    Point Origin, double Density, Rect Icon, Rect Title, Rect Caption, Rect Paper,
    Color FrameColor, BitmapSource Empty, BitmapSource Complete, BitmapSource? Plate,
    IntroSlice[] Slices, IntroDetail[] Details, bool HasBackdrop)
{
    public double Width => Complete.PixelWidth;
    public double Height => Complete.PixelHeight;
    public Point Target => new(Icon.X + Icon.Width / 2, Icon.Y + Icon.Height / 2);
    public bool Maximized { get; init; }
    public bool ShowShadow { get; init; }

    // 内容区与显示器都可能有非零原点。按两端的实际屏幕坐标对齐，而非用 DIP 推算窗口外框。
    internal static Rect ScreenPixels(FrameworkElement element)
    {
        var p = element.PointToScreen(new Point());
        var q = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new Rect(new Point(Math.Round(p.X), Math.Round(p.Y)),
            new Point(Math.Round(q.X), Math.Round(q.Y)));
    }

    public static IntroScene Capture(MainWindow window)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        var scale = VisualTreeHelper.GetDpi(root);
        double dpi = scale.DpiScaleX;
        var client = ScreenPixels(root);
        int width = (int)client.Width;
        int height = (int)client.Height;
        var bounds = new Rect(0, 0, width, height);
        var origin = client.TopLeft;
        var elements = Visible(root).ToList();
        FrameworkElement Named(string name) => elements.First(x => x.Name == name);
        Rect Box(FrameworkElement element, double extra = 0)
        {
            var p = element.TranslatePoint(new Point(), root);
            double l = Math.Round((p.X - extra) * dpi), t = Math.Round((p.Y - extra) * scale.DpiScaleY);
            double r = Math.Round((p.X + element.ActualWidth + extra) * dpi);
            double b = Math.Round((p.Y + element.ActualHeight + extra) * scale.DpiScaleY);
            return Rect.Intersect(new Rect(l, t, r - l, b - t), bounds);
        }

        BitmapSource Snapshot(int rows)
        {
            var buffer = new RenderTargetBitmap(width, rows, 96 * dpi, 96 * scale.DpiScaleY, PixelFormats.Pbgra32);
            buffer.Render(root);
            buffer.Freeze();
            return buffer;
        }

        var icon = Named("IntroStar");
        var title = Named("IntroTitle");
        var caption = Named("IntroCaption");
        var paper = Box(Named("IntroPaper"));
        var nav = elements.OfType<NavigationPanel>().First();
        var deck = elements.OfType<PageDeck>().First();
        var tray = elements.OfType<DownloadTrayOverlay>().FirstOrDefault();
        var cards = elements.FirstOrDefault(e => e.Name == "IntroCards") as StackPanel;
        var hero = cards?.Children.OfType<Border>().FirstOrDefault(c=>c.IsVisible && c.ActualHeight>0);
        var flattened = Snapshot(height);
        BitmapSource Without(int rows, IEnumerable<FrameworkElement?> layers)
        {
            var saved = layers.OfType<FrameworkElement>().Select(e => (Element:e, e.Opacity)).ToArray();
            try
            {
                foreach (var item in saved) item.Element.SetCurrentValue(UIElement.OpacityProperty, 0d);
                return Snapshot(rows);
            }
            finally
            {
                foreach (var item in saved) item.Element.SetCurrentValue(UIElement.OpacityProperty, item.Opacity);
            }
        }
        var empty = Without(height,[icon, title, caption, nav, deck, tray]);
        // 单独保存可动小部件的底图，免得回弹时透出第二份按钮或小鸡。
        var pieces = new List<FrameworkElement>();
        var details = new List<IntroDetail>();
        void Detail(FrameworkElement? e, IntroPart part)
        {
            if (e is null || !e.IsVisible) return;
            var box=Box(e);
            if (box.IsEmpty || box.Width<1 || box.Height<1) return;
            pieces.Add(e);
            details.Add(new IntroDetail(box,part));
        }
        Detail(elements.FirstOrDefault(e=>e.Name=="ChickenImage"),IntroPart.Chicken);
        if(hero!=null)
        {
            var children=Visible(hero).ToList();
            Detail(children.FirstOrDefault(e=>e.Name=="IntroLaunch"),IntroPart.Launch);
            Detail(children.FirstOrDefault(e=>e.Name=="IntroVanilla"),IntroPart.Vanilla);
            Detail(children.OfType<ValleyArtwork>().FirstOrDefault(),IntroPart.Landscape);
        }
        var slices = new List<IntroSlice>();
        void Add(Rect box, int start, int span, double dx, double dy, IntroPart part=IntroPart.Normal)
        {
            if (box.IsEmpty || box.Width <= 0 || box.Height <= 0) return;
            slices.Add(new IntroSlice(box, start, span, dx*dpi, dy*dpi, part));
        }

        // 所有子项用落位后的相对时间，调整飞行时长不会打乱窗口里的节拍。
        var navItems = Visible(nav).OfType<ListBoxItem>().Select(x => Box(x))
            .Where(b => !b.IsEmpty).OrderBy(b => b.Top).ToList();
        var edge = paper.Top;
        int ordinal = 0;
        foreach (var row in navItems)
        {
            if (row.Top > edge + 2)
                Add(new Rect(0,edge,paper.X,row.Top-edge), 68 + ordinal*41, 348, -22, 0,
                    ordinal==0 ? IntroPart.Brand : IntroPart.Navigation);
            int when = Math.Max(107 + ordinal*36, (int)(294*row.Top/height));
            Add(new Rect(0,row.Top,paper.X,row.Height), when, 340, -31, 0, IntroPart.Navigation);
            edge = row.Bottom;
            ordinal++;
        }
        if (edge < height) Add(new Rect(0,edge,paper.X,height-edge), 332,310,-17,0,IntroPart.Navigation);

        // 统计数据和快捷卡片逐个进场。用各控件的可见边界兼容两套首页和小窗口。
        if (cards is null)
        {
            Add(paper, 215, 425, 0, 35);
        }
        else
        {
            var content = cards.Children.OfType<FrameworkElement>().Where(c => c.IsVisible && c.ActualHeight > 0);
            foreach (var c in content)
            {
                if (c is TextBlock { Text.Length: 0 }) continue;
                if (c==hero) Add(Rect.Intersect(Box(c,4),paper),192,448,0,54,IntroPart.Hero);
                else if (c is UniformGrid { Columns: 4 } counts)
                {
                    int n=0;
                    foreach(var item in counts.Children.OfType<FrameworkElement>())
                        Add(Rect.Intersect(Box(item),paper),293 + 32*n++,350,0,33,IntroPart.Stat);
                }
                else if (c is UniformGrid { Columns: 3 } actions)
                {
                    int n=0;
                    foreach(var item in actions.Children.OfType<FrameworkElement>())
                        Add(Rect.Intersect(Box(item,3),paper),380 + 46*n++,402,0,49,IntroPart.Action);
                }
                else
                    Add(Rect.Intersect(Box(c,4),paper),c is TextBlock ? 558 : 374,303,0,17);
            }
        }

        var plateHeight=(int)slices.Where(s=>s.Part is IntroPart.Hero or IntroPart.Brand)
            .Select(s=>s.Bounds.Bottom).DefaultIfEmpty(0).Max();
        var plate=pieces.Count>0 && plateHeight>0 ? Without(plateHeight,pieces) : null;
        var color = ((SolidColorBrush)root.FindResource("FrameBrush")).Color;
        return new IntroScene(origin,dpi,Box(icon),Box(title,1),Box(caption),paper,
            color,empty,flattened,plate,slices.ToArray(),details.ToArray(),
            root.TryFindResource("ContentBackdropBrush") is ImageBrush)
        {
            Maximized = window.WindowState == WindowState.Maximized,
            ShowShadow = window.WindowState == WindowState.Normal && SystemParameters.DropShadow
        };
    }

    private static IEnumerable<FrameworkElement> Visible(DependencyObject parent)
    {
        if (parent is FrameworkElement e)
        {
            if (e.Visibility != Visibility.Visible) yield break;
            yield return e;
        }
        for (var i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var item in Visible(VisualTreeHelper.GetChild(parent,i)))
                yield return item;
    }
}

internal enum IntroPart { Normal, Brand, Navigation, Hero, Action, Stat, Chicken, Launch, Vanilla, Landscape }
internal readonly record struct IntroSlice(Rect Bounds, int At, int Span, double Dx, double Dy, IntroPart Part);
internal readonly record struct IntroDetail(Rect Bounds, IntroPart Part);
