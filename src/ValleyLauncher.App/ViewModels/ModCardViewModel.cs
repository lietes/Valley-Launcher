using System.Windows.Media;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

public enum CardInstallState
{
    NotInstalled = 0,
    Installed,
    UpdateAvailable,
    Disabled
}

/// <summary>One mod card in the Discover grid.</summary>
public sealed class ModCardViewModel : ObservableObject
{
    private ImageSource? _cover;
    private CardInstallState _installState = CardInstallState.NotInstalled;
    private string? _installedVersionLabel;

    public ModCardViewModel(NexusModSummary model)
    {
        Model = model;
    }

    public NexusModSummary Model { get; }

    public long ModId => Model.ModId;

    public string Name => Model.Name;

    public string Author => string.IsNullOrWhiteSpace(Model.Author) ? "未知作者" : Model.Author;

    public string Summary => string.IsNullOrWhiteSpace(Model.Summary)
        ? string.Empty
        : Model.Summary.Trim();

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    public string VersionText => string.IsNullOrWhiteSpace(Model.Version) ? string.Empty : ModDetailViewModel.VersionLabel(Model.Version);

    public bool HasVersion => !string.IsNullOrWhiteSpace(VersionText);

    public CardInstallState InstallState => _installState;

    public bool HasInstallBadge => _installState != CardInstallState.NotInstalled;

    public bool IsInstalledNormal => _installState == CardInstallState.Installed;

    public bool IsUpdateAvailable => _installState == CardInstallState.UpdateAvailable;

    public bool IsInstalledDisabled => _installState == CardInstallState.Disabled;

    public string InstallBadgeText => _installState switch
    {
        CardInstallState.UpdateAvailable => "可更新",
        CardInstallState.Installed => "已安装",
        CardInstallState.Disabled => "已安装 · 已禁用",
        _ => string.Empty
    };

    public string? InstallBadgeToolTip => _installState switch
    {
        CardInstallState.UpdateAvailable => !string.IsNullOrWhiteSpace(_installedVersionLabel) && HasVersion
            ? $"本地已安装 {_installedVersionLabel}，可更新至 {VersionText}"
            : "本地已安装，发现新版本",
        CardInstallState.Installed => !string.IsNullOrWhiteSpace(_installedVersionLabel)
            ? $"本地已安装 {_installedVersionLabel}"
            : "本地已安装",
        CardInstallState.Disabled => !string.IsNullOrWhiteSpace(_installedVersionLabel)
            ? $"本地已安装 {_installedVersionLabel}（当前已禁用）"
            : "本地已安装（当前已禁用）",
        _ => null
    };

    internal void SetInstallation(CardInstallState state, string? installedVersionLabel)
    {
        var changed = _installState != state
            || !string.Equals(_installedVersionLabel, installedVersionLabel, StringComparison.Ordinal);
        if (!changed)
        {
            return;
        }

        _installState = state;
        _installedVersionLabel = installedVersionLabel;
        Raise(nameof(InstallState));
        Raise(nameof(HasInstallBadge));
        Raise(nameof(IsInstalledNormal));
        Raise(nameof(IsUpdateAvailable));
        Raise(nameof(IsInstalledDisabled));
        Raise(nameof(InstallBadgeText));
        Raise(nameof(InstallBadgeToolTip));
    }

    public string UpdatedText => Model.UpdatedAt is { } updated
        ? "上次更新于 " + updated.ToLocalTime().ToString("yyyy-MM-dd")
        : string.Empty;

    public string RawCategory => string.IsNullOrWhiteSpace(Model.Category) ? string.Empty : Model.Category.Trim();

    public string CategoryText => NexusCategories.Translate(Model.Category);

    public bool HasCategory => !string.IsNullOrWhiteSpace(CategoryText);

    public string? CategoryToolTip =>
        !string.IsNullOrWhiteSpace(RawCategory)
        && !string.Equals(RawCategory, CategoryText, StringComparison.Ordinal)
            ? RawCategory
            : null;

    public string MetaText
    {
        get
        {
            var parts = new List<string>(2);
            if (Model.Downloads > 0)
            {
                parts.Add("下载量 " + FormatCount(Model.Downloads));
            }

            if (Model.Endorsements > 0)
            {
                parts.Add("推荐数 " + FormatCount(Model.Endorsements));
            }

            return string.Join(" · ", parts);
        }
    }

    public string WebUrl => Model.WebUrl;

    public string? ThumbnailUrl => Model.ThumbnailUrl ?? Model.PictureUrl;

    public ImageSource? Cover
    {
        get => _cover;
        private set
        {
            if (Set(ref _cover, value))
            {
                Raise(nameof(HasCover));
            }
        }
    }

    public bool HasCover => _cover is not null;

    public void SetCover(ImageSource? image) => Cover = image;

    internal static string FormatCount(long value)
    {
        return value switch
        {
            >= 100_000_000 => (value / 100_000_000d).ToString("0.#") + " 亿",
            >= 10_000 => (value / 10_000d).ToString("0.#") + " 万",
            >= 1_000 => value.ToString("N0"),
            _ => value.ToString()
        };
    }
}
