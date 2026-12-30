using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

/// <summary>「我的模组」页内模组信息浮层的只读视图模型。</summary>
public sealed class ModInfoModalViewModel : ObservableObject
{
    private bool _isCheckingUpdate;
    private bool _hasUpdate;
    private bool _isUpToDate;
    private string? _latestVersionLabel;
    public ModInfoModalViewModel(
        ScannedMod mod,
        ModSourceRecord? source,
        Action openFolder,
        Action<long>? openInDiscover,
        Action deleteMod,
        Action close)
    {
        Mod = mod ?? throw new ArgumentNullException(nameof(mod));
        ArgumentNullException.ThrowIfNull(openFolder);
        ArgumentNullException.ThrowIfNull(deleteMod);
        ArgumentNullException.ThrowIfNull(close);

        Name = mod.DisplayName;
        UniqueId = string.IsNullOrWhiteSpace(mod.UniqueId) ? "（无 UniqueID）" : mod.UniqueId;
        Version = mod.VersionText;
        Author = mod.Author;
        KindText = mod.IsContentPack ? "内容包" : "代码模组";
        IsDisabled = mod.IsDisabled;
        StateText = mod.IsDisabled ? "已禁用" : "已启用";

        var description = mod.Manifest?.Description?.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description;

        RelativePath = mod.RelativePath;
        FolderPath = mod.FolderPath;

        var minApi = mod.Manifest?.MinimumApiVersion?.Trim();
        MinimumApiVersion = string.IsNullOrWhiteSpace(minApi) ? null : minApi;

        var entryDll = mod.Manifest?.EntryDll?.Trim();
        EntryDll = string.IsNullOrWhiteSpace(entryDll) ? null : entryDll;

        ContentPackTarget = BuildContentPackTarget(mod.Manifest);

        var dependencies = mod.Manifest?.Dependencies ?? [];
        HasDependencies = dependencies.Count > 0;
        DependenciesText = BuildDependenciesText(dependencies);

        Issues = mod.Issues;
        HasErrorIssue = Issues.Any(i => i.Severity == ModIssueSeverity.Error);

        NexusModId = NexusUpdateKeyParser.TryParseNexusModId(mod.Manifest?.UpdateKeys)
            ?? (!NexusUpdateKeyParser.HasAnyNexusKey(mod.Manifest?.UpdateKeys) && source is { ModId: > 0 }
                ? source.ModId : null);
        SourceSummary = BuildSourceSummary(NexusModId, source);

        OpenFolderCommand = new RelayCommand(openFolder);
        OpenInDiscoverCommand = new RelayCommand(
            () =>
            {
                if (NexusModId is > 0 && openInDiscover is not null)
                {
                    openInDiscover(NexusModId.Value);
                }
            },
            () => NexusModId is > 0 && openInDiscover is not null);
        DeleteCommand = new RelayCommand(deleteMod);
        CloseCommand = new RelayCommand(close);
    }

    public ScannedMod Mod { get; }

    public string Name { get; }

    public string UniqueId { get; }

    public string Version { get; }

    public string Author { get; }

    public string KindText { get; }

    public string StateText { get; }

    public bool IsDisabled { get; }

    public string? Description { get; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public string RelativePath { get; }

    public string FolderPath { get; }

    public string? MinimumApiVersion { get; }

    public bool HasMinimumApiVersion => !string.IsNullOrWhiteSpace(MinimumApiVersion);

    public string? EntryDll { get; }

    public bool HasEntryDll => !string.IsNullOrWhiteSpace(EntryDll);

    public string? ContentPackTarget { get; }

    public bool HasContentPackTarget => !string.IsNullOrWhiteSpace(ContentPackTarget);

    public string DependenciesText { get; }

    public bool HasDependencies { get; }

    public IReadOnlyList<ModIssue> Issues { get; }

    public bool HasIssues => Issues.Count > 0;

    public bool HasErrorIssue { get; }

    public long? NexusModId { get; }

    public bool HasNexusModId => NexusModId is > 0;

    public string SourceSummary { get; }

    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        private set
        {
            if (Set(ref _isCheckingUpdate, value))
            {
                RaiseUpdateProperties();
            }
        }
    }

    public bool HasUpdate
    {
        get => _hasUpdate;
        private set
        {
            if (Set(ref _hasUpdate, value))
            {
                RaiseUpdateProperties();
            }
        }
    }

