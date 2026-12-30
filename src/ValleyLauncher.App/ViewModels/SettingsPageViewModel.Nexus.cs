using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.ViewModels;

/// <summary>设置页里的 Nexus 账户、下载目录与 nxm 协议三块内容。</summary>
public sealed partial class SettingsPageViewModel
{
    private NexusServices? _nexus;
    private INexusConnection? _connection;
    private string _apiKeyInput = string.Empty;
    private bool _apiKeyMasked;
    private bool _isConnecting;
    private string? _nexusMessage;
    private bool _nexusMessageIsError;
    private string? _nxmMessage;

    internal event Action? FocusNexusRequested;

    internal event Action? AutoInstallChanged;

    internal bool PendingFocusNexus { get; private set; }

    public void RequestFocusNexus()
    {
        PendingFocusNexus = true;
        FocusNexusRequested?.Invoke();
    }

    internal bool ConsumePendingFocusNexus()
    {
        if (!PendingFocusNexus)
        {
            return false;
        }

        PendingFocusNexus = false;
        return true;
    }

    public void AttachNexus(NexusServices nexus)
    {
        _nexus = nexus;
        _connection = nexus.Connection;
        _connection.Changed += OnNexusChanged;
        _ = InitializeNexusAsync();
    }

    public void OnNavigatedTo()
    {
        Raise(nameof(StartupIntroHint));
        Raise(nameof(HasStartupIntroHint));
        PreviewIntroCommand.RaiseCanExecuteChanged();
        UpdateNexusState();
        UpdateNxmState();
    }

    private async Task InitializeNexusAsync()
    {
        if (_connection is null)
        {
            return;
        }

        await _connection.InitializeAsync();
        UpdateNexusState();
        UpdateNxmState();
    }

