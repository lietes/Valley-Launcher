using System.Windows.Media;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

/// <summary>One mod card in the Discover grid.</summary>
public sealed class ModCardViewModel : ObservableObject
{
    private ImageSource? _cover;

    public ModCardViewModel(NexusModSummary model)
    {
        Model = model;
    }

    public NexusModSummary Model { get; }

    public long ModId => Model.ModId;

    public string Name => Model.Name;

    public string Author => string.IsNullOrWhiteSpace(Model.Author) ? "未知作者" : Model.Author;

    public string Summary => string.IsNullOrWhiteSpace(Model.Summary)
        ? "（这个模组还没有简介）"
        : Model.Summary.Trim();

    public string VersionText => string.IsNullOrWhiteSpace(Model.Version) ? string.Empty : "v" + Model.Version;

    public string UpdatedText => Model.UpdatedAt is { } updated
        ? "更新于 " + updated.ToLocalTime().ToString("yyyy-MM-dd")
        : string.Empty;

    public string CategoryText => Model.Category ?? string.Empty;

    public string MetaText
    {
        get
        {
            var parts = new List<string>(3);
            if (Model.Downloads > 0)
            {
                parts.Add("下载 " + FormatCount(Model.Downloads));
            }

            if (Model.Endorsements > 0)
            {
                parts.Add("认证 " + FormatCount(Model.Endorsements));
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
            >= 100_000_000 => (value / 100_000_000d).ToString("0.##") + "亿",
            >= 10_000 => (value / 10_000d).ToString("0.##") + "万",
            >= 1_000 => value.ToString("N0"),
            _ => value.ToString()
        };
    }
}
