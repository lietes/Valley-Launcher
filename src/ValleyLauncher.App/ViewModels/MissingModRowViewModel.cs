using System.IO;
using System.Text;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.App.ViewModels;

/// <summary>当前方案中在 Mods 目录里未找到的一条模组记录。</summary>
public sealed class MissingModRowViewModel : ObservableObject
{
    private bool _isBusy;
    private string? _statusText;
    private bool _statusIsError;

    public MissingModRowViewModel(string uniqueId, ModSourceRecord? source)
    {
        UniqueId = uniqueId;

        if (source is { ModId: > 0 })
        {
            NexusModId = source.ModId;
            LastFileId = source.FileId > 0 ? source.FileId : null;
            LastFileName = string.IsNullOrWhiteSpace(source.FileName) ? null : source.FileName.Trim();
            LastFileVersion = string.IsNullOrWhiteSpace(source.FileVersion) ? null : source.FileVersion.Trim();
        }

        DisplayName = DeriveDisplayName(uniqueId, source);
        SearchKeyword = DeriveSearchKeyword(uniqueId);
        SourceText = BuildSourceText(NexusModId, LastFileName, LastFileVersion);
    }

    public string UniqueId { get; }

    public string DisplayName { get; }

    public string SourceText { get; }

    public long? NexusModId { get; }

    public long? LastFileId { get; }

    public string? LastFileName { get; }

    public string? LastFileVersion { get; }

    public string SearchKeyword { get; }

    public bool HasNexusSource => NexusModId is > 0;

    public string PrimaryActionText => HasNexusSource ? "下载并安装" : "去发现页查找";

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
            {
                Raise(nameof(CanRunPrimaryAction));
            }
        }
    }

    public bool CanRunPrimaryAction => !_isBusy;

    public string? StatusText
    {
        get => _statusText;
        private set
        {
            if (Set(ref _statusText, value))
            {
                Raise(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(_statusText);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => Set(ref _statusIsError, value);
    }

    public void SetStatus(string? text, bool isError = false)
    {
        StatusIsError = isError;
        StatusText = text;
    }

    private static string DeriveDisplayName(string uniqueId, ModSourceRecord? source)
    {
        if (source is not null)
        {
            if (!string.IsNullOrWhiteSpace(source.TargetFolder))
            {
                var trimmed = Path.TrimEndingDirectorySeparator(source.TargetFolder.Trim());
                var folderName = Path.GetFileName(trimmed).TrimStart('.');
                if (!string.IsNullOrWhiteSpace(folderName)
                    && !string.Equals(folderName, "Mods", StringComparison.OrdinalIgnoreCase))
                {
                    return folderName;
                }
            }

            if (!string.IsNullOrWhiteSpace(source.FileName))
            {
                var fileBase = Path.GetFileNameWithoutExtension(source.FileName.Trim());
                if (!string.IsNullOrWhiteSpace(fileBase))
                {
                    return fileBase;
                }
            }
        }

        var dot = uniqueId.IndexOf('.');
        if (dot > 0 && uniqueId.Length - dot - 1 >= 3)
        {
            return uniqueId[(dot + 1)..];
        }

        return uniqueId;
    }

    internal static string DeriveSearchKeyword(string uniqueId)
    {
        if (string.IsNullOrWhiteSpace(uniqueId))
        {
            return string.Empty;
        }

        var text = uniqueId.Trim();
        var dot = text.IndexOf('.');
        if (dot > 0 && text.Length - dot - 1 >= 3)
        {
            text = text[(dot + 1)..];
        }

        var sb = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var curr = text[i];
            if (curr is '.' or '_' or '-')
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }
                continue;
            }

            if (i > 0 && sb.Length > 0 && sb[^1] != ' ')
            {
                var prev = text[i - 1];
                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                var split =
                    (char.IsLower(prev) && char.IsUpper(curr)) ||
                    (char.IsUpper(prev) && char.IsUpper(curr) && char.IsLower(next)) ||
                    (char.IsLetter(prev) && char.IsDigit(curr) && prev is not ('v' or 'V')) ||
                    (char.IsDigit(prev) && char.IsUpper(curr));
                if (split)
                {
                    sb.Append(' ');
                }
            }

            sb.Append(curr);
        }

        return sb.ToString().Trim();
    }

    private static string BuildSourceText(long? nexusModId, string? fileName, string? fileVersion)
    {
        if (nexusModId is not > 0)
        {
            return "未记录 Nexus 来源 · 可前往发现页搜索，或将 .zip 直接拖入窗口安装";
        }

        var parts = new List<string>(3) { $"Nexus #{nexusModId}" };
        if (!string.IsNullOrWhiteSpace(fileVersion) && !string.Equals(fileVersion, "未知", StringComparison.Ordinal))
        {
            var ver = fileVersion.StartsWith('v') || fileVersion.StartsWith('V') ? fileVersion : "v" + fileVersion;
            parts.Add($"上次安装 {ver}");
        }

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            parts.Add(fileName);
        }

        return string.Join(" · ", parts);
    }
}