    private void OnNexusChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(UpdateNexusState);
            return;
        }

        UpdateNexusState();
    }

    // ── Nexus 账户 ─────────────────────────────────────────

    /// <summary>保存了 Key 时输入框里显示的掩码，不代表真实内容。</summary>
    public const string ApiKeyMask = "••••••••••••";

    public bool IsApiKeyMasked => _apiKeyMasked;

    public string ApiKeyInput
    {
        get => _apiKeyInput;
        set
        {
            if (Set(ref _apiKeyInput, value))
            {
                if (value != ApiKeyMask && _apiKeyMasked)
                {
                    _apiKeyMasked = false;
                    Raise(nameof(IsApiKeyMasked));
                }

                ConnectNexusCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>从编辑态退回“已保存 Key”的掩码显示。</summary>
    public void RestoreApiKeyMask()
    {
        if (!NexusConnected || _apiKeyMasked || !string.IsNullOrEmpty(_apiKeyInput))
        {
            return;
        }

        _apiKeyMasked = true;
        _apiKeyInput = ApiKeyMask;
        Raise(nameof(ApiKeyInput));
        Raise(nameof(IsApiKeyMasked));
        ConnectNexusCommand.RaiseCanExecuteChanged();
    }

    /// <summary>用户开始输入新 Key 时清掉掩码。</summary>
    public void ClearApiKeyInputForEditing()
    {
        if (!_apiKeyMasked)
        {
            return;
        }

        _apiKeyMasked = false;
        _apiKeyInput = string.Empty;
        Raise(nameof(ApiKeyInput));
        Raise(nameof(IsApiKeyMasked));
        ConnectNexusCommand.RaiseCanExecuteChanged();
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (Set(ref _isConnecting, value))
            {
                Raise(nameof(CanEditConnection));
                ConnectNexusCommand.RaiseCanExecuteChanged();
                DisconnectNexusCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanEditConnection => !_isConnecting;

    public bool NexusConnected => _connection?.State == NexusConnectionState.Connected;

    public bool NexusInvalid => _connection?.State == NexusConnectionState.Invalid;

    public bool NexusNotConnected => _connection?.State is null or NexusConnectionState.NotConnected;

    public bool CanDisconnectNexus => !NexusNotConnected;

    public string NexusStateText => _connection?.State switch
    {
        NexusConnectionState.Connected => _connection.User?.Name ?? "Nexus 用户",
        NexusConnectionState.Invalid => "API Key 已失效，请重新连接",
        _ => "未连接"
    };

    public string NexusAccountTier => _connection?.User?.IsPremium switch
    {
        true => "Premium",
        false => "免费",
        null => string.Empty
    };

    public string NexusRateLimitText
    {
        get
        {
            if (_connection?.State != NexusConnectionState.Connected || _connection.RateLimit is null)
            {
                return string.Empty;
            }

            return _connection.RateLimit.Describe();
        }
    }

    public bool HasNexusRateLimit => NexusRateLimitText.Length > 0;

    private string _displayNexusMessage = string.Empty;

    public string? NexusMessage
    {
        get => _nexusMessage;
        private set
        {
            if (Set(ref _nexusMessage, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _displayNexusMessage = value;
                    Raise(nameof(DisplayNexusMessage));
                }
                Raise(nameof(HasNexusMessage));
            }
        }
    }

    public string DisplayNexusMessage => _displayNexusMessage;

    public bool HasNexusMessage => !string.IsNullOrWhiteSpace(_nexusMessage);

    public bool NexusMessageIsError
    {
        get => _nexusMessageIsError;
        private set => Set(ref _nexusMessageIsError, value);
    }

    public RelayCommand ConnectNexusCommand => _connectNexusCommand ??= new RelayCommand(
        () => _ = ConnectNexusAsync(),
        () => !_isConnecting && _apiKeyInput.Trim().Length > 0);

    public RelayCommand DisconnectNexusCommand => _disconnectNexusCommand ??= new RelayCommand(
        () => _ = DisconnectNexusAsync(),
        () => !_isConnecting && !NexusNotConnected);

    public RelayCommand OpenApiKeyPageCommand => _openApiKeyPageCommand ??= new RelayCommand(
        () => Open("https://www.nexusmods.com/users/myaccount?tab=api"));

    private RelayCommand? _connectNexusCommand;
    private RelayCommand? _disconnectNexusCommand;
    private RelayCommand? _openApiKeyPageCommand;

    private async Task ConnectNexusAsync()
    {
        if (_connection is null)
        {
            return;
        }

        var key = _apiKeyInput.Trim();
        if (key.Length == 0)
        {
            NexusMessage = "先填入 Nexus API Key。";
            NexusMessageIsError = true;
            return;
        }

        IsConnecting = true;
        NexusMessage = "正在验证 API Key…";
        NexusMessageIsError = false;

        try
        {
            // 掩码只是显示；点“连接”时用已保存的 Key 重新验证。
            var result = _apiKeyMasked || key == ApiKeyMask
                ? await _connection.RefreshAsync()
                : await _connection.ConnectAsync(key);
            if (result.Success)
            {
                _apiKeyMasked = true;
                _apiKeyInput = ApiKeyMask;
                Raise(nameof(ApiKeyInput));
                Raise(nameof(IsApiKeyMasked));
                NexusMessage = null;
                NexusMessageIsError = false;
                UpdateNexusState();
            }
            else
            {
                NexusMessage = result.Error ?? "连接失败，请检查 API Key。";
                NexusMessageIsError = true;
            }
        }
        catch (OperationCanceledException)
        {
            NexusMessage = "连接已取消或超时，请稍后重试。";
            NexusMessageIsError = true;
        }
        catch (Exception ex)
        {
            NexusMessage = "连接 Nexus 失败：" + ex.Message;
            NexusMessageIsError = true;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private async Task DisconnectNexusAsync()
    {
        if (_connection is null)
        {
            return;
        }

        IsConnecting = true;
        NexusMessage = "正在断开…";
        NexusMessageIsError = false;
        try
        {
            await _connection.DisconnectAsync();
            _apiKeyMasked = false;
            _apiKeyInput = string.Empty;
            Raise(nameof(ApiKeyInput));
            Raise(nameof(IsApiKeyMasked));
            NexusMessage = "已删除本机保存的 API Key";
            NexusMessageIsError = false;
            UpdateNexusState();
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private void UpdateNexusState()
    {
        Raise(nameof(NexusConnected));
        Raise(nameof(NexusInvalid));
        Raise(nameof(NexusNotConnected));
        Raise(nameof(CanDisconnectNexus));
        Raise(nameof(NexusStateText));
        Raise(nameof(NexusAccountTier));
        Raise(nameof(NexusRateLimitText));
        Raise(nameof(HasNexusRateLimit));
        Raise(nameof(CanEditConnection));
        ConnectNexusCommand.RaiseCanExecuteChanged();
        DisconnectNexusCommand.RaiseCanExecuteChanged();
        RestoreApiKeyMask();
    }

    // ── 下载目录与 nxm ─────────────────────────────────────

    public string DownloadDirectoryText
    {
        get
        {
            var configured = _settings.DownloadDirectory;
            return string.IsNullOrWhiteSpace(configured)
                ? NexusServices.DefaultDownloadDirectory()
                : configured;
        }
    }

    internal string? SettingsReadError { get; set; }

    public bool NxmProtocolEnabled
    {
        get => _settings.NxmProtocolEnabled;
        set
        {
            if (_settings.NxmProtocolEnabled == value)
            {
                return;
            }

            if (SettingsReadError is { } reason)
            {
                NxmMessage = reason + " 恢复设置并重新启动后才能更改协议关联。";
                Raise(nameof(NxmProtocolEnabled));
                return;
            }

            if (value)
            {
                EnableNxm();
            }
            else
            {
                DisableNxm();
            }

            Raise(nameof(NxmProtocolEnabled));
            Raise(nameof(NxmStatusText));
            Raise(nameof(NxmHintText));
        }
    }

    /// <summary>收到 nxm 授权后自动下载并安装。</summary>
    public bool NxmAutoInstall
    {
        get => _settings.NxmAutoInstall;
        set
        {
            if (_settings.NxmAutoInstall == value)
            {
                return;
            }

            _settings.NxmAutoInstall = value;
            _persist();
            Raise(nameof(NxmAutoInstall));
            AutoInstallChanged?.Invoke();
        }
    }

    /// <summary>nxm 到达时把启动器切回前台。</summary>
    public bool NxmBringToFront
    {
        get => _settings.NxmBringToFront;
        set
        {
            if (_settings.NxmBringToFront == value)
            {
                return;
            }

            _settings.NxmBringToFront = value;
            _persist();
            Raise(nameof(NxmBringToFront));
        }
    }

    public string NxmStatusText
    {
        get
        {
            if (_nexus is null)
            {
                return string.Empty;
            }

            var status = _nexus.Registry.GetStatus(ExecutablePath());
            if (status.RegisteredToSelf)
            {
                return "当前由 ValleyKit 处理 nxm 链接。";
            }

            if (status.KeyExists && !string.IsNullOrWhiteSpace(status.CurrentCommand))
            {
                return "当前由其它程序处理：" + ShortenCommand(status.CurrentCommand);
            }

            return "当前没有程序注册 nxm 链接。";
        }
    }

    public string NxmHintText => _settings.NxmProtocolEnabled
        ? "关闭时会恢复注册前的处理程序；如果注册被其它程序占用，本程序不会覆盖。"
        : "默认开启。浏览器点「Mod Manager 下载」会交给本程序；关闭可恢复原处理程序。";

    private string _displayNxmMessage = string.Empty;

    public string? NxmMessage
    {
        get => _nxmMessage;
        private set
        {
            if (Set(ref _nxmMessage, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _displayNxmMessage = value;
                    Raise(nameof(DisplayNxmMessage));
                }
                Raise(nameof(HasNxmMessage));
            }
        }
    }

    public string DisplayNxmMessage => _displayNxmMessage;

    public bool HasNxmMessage => !string.IsNullOrWhiteSpace(_nxmMessage);

    public RelayCommand BrowseDownloadFolderCommand => _browseDownloadCommand ??= new RelayCommand(BrowseDownloadFolder);

    public RelayCommand OpenDownloadFolderCommand => _openDownloadCommand ??= new RelayCommand(OpenDownloadFolder);

    public RelayCommand RefreshNxmStatusCommand => _refreshNxmCommand ??= new RelayCommand(() =>
    {
        UpdateNxmState();
        NxmMessage = "已刷新。";
    });

    private RelayCommand? _browseDownloadCommand;
    private RelayCommand? _openDownloadCommand;
    private RelayCommand? _refreshNxmCommand;

    private void BrowseDownloadFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择下载文件保存目录",
            Multiselect = false,
        };

        var current = DownloadDirectoryText;
        if (Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _settings.DownloadDirectory = dialog.FolderName;
        _persist();
        if (_nexus is not null)
        {
            _nexus.Downloads.DownloadDirectory = dialog.FolderName;
        }

        Raise(nameof(DownloadDirectoryText));
        NxmMessage = "下载目录已更新。";
    }

    private void OpenDownloadFolder()
    {
        var path = DownloadDirectoryText;
        try
        {
            Directory.CreateDirectory(path);
            Open(path);
            NxmMessage = null;
        }
        catch (Exception ex)
        {
            NxmMessage = "打不开下载目录：" + ex.Message;
        }
    }

    private void EnableNxm()
    {
        if (_nexus is null)
        {
            return;
        }

        var exe = ExecutablePath();
        var change = _nexus.Registry.Enable(exe);
        if (!change.Success)
        {
            NxmMessage = change.Message;
            return;
        }

        _settings.NxmProtocolEnabled = true;
        _settings.NxmPreviousHandlerCommand = change.PreviousCommand;
        _persist();
        NxmMessage = change.PreviousCommand is null
            ? "已接管 nxm 链接。"
            : "已接管 nxm 链接，原处理程序已记录，关闭时可恢复。";
    }

    private void DisableNxm()
    {
        if (_nexus is null)
        {
            return;
        }

        var exe = ExecutablePath();
        var change = _nexus.Registry.Disable(_settings.NxmPreviousHandlerCommand, exe);
        if (!change.Success)
        {
            var status = _nexus.Registry.GetStatus(exe);
            if (status.KeyExists && !status.RegisteredToSelf)
            {
                _settings.NxmProtocolEnabled = false;
                _settings.NxmPreviousHandlerCommand = null;
                _persist();
                NxmMessage = "已关闭本程序的 nxm 接管设置（当前系统关联由其它程序持有，未作改动）。";
                return;
            }

            NxmMessage = change.Message;
            Raise(nameof(NxmProtocolEnabled));
            return;
        }

        _settings.NxmProtocolEnabled = false;
        _settings.NxmPreviousHandlerCommand = null;
        _persist();
        NxmMessage = change.PreviousCommand is null
            ? "已取消接管，nxm 链接不再由本程序处理。"
            : "已取消接管，并恢复了原来的处理程序。";
    }

    private void UpdateNxmState()
    {
        Raise(nameof(DownloadDirectoryText));
        Raise(nameof(NxmProtocolEnabled));
        Raise(nameof(NxmStatusText));
        Raise(nameof(NxmHintText));
    }

    private static string ExecutablePath()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            return path;
        }

        return Path.Combine(AppContext.BaseDirectory, "ValleyLauncher.App.exe");
    }

    private static string ShortenCommand(string command)
    {
        const int limit = 70;
        return command.Length <= limit ? command : command[..limit] + "…";
    }
}
