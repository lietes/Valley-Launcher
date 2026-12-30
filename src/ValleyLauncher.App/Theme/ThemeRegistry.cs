using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.Theme;

/// <summary>
/// 令牌登记处：把「配色 → 文件」「布局 → 文件」映射集中在一处。
/// 浅色按配色读取，深色独立使用黑白色板，保留用户上次选择的浅色配色。
/// </summary>
public static class ThemeRegistry
{
    private const string PackRoot = "pack://application:,,,/ValleyLauncher.App;component/Themes/";

    public static bool IsPaletteAvailable(PaletteKind palette) =>
        palette is PaletteKind.Autumn or PaletteKind.Mono;

    public static PaletteKind NormalizePalette(PaletteKind palette) =>
        IsPaletteAvailable(palette) ? palette : PaletteKind.Autumn;

    public static Uri PaletteUri(PaletteKind palette, bool dark) =>
        new(PackRoot + (dark ? "Palette.Mono.Dark.xaml" : $"Palette.{NormalizePalette(palette)}.Light.xaml"), UriKind.Absolute);

    public static Uri MetricsUri(LayoutKind layout) =>
        new($"{PackRoot}Metrics.{layout}.xaml", UriKind.Absolute);

    public static Uri BaseUri => new($"{PackRoot}Base.xaml", UriKind.Absolute);

    public static Uri JournalStylesUri => new($"{PackRoot}Base.Journal.xaml", UriKind.Absolute);

    /// <summary>色板文件名里的名字（与 PaletteKind 成员同名）。</summary>
    public static string FileName(PaletteKind palette) => palette.ToString();

    /// <summary>颜色令牌的完整键名集合。所有色板必须一一对应（测试会校验）。</summary>
    public static IReadOnlyList<string> ColorKeys { get; } = new[]
    {
        "FrameBrush", "FrameAltBrush",
        "OnFrameBrush", "OnFrameSecondaryBrush", "OnFrameTertiaryBrush", "OnFrameLineBrush",
        "SurfaceBrush", "SurfaceAltBrush", "SurfaceAlt2Brush",
        "LineBrush", "LineStrongBrush",
        "TextPrimaryBrush", "TextSecondaryBrush", "TextTertiaryBrush",
        "AccentBrush", "AccentHoverBrush", "OnAccentBrush", "AccentWeakBrush", "AccentLineBrush",
        "OkBrush", "OkWeakBrush", "WarnBrush", "WarnWeakBrush", "ErrBrush", "ErrWeakBrush",
        "HoverBrush", "SelectedBrush",
        "NavPillBrush", "NavPillHoverBrush",
        "LaunchBgBrush", "LaunchLineBrush", "LaunchFgBrush",
    };

    /// <summary>度量令牌的完整键名集合。所有布局必须一一对应。</summary>
    public static IReadOnlyList<string> MetricKeys { get; } = new[]
    {
        "SidebarWidth", "SidebarPadding",
        "ShellContentMargin", "ShellPanelRadius", "ShellPanelMaxWidth", "ShellShadow",
        "PagePadding", "PageMaxWidth",
        "RowHeight", "ControlHeight",
        "TitleFontSize", "BodyFontSize",
    };
}
