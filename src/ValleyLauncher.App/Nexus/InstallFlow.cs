using System.IO;
using System.Windows;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.App.Views;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.Nexus;

/// <summary>
/// 本地导入与 Nexus 下载共用安装计划，自动安装只提交无需额外确认的计划。
/// </summary>
public static class InstallFlow
{
    public static async Task<bool> RunArchivesAsync(Window? owner, ModsPageViewModel page, IReadOnlyList<string> archives)
    {
        var result = await page.ImportAsync(archives, plan => Confirm(owner, plan));
        if (!result.Success && result.Status != InstallStatus.Cancelled) Show(owner, result.Summary);
        return result.Success;
    }

    public static async Task<bool> RunDownloadAsync(Window? owner, ModsPageViewModel page,
        IModSourceStore sources, DownloadJob job)
    {
        var result = await InstallDownloadAsync(owner, page, sources, job, automatic: false);
        if (!result.Success && result.Status != InstallStatus.Cancelled) Show(owner, result.Summary);
        return result.Success;
    }

    public static async Task<(bool Success, string? Error)> RunDownloadAutomaticallyAsync(
        ModsPageViewModel page, IModSourceStore sources, DownloadJob job)
    {
        var result = await InstallDownloadAsync(null, page, sources, job, automatic: true);
        return (result.Success, result.Success ? null : result.Summary);
    }

    private static async Task<InstallResult> InstallDownloadAsync(Window? owner, ModsPageViewModel page,
        IModSourceStore sources, DownloadJob job, bool automatic)
    {
        if (string.IsNullOrWhiteSpace(job.FilePath) || !File.Exists(job.FilePath))
            return new InstallResult { Status = InstallStatus.Failed, Errors = ["下载文件不存在，可能被移走或删除了。"] };

        bool Preview(InstallPlan plan)
        {
            if (page.TasksPage?.DownloadTargetWarning(job) is not null)
                plan = plan with { Warnings = ["下载时的方案或游戏目录已变化，请确认要安装到当前方案。", .. plan.Warnings] };
            if (job.RequiresFileConfirmation)
                plan = plan with { Warnings = ["文件与找回记录不一致，请确认所选变体。", .. plan.Warnings] };
            return Confirm(owner, plan);
        }

        string? CheckTarget() => page.TasksPage is { } tasks
            ? tasks.AutoInstallBlockReason(job) : "无法确认下载目标，请手动安装。";
        return await page.ImportAsync([job.FilePath], automatic ? null : Preview,
            automatic ? CheckTarget : null, job.ExpectedUniqueId, result =>
            {
                RecordSources(sources, result, job);
                return sources.LastError;
            });
    }

    private static bool Confirm(Window? owner, InstallPlan plan)
    {
        var window = new InstallPlanWindow(plan);
        if (owner is not null)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        return window.ShowDialog() == true && window.Confirmed;
    }

    private static void RecordSources(IModSourceStore sources, InstallResult result, DownloadJob source)
    {
        var installedAt = DateTimeOffset.UtcNow;
        var records = result.Written
            .Where(item => !item.IsSkipped && !string.IsNullOrWhiteSpace(item.UniqueId))
            .Select(item => new ModSourceRecord(
                item.UniqueId,
                NexusConstants.GameDomain,
                source.ModId,
                source.FileId,
                string.IsNullOrWhiteSpace(source.FileName) ? Path.GetFileName(item.TargetFolder) : source.FileName,
                string.IsNullOrWhiteSpace(source.FileVersion) ? (item.Version ?? "未知") : source.FileVersion!,
                item.TargetFolder,
                installedAt))
            .ToList();

        if (records.Count > 0)
        {
            sources.Record(records);
        }
    }

    private static void Show(Window? owner, string message)
    {
        if (owner is not null)
        {
            MessageBox.Show(owner, message, "Valley Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(message, "Valley Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