    public bool IsUpToDate
    {
        get => _isUpToDate;
        private set
        {
            if (Set(ref _isUpToDate, value))
            {
                RaiseUpdateProperties();
            }
        }
    }

    public string UpdateBadgeText => HasUpdate
        ? $"可更新至 {_latestVersionLabel}"
        : IsUpToDate
            ? "已是最新"
            : IsCheckingUpdate
                ? "检查更新中…"
                : string.Empty;

    public bool HasUpdateBadge => !string.IsNullOrWhiteSpace(UpdateBadgeText);

    public string PrimaryDiscoverButtonText => HasUpdate ? "前往更新" : "在发现页查看详情";

    internal void BeginUpdateCheck()
    {
        _hasUpdate = false;
        _isUpToDate = false;
        _latestVersionLabel = null;
        _isCheckingUpdate = true;
        RaiseUpdateProperties();
    }

    internal void ApplyRemoteVersion(string? remoteVersion)
    {
        _isCheckingUpdate = false;
        _hasUpdate = false;
        _isUpToDate = false;
        _latestVersionLabel = null;

        var local = TryParseVersion(Mod.Manifest?.Version);
        var remote = TryParseVersion(remoteVersion);
        if (local is not null && remote is not null)
        {
            var cmp = remote.CompareTo(local);
            if (cmp > 0)
            {
                _hasUpdate = true;
                _latestVersionLabel = ModDetailViewModel.VersionLabel(remoteVersion);
            }
            else
            {
                _isUpToDate = true;
            }
        }

        RaiseUpdateProperties();
    }

    internal void CancelUpdateCheck()
    {
        if (!_isCheckingUpdate) return;
        _isCheckingUpdate = false;
        RaiseUpdateProperties();
    }

    private void RaiseUpdateProperties()
    {
        Raise(nameof(IsCheckingUpdate));
        Raise(nameof(HasUpdate));
        Raise(nameof(IsUpToDate));
        Raise(nameof(UpdateBadgeText));
        Raise(nameof(HasUpdateBadge));
        Raise(nameof(PrimaryDiscoverButtonText));
    }

    private static SemanticVersion? TryParseVersion(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value[1..];
        return SemanticVersion.TryParse(value, out var ver) ? ver : null;
    }

    public RelayCommand OpenFolderCommand { get; }

    public RelayCommand OpenInDiscoverCommand { get; }

    public RelayCommand DeleteCommand { get; }

    public RelayCommand CloseCommand { get; }

    private static string? BuildContentPackTarget(ModManifest? manifest)
    {
        var targetId = manifest?.ContentPackForUniqueId?.Trim();
        if (string.IsNullOrWhiteSpace(targetId))
        {
            return null;
        }

        var minVersion = manifest?.ContentPackForMinimumVersion?.Trim();
        return string.IsNullOrWhiteSpace(minVersion)
            ? targetId
            : $"{targetId} (≥ {minVersion})";
    }

    private static string BuildDependenciesText(IReadOnlyList<ModDependency> dependencies)
    {
        if (dependencies.Count == 0)
        {
            return "无声明前置";
        }

        var lines = dependencies
            .OrderByDescending(d => d.IsRequired)
            .Select(d =>
            {
                var role = d.IsRequired ? "必装" : "可选";
                var minVer = d.MinimumVersion?.Trim();
                var suffix = string.IsNullOrWhiteSpace(minVer) ? string.Empty : $" (≥ {minVer})";
                return $"· [{role}] {d.UniqueId}{suffix}";
            });

        return string.Join(Environment.NewLine, lines);
    }

    private static string BuildSourceSummary(long? nexusModId, ModSourceRecord? source)
    {
        if (nexusModId is not > 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(3) { $"Nexus #{nexusModId.Value}" };
        if (source is { ModId: > 0 } && source.ModId == nexusModId.Value)
        {
            var fileVersion = source.FileVersion?.Trim();
            if (!string.IsNullOrWhiteSpace(fileVersion) &&
                !string.Equals(fileVersion, "未知", StringComparison.Ordinal))
            {
                var ver = fileVersion.StartsWith('v') || fileVersion.StartsWith('V')
                    ? fileVersion
                    : "v" + fileVersion;
                parts.Add($"上次安装 {ver}");
            }

            var fileName = source.FileName?.Trim();
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                parts.Add(fileName);
            }
        }

        return string.Join(" · ", parts);
    }
}
