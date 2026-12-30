using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

public enum RequirementInstallState
{
    Unknown = 0,
    NotInstalled,
    Installed,
    InstalledDisabled,
    Outdated
}

public enum DetailInstallBadgeKind
{
    None = 0,
    Latest,
    UpdateAvailable,
    Installed,
    Disabled
}

/// <summary>One prerequisite row in the mod detail view (Nexus mod, external dependency, or DLC).</summary>
public sealed class NexusRequirementRowViewModel : ObservableObject
{
    private readonly SemanticVersion? _noteMinimumVersion;
    private readonly bool _noteIsBareVersion;
    private RequirementInstallState _installState = RequirementInstallState.Unknown;
    private string? _installedVersion;
    private SemanticVersion? _requiredVersion;
    private string? _requiredVersionLabel;
    private bool _isBareVersionNote;
    private bool _isOutdatedDisabled;
    private bool _isBusy;
    private string? _rowStatus;
    private bool _rowStatusIsError;
    private DownloadJob? _activeJob;

    public NexusRequirementRowViewModel(
        string name,
        long? modId,
        string? url,
        string? notes,
        bool isExternal,
        bool isDlc)
    {
        Name = string.IsNullOrWhiteSpace(name)
            ? (modId is > 0 ? $"模组 #{modId}" : "未命名前置")
            : name.Trim();
        ModId = modId is > 0 ? modId : null;
        Url = url?.Trim();
        Notes = BbCodeParser.CleanInlineDescription(notes);
        IsExternal = isExternal;
        IsDlc = isDlc;

        if (!isDlc && NexusRequirementVersionParser.TryExtractMinimumVersion(Notes, Name, out var minVer, out var isBare))
        {
            _noteMinimumVersion = minVer;
            _noteIsBareVersion = isBare;
        }
    }

    public string Name { get; }

    public long? ModId { get; }

    public string? Url { get; }

    public string Notes { get; }

    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    public bool ShowNotes => HasNotes && !(_isBareVersionNote && HasRequiredVersion);

    public SemanticVersion? RequiredVersion => _requiredVersion;

    public string RequiredVersionText => string.IsNullOrWhiteSpace(_requiredVersionLabel)
        ? string.Empty
        : $"需 ≥ {_requiredVersionLabel}";

    public bool HasRequiredVersion => !string.IsNullOrWhiteSpace(_requiredVersionLabel);

    public bool IsExternal { get; }

    public bool IsDlc { get; }

    public bool IsSmapi => !IsExternal && !IsDlc && ModId == 2400;

    public bool CanOpenInDiscover => !IsExternal && !IsDlc && ModId is > 0;

    public bool HasSafeExternalUrl => (IsExternal || ModId is null) && BbCodeParser.IsSafeUrl(Url, out _);

    public RequirementInstallState InstallState
    {
        get => _installState;
        private set
        {
            if (Set(ref _installState, value))
            {
                RaiseStateProperties();
            }
        }
    }

    public string? InstalledVersion
    {
        get => _installedVersion;
        private set
        {
            if (Set(ref _installedVersion, value))
            {
                Raise(nameof(BadgeText));
                Raise(nameof(BadgeToolTip));
            }
        }
    }

    public bool IsInstalled => _installState is RequirementInstallState.Installed
        or RequirementInstallState.InstalledDisabled
        or RequirementInstallState.Outdated;

    public bool IsInstalledEnabled => _installState == RequirementInstallState.Installed;

    public bool IsInstalledDisabled => _installState == RequirementInstallState.InstalledDisabled;

    public bool IsOutdated => _installState == RequirementInstallState.Outdated;

    public bool IsBusy
    {
        get => _isBusy;
        internal set
        {
            if (Set(ref _isBusy, value))
            {
                RaiseActionProperties();
            }
        }
    }

    public string? RowStatus
    {
        get => _rowStatus;
        private set
        {
            if (Set(ref _rowStatus, value))
            {
                Raise(nameof(HasRowStatus));
            }
        }
    }

    public bool HasRowStatus => !string.IsNullOrWhiteSpace(_rowStatus);

    public bool RowStatusIsError
    {
        get => _rowStatusIsError;
        private set => Set(ref _rowStatusIsError, value);
    }

    public DownloadJob? ActiveJob
    {
        get => _activeJob;
        private set
        {
            if (!Equals(_activeJob, value))
            {
                _activeJob = value;
                RaiseActionProperties();
            }
        }
    }

    public string BadgeText
    {
        get
        {
            if (IsDlc) return "DLC";
            if (IsExternal) return "站外前置";
            return _installState switch
            {
                RequirementInstallState.Installed => string.IsNullOrWhiteSpace(_installedVersion)
                    ? "✓ 已安装"
                    : $"✓ 已安装 {_installedVersion}",
                RequirementInstallState.InstalledDisabled => "已安装（已禁用）",
                RequirementInstallState.Outdated => _isOutdatedDisabled
                    ? (string.IsNullOrWhiteSpace(_installedVersion) ? "版本过低（已禁用）" : $"版本过低（已禁用）{_installedVersion}")
                    : (string.IsNullOrWhiteSpace(_installedVersion) ? "版本过低" : $"版本过低 {_installedVersion}"),
                RequirementInstallState.NotInstalled => "未安装",
                _ => string.Empty
            };
        }
    }

    public string? BadgeToolTip => IsOutdated && HasRequiredVersion
        ? $"当前已安装 {_installedVersion ?? "旧版本"}，低于所需版本 {_requiredVersionLabel}"
        : null;

    public bool HasBadge => !string.IsNullOrWhiteSpace(BadgeText);

    public bool ShowActionButton
    {
        get
        {
            if (IsDlc) return false;
            if (IsExternal) return HasSafeExternalUrl;
            if (!CanOpenInDiscover) return HasSafeExternalUrl;
            if (IsOutdated) return true;
            if (IsInstalled) return false;
            return true;
        }
    }

    public bool IsPrimaryAction => CanOpenInDiscover && !IsSmapi && (!IsInstalled || IsOutdated) && !_isBusy
        && (_activeJob is null or { State: DownloadState.Downloaded or DownloadState.Failed or DownloadState.Cancelled or DownloadState.Expired or DownloadState.Done });

    public bool ShowPrimaryActionButton => ShowActionButton && IsPrimaryAction;

    public bool ShowSecondaryActionButton => ShowActionButton && !IsPrimaryAction;

    public string ActionButtonText
    {
        get
        {
            if (IsExternal || !CanOpenInDiscover) return "打开网页";
            if (IsInstalledDisabled) return "查看详情";
            if (IsSmapi) return IsOutdated ? "查看更新" : "查看安装";
            if (_isBusy) return "准备中…";
            return _activeJob?.State switch
            {
                DownloadState.Waiting or DownloadState.Resolving => "等待中…",
                DownloadState.Downloading => _activeJob.ExpectedBytes > 0 ? $"下载 {_activeJob.ProgressPercent}%" : "下载中…",
                DownloadState.Installing => IsOutdated ? "更新中…" : "安装中…",
                DownloadState.Downloaded => IsOutdated ? "安装更新" : "立即安装",
                _ => IsOutdated ? "更新" : "安装"
            };
        }
    }

    public bool ActionButtonEnabled
    {
        get
        {
            if (!ShowActionButton) return false;
            if (IsExternal || !CanOpenInDiscover || IsInstalledDisabled || IsSmapi) return true;
            if (_isBusy) return false;
            return _activeJob is null || !_activeJob.IsActive;
        }
    }

