using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.Theme;

/// <summary>
/// 把「布局 × 配色 × 深浅」落到资源字典上。
/// 结构只写一次（Base.xaml），这里只负责换第 2、3 份字典，外加极少数跨维度修正。
/// </summary>
public sealed class ThemeManager : IThemeApplier
{
    private readonly Application _app;

    public ThemeManager(Application app, AppSettings settings)
    {
        _app = app;
        Settings = settings;
    }

    public AppSettings Settings { get; }

    /// <summary>实际生效的深浅（System 已解析成 true/false）。</summary>
    public bool IsDark { get; private set; }

    public event EventHandler? Applied;

    public void Apply()
    {
        IsDark = Settings.Theme switch
        {
            AppearanceMode.Dark => true,
            AppearanceMode.Light => false,
            _ => IsSystemDark(),
        };

        var dicts = _app.Resources.MergedDictionaries;
        dicts.Clear();

        dicts.Add(new ResourceDictionary { Source = ThemeRegistry.BaseUri });
        dicts.Add(new ResourceDictionary { Source = ThemeRegistry.PaletteUri(Settings.Palette, IsDark) });
        dicts.Add(new ResourceDictionary { Source = ThemeRegistry.MetricsUri(Settings.Layout) });

        if (Settings.Layout == LayoutKind.Journal)
        {
            dicts.Add(new ResourceDictionary { Source = ThemeRegistry.JournalStylesUri });
        }

        var overrides = BuildOverrides();
        if (overrides is not null)
        {
            dicts.Add(overrides);
        }

        ApplyBackdrop();

        Applied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 背景图是独立维度：只有选「官网背景」时才铺图，纸面叠一层半透明让图透出来；
    /// 选「纯色」时把两个键清掉，回到色板自己的纸面与外框。
    /// </summary>
    private void ApplyBackdrop()
    {
        var res = _app.Resources;

        if (Settings.Background != BackgroundMode.Image)
        {
            res.Remove("ContentBackdropBrush");
            // 纯色模式：纸面就是色板给的 SurfaceBrush
            res["PaperBackdropBrush"] = res["SurfaceBrush"] is Brush surface0 ? surface0 : Brushes.White;
            return;
        }

        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/ValleyLauncher.App;component/Assets/bg-stardew.png", UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();

        res["ContentBackdropBrush"] = new ImageBrush(image)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentY = AlignmentY.Center,
            Opacity = IsDark ? 0.5 : 1.0,
        };

        // 纸面透出 16% 的图，正文靠 SurfaceBrush 的深色文字保证可读。
        if (res["SurfaceBrush"] is SolidColorBrush surface)
        {
            var c = surface.Color;
            var paper = new SolidColorBrush(Color.FromArgb((byte)(IsDark ? 0xE6 : 0xD9), c.R, c.G, c.B));
            paper.Freeze();
            res["PaperBackdropBrush"] = paper;
        }
    }

    /// <summary>
    /// 跨维度修正：只有「窗格布局 + 田野配色」需要把外框调深一档，
    /// 否则浅黄外框和浅黄纸面糊在一起。其它组合一律不做特判。
    /// </summary>
    private ResourceDictionary? BuildOverrides()
    {
        if (Settings.Layout != LayoutKind.Window || Settings.Palette != PaletteKind.Field)
        {
            return null;
        }

        var fake = Parse(IsDark ? "#100E08" : "#F2E59A");
        var alt = Parse(IsDark ? "#17150D" : "#EADD8C");

        return new ResourceDictionary
        {
            { "FrameBrush", new SolidColorBrush(fake) },
            { "FrameAltBrush", new SolidColorBrush(alt) },
        };
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
