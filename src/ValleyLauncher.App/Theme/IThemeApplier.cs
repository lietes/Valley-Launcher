namespace ValleyLauncher.App.Theme;

/// <summary>
/// 「能刷新外观」这一件事。视图模型只依赖它，不直接依赖 WPF 的 Application。
/// </summary>
public interface IThemeApplier
{
    bool IsDark { get; }

    void Apply();
}
