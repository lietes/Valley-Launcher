namespace ValleyLauncher.Core.Theming;

/// <summary>配色（色板）：四季 + 纯粹黑白。加新主题 = 新增一份 Palette.&lt;Name&gt;.&lt;Light|Dark&gt;.xaml 并在 ThemeRegistry 启用。</summary>
public enum PaletteKind
{
    Spring = 0,
    Summer = 1,
    Autumn = 2,
    Winter = 3,
    Mono = 4,
}

/// <summary>布局（度量 + 结构密度），与配色正交。Journal 为默认布局（山谷手册），Page 为纸页布局。</summary>
public enum LayoutKind
{
    Journal = 0,
    Page = 1,
}

/// <summary>深浅。System 表示跟随系统设置。</summary>
public enum AppearanceMode
{
    Light = 0,
    Dark = 1,
    System = 2,
}

/// <summary>主内容区背景：内置图片，或纯色。</summary>
public enum BackgroundMode
{
    Image = 0,
    Solid = 1,
}

/// <summary>独立于布局的启动动画。顺序对应外观页的四个选项。</summary>
public enum IntroStyle
{
    Paper = 0,
    Pixel = 1,
    Circle = 2,
    Off = 3,
}