    internal void SetInstallState(
        RequirementInstallState state,
        string? version,
        SemanticVersion? manifestMinVersion = null,
        bool allowNoteVersionFallback = false)
    {
        var effectiveMin = manifestMinVersion ?? (allowNoteVersionFallback ? _noteMinimumVersion : null);
        _requiredVersion = effectiveMin;
        _requiredVersionLabel = effectiveMin is not null
            ? ModDetailViewModel.VersionLabel(effectiveMin.ToString())
            : null;
        _isBareVersionNote = allowNoteVersionFallback
            && _noteIsBareVersion
            && effectiveMin is not null
            && (_noteMinimumVersion is null || effectiveMin.Equals(_noteMinimumVersion));

        var effectiveState = state;
        var outdatedDisabled = false;
        if (effectiveMin is not null
            && state is RequirementInstallState.Installed or RequirementInstallState.InstalledDisabled
            && ModDetailViewModel.TryParseVersion(version) is { } installedVer
            && installedVer < effectiveMin)
        {
            effectiveState = RequirementInstallState.Outdated;
            outdatedDisabled = state == RequirementInstallState.InstalledDisabled;
        }

        var prevState = _installState;
        _installState = effectiveState;
        _installedVersion = version;
        _isOutdatedDisabled = outdatedDisabled;
        if (effectiveState == RequirementInstallState.Installed && prevState != RequirementInstallState.Installed && !_rowStatusIsError)
        {
            _rowStatus = null;
            Raise(nameof(RowStatus));
            Raise(nameof(HasRowStatus));
        }
        RaiseStateProperties();
    }

    internal void SetActiveJob(DownloadJob? job)
    {
        ActiveJob = job;
    }

    internal void SetStatus(string? message, bool isError)
    {
        RowStatusIsError = isError;
        RowStatus = message;
    }

    private void RaiseStateProperties()
    {
        Raise(nameof(InstallState));
        Raise(nameof(InstalledVersion));
        Raise(nameof(RequiredVersion));
        Raise(nameof(RequiredVersionText));
        Raise(nameof(HasRequiredVersion));
        Raise(nameof(ShowNotes));
        Raise(nameof(IsInstalled));
        Raise(nameof(IsInstalledEnabled));
        Raise(nameof(IsInstalledDisabled));
        Raise(nameof(IsOutdated));
        Raise(nameof(BadgeText));
        Raise(nameof(BadgeToolTip));
        Raise(nameof(HasBadge));
        RaiseActionProperties();
    }

    private void RaiseActionProperties()
    {
        Raise(nameof(ShowActionButton));
        Raise(nameof(IsPrimaryAction));
        Raise(nameof(ShowPrimaryActionButton));
        Raise(nameof(ShowSecondaryActionButton));
        Raise(nameof(ActionButtonText));
        Raise(nameof(ActionButtonEnabled));
    }
}

/// <summary>One selectable file in the detail page.</summary>
public sealed class NexusFileRowViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isInstalledVersion;

    public NexusFileRowViewModel(NexusModFile file, ModDetailViewModel owner)
    {
        File = file;
        Owner = owner;
        Description = BbCodeParser.CleanInlineDescription(file.Description);
    }

    public NexusModFile File { get; }

    public ModDetailViewModel Owner { get; }

    public string Name => File.Name;

    public string VersionText => string.IsNullOrWhiteSpace(File.Version) ? string.Empty : ModDetailViewModel.VersionLabel(File.Version);

    public string CategoryText => File.Category.ToDisplayName();

    public string SizeText => File.SizeIsEstimate && File.SizeBytes > 0 ? "约 " + File.SizeText : File.SizeText;

    public string DateText => File.UploadedAt is { } date
        ? date.ToLocalTime().ToString("yyyy-MM-dd")
        : string.Empty;

    public string Description { get; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public bool IsPrimary => File.Primary;

    public string BadgeText => File.Primary ? "主文件" : CategoryText;

    public bool IsSelectable => File.Category.IsSelectable();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !IsSelectable)
            {
                return;
            }

            if (Set(ref _isSelected, value) && value)
            {
                Owner.SelectFile(this);
            }
        }
    }

    public void Select()
    {
        if (IsSelectable)
        {
            IsSelected = true;
        }
    }

    public bool IsInstalledVersion
    {
        get => _isInstalledVersion;
        internal set => Set(ref _isInstalledVersion, value);
    }

    internal void SetSelectedSilent(bool value)
    {
        _isSelected = value;
        Raise(nameof(IsSelected));
    }
}

/// <summary>The mod detail view: metadata, safe description, grouped files and capability-aware download.</summary>
public sealed class ModDetailViewModel : ObservableObject
{
    private readonly INexusConnection _connection;
    private readonly IDownloadQueue _queue;
    private readonly Action<string> _openUrl;
    private readonly Action _goSettings;
    private readonly Action _goTasks;
    private readonly Action _goBack;
    private readonly Func<Guid, Task<string?>> _installDownload;
    private readonly Func<long, Task>? _openRequirementMod;
    private readonly Func<long, Task<NexusModDetail>>? _loadModDetail;
    private readonly long? _ticketFileId;
    private readonly string? _recoveryId;
    private readonly string? _nxmKey;
    private readonly long? _nxmExpires;
    private readonly Func<bool>? _isAutoInstallEnabled;
    private readonly Func<bool>? _isRequirementNotesParsingEnabled;
    private readonly Action? _onDownloadEnqueued;
    private DownloadJob? _job;
    private Guid? _completedJobId;
    private bool _isEnqueueing;
    private bool _isDescriptionExpanded;
    private bool _isDescriptionContentMounted;
    private IReadOnlyList<ScannedMod>? _installedMods;
    private string? _installedSmapiVersion;
    private SemanticVersion? _installedVersion;
    private int? _selectedVersionComparison;
    private DetailInstallBadgeKind _installBadgeKind = DetailInstallBadgeKind.None;
    private string _installStatusBadgeText = string.Empty;

    private NexusFileRowViewModel? _selectedRow;
    private ImageSource? _cover;
    private string _actionText = "请选择文件";
    private string _actionHint = string.Empty;
    private bool _actionEnabled;
    private string? _requestMessage;
    private bool _requestFailed;
    private bool _isRevealed;

