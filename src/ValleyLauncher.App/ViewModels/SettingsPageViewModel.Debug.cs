using System.IO;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Infrastructure.Downloads;
using ValleyLauncher.Infrastructure.Nexus;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.App.ViewModels;

public sealed partial class SettingsPageViewModel
{
    private bool _developerToolsUnlocked;
    private bool _advancedExpanded;
    public bool AdvancedExpanded
    {
        get => _advancedExpanded;
        set => Set(ref _advancedExpanded, value);
    }
    internal bool RevealDebugTools { get; set; }

    private readonly Queue<long> _clicks = new();
    public bool DeveloperToolsVisible => _developerToolsUnlocked || DebugMode;
    internal Func<string>? DiagnosticReport { get; set; }

    internal bool RegisterSettingsClick()
    {
        if (DeveloperToolsVisible) return false;
        long now = Environment.TickCount64;
        while (_clicks.Count > 0 && now - _clicks.Peek() > 3000) _clicks.Dequeue();
        _clicks.Enqueue(now);
        if (_clicks.Count < 10) return false;
        UnlockDeveloperTools();
        return true;
    }

    internal void UnlockDeveloperTools()
    {
        _clicks.Clear();
        _developerToolsUnlocked = true;
        RevealDebugTools = true;
        if (SettingsReadError == null) DebugMode = true;
        Raise(nameof(DeveloperToolsVisible));
        AdvancedExpanded = true;
    }

    internal async Task<string> RunDataToolAsync(string operation)
    {
        if (!DebugMode) return "调试模式未开启";
        switch (operation)
        {
            case "cache" when _nexus?.Images is HttpImageCache images:
                var count = await Task.Run(images.ClearCachedImages);
                return $"已清理 {count} 个缓存文件";
            case "queue" when _nexus?.Downloads is DownloadQueue queue:
                if (ImportInProgress?.Invoke() == true) return "请等待安装结束";
                return queue.ResetIdleQueue() ?? "已重置下载队列";
            case "settings":
                if (SettingsReadError is not null) return SettingsReadError;
                if (_updatingSmapi || _checkingSmapi || ImportInProgress?.Invoke() == true)
                    return "请等待当前任务结束";
                return ResetPreferences();
            default: return "当前环境不可用";
        }
    }

    private string ResetPreferences()
    {
        var previous = _settings.Clone();
        var defaults = SettingsStore.DistributionDefaults();
        void Apply(AppSettings from)
        {
            _settings.Layout = from.Layout;
            _settings.Theme = from.Theme;
            _settings.Palette = from.Palette;
            _settings.Background = from.Background;
            _settings.StartupIntro = from.StartupIntro;
            _settings.ClassicSidebar = from.ClassicSidebar;
            _settings.ModFolderView = from.ModFolderView;
            _settings.FoldSingleModFolders = from.FoldSingleModFolders;
            _settings.ExperimentalParseRequirementNotes = from.ExperimentalParseRequirementNotes;
            _settings.NxmAutoInstall = from.NxmAutoInstall;
            _settings.NxmBringToFront = from.NxmBringToFront;
            _settings.InstallNoticeAccepted = from.InstallNoticeAccepted;
        }
        Apply(defaults);
        _persist();
        if (PersistenceError?.Invoke() is { } error) { Apply(previous); return error; }
        FolderPreferenceChanged?.Invoke();
        ExperimentalFeatureChanged?.Invoke();
        AutoInstallChanged?.Invoke();
        _theme.Apply();
        _refresh();
        foreach (var name in new[] { nameof(LayoutIndex), nameof(PaletteIndex), nameof(ThemeIndex), nameof(IsDarkMode),
            nameof(BackgroundIndex), nameof(StartupIntroIndex), nameof(StartupIntroHint), nameof(HasStartupIntroHint),
            nameof(CanDebugSelection), nameof(PreviewIntroHint), nameof(ClassicSidebar), nameof(FoldSingleModFolders),
            nameof(ExperimentalParseRequirementNotes), nameof(NxmAutoInstall), nameof(NxmBringToFront) })
            Raise(name);
        return "已恢复默认偏好";
    }

    internal async Task ExportDiagnosticLogAsync(string path)
    {
        if (!DebugMode || DiagnosticReport == null) throw new InvalidOperationException("诊断未就绪");
        var summary = DiagnosticReport();
        var log = Path.Combine(_dataDirectory,"launch.log");
        await Task.Run(() =>
        {
            var events = TasksPageViewModel.ReadSharedLines(log).Where(TasksPageViewModel.IsTimestampedLogLine)
                .TakeLast(120).Select(line =>
                {
                    var end = line.IndexOf(']');
                    if (end <= 0 || !DateTime.TryParse(line[1..end],out var time)) return null;
                    var body = line[(end+1)..].TrimStart();
                    var label = new[] { "已启动", "启动前", "游戏已经在运行", "拒绝启动", "启动失败" }
                        .FirstOrDefault(s => body.StartsWith(s, StringComparison.Ordinal)) ?? "其他事件";
                    return $"[{time:yyyy-MM-dd HH:mm:ss}] {label}";
                }).Where(s=>s!=null);
            File.WriteAllText(path,summary + Environment.NewLine + "启动记录（已脱敏）" + Environment.NewLine +
                string.Join(Environment.NewLine, events));
        });
    }
}
