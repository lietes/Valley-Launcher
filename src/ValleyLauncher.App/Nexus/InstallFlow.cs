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
    /// <summary>Runs the preview for manually chosen archives. Returns true when the plan was executed.</summary>
    public static bool RunArchives(Window? owner, ModsPageViewModel page, IReadOnlyList<string> archives)
    {
        if (archives.Count == 0)
        {
            return false;
        }

        var plan = page.PrepareImport(archives, out var error);
        if (plan is null)
        {
            Show(owner, error ?? "没能从压缩包里读出模组。");
            return false;
        }

        return PreviewAndExecute(owner, page, plan, null, null);
    }

    /// <summary>Runs the preview for a finished download and records where the mod came from.</summary>
    public static bool RunDownload(
        Window? owner,
        ModsPageViewModel page,
        IModSourceStore sources,
        DownloadJob job)
    {
        if (string.IsNullOrWhiteSpace(job.FilePath) || !File.Exists(job.FilePath))
        {
            Show(owner, "下载文件不存在，可能被移走或删除了。");
            return false;
        }

        var plan = page.PrepareImport([job.FilePath], out var error);
        if (plan is null)
        {
            Show(owner, error ?? "没能从压缩包里读出模组。");
            return false;
        }

        var request = new NexusDownloadRequest(
            job.ModId,
            job.FileId,
            job.ModName,
            job.FileName,
            job.FileVersion,
            job.Category,
            job.ExpectedBytes,
            job.Extension);
        return PreviewAndExecute(owner, page, plan, sources, request);
    }

    /// <summary>
    /// 自动安装：跳过预览窗口，直接把下载好的压缩包安装到 Mods。
    /// 只在用户开启「下载后自动安装」时使用。
    /// </summary>
    public static (bool Success, string? Error) RunDownloadAutomatically(
        ModsPageViewModel page,
        IModSourceStore sources,
        DownloadJob job)
    {
        if (string.IsNullOrWhiteSpace(job.FilePath) || !File.Exists(job.FilePath))
        {
            return (false, "下载文件不存在，可能被移走或删除了。");
        }

        var plan = page.PrepareImport([job.FilePath], out var error);
        if (plan is null)
        {
            return (false, error ?? "没能从压缩包里读出模组。");
        }

        if (!plan.HasAnythingToInstall || plan.SkipCount > 0 || plan.HasMissingPrerequisites)
        {
            var reason = plan.Items.FirstOrDefault(i => i.IsSkipped)?.Note ?? plan.DependencyText;
            var message = plan.HasAnythingToInstall
                ? $"请手动确认安装。{reason}" : $"没有可安装的模组。{reason}";
            page.CancelImport(plan);
            page.ShowFailure(message);
            return (false, message);
        }

        var result = page.ApplyImport(plan);
        var request = new NexusDownloadRequest(
            job.ModId,
            job.FileId,
            job.ModName,
            job.FileName,
            job.FileVersion,
            job.Category,
            job.ExpectedBytes,
            job.Extension);
        RecordSources(sources, result, request);
        return (result.Success, result.Success ? null : result.Summary);
    }

    private static bool PreviewAndExecute(
        Window? owner,
        ModsPageViewModel page,
        InstallPlan plan,
        IModSourceStore? sources,
        NexusDownloadRequest? source)
    {
        var window = new InstallPlanWindow(plan);
        if (owner is not null)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        try
        {
            if (window.ShowDialog() != true || !window.Confirmed)
            {
                page.CancelImport(plan);
                return false;
            }
        }
        catch
        {
            page.CancelImport(plan);
            throw;
        }

        var result = page.ApplyImport(plan);
        if (sources is not null && source is not null)
            RecordSources(sources, result, source);
        if (!result.Success) Show(owner, result.Summary);
        return result.Success;
    }

    private static void RecordSources(IModSourceStore sources, InstallResult result, NexusDownloadRequest source)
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