    public ModDetailViewModel(
        NexusModDetail model,
        INexusConnection connection,
        IDownloadQueue queue,
        Action<string> openUrl,
        Action goSettings,
        Action goTasks,
        Action goBack,
        Func<Guid, Task<string?>> installDownload,
        NxmLink? ticket = null,
        Func<bool>? isAutoInstallEnabled = null,
        IReadOnlyList<BbcBlock>? descriptionBlocks = null,
        IImageCache? imageCache = null,
        Action? onDownloadEnqueued = null,
        MissingModRowViewModel? recovery = null,
        Func<long, Task>? openRequirementMod = null,
        Func<long, Task<NexusModDetail>>? loadModDetail = null,
        Func<bool>? isRequirementNotesParsingEnabled = null)
    {
        Model = model;
        ImageCache = imageCache;
        _connection = connection;
        _queue = queue;
        _openUrl = openUrl;
        _goSettings = goSettings;
        _goTasks = goTasks;
        _goBack = goBack;
        _installDownload = installDownload;
        _isAutoInstallEnabled = isAutoInstallEnabled;
        _isRequirementNotesParsingEnabled = isRequirementNotesParsingEnabled;
        _onDownloadEnqueued = onDownloadEnqueued;
        _recoveryId = recovery?.UniqueId;
        _openRequirementMod = openRequirementMod;
        _loadModDetail = loadModDetail;

        if (ticket is not null && ticket.FileId > 0)
        {
            _ticketFileId = ticket.FileId;
            _nxmKey = ticket.Key;
            _nxmExpires = ticket.Expires;
        }

        var rows = model.Files.Select(file => new NexusFileRowViewModel(file, this)).ToList();
        _allRows = rows;

        foreach (var row in rows)
        {
            if (row.File.Category is NexusFileCategory.Main or NexusFileCategory.Update)
            {
                MainFiles.Add(row);
            }
            else if (row.File.Category is NexusFileCategory.Optional
                     or NexusFileCategory.Miscellaneous
                     or NexusFileCategory.Unknown)
            {
                OptionalFiles.Add(row);
            }
            else
            {
                OldFiles.Add(row);
            }
        }

        RequirementsKnown = model.Requirements.Known;
        BuildRequirementRows(model.Requirements);

        // 文件列表只铺前几个：SMAPI 这类模组有几百个历史版本，
        // 一次性全部生成会卡住 UI 线程，页面像“顿一下直接蹦出来”。
        MainFilesPreview = MainFiles.Take(FilePreviewLimit).ToList();
        OptionalFilesPreview = OptionalFiles.Take(FilePreviewLimit).ToList();
        OldFilesPreview = OldFiles.Take(FilePreviewLimit).ToList();
        DisplayTags = BuildDisplayTags(model.Tags, model.Category);
        TagsText = string.Join(" · ", DisplayTags);
        DescriptionBlocks = descriptionBlocks ?? BbCodeParser.Parse(model.Description);

        PrimaryActionCommand = new RelayCommand(() => _ = PrimaryActionAsync());
        OpenWebCommand = new RelayCommand(() => _openUrl(Model.WebUrl));
        OpenFilesCommand = new RelayCommand(() => _openUrl(Model.WebUrl.TrimEnd('/') + "?tab=files"));
        GoTasksCommand = new RelayCommand(_goTasks);
        BackCommand = new RelayCommand(_goBack);
        SelectFileCommand = new RelayCommand<NexusFileRowViewModel>(row => row?.Select());
        ExpandDescriptionCommand = new RelayCommand(() => IsDescriptionExpanded = true, () => HasDescription);
        CloseDescriptionCommand = new RelayCommand(CloseDescription);
        InstallRequirementCommand = new RelayCommand<NexusRequirementRowViewModel>(
            row => { if (row is not null) _ = InstallRequirementAsync(row); },
            row => row is { ActionButtonEnabled: true });
        OpenRequirementDetailCommand = new RelayCommand<NexusRequirementRowViewModel>(
            row => { if (row is { CanOpenInDiscover: true, ModId: long id }) _ = OpenRequirementModAsync(id); },
            row => row is { CanOpenInDiscover: true });

        NexusFileRowViewModel? preferred = null;
        if (_ticketFileId is > 0)
        {
            var ticketRow = rows.FirstOrDefault(row => row.File.FileId == _ticketFileId);
            if (ticketRow is { IsSelectable: true })
            {
                preferred = ticketRow;
            }
            else if (ticketRow is not null)
            {
                _requestMessage = "该 nxm 链接指向历史版本，不支持自动下载，请重新选择可用文件。";
                _requestFailed = true;
            }
            else
            {
                _requestMessage = $"找不到 nxm 链接对应的文件（#{_ticketFileId}），请核对文件列表。";
                _requestFailed = true;
            }
        }
        else if (recovery is not null)
        {
            // 变体需要用户主动选择，不继承普通详情页预选的主包。
            _requestMessage = $"正在找回 {recovery.UniqueId}。原记录为 {recovery.SourceText}，请选择对应版本。";
        }
        else
        {
            // 历史版本支持手动点击下载，但进详情页默认绝不自动预选历史版本。
            preferred = rows.FirstOrDefault(row => row.File.Primary && row.IsSelectable && row.File.Category != NexusFileCategory.OldVersion)
                        ?? rows.FirstOrDefault(row => row.IsSelectable && row.File.Category != NexusFileCategory.OldVersion);
        }
        if (preferred is not null)
        {
            preferred.IsSelected = true;
        }
        else
        {
            UpdateAction();
        }
    }

    private readonly List<NexusFileRowViewModel> _allRows;

    public NexusModDetail Model { get; }

    public IImageCache? ImageCache { get; }

    public string Name => Model.Name;

    public string Author => string.IsNullOrWhiteSpace(Model.Author) ? "未知作者" : Model.Author;

    public string Summary => Model.Summary?.Trim() ?? string.Empty;

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    public string VersionText => VersionLabel(Model.Version);

    public string UpdatedText => Model.UpdatedAt is { } updated
        ? "上次更新于 " + updated.ToLocalTime().ToString("yyyy-MM-dd")
        : "更新时间未知";

    public string StatsText => $"下载量 {ModCardViewModel.FormatCount(Model.Downloads)}    推荐数 {ModCardViewModel.FormatCount(Model.Endorsements)}";

    public string RawCategory => string.IsNullOrWhiteSpace(Model.Category) ? string.Empty : Model.Category.Trim();

    public string CategoryText => NexusCategories.Translate(Model.Category);

    public bool HasCategory => !string.IsNullOrWhiteSpace(CategoryText);

    public string? CategoryToolTip =>
        !string.IsNullOrWhiteSpace(RawCategory)
        && !string.Equals(RawCategory, CategoryText, StringComparison.Ordinal)
            ? RawCategory
            : null;

    public IReadOnlyList<string> DisplayTags { get; }

    public string TagsText { get; }

    public bool HasTags => DisplayTags.Count > 0;

    public bool HasCategoryOrTags => HasCategory || HasTags;

    public string WebUrl => Model.WebUrl;

    public string ModNumber => Model.ModId.ToString(CultureInfo.InvariantCulture);

    public IReadOnlyList<BbcBlock> DescriptionBlocks { get; }

    public bool HasDescription => DescriptionBlocks.Count > 0;

    public bool IsDescriptionExpanded
    {
        get => _isDescriptionExpanded;
        set
        {
            if (Set(ref _isDescriptionExpanded, value))
            {
                if (value && !_isDescriptionContentMounted)
                {
                    _isDescriptionContentMounted = true;
                    Raise(nameof(ExpandedDescriptionBlocks));
                }
            }
        }
    }

    public IReadOnlyList<BbcBlock>? ExpandedDescriptionBlocks => _isDescriptionContentMounted ? DescriptionBlocks : null;

    public void CloseDescription() => IsDescriptionExpanded = false;

    internal void ReleaseExpandedDescriptionContent()
    {
        if (_isDescriptionExpanded || !_isDescriptionContentMounted)
        {
            return;
        }

        _isDescriptionContentMounted = false;
        Raise(nameof(ExpandedDescriptionBlocks));
    }

    public ObservableCollection<NexusRequirementRowViewModel> RequirementRows { get; } = new();

    public bool HasRequirementRows => RequirementRows.Count > 0;

    public bool AllRequirementsInstalled =>
        RequirementRows.Count > 0 &&
        RequirementRows.All(r => r.CanOpenInDiscover && r.IsInstalledEnabled);

    public bool HasOutdatedRequirements =>
        RequirementRows.Any(r => r.CanOpenInDiscover && r.IsOutdated);

    public string RequirementsSummaryBadge
    {
        get
        {
            if (RequirementRows.Count == 0)
            {
                return string.Empty;
            }

            if (AllRequirementsInstalled)
            {
                return "前置均已安装";
            }

            // 站外前置和 DLC 无法由本地扫描确认。
            var outdated = RequirementRows.Count(r => r.CanOpenInDiscover && r.IsOutdated);
            var missing = RequirementRows.Count(r => r.CanOpenInDiscover && r.InstallState == RequirementInstallState.NotInstalled);
            var disabled = RequirementRows.Count(r => r.CanOpenInDiscover && r.IsInstalledDisabled);
            var unknown = RequirementRows.Count(r => !r.CanOpenInDiscover || r.InstallState == RequirementInstallState.Unknown);
            var parts = new List<string>(4);
            if (outdated > 0) parts.Add($"{outdated} 项版本过低");
            if (missing > 0) parts.Add($"{missing} 项未安装");
            if (disabled > 0) parts.Add($"{disabled} 项已禁用");
            if (unknown > 0) parts.Add($"{unknown} 项待确认");
            return string.Join(" · ", parts);
        }
    }

    public bool HasRequirementsSummaryBadge => !string.IsNullOrWhiteSpace(RequirementsSummaryBadge);

    public ObservableCollection<NexusFileRowViewModel> MainFiles { get; } = new();

    public ObservableCollection<NexusFileRowViewModel> OptionalFiles { get; } = new();

    public ObservableCollection<NexusFileRowViewModel> OldFiles { get; } = new();

    private const int FilePreviewLimit = 6;

    public IReadOnlyList<NexusFileRowViewModel> MainFilesPreview { get; }

    public IReadOnlyList<NexusFileRowViewModel> OptionalFilesPreview { get; }

    public IReadOnlyList<NexusFileRowViewModel> OldFilesPreview { get; }

    public bool HasMoreMainFiles => MainFiles.Count > FilePreviewLimit;

    public bool HasMoreOptionalFiles => OptionalFiles.Count > FilePreviewLimit;

    public bool HasMoreOldFiles => OldFiles.Count > FilePreviewLimit;

    public string MainFilesMoreText => HasMoreMainFiles
        ? $"还有 {MainFiles.Count - FilePreviewLimit} 个文件，"
        : string.Empty;

