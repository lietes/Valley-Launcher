namespace ValleyLauncher.Core.Theming;

/// <summary>配色（色板）。加新主题 = 新增一个成员 + 一份 Palette.*.xaml + 注册一行。</summary>
public enum PaletteKind
{
    Pine = 0,
    Field = 1,
    Plain = 2,
    Sage = 3,
}

/// <summary>布局（度量 + 结构密度），与配色正交。</summary>
public enum LayoutKind
{
    Window = 0,
    Page = 1,
    Journal = 2,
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
