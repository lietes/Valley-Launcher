using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

/// <summary>One selectable file in the detail page.</summary>
public sealed class NexusFileRowViewModel : ObservableObject
{
    private bool _isSelected;

    public NexusFileRowViewModel(NexusModFile file, ModDetailViewModel owner)
    {
        File = file;
        Owner = owner;
    }

    public NexusModFile File { get; }

    public ModDetailViewModel Owner { get; }

    public string Name => File.Name;

    public string VersionText => string.IsNullOrWhiteSpace(File.Version) ? string.Empty : "v" + File.Version;

    public string CategoryText => File.Category.ToDisplayName();

    public string SizeText => File.SizeText;

    public string DateText => File.UploadedAt is { } date
        ? date.ToLocalTime().ToString("yyyy-MM-dd")
        : string.Empty;

    public string Description => File.Description;

    public bool HasDescription => !string.IsNullOrWhiteSpace(File.Description);

    public bool IsPrimary => File.Primary;

    public string BadgeText => File.Primary ? "主文件" : CategoryText;

    public bool IsSelectable => File.Category.IsSelectable();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value) && value)
            {
                Owner.SelectFile(this);
            }
        }
    }

    public void Select() => IsSelected = true;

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
    private readonly long? _ticketFileId;
    private readonly string? _recoveryId;
    private readonly string? _nxmKey;
    private readonly long? _nxmExpires;
    private readonly Func<bool>? _isAutoInstallEnabled;
    private readonly Action? _onDownloadEnqueued;
    private DownloadJob? _job;
    private Guid? _completedJobId;
    private bool _isEnqueueing;
    private IReadOnlyList<ScannedMod>? _installedMods;
    private SemanticVersion? _installedVersion;
    private int? _selectedVersionComparison;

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
        MissingModRowViewModel? recovery = null)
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
        _onDownloadEnqueued = onDownloadEnqueued;
        _recoveryId = recovery?.UniqueId;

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

        RequirementsText = BuildRequirements(model.Requirements, out var known);
        RequirementsKnown = known;

        // 文件列表只铺前几个：SMAPI 这类模组有几百个历史版本，
        // 一次性全部生成会卡住 UI 线程，页面像“顿一下直接蹦出来”。
        MainFilesPreview = MainFiles.Take(FilePreviewLimit).ToList();
        OptionalFilesPreview = OptionalFiles.Take(FilePreviewLimit).ToList();
        OldFilesPreview = OldFiles.Take(FilePreviewLimit).ToList();
        TagsText = model.Tags.Count switch
        {
            0 => string.Empty,
            <= 10 => string.Join(" · ", model.Tags),
            _ => string.Join(" · ", model.Tags.Take(10)) + $" · 等 {model.Tags.Count} 个标签",
        };
        DescriptionBlocks = descriptionBlocks ?? BbCodeParser.Parse(model.Description);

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
                _requestMessage = "该 nxm 链接指向历史版本文件，暂不支持自动下载；请从下方重新选择可用文件，或前往 Nexus 网页查看。";
                _requestFailed = true;
            }
            else
            {
                _requestMessage = $"找不到 nxm 链接对应的文件（#{_ticketFileId}）；请核对下方文件列表。";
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
            preferred = rows.FirstOrDefault(row => row.File.Primary && row.IsSelectable)
                        ?? rows.FirstOrDefault(row => row.IsSelectable);
        }
        if (preferred is not null)
        {
            preferred.IsSelected = true;
        }
        else
        {
            UpdateAction();
        }

        PrimaryActionCommand = new RelayCommand(() => _ = PrimaryActionAsync());
        OpenWebCommand = new RelayCommand(() => _openUrl(Model.WebUrl));
        OpenFilesCommand = new RelayCommand(() => _openUrl(Model.WebUrl.TrimEnd('/') + "?tab=files"));
        GoTasksCommand = new RelayCommand(_goTasks);
        BackCommand = new RelayCommand(_goBack);
        SelectFileCommand = new RelayCommand<NexusFileRowViewModel>(row => row?.Select());
    }

    private readonly List<NexusFileRowViewModel> _allRows;

    public NexusModDetail Model { get; }

    public IImageCache? ImageCache { get; }

    public string Name => Model.Name;

    public string Author => string.IsNullOrWhiteSpace(Model.Author) ? "未知作者" : Model.Author;

    public string Summary => Model.Summary;

    public string VersionText => string.IsNullOrWhiteSpace(Model.Version) ? "未知版本" : "v" + Model.Version;

    public string UpdatedText => Model.UpdatedAt is { } updated
        ? "更新于 " + updated.ToLocalTime().ToString("yyyy-MM-dd")
        : "更新时间未知";

    public string StatsText => $"下载 {ModCardViewModel.FormatCount(Model.Downloads)} · 认证 {ModCardViewModel.FormatCount(Model.Endorsements)}";

    public string CategoryText => string.IsNullOrWhiteSpace(Model.Category) ? "未分类" : Model.Category;

    public string TagsText { get; }

    public bool HasTags => !string.IsNullOrWhiteSpace(TagsText);

    public string WebUrl => Model.WebUrl;

    public IReadOnlyList<BbcBlock> DescriptionBlocks { get; }

    public bool HasDescription => DescriptionBlocks.Count > 0;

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

    public string RequirementsText { get; }

    public bool RequirementsKnown { get; }

    public string RequirementsHint => RequirementsKnown
        ? "前置信息来自 Nexus 的模组要求列表。"
        : "Nexus 没有返回前置信息，这不等于“没有前置”。";

    public NexusFileRowViewModel? SelectedRow => _selectedRow;

    public NexusModFile? SelectedFile => _selectedRow?.File;

    public string SelectedFileText
    {
        get
        {
            var file = SelectedFile;
            if (file is null)
            {
                return "尚未选择文件";
            }

            var version = " · " + VersionLabel(file.Version);
            var size = string.IsNullOrWhiteSpace(file.SizeText) ? string.Empty : " · " + file.SizeText;
            return "所选文件  " + file.Name + version + size;
        }
    }

    public bool HasLocalInstallation => _installedMods is { Count: > 0 };

    public string LocalInstallationText
    {
        get
        {
            if (_installedMods is null)
            {
                return "本机安装情况待扫描";
            }

            if (_installedMods.Count == 0)
            {
                return "本机未识别到此模组";
            }

            var disabled = _installedMods.Count(mod => mod.IsDisabled);
            var versions = _installedMods.Select(mod => VersionLabel(mod.Manifest?.Version)).Distinct();
            var components = _installedMods.Count == 1 ? string.Empty : $" {_installedMods.Count} 个组件 ·";
            var disabledText = disabled == 0 ? string.Empty
                : disabled == _installedMods.Count ? " · 已禁用" : $" · {disabled} 个已禁用";
            return $"✓ 本机已安装{components} {string.Join(" / ", versions)}{disabledText}";
        }
    }

    public bool HasNewerSelectedVersion => _selectedVersionComparison is > 0;

    public string VersionComparisonText => _selectedVersionComparison switch
    {
        > 0 => "所选版本较新",
        0 => "版本相同",
        < 0 => "所选版本较旧",
        _ => string.Empty
    };

    public string ActionText
    {
        get => _actionText;
        private set => Set(ref _actionText, value);
    }

    public string ActionHint
    {
        get => _actionHint;
        private set => Set(ref _actionHint, value);
    }

    public bool ActionEnabled
    {
        get => _actionEnabled;
        private set => Set(ref _actionEnabled, value);
    }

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
        if (ReferenceEquals(_selectedRow, row))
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
        RefreshVersionComparison();
        RefreshDownloadState();
    }

    internal void RefreshInstallation(ModScanResult? scan, IModSourceStore sources)
    {
        _installedMods = null;
        _installedVersion = null;
        if (scan is not null)
        {
            var sourceIds = sources.Load()
                .Where(source => source is not null && source.ModId == Model.ModId
                    && string.Equals(source.GameDomain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
                .Select(source => source.UniqueId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nexusKey = "Nexus:" + Model.ModId.ToString(CultureInfo.InvariantCulture);
            _installedMods = scan.Mods.Where(mod => mod.Manifest is { } manifest
                && (manifest.UpdateKeys.Any(key => string.Equals(key.Trim(), nexusKey, StringComparison.OrdinalIgnoreCase))
                    || (sourceIds.Contains(manifest.UniqueId)
                        && !manifest.UpdateKeys.Any(key => key.TrimStart().StartsWith("Nexus:", StringComparison.OrdinalIgnoreCase)))))
                .ToArray();

            // Compare a release only when the installed components agree on their version.
            var versions = _installedMods.Select(mod => ParseVersion(mod.Manifest?.Version)).Distinct().ToArray();
            _installedVersion = versions.Length == 1 ? versions[0] : null;
        }

        Raise(nameof(HasLocalInstallation));
        Raise(nameof(LocalInstallationText));
        RefreshVersionComparison();
        if (!HasLocalInstallation || _selectedVersionComparison is > 0 or < 0)
        {
            _completedJobId = null;
        }
        RaiseStatus();
    }

    private void RefreshVersionComparison()
    {
        _selectedVersionComparison = SelectedFile is { Category: NexusFileCategory.Main or NexusFileCategory.Update } file
            && _installedVersion is { } installed && ParseVersion(file.Version) is { } selected
                ? selected.CompareTo(installed)
                : null;
        Raise(nameof(VersionComparisonText));
        Raise(nameof(HasNewerSelectedVersion));
    }

    private static SemanticVersion? ParseVersion(string? text)
    {
        var value = text?.Trim();
        if (value is not null && value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            value = value[1..];
        }

        return SemanticVersion.TryParse(value, out var version) ? version : null;
    }

    private static string VersionLabel(string? text)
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
            ActionHint = "从上面的文件列表里选择一个要下载的文件。";
            ActionEnabled = false;
            return;
        }

        if (_job is { State: var jobState })
        {
            switch (jobState)
            {
                case DownloadState.Waiting:
                case DownloadState.Resolving:
                case DownloadState.Downloading:
                    ActionText = AutoInstallEnabled ? "取消安装" : "取消下载";
                    ActionHint = "取消后可在下载历史里查看。";
                    ActionEnabled = true;
                    return;
                case DownloadState.Downloaded:
                    ActionText = "安装";
                    ActionHint = "打开安装预览。";
                    ActionEnabled = true;
                    return;
                case DownloadState.Installing:
                    ActionText = "安装中…";
                    ActionHint = "正在解压并写入 Mods，请稍候。";
                    ActionEnabled = false;
                    return;
            }
        }

        if (_isEnqueueing)
        {
            ActionText = "正在加入队列…";
            ActionHint = string.Empty;
            ActionEnabled = false;
            return;
        }

        if (!file.IsZip && !string.IsNullOrWhiteSpace(file.Extension))
        {
            ActionText = "该文件不是 .zip";
            ActionHint = "首版只支持 .zip 自动安装；可以下载后在网页查看其它格式。";
            ActionEnabled = false;
            return;
        }

        if (HasUsableTicket)
        {
            ActionText = "安装";
            ActionHint = "Nexus 下载授权已收到。";
            ActionEnabled = true;
            return;
        }

        if (IsConnected && IsPremium)
        {
            ActionText = "安装";
            ActionHint = AutoInstallEnabled ? "下载完成后自动安装。" : "先下载文件，再预览安装。";
            ActionEnabled = true;
            return;
        }

        if (IsConnected)
        {
            ActionText = "安装";
            ActionHint = "在 Nexus 网页点击“Mod Manager 下载”。";
            ActionEnabled = true;
            return;
        }

        ActionText = "需要连接账户";
        ActionHint = "连接 Nexus 账户后可直接下载；也可以使用网页上的“Mod Manager 下载”。";
        ActionEnabled = false;
    }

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
            HasUsableTicket ? _nxmExpires : null) { Target = target, ExpectedUniqueId = _recoveryId };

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
        UpdateAction();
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
        Raise(nameof(HasStatus));
        Raise(nameof(StatusIsError));
        Raise(nameof(StatusIsSuccess));
    }

    private static string BuildRequirements(NexusRequirements requirements, out bool known)
    {
        known = requirements.Known;
        if (!requirements.Known)
        {
            return "未知：Nexus 没有返回前置信息。";
        }

        if (!requirements.HasAny)
        {
            return "Nexus 上没有登记前置模组。";
        }

        var parts = new List<string>();
        foreach (var requirement in requirements.Mods)
        {
            parts.Add(requirement.ModId is > 0
                ? $"{requirement.Name}（模组 {requirement.ModId}）"
                : requirement.Name);
        }

        foreach (var dlc in requirements.Dlc)
        {
            parts.Add(dlc.Name);
        }

        return string.Join("、", parts);
    }
}