    public string OptionalFilesMoreText => HasMoreOptionalFiles
        ? $"还有 {OptionalFiles.Count - FilePreviewLimit} 个文件，"
        : string.Empty;

    public string OldFilesMoreText => HasMoreOldFiles
        ? $"还有 {OldFiles.Count - FilePreviewLimit} 个历史版本，"
        : string.Empty;

    public bool HasMainFiles => MainFiles.Count > 0;

    public bool HasOptionalFiles => OptionalFiles.Count > 0;

    public bool HasOldFiles => OldFiles.Count > 0;

    public string FilesEmptyText => Model.Files.Count == 0
        ? "Nexus 没有返回文件列表。可以打开网页查看。"
        : string.Empty;

    public string? ThumbnailUrl => Model.PictureUrl ?? Model.ThumbnailUrl;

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

    public bool RequirementsKnown { get; }

    public string RequirementsText => HasRequirementRows ? string.Empty
        : RequirementsKnown ? "Nexus 未列出前置需求" : "无法获取前置需求";

    public NexusFileRowViewModel? SelectedRow => _selectedRow;

    public NexusModFile? SelectedFile => _selectedRow?.File;

    public bool HasSelectedFile => SelectedFile is not null;

    public string SelectedFileText => SelectedFile is not { } file ? string.Empty
        : string.IsNullOrWhiteSpace(file.Name) ? $"文件 #{file.FileId}" : file.Name;

    public string SelectedVersionText => SelectedFile is { } file ? VersionLabel(file.Version) : string.Empty;

    public string SelectedSizeText => SelectedRow?.SizeText ?? string.Empty;

    public bool HasLocalInstallation =>
        !string.IsNullOrWhiteSpace(_installedSmapiVersion) || _installedMods is { Count: > 0 };

    public DetailInstallBadgeKind InstallBadgeKind => _installBadgeKind;

    public string InstallStatusBadgeText => _installStatusBadgeText;

    // 标题旁只显示状态，版本号和完整说明分别留在元数据行与悬停提示里。
    public string InstallStatusText { get; private set; } = string.Empty;

    public bool HasInstallStatusBadge =>
        _installBadgeKind != DetailInstallBadgeKind.None && !string.IsNullOrWhiteSpace(_installStatusBadgeText);

    public bool IsInstallBadgeLatestOrInstalled =>
        _installBadgeKind is DetailInstallBadgeKind.Latest or DetailInstallBadgeKind.Installed;

    public bool IsInstallBadgeUpdate => _installBadgeKind == DetailInstallBadgeKind.UpdateAvailable;

    public bool IsInstallBadgeDisabled => _installBadgeKind == DetailInstallBadgeKind.Disabled;

    public string LocalInstallationText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_installedSmapiVersion))
            {
                return VersionLabel(_installedSmapiVersion);
            }

            if (_installedMods is null)
            {
                return "待扫描";
            }

            if (_installedMods.Count == 0)
            {
                return "未识别";
            }

            var disabled = _installedMods.Count(mod => mod.IsDisabled);
            var versions = _installedMods.Select(mod => VersionLabel(mod.Manifest?.Version)).Distinct();
            var components = _installedMods.Count == 1 ? string.Empty : $" · {_installedMods.Count} 个组件";
            var disabledText = disabled == 0 ? string.Empty
                : disabled == _installedMods.Count ? " · 已禁用" : $" · {disabled} 个已禁用";
            return $"{string.Join(" / ", versions)}{components}{disabledText}";
        }
    }

    // 同一 Nexus 页面可能有多份主包或独立补丁。信息不足时只列版本，不推荐覆盖。
    private bool HasHealthyLocalInstall =>
        !string.IsNullOrWhiteSpace(_installedSmapiVersion)
        || (_installedMods is { Count: > 0 } && _installedMods.All(mod => !mod.HasIssue));

    private bool CanCompareSelectedFile => SelectedFile is { Category: NexusFileCategory.Main, IsZip: true } file
        && file.ModId == Model.ModId && Model.ModId > 0 && _recoveryId is null
        && Model.Files.Count(f => f.Category == NexusFileCategory.Main) == 1
        && HasHealthyLocalInstall;

    public bool IsSelectedOldVersion => SelectedFile?.Category == NexusFileCategory.OldVersion;

    public bool HasNewerSelectedVersion => _selectedVersionComparison is > 0 && CanCompareSelectedFile;

    public bool IsSameInstalledVersion =>
        _selectedVersionComparison == 0
        && (CanCompareSelectedFile || (IsSelectedOldVersion && HasHealthyLocalInstall));

    public bool IsOlderSelectedVersion =>
        _selectedVersionComparison is < 0
        && (CanCompareSelectedFile || (IsSelectedOldVersion && HasHealthyLocalInstall));

    public bool UseSecondaryActionStyle =>
        ActionEnabled
        && (_job is { CanCancel: true }
            || (_job is null && (IsSameInstalledVersion || IsOlderSelectedVersion || IsSelectedOldVersion)));

    public string VersionComparisonText
    {
        get
        {
            if (CanCompareSelectedFile)
            {
                return _selectedVersionComparison switch
                {
                    > 0 => "可更新",
                    0 => "版本相同",
                    < 0 => "低于本地版本",
                    _ => string.Empty
                };
            }

            if (IsSelectedOldVersion && HasHealthyLocalInstall)
            {
                return _selectedVersionComparison switch
                {
                    0 => "版本相同",
                    < 0 => "低于本地版本",
                    _ => string.Empty
                };
            }

            return string.Empty;
        }
    }

    public string ActionText
    {
        get => _actionText;
        private set => Set(ref _actionText, value);
    }

    public string ActionHint
    {
        get => _actionHint;
        private set
        {
            if (Set(ref _actionHint, value))
            {
                Raise(nameof(HasActionHint));
            }
        }
    }

    public bool HasActionHint => !string.IsNullOrWhiteSpace(_actionHint);

    public bool ActionEnabled
    {
        get => _actionEnabled;
        private set => Set(ref _actionEnabled, value);
    }

    private string _lastStatusText = string.Empty;

    public string? StatusText => _requestMessage ?? (_job?.State switch
    {
        DownloadState.Waiting => "等待下载…",
        DownloadState.Resolving => "正在获取下载地址…",
        DownloadState.Downloading => IsProgressIndeterminate ? "下载中…" : $"下载中 · {JobProgress}%",
        DownloadState.Downloaded => _job.Error ?? "下载完成，可以安装",
        DownloadState.Installing => "安装中…",
        DownloadState.Done when StatusIsSuccess => HasLocalInstallation ? "✓ 已安装" : "✓ 安装完成",
        DownloadState.Failed => string.IsNullOrWhiteSpace(_job.Error) ? "任务失败" : $"任务失败 · {_job.Error}",
        DownloadState.Cancelled => "已取消下载",
        DownloadState.Expired => "授权链接已过期",
        _ => null
    });

    public string DisplayStatusText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(StatusText))
            {
                _lastStatusText = StatusText;
            }
            return _lastStatusText;
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public bool StatusIsError => _requestMessage is not null
        ? _requestFailed
        : _job?.State is DownloadState.Failed or DownloadState.Expired;

    public bool StatusIsSuccess => _requestMessage is null && _job is { State: DownloadState.Done } job
        && job.Id == _completedJobId;

    public bool ShowProgress => _job?.State == DownloadState.Downloading;

    public bool IsProgressIndeterminate => _job is { ExpectedBytes: <= 0 };

    public int JobProgress => _job?.ProgressPercent ?? 0;

    /// <summary>加载壳退场后由页面置为 true：详情各区块按先后顺序淡入。</summary>
    public bool IsRevealed
    {
        get => _isRevealed;
        set => Set(ref _isRevealed, value);
    }

    public bool IsConnected => _connection.State == NexusConnectionState.Connected;

    public bool IsPremium => _connection.User?.IsPremium == true;

    public RelayCommand PrimaryActionCommand { get; }

    public RelayCommand OpenWebCommand { get; }

    public RelayCommand OpenFilesCommand { get; }

    public RelayCommand GoTasksCommand { get; }

    public RelayCommand BackCommand { get; }

    public RelayCommand<NexusFileRowViewModel> SelectFileCommand { get; }

    public RelayCommand ExpandDescriptionCommand { get; }

    public RelayCommand CloseDescriptionCommand { get; }

    public RelayCommand<NexusRequirementRowViewModel> InstallRequirementCommand { get; }

    public RelayCommand<NexusRequirementRowViewModel> OpenRequirementDetailCommand { get; }

    public bool HasRequirementMod(long modId) =>
        modId > 0 && RequirementRows.Any(r => r.ModId == modId && r.CanOpenInDiscover);

    public async Task LoadCoverAsync(IImageCache images, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ThumbnailUrl))
        {
            return;
        }

        try
        {
            var bytes = await images.GetAsync(ThumbnailUrl, cancellationToken);
            var cover = await ImageHelper.DecodeAsync(bytes, 640, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Cover = cover;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Missing images fall back to the placeholder.
        }
    }

    internal void SelectFile(NexusFileRowViewModel row)
    {
        if (!row.IsSelectable || ReferenceEquals(_selectedRow, row))
        {
            return;
        }

        _selectedRow = row;
        _completedJobId = null;
        _requestMessage = null;
        _requestFailed = false;
        foreach (var candidate in _allRows)
        {
            if (!ReferenceEquals(candidate, row))
            {
                candidate.SetSelectedSilent(false);
            }
        }

        Raise(nameof(SelectedRow));
        Raise(nameof(SelectedFile));
        Raise(nameof(SelectedFileText));
        Raise(nameof(HasSelectedFile));
        Raise(nameof(SelectedVersionText));
        Raise(nameof(SelectedSizeText));
        RefreshVersionComparison();
        RefreshDownloadState();
    }

    internal void RefreshInstallation(ModScanResult? scan, IModSourceReader sources)
    {
        IReadOnlyList<ModSourceRecord> records = scan is null ? [] : sources.Load();
        _installedMods = null;
        _installedSmapiVersion = null;
        _installedVersion = null;
        HashSet<long>? installedFileIds = null;
        if (scan is not null)
        {
            if (Model.ModId == 2400 && !string.IsNullOrWhiteSpace(scan.SmapiVersion))
            {
                // SMAPI 安装在游戏根目录而非 Mods 内，通过扫描结果里的 SmapiVersion 识别当前已装版本。
                _installedSmapiVersion = scan.SmapiVersion.Trim();
                _installedMods = [];
                _installedVersion = ParseVersion(_installedSmapiVersion);
            }
            else
            {
                var sourceRecords = records
                    .Where(source => source is not null && source.ModId == Model.ModId
                        && string.Equals(source.GameDomain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var sourceIds = sourceRecords
                    .Select(source => source.UniqueId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                _installedMods = scan.Mods.Where(mod => mod.Manifest is { } manifest
                    && (NexusUpdateKeyParser.MatchesNexusModId(manifest.UpdateKeys, Model.ModId)
                        || (sourceIds.Contains(manifest.UniqueId)
                            && !NexusUpdateKeyParser.HasAnyNexusKey(manifest.UpdateKeys))))
                    .ToArray();

                if (_installedMods.Count > 0)
                {
                    var installedUniqueIds = _installedMods
                        .Select(m => m.UniqueId)
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    installedFileIds = sourceRecords
                        .Where(r => r.FileId > 0 && installedUniqueIds.Contains(r.UniqueId))
                        .Select(r => r.FileId)
                        .ToHashSet();
                }

                // Compare a release only when the installed components agree on their version.
                var versions = _installedMods.Select(mod => ParseVersion(mod.Manifest?.Version)).Distinct().ToArray();
                _installedVersion = versions.Length == 1 ? versions[0] : null;
            }
        }

        // 在文件列表里给与本地版本一致的条目打上「当前安装版本」标签。
        foreach (var row in _allRows)
        {
            var byFileId = installedFileIds is { Count: > 0 } && installedFileIds.Contains(row.File.FileId)
                && (_installedVersion is null || ParseVersion(row.File.Version)?.CompareTo(_installedVersion) == 0);
            var byVersion = HasLocalInstallation
                && _installedVersion is { } instVer
                && row.File.Category is NexusFileCategory.Main or NexusFileCategory.Update or NexusFileCategory.OldVersion
                && ParseVersion(row.File.Version)?.CompareTo(instVer) == 0;
            row.IsInstalledVersion = byFileId || byVersion;
        }

        Raise(nameof(HasLocalInstallation));
        Raise(nameof(LocalInstallationText));
        RefreshHeroInstallBadge();
        RefreshVersionComparison();
        if (!HasLocalInstallation || _selectedVersionComparison is > 0 or < 0)
        {
            _completedJobId = null;
        }
        RefreshRequirementInstallations(scan, records);
        RefreshRequirementJobs();
        UpdateAction();
        RaiseStatus();
    }

    private void RefreshHeroInstallBadge()
    {
        var kind = DetailInstallBadgeKind.None;
        var text = string.Empty;
        var shortText = string.Empty;

        if (HasLocalInstallation)
        {
            var (latestVersion, latestLabel) = ResolveLatestRemoteVersion();
            var isSmapi = !string.IsNullOrWhiteSpace(_installedSmapiVersion);
            var allDisabled = !isSmapi && _installedMods is { Count: > 0 } && _installedMods.All(m => m.IsDisabled);
            var partialDisabled = !isSmapi && !allDisabled && _installedMods is { Count: > 0 } && _installedMods.Any(m => m.IsDisabled);
            var hasCorruptOrDuplicate = !isSmapi && _installedMods is { Count: > 0 }
                && _installedMods.Any(m => m.Issues.Any(i => i.Kind is ModIssueKind.BrokenManifest or ModIssueKind.DuplicateUniqueId));

            int? cmp = !hasCorruptOrDuplicate && _installedVersion is { } localVer && latestVersion is { } remoteVer
                ? remoteVer.CompareTo(localVer)
                : null;

            shortText = allDisabled ? "已禁用" : partialDisabled ? "部分已禁用" : string.Empty;
            if (cmp is > 0)
                shortText = shortText.Length > 0 ? shortText + " · 可更新" : "可更新";
            else if (shortText.Length == 0)
                shortText = cmp is <= 0 ? "已是最新" : "已安装";

            if (allDisabled)
            {
                kind = DetailInstallBadgeKind.Disabled;
                text = cmp switch
                {
                    > 0 => $"已安装（已禁用）· 可更新至 {latestLabel}",
                    <= 0 => "已安装（已禁用）· 当前为最新版本",
                    _ => "已安装（已禁用）"
                };
            }
            else if (cmp is > 0)
            {
                kind = DetailInstallBadgeKind.UpdateAvailable;
                text = partialDisabled
                    ? $"已安装（部分已禁用）· 可更新至 {latestLabel}"
                    : $"已安装 · 可更新至 {latestLabel}";
            }
            else if (cmp is <= 0)
            {
                kind = partialDisabled ? DetailInstallBadgeKind.Disabled : DetailInstallBadgeKind.Latest;
                text = partialDisabled
                    ? "已安装（部分已禁用）· 当前为最新版本"
                    : "已安装 · 当前为最新版本";
            }
            else
            {
                kind = partialDisabled ? DetailInstallBadgeKind.Disabled : DetailInstallBadgeKind.Installed;
                text = partialDisabled
                    ? "已安装（部分已禁用）"
                    : _installedVersion is not null
                        ? $"已安装 {VersionLabel(_installedVersion.ToString())}"
                        : "已安装";
            }
        }

        if (_installBadgeKind == kind && string.Equals(_installStatusBadgeText, text, StringComparison.Ordinal))
        {
            return;
        }

        _installBadgeKind = kind;
        _installStatusBadgeText = text;
        InstallStatusText = shortText;
        Raise(nameof(InstallStatusText));
        Raise(nameof(InstallBadgeKind));
        Raise(nameof(InstallStatusBadgeText));
        Raise(nameof(HasInstallStatusBadge));
        Raise(nameof(IsInstallBadgeLatestOrInstalled));
        Raise(nameof(IsInstallBadgeUpdate));
        Raise(nameof(IsInstallBadgeDisabled));
    }

    private (SemanticVersion? Version, string Label) ResolveLatestRemoteVersion()
    {
        var mainFiles = Model.Files.Where(f => f.Category == NexusFileCategory.Main).ToList();
        if (mainFiles.Count == 1 && ParseVersion(mainFiles[0].Version) is { } mainVer)
        {
            return (mainVer, VersionLabel(mainFiles[0].Version));
        }

        if (ParseVersion(Model.Version) is { } headerVer)
        {
            return (headerVer, VersionLabel(Model.Version));
        }

        return (null, string.Empty);
    }

    private void BuildRequirementRows(NexusRequirements? requirements)
    {
        if (requirements is null || !requirements.Known || !requirements.HasAny)
        {
            return;
        }

        if (requirements.Mods is not null)
        {
            foreach (var req in requirements.Mods)
            {
                if (req is null) continue;
                RequirementRows.Add(new NexusRequirementRowViewModel(
                    req.Name,
                    req.ModId,
                    req.Url,
                    req.Notes,
                    req.External,
                    isDlc: false));
            }
        }

        if (requirements.Dlc is not null)
        {
            foreach (var dlc in requirements.Dlc)
            {
                if (dlc is null) continue;
                RequirementRows.Add(new NexusRequirementRowViewModel(
                    dlc.Name,
                    null,
                    null,
                    dlc.Notes,
                    isExternal: false,
                    isDlc: true));
            }
        }
    }

    private void RefreshRequirementInstallations(ModScanResult? scan, IReadOnlyList<ModSourceRecord> records)
    {
        if (RequirementRows.Count == 0)
        {
            return;
        }

        var sourceByModId = new Dictionary<long, HashSet<string>>();
        if (scan is not null)
        {
            foreach (var record in records)
            {
                if (record is null || record.ModId <= 0 || string.IsNullOrWhiteSpace(record.UniqueId))
                {
                    continue;
                }

                if (!string.Equals(record.GameDomain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!sourceByModId.TryGetValue(record.ModId, out var set))
                {
                    sourceByModId[record.ModId] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                set.Add(record.UniqueId);
            }
        }

        // 第一层（权威）：如果当前查看的模组已在本地安装，从其 manifest.json 提取 SMAPI 与前置依赖的最低版本要求。
        SemanticVersion? manifestMinSmapi = null;
        var manifestMinByUniqueId = new Dictionary<string, SemanticVersion>(StringComparer.OrdinalIgnoreCase);
        if (_installedMods is { Count: > 0 })
        {
            foreach (var installedMod in _installedMods)
            {
                if (installedMod.Manifest is not { } manifest) continue;

                if (ParseVersion(manifest.MinimumApiVersion) is { } minApi
                    && (manifestMinSmapi is null || minApi > manifestMinSmapi))
                {
                    manifestMinSmapi = minApi;
                }

                if (!string.IsNullOrWhiteSpace(manifest.ContentPackForUniqueId)
                    && ParseVersion(manifest.ContentPackForMinimumVersion) is { } cpMin)
                {
                    if (!manifestMinByUniqueId.TryGetValue(manifest.ContentPackForUniqueId, out var existing) || cpMin > existing)
                    {
                        manifestMinByUniqueId[manifest.ContentPackForUniqueId] = cpMin;
                    }
                }

                foreach (var dep in manifest.Dependencies)
                {
                    if (!string.IsNullOrWhiteSpace(dep.UniqueId)
                        && ParseVersion(dep.MinimumVersion) is { } depMin)
                    {
                        if (!manifestMinByUniqueId.TryGetValue(dep.UniqueId, out var existing) || depMin > existing)
                        {
                            manifestMinByUniqueId[dep.UniqueId] = depMin;
                        }
                    }
                }
            }
        }

        var allowNoteFallback = _isRequirementNotesParsingEnabled?.Invoke() == true;

        foreach (var row in RequirementRows)
        {
            if (!row.CanOpenInDiscover || row.ModId is not long modId)
            {
                row.SetInstallState(RequirementInstallState.Unknown, null, null, allowNoteFallback);
                continue;
            }

            if (scan is null)
            {
                row.SetInstallState(RequirementInstallState.Unknown, null, row.IsSmapi ? manifestMinSmapi : null, allowNoteFallback);
                continue;
            }

            if (row.IsSmapi)
            {
                if (!string.IsNullOrWhiteSpace(scan.SmapiVersion))
                {
                    row.SetInstallState(RequirementInstallState.Installed, VersionLabel(scan.SmapiVersion), manifestMinSmapi, allowNoteFallback);
                }
                else
                {
                    row.SetInstallState(RequirementInstallState.NotInstalled, null, manifestMinSmapi, allowNoteFallback);
                }
                continue;
            }

            sourceByModId.TryGetValue(modId, out var sourceIds);
            var matched = scan.Mods.Where(mod => mod.Manifest is { } manifest
                && (NexusUpdateKeyParser.MatchesNexusModId(manifest.UpdateKeys, modId)
                    || (sourceIds is not null
                        && sourceIds.Contains(manifest.UniqueId)
                        && !NexusUpdateKeyParser.HasAnyNexusKey(manifest.UpdateKeys))))
                .ToArray();

            SemanticVersion? manifestMinReq = null;
            if (manifestMinByUniqueId.Count > 0)
            {
                foreach (var m in matched)
                {
                    if (!string.IsNullOrWhiteSpace(m.UniqueId)
                        && manifestMinByUniqueId.TryGetValue(m.UniqueId, out var reqMin)
                        && (manifestMinReq is null || reqMin > manifestMinReq))
                    {
                        manifestMinReq = reqMin;
                    }
                }

                if (manifestMinReq is null && sourceIds is not null)
                {
                    foreach (var uid in sourceIds)
                    {
                        if (manifestMinByUniqueId.TryGetValue(uid, out var reqMin)
                            && (manifestMinReq is null || reqMin > manifestMinReq))
                        {
                            manifestMinReq = reqMin;
                        }
                    }
                }
            }

            if (matched.Length == 0)
            {
                row.SetInstallState(RequirementInstallState.NotInstalled, null, manifestMinReq, allowNoteFallback);
            }
            else
            {
                var allDisabled = matched.All(mod => mod.IsDisabled);
                var versions = matched.Select(mod => mod.Manifest?.Version?.Trim())
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var version = versions.Length == 1 ? VersionLabel(versions[0]) : null;
                row.SetInstallState(
                    allDisabled ? RequirementInstallState.InstalledDisabled : RequirementInstallState.Installed,
                    version,
                    manifestMinReq,
                    allowNoteFallback);
            }
        }

        Raise(nameof(AllRequirementsInstalled));
        Raise(nameof(HasOutdatedRequirements));
        Raise(nameof(RequirementsSummaryBadge));
        Raise(nameof(HasRequirementsSummaryBadge));
        InstallRequirementCommand?.RaiseCanExecuteChanged();
    }

    internal void RefreshRequirementJobs()
    {
        if (RequirementRows.Count == 0)
        {
            return;
        }

        var jobs = _queue.Jobs;
        foreach (var row in RequirementRows)
        {
            if (!row.CanOpenInDiscover || row.ModId is not long modId)
            {
                continue;
            }

            row.SetActiveJob(FindRequirementJob(jobs, modId, row.RequiredVersion));
        }

        InstallRequirementCommand?.RaiseCanExecuteChanged();
    }

    private static bool MeetsMinimum(string? version, SemanticVersion? minimum) =>
        minimum is null || (ParseVersion(version) is { } parsed && parsed >= minimum);

    // 只有能满足当前前置的主包或更新包才接管按钮。历史文件和其他变体仍可在队列里手动安装。
    private static DownloadJob? FindRequirementJob(IReadOnlyList<DownloadJob> jobs, long modId, SemanticVersion? minimum) =>
        jobs.Where(job => job.ModId == modId && (job.IsActive || job.CanInstall)
                && job.Category is (NexusFileCategory.Main or NexusFileCategory.Update)
                && !job.RequiresFileConfirmation
                && (job.CanInstall
                    ? string.Equals(Path.GetExtension(job.FilePath), ".zip", StringComparison.OrdinalIgnoreCase)
                    : string.Equals(job.Extension, "zip", StringComparison.OrdinalIgnoreCase))
                && MeetsMinimum(job.FileVersion, minimum))
            .OrderByDescending(job => job.CreatedAt)
            .FirstOrDefault();

    private async Task OpenRequirementModAsync(long modId)
    {
        if (_openRequirementMod is not null)
        {
            await _openRequirementMod(modId);
        }
        else
        {
            _openUrl(NexusConstants.ModPage(modId));
        }
    }

    private async Task InstallRequirementAsync(NexusRequirementRowViewModel row)
    {
        if (row.IsExternal || !row.CanOpenInDiscover)
        {
            if (row.HasSafeExternalUrl && !string.IsNullOrWhiteSpace(row.Url))
            {
                _openUrl(row.Url);
            }
            return;
        }

        if (row.ModId is not long modId || modId <= 0)
        {
            return;
        }

        if (row.IsInstalledEnabled)
        {
            row.SetStatus("已安装", false);
            return;
        }

        if (row.IsInstalledDisabled)
        {
            await OpenRequirementModAsync(modId);
            return;
        }

        if (row.IsSmapi)
        {
            row.SetStatus(row.IsOutdated ? "当前 SMAPI 版本过低，请前往主页或详情页更新" : "SMAPI 需要手动安装", false);
            await OpenRequirementModAsync(modId);
            return;
        }

        // 队列、安装状态或最低要求可能在两次 UI 通知之间发生变化。
        var current = FindRequirementJob(_queue.Jobs, modId, row.RequiredVersion);
        row.SetActiveJob(current);
        if (current is { IsActive: true }) return;
        if (current is { State: DownloadState.Downloaded } downloaded)
        {
            var err = await _installDownload(downloaded.Id);
            if (!string.IsNullOrWhiteSpace(err))
            {
                row.SetStatus(err, isError: true);
            }
            return;
        }

        if (!IsConnected || _loadModDetail is null)
        {
            await OpenRequirementModAsync(modId);
            return;
        }

        if (AutoInstallEnabled && AcceptInstallNotice?.Invoke() == false) return;
        row.IsBusy = true;
        row.SetStatus("正在获取前置文件信息…", false);
        InstallRequirementCommand.RaiseCanExecuteChanged();
        try
        {
            var detail = await Task.Run(() => _loadModDetail(modId));
            if (detail.ModId != modId) throw new InvalidDataException("返回的前置模组与请求不一致。");
            var file = PickRequirementZip(detail.Files, row.RequiredVersion);
            if (file is null)
            {
                row.SetStatus("请选择要下载的版本", false);
                await OpenRequirementModAsync(modId);
                return;
            }

            if (IsPremium)
            {
                var duplicate = _queue.Jobs.FirstOrDefault(j =>
                    j.ModId == detail.ModId && j.FileId == file.FileId && (j.IsActive || j.CanInstall));
                if (duplicate is not null)
                {
                    row.SetStatus("已在下载队列中", false);
                    RefreshRequirementJobs();
                    return;
                }

                var request = new NexusDownloadRequest(
                    detail.ModId,
                    file.FileId,
                    detail.Name,
                    file.Name,
                    file.Version,
                    file.Category,
                    file.SizeIsEstimate ? 0 : file.SizeBytes,
                    file.Extension)
                {
                    Target = _queue.Target,
                    AllowAutoInstall = _isAutoInstallEnabled?.Invoke()
                };
                await _queue.EnqueueAsync(request);
                row.SetStatus("已加入下载队列", false);
                RefreshRequirementJobs();
            }
            else
            {
                _openUrl(NexusConstants.ModFilesPage(detail.ModId, file.FileId));
                row.SetStatus("已打开 Nexus 文件页，请点击「Mod Manager 下载」", false);
            }
        }
        catch (Exception ex)
        {
            row.SetStatus("获取前置失败：" + ex.Message, isError: true);
        }
        finally
        {
            row.IsBusy = false;
            InstallRequirementCommand.RaiseCanExecuteChanged();
        }
    }

    private static NexusModFile? PickRequirementZip(IReadOnlyList<NexusModFile> files, SemanticVersion? minimum)
    {
        var selectableZips = files
            .Where(f => f.IsZip && f.Category is (NexusFileCategory.Main or NexusFileCategory.Update)
                && MeetsMinimum(f.Version, minimum))
            .ToList();

        var primary = selectableZips.Where(f => f.Primary).ToList();
        if (primary.Count == 1)
        {
            return primary[0];
        }

        var mains = selectableZips.Where(f => f.Category == NexusFileCategory.Main).ToList();
        return mains.Count == 1 ? mains[0] : null;
    }

    private void RefreshVersionComparison()
    {
        _selectedVersionComparison = SelectedFile is { Category: NexusFileCategory.Main or NexusFileCategory.Update or NexusFileCategory.OldVersion } file
            && _installedVersion is { } installed && ParseVersion(file.Version) is { } selected
                ? selected.CompareTo(installed)
                : null;
        Raise(nameof(VersionComparisonText));
        Raise(nameof(IsSelectedOldVersion));
        Raise(nameof(HasNewerSelectedVersion));
        Raise(nameof(IsSameInstalledVersion));
        Raise(nameof(IsOlderSelectedVersion));
        Raise(nameof(UseSecondaryActionStyle));
    }

    internal static SemanticVersion? TryParseVersion(string? text) => ParseVersion(text);

    private static SemanticVersion? ParseVersion(string? text)
    {
        var value = text?.Trim();
        if (value is not null && value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            value = value[1..];
        }

        return SemanticVersion.TryParse(value, out var version) ? version : null;
    }

    internal static string VersionLabel(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return "未知版本";
        }

        return value.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? value : "v" + value;
    }

    /// <summary>nxm 授权到达后由发现页调用：票据可用就直接入队，不再等用户点一次。</summary>
    public async Task TryAutoDownloadAsync(DownloadTarget target)
    {
        RefreshDownloadState();
        if (HasUsableTicket && SelectedFile is { } file)
        {
            if (!file.CanDownloadFromLink)
            {
                SetRequestStatus("此文件不可用或格式不受支持，请重新选择 ZIP 文件。", isError: true);
                return;
            }
            await EnqueueAsync(file, target);
            return;
        }

        if (_ticketFileId is > 0 && string.IsNullOrWhiteSpace(_requestMessage))
        {
            var expired = !string.IsNullOrWhiteSpace(_nxmKey)
                          && _nxmExpires is > 0
                          && _nxmExpires.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _requestMessage = expired
                ? "nxm 下载授权已过期，请回 Nexus 网页重新点击「Mod Manager 下载」。"
                : "该 nxm 链接缺少有效下载授权，请重新在 Nexus 网页点击「Mod Manager 下载」。";
            _requestFailed = true;
            Raise(nameof(StatusText));
            Raise(nameof(DisplayStatusText));
            Raise(nameof(HasStatus));
            Raise(nameof(StatusIsError));
            Raise(nameof(StatusIsSuccess));
        }
    }

    private bool HasUsableTicket =>
        _ticketFileId is > 0
        && SelectedFile is not null
        && _ticketFileId == SelectedFile.FileId
        && !string.IsNullOrWhiteSpace(_nxmKey)
        && _nxmExpires is > 0
        && _nxmExpires.Value > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private void UpdateAction()
    {
        var file = SelectedFile;
        if (file is null)
        {
            ActionText = "请选择文件";
            ActionHint = string.Empty;
            ActionEnabled = false;
            Raise(nameof(UseSecondaryActionStyle));
            return;
        }

        if (_job is { State: var jobState })
        {
            switch (jobState)
            {
                case DownloadState.Waiting:
                case DownloadState.Resolving:
                case DownloadState.Downloading:
                    ActionText = "取消下载";
                    ActionHint = string.Empty;
                    ActionEnabled = true;
                    Raise(nameof(UseSecondaryActionStyle));
                    return;
                case DownloadState.Downloaded:
                    ActionText = HasNewerSelectedVersion ? "安装更新"
                        : IsSameInstalledVersion ? "重新安装"
                        : (IsOlderSelectedVersion || IsSelectedOldVersion) ? "安装旧版"
                        : "安装";
                    ActionHint = string.Empty;
                    ActionEnabled = true;
                    Raise(nameof(UseSecondaryActionStyle));
                    return;
                case DownloadState.Installing:
                    ActionText = HasNewerSelectedVersion ? "更新中…" : "安装中…";
                    ActionHint = string.Empty;
                    ActionEnabled = false;
                    Raise(nameof(UseSecondaryActionStyle));
                    return;
            }
        }

        if (_isEnqueueing)
        {
            ActionText = "正在加入队列…";
            ActionHint = string.Empty;
            ActionEnabled = false;
            Raise(nameof(UseSecondaryActionStyle));
            return;
        }

        if (!file.IsZip && !string.IsNullOrWhiteSpace(file.Extension))
        {
            ActionText = "不支持的格式";
            ActionHint = "仅支持 ZIP 格式";
            ActionEnabled = false;
            Raise(nameof(UseSecondaryActionStyle));
            return;
        }

        if (HasUsableTicket || (IsConnected && IsPremium))
        {
            if (HasNewerSelectedVersion)
            {
                ActionText = AutoInstallEnabled ? "下载并更新" : "下载更新";
            }
            else if (IsSameInstalledVersion)
            {
                ActionText = AutoInstallEnabled ? "重新安装" : "重新下载";
            }
            else if (IsOlderSelectedVersion || IsSelectedOldVersion)
            {
                ActionText = AutoInstallEnabled ? "安装旧版" : "下载旧版";
            }
            else
            {
                ActionText = AutoInstallEnabled ? "下载并安装" : "下载";
            }

            ActionHint = string.Empty;
            ActionEnabled = true;
            Raise(nameof(UseSecondaryActionStyle));
            return;
        }

        if (IsConnected)
        {
            ActionText = HasNewerSelectedVersion ? "下载更新"
                : IsSameInstalledVersion ? "重新下载"
                : (IsOlderSelectedVersion || IsSelectedOldVersion) ? "下载旧版"
                : "下载";
            ActionHint = "在网页点击「Mod Manager 下载」";
            ActionEnabled = true;
            Raise(nameof(UseSecondaryActionStyle));
            return;
        }

        ActionText = "需要连接账户";
        ActionHint = "连接 Nexus 账户后可下载";
        ActionEnabled = false;
        Raise(nameof(UseSecondaryActionStyle));
    }

    internal Func<bool>? AcceptInstallNotice { get; init; }

    private async Task PrimaryActionAsync()
    {
        RefreshDownloadState();
        if (SelectedFile is not { } file || !ActionEnabled)
        {
            return;
        }

        if (_job is { CanInstall: true } downloaded)
        {
            var error = await _installDownload(downloaded.Id);
            if (error is not null && SelectedFile?.FileId == file.FileId)
            {
                SetRequestStatus(error, isError: true);
            }
            return;
        }

        if (_job is { CanCancel: true } active)
        {
            _queue.Cancel(active.Id);
            return;
        }

        if (AutoInstallEnabled && (HasUsableTicket || IsConnected) && AcceptInstallNotice?.Invoke() == false)
            return;

        if (HasUsableTicket || (IsConnected && IsPremium))
        {
            await EnqueueAsync(file);
            return;
        }

        if (IsConnected)
        {
            _openUrl(NexusConstants.ModFilesPage(Model.ModId, file.FileId));
            SetRequestStatus("已打开 Nexus 文件页，请点击“Mod Manager 下载”。");
            return;
        }

        _goSettings();
    }

    private async Task EnqueueAsync(NexusModFile file, DownloadTarget? target = null)
    {
        if (_isEnqueueing || _job is { IsActive: true } or { CanInstall: true })
        {
            return;
        }

        var request = new NexusDownloadRequest(
            Model.ModId,
            file.FileId,
            Model.Name,
            file.Name,
            file.Version,
            file.Category,
            file.SizeIsEstimate ? 0 : file.SizeBytes,
            file.Extension,
            HasUsableTicket ? _nxmKey : null,
            HasUsableTicket ? _nxmExpires : null)
        {
            Target = target,
            ExpectedUniqueId = _recoveryId,
            AllowAutoInstall = target?.AutoInstall ?? _isAutoInstallEnabled?.Invoke()
        };

        _isEnqueueing = true;
        SetRequestStatus("正在加入下载队列…");
        UpdateAction();
        try
        {
            await _queue.EnqueueAsync(request);
            _onDownloadEnqueued?.Invoke();
        }
        catch (Exception ex)
        {
            if (SelectedFile?.FileId == file.FileId)
            {
                SetRequestStatus("加入下载队列失败 · " + ex.Message, isError: true);
            }
        }
        finally
        {
            _isEnqueueing = false;
            RefreshDownloadState();
        }
    }

    private bool AutoInstallEnabled => _isAutoInstallEnabled?.Invoke() ?? false;

    internal void RefreshDownloadState(Guid? completedJobId = null)
    {
        var job = SelectedFile is { } file
            ? _queue.Jobs
                .Where(candidate => candidate.ModId == Model.ModId && candidate.FileId == file.FileId)
                .OrderByDescending(candidate => candidate.IsActive || candidate.CanInstall)
                .ThenByDescending(candidate => candidate.CreatedAt)
                .FirstOrDefault()
            : null;
        if (job is not null && (job.Id != _job?.Id || job.State != _job?.State))
        {
            _requestMessage = null;
            _requestFailed = false;
        }

        _job = job;
        _completedJobId = completedJobId ?? _completedJobId;
        RaiseStatus();
        Raise(nameof(ShowProgress));
        Raise(nameof(IsProgressIndeterminate));
        Raise(nameof(JobProgress));
        RefreshRequirementJobs();
        UpdateAction();
    }

    internal void ClearTransientStatus()
    {
        if (_requestMessage is null && !_requestFailed)
        {
            return;
        }

        _requestMessage = null;
        _requestFailed = false;
        RaiseStatus();
    }

    private void SetRequestStatus(string message, bool isError = false)
    {
        _requestMessage = message;
        _requestFailed = isError;
        RaiseStatus();
    }

    private void RaiseStatus()
    {
        Raise(nameof(StatusText));
        Raise(nameof(DisplayStatusText));
        Raise(nameof(HasStatus));
        Raise(nameof(StatusIsError));
        Raise(nameof(StatusIsSuccess));
    }

    private static readonly HashSet<string> LanguageTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "English", "French", "German", "Italian", "Japanese", "Korean", "Chinese",
        "Chinese - Simplified", "Chinese - Traditional", "Simplified Chinese", "Traditional Chinese",
        "Polish", "Spanish", "Russian", "Portuguese", "Brazilian Portuguese", "Turkish",
        "Hungarian", "Ukrainian", "Czech", "Dutch", "Swedish", "Thai", "Vietnamese",
        "Arabic", "Indonesian", "Romanian", "Greek", "Finnish", "Norwegian", "Danish",
        "Bulgarian", "Croatian", "Hebrew", "Malay", "Slovak", "Slovenian", "Serbian",
        "Tagalog", "Filipino", "Catalan", "Estonian", "Latvian", "Lithuanian",
        "Translation", "Translations", "Translated", "Non-English", "English Only",
        "Translated / Non-English", "Language", "Multilingual", "Multi-language", "Other languages",
        "中文", "简体中文", "繁体中文", "繁體中文"
    };

    private static readonly HashSet<string> ChineseLanguageTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chinese", "Chinese - Simplified", "Chinese - Traditional",
        "Simplified Chinese", "Traditional Chinese", "中文", "简体中文", "繁体中文", "繁體中文"
    };

    private static IReadOnlyList<string> BuildDisplayTags(IReadOnlyList<string> rawTags, string? category)
    {
        if (rawTags is null || rawTags.Count == 0)
        {
            return [];
        }

        var hasChinese = false;
        var features = new List<string>(5);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(category))
        {
            seen.Add(category.Trim());
        }

        foreach (var raw in rawTags)
        {
            var tag = raw?.Trim();
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (ChineseLanguageTags.Contains(tag))
            {
                hasChinese = true;
                continue;
            }

            if (LanguageTags.Contains(tag) || !seen.Add(tag))
            {
                continue;
            }

            if (features.Count < 4)
            {
                features.Add(tag);
            }
        }

        if (hasChinese)
        {
            features.Insert(0, "支持中文");
        }

        return features;
    }
}
