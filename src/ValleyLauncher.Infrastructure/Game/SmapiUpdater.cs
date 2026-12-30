using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ValleyLauncher.Core.Game;

namespace ValleyLauncher.Infrastructure.Game;

/// <summary>
/// SMAPI 检查更新与一键安装/升级服务：
/// 1) 优先走 github.com/releases/latest 的 302 跳转拿最新版本号，避免公共代理撞 api.github.com 60/h 限频；
/// 2) 流式下载官方安装包 → 安全解压校验防穿越 → 调用官方 SMAPI.Installer.exe --no-prompt --install 静默完成升级；
/// 3) 自动检测目录写权限（受保护目录如 Program Files 自动走 UAC 提权）并在结束/取消后清理暂存文件。
/// </summary>
public sealed partial class SmapiUpdater : ISmapiUpdater
{
    private const string LatestWebUrl = "https://github.com/Pathoschild/SMAPI/releases/latest";
    private const string LatestApiUrl = "https://api.github.com/repos/Pathoschild/SMAPI/releases/latest";
    private const string UserAgent = "ValleyLauncher/0.1";
    private const int ErrorCancelledWin32 = 1223;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    private readonly IGameLocator _locator;
    private readonly string _stagingRoot;
    private readonly Func<HttpMessageHandler>? _handlerFactory;
    private string? _cachedLatestTag;
    private DateTimeOffset _cachedLatestAt;

    public SmapiUpdater(IGameLocator locator, string stagingRoot, Func<HttpMessageHandler>? handlerFactory = null)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _stagingRoot = stagingRoot ?? throw new ArgumentNullException(nameof(stagingRoot));
        _handlerFactory = handlerFactory;
    }

    public static string? TryParseReleaseTagFromUrl(Uri? location)
    {
        if (location is null) return null;
        var raw = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        var q = raw.IndexOfAny(['?', '#']);
        if (q >= 0) raw = raw[..q];

        const string marker = "/releases/tag/";
        var idx = raw.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var tag = Uri.UnescapeDataString(raw[(idx + marker.Length)..]).Trim('/').TrimStart('v', 'V').Trim();
        return IsSafeVersionTag(tag) ? tag : null;
    }

    public static bool IsSafeVersionTag(string? tag)
        => !string.IsNullOrWhiteSpace(tag)
           && tag.Length <= 40
           && !tag.Contains("..", StringComparison.Ordinal)
           && SafeTagRegex().IsMatch(tag);

    public static string BuildInstallerZipUrl(string version)
    {
        if (!IsSafeVersionTag(version))
        {
            throw new ArgumentException("版本号格式无效。", nameof(version));
        }

        var escaped = Uri.EscapeDataString(version);
        return $"https://github.com/Pathoschild/SMAPI/releases/download/{escaped}/SMAPI-{escaped}-installer.zip";
    }

    public static string BuildReleasePageUrl(string? version = null)
        => IsSafeVersionTag(version)
            ? $"https://github.com/Pathoschild/SMAPI/releases/tag/{Uri.EscapeDataString(version!)}"
            : LatestWebUrl;

    public async Task<SmapiCheckResult> CheckLatestAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_cachedLatestTag)
            && DateTimeOffset.UtcNow - _cachedLatestAt < CacheTtl)
        {
            return new SmapiCheckResult(true, _cachedLatestTag, null);
        }

        string? tag = null;
        Exception? redirectError = null;

        try
        {
            using var handler = CreateHandler(allowAutoRedirect: false);
            using var webHttp = CreateClient(handler, TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Head, LatestWebUrl);
            using var webRes = await webHttp.SendAsync(req, ct).ConfigureAwait(false);
            tag = TryParseReleaseTagFromUrl(webRes.Headers.Location)
                ?? TryParseReleaseTagFromUrl(webRes.RequestMessage?.RequestUri);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            redirectError = ex;
        }

        if (string.IsNullOrWhiteSpace(tag))
        {
            try
            {
                using var handler = CreateHandler(allowAutoRedirect: true);
                using var apiHttp = CreateClient(handler, TimeSpan.FromSeconds(8));
                using var response = await apiHttp.GetAsync(LatestApiUrl, ct).ConfigureAwait(false);
                var rateLimited = response.StatusCode == HttpStatusCode.TooManyRequests
                    || response.StatusCode == HttpStatusCode.Forbidden
                        && (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")
                            || response.ReasonPhrase?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true);
                if (rateLimited)
                {
                    var msg = redirectError is OperationCanceledException
                        ? "检查超时，请稍后重试"
                        : "检查失败，GitHub 请求已达上限，请稍后重试";
                    return new SmapiCheckResult(false, null, msg, RateLimited: true);
                }

                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                var rawTag = doc.RootElement.TryGetProperty("tag_name", out var t)
                    ? t.GetString()?.TrimStart('v', 'V').Trim()
                    : null;
                tag = IsSafeVersionTag(rawTag) ? rawTag : null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new SmapiCheckResult(false, null, DescribeNetworkError("检查", ex));
            }
        }

        if (string.IsNullOrWhiteSpace(tag))
        {
            return new SmapiCheckResult(false, null, "检查失败，未获取到版本号");
        }

        _cachedLatestTag = tag;
        _cachedLatestAt = DateTimeOffset.UtcNow;
        return new SmapiCheckResult(true, tag, null);
    }

    public async Task<SmapiInstallResult> InstallOrUpdateAsync(
        string gamePath,
        string version,
        IProgress<SmapiUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!IsSafeVersionTag(version))
        {
            return new SmapiInstallResult(false, null, "版本号无效，无法下载安装包。", CanOpenDownloadPage: true);
        }

        var game = _locator.Inspect(gamePath);
        if (!game.IsValid || string.IsNullOrWhiteSpace(game.GamePath))
        {
            return new SmapiInstallResult(false, null, "请先设置有效的星露谷游戏目录。");
        }

        var targetGamePath = game.GamePath;
        var stageDir = Path.Combine(_stagingRoot, $"smapi-{version}-{Guid.NewGuid():N}");
        var zipPartPath = Path.Combine(stageDir, $"SMAPI-{version}-installer.zip.part");
        var zipPath = Path.Combine(stageDir, $"SMAPI-{version}-installer.zip");
        var extractDir = Path.Combine(stageDir, "extracted");

        try
        {
            Directory.CreateDirectory(stageDir);

            // 1) 下载官方安装包（统一总进度 0% → 70%）
            progress?.Report(new SmapiUpdateProgress(SmapiUpdatePhase.Downloading, 0, $"正在下载 SMAPI {version}…"));
            await DownloadZipAsync(BuildInstallerZipUrl(version), zipPartPath, zipPath, version, progress, ct)
                .ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            // 2) 安全解压校验（统一总进度 70% → 82%）
            progress?.Report(new SmapiUpdateProgress(SmapiUpdatePhase.Extracting, 70, "正在解压安装包…"));
            ExtractArchiveSafely(zipPath, extractDir, progress, ct);

            var located = FindWindowsInstaller(extractDir);
            if (located is null)
            {
                return new SmapiInstallResult(
                    false,
                    null,
                    "安装包中未找到 Windows 安装程序（可能被安全软件拦截）。",
                    CanOpenDownloadPage: true);
            }

            // 3) 写入前对现有 SMAPI 核心文件做轻量快照备份（82% → 85%，不碰用户第三方模组）
            SmapiBackupSnapshot? backup = null;
            var writable = CanWriteDirectory(targetGamePath);
            if (writable)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new SmapiUpdateProgress(SmapiUpdatePhase.BackingUp, 84, "正在备份原 SMAPI 文件…"));
                try
                {
                    backup = CreateBackup(targetGamePath, Path.Combine(stageDir, "backup"), game.SmapiVersion);
                }
                catch
                {
                    backup = null;
                }
            }

            // 4) 静默执行官方安装器（85% → 98%，实测约 1–3 秒）：
            //    必须走 UseShellExecute=true + Hidden 以保留真实隐藏控制台缓冲，避免官方安装器里的 Console.Clear() 报句柄无效而卡死。
            progress?.Report(new SmapiUpdateProgress(
                SmapiUpdatePhase.Installing,
                writable ? 88 : null,
                writable ? $"正在写入 SMAPI {version}…" : $"正在请求管理员授权并安装 SMAPI {version}…"));
            var run = await RunInstallerAsync(located.Value.ExePath, located.Value.WorkingDirectory, targetGamePath, writable)
                .ConfigureAwait(false);

            if (run.Cancelled)
            {
                return new SmapiInstallResult(false, null, "已取消管理员授权，未改动游戏文件。", Cancelled: true);
            }

            if (run.TimedOut)
            {
                var rollbackNote = TryRestoreBackupNote(backup, targetGamePath);
                var msg = string.IsNullOrWhiteSpace(rollbackNote)
                    ? "SMAPI 安装程序响应超时，已中止。"
                    : $"SMAPI 安装程序响应超时（{rollbackNote}）。";
                return new SmapiInstallResult(false, null, msg, CanOpenDownloadPage: true);
            }

            if (run.ExitCode != 0)
            {
                var rollbackNote = TryRestoreBackupNote(backup, targetGamePath);
                var detail = ExtractConciseFailure(run.Output, run.Error);
                var suffix = string.IsNullOrWhiteSpace(detail)
                    ? $"退出代码 {run.ExitCode}"
                    : detail;
                var msg = string.IsNullOrWhiteSpace(rollbackNote)
                    ? $"安装失败：{suffix}"
                    : $"安装失败（{rollbackNote}）：{suffix}";
                return new SmapiInstallResult(false, null, msg, CanOpenDownloadPage: true);
            }

            // 5) 安装完成后重新探测实际版本（99% → 100%）并校验版本确实升级到位
            progress?.Report(new SmapiUpdateProgress(SmapiUpdatePhase.Installing, 99, "正在校验安装结果…"));
            var after = _locator.Inspect(targetGamePath);
            if (!after.HasSmapi)
            {
                var rollbackNote = TryRestoreBackupNote(backup, targetGamePath);
                var msg = string.IsNullOrWhiteSpace(rollbackNote)
                    ? "安装程序已结束，但游戏目录中未检测到 SMAPI。"
                    : $"安装后未检测到有效 SMAPI（{rollbackNote}）。";
                return new SmapiInstallResult(
                    false,
                    null,
                    msg,
                    CanOpenDownloadPage: true);
            }

            if (ValleyLauncher.Core.Models.SemanticVersion.TryParse(version, out var expectedVer)
                && ValleyLauncher.Core.Models.SemanticVersion.TryParse(after.SmapiVersion, out var actualVer)
                && actualVer < expectedVer)
            {
                var rollbackNote = TryRestoreBackupNote(backup, targetGamePath);
                var msg = string.IsNullOrWhiteSpace(rollbackNote)
                    ? $"安装程序未完成升级（当前仍为 {after.SmapiVersion}，可能游戏版本不兼容）。"
                    : $"安装程序未完成升级（当前仍为 {after.SmapiVersion}，{rollbackNote}）。";
                return new SmapiInstallResult(false, null, msg, CanOpenDownloadPage: true);
            }

            var installed = after.SmapiVersion ?? version;
            progress?.Report(new SmapiUpdateProgress(SmapiUpdatePhase.Done, 100, $"已更新至 {installed}"));
            return new SmapiInstallResult(true, installed, $"已更新至 {installed}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new SmapiInstallResult(false, null, "已取消更新。", Cancelled: true);
        }
        catch (InvalidDataException)
        {
            return new SmapiInstallResult(
                false,
                null,
                "下载的安装包不完整或已损坏，请重试或手动下载。",
                CanOpenDownloadPage: true);
        }
        catch (Exception ex)
        {
            return new SmapiInstallResult(
                false,
                null,
                DescribeNetworkError("下载或安装", ex),
                CanOpenDownloadPage: true);
        }
        finally
        {
            CleanupDirectoryBestEffort(stageDir);
        }
    }

    public static void ExtractArchiveSafely(string zipPath, string destinationDir, CancellationToken ct = default)
        => ExtractArchiveSafely(zipPath, destinationDir, progress: null, ct);

    public static void ExtractArchiveSafely(
        string zipPath,
        string destinationDir,
        IProgress<SmapiUpdateProgress>? progress,
        CancellationToken ct = default)
    {
        ValidateZipMagic(zipPath);
        Directory.CreateDirectory(destinationDir);
        var fullRoot = Path.GetFullPath(destinationDir);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        using var archive = ZipFile.OpenRead(zipPath);
        var total = Math.Max(1, archive.Entries.Count);
        var processed = 0;
        var lastExtractPct = -1;
        var lastReport = Stopwatch.StartNew();

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();

            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(normalized))
            {
                processed++;
                continue;
            }

            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => s is "." or ".."))
            {
                throw new InvalidDataException($"安装包包含非法路径：{entry.FullName}");
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(segments)));
            if (!targetPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"安装包路径越界：{entry.FullName}");
            }

            if (normalized.EndsWith('/'))
            {
                Directory.CreateDirectory(targetPath);
            }
            else
            {
                var parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                entry.ExtractToFile(targetPath, overwrite: true);
            }

            processed++;
            if (progress is not null)
            {
                var extractPct = (int)Math.Clamp(processed * 100L / total, 0, 100);
                if (extractPct != lastExtractPct && (extractPct == 100 || lastReport.ElapsedMilliseconds >= 70))
                {
                    lastExtractPct = extractPct;
                    lastReport.Restart();
                    var overall = 70 + (int)Math.Clamp(processed * 12L / total, 0, 12);
                    progress.Report(new SmapiUpdateProgress(
                        SmapiUpdatePhase.Extracting,
                        overall,
                        $"正在解压安装包 · {extractPct}%"));
                }
            }
        }
    }

    /// <summary>将 SMAPI 官方安装器 stdout 的实时日志行映射为中文步骤与阶段进度（85–98%）。</summary>
    public static (int Percent, string Message)? TryMapInstallerStep(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var text = line.Trim();

        if (text.Contains("Removing previous SMAPI", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Removing SMAPI", StringComparison.OrdinalIgnoreCase))
        {
            return (88, "正在清理旧版 SMAPI 文件…");
        }

        if (text.Contains("Adding SMAPI files", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Safely replacing game launcher", StringComparison.OrdinalIgnoreCase))
        {
            return (92, "正在写入 SMAPI 核心文件…");
        }

        if (text.Contains("Creating mods directory", StringComparison.OrdinalIgnoreCase))
        {
            return (95, "正在检查 Mods 目录…");
        }

        if (text.Contains("Adding bundled mods", StringComparison.OrdinalIgnoreCase)
            || text.Contains("adding ConsoleCommands", StringComparison.OrdinalIgnoreCase)
            || text.Contains("adding SaveBackup", StringComparison.OrdinalIgnoreCase))
        {
            return (97, "正在更新内置模组…");
        }

        return null;
    }

    public static (string ExePath, string WorkingDirectory)? FindWindowsInstaller(string extractDir)
    {
        if (!Directory.Exists(extractDir))
        {
            return null;
        }

        foreach (var exe in Directory.EnumerateFiles(extractDir, "SMAPI.Installer.exe", SearchOption.AllDirectories))
        {
            var winDir = Path.GetDirectoryName(exe);
            if (string.IsNullOrEmpty(winDir))
            {
                continue;
            }

            var dll = Path.Combine(winDir, "SMAPI.Installer.dll");
            if (!File.Exists(dll))
            {
                continue;
            }

            // 官方 install on Windows.bat 从 internal 的上级目录启动 internal\windows\SMAPI.Installer.exe
            var internalDir = Directory.GetParent(winDir);
            var workingDir = internalDir is not null
                             && string.Equals(internalDir.Name, "internal", StringComparison.OrdinalIgnoreCase)
                             && internalDir.Parent is not null
                ? internalDir.Parent.FullName
                : winDir;

            return (exe, workingDir);
        }

        return null;
    }

    internal static string? ExtractConciseFailure(string stdout, string stderr)
    {
        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr + "\n" + stdout;
        if (string.IsNullOrWhiteSpace(combined))
        {
            return null;
        }

        var lines = combined
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var hit = lines.FirstOrDefault(l =>
            l.Contains("error", StringComparison.OrdinalIgnoreCase)
            || l.Contains("oops", StringComparison.OrdinalIgnoreCase)
            || l.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || l.Contains("doesn't seem to", StringComparison.OrdinalIgnoreCase)
            || l.Contains("access", StringComparison.OrdinalIgnoreCase)
            || l.Contains("need", StringComparison.OrdinalIgnoreCase));

        var chosen = hit ?? lines.LastOrDefault();
        if (string.IsNullOrWhiteSpace(chosen))
        {
            return null;
        }

        return chosen.Length > 140 ? chosen[..140] + "…" : chosen;
    }

    private async Task DownloadZipAsync(
        string url,
        string partPath,
        string finalPath,
        string version,
        IProgress<SmapiUpdateProgress>? progress,
        CancellationToken ct)
    {
        using var handler = CreateHandler(allowAutoRedirect: true, disableDecompression: true);
        using var http = CreateClient(handler, TimeSpan.FromMinutes(3));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using (var remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var local = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long received = 0;
            var lastReport = Stopwatch.StartNew();
            var lastPercent = -1;

            while (true)
            {
                var read = await remote.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;

                if (totalBytes is > 0)
                {
                    var pct = (int)Math.Clamp(received * 100L / totalBytes.Value, 0, 100);
                    if (pct != lastPercent && (pct == 100 || lastReport.ElapsedMilliseconds >= 80))
                    {
                        lastPercent = pct;
                        lastReport.Restart();
                        var overall = (int)Math.Clamp(received * 70L / totalBytes.Value, 0, 70);
                        progress?.Report(new SmapiUpdateProgress(
                            SmapiUpdatePhase.Downloading,
                            overall,
                            $"正在下载 SMAPI {version} · {pct}%"));
                    }
                }
                else if (lastReport.ElapsedMilliseconds >= 160)
                {
                    lastReport.Restart();
                    var mb = received / (1024d * 1024d);
                    progress?.Report(new SmapiUpdateProgress(
                        SmapiUpdatePhase.Downloading,
                        null,
                        $"正在下载 SMAPI {version} · {mb:0.0} MB"));
                }
            }
        }

        if (File.Exists(finalPath))
        {
            File.Delete(finalPath);
        }
        File.Move(partPath, finalPath);
    }

    public sealed record SmapiBackupSnapshot(
        string BackupRoot,
        string? PreviousVersion,
        bool HadExistingFiles,
        IReadOnlyList<string> BackedUpRootFiles,
        IReadOnlyList<string> BackedUpRelativeDirs);

    private static readonly string[] BuiltInSmapiDirs =
    [
        "smapi-internal",
        Path.Combine("Mods", "ConsoleCommands"),
        Path.Combine("Mods", "SaveBackup")
    ];

    /// <summary>备份游戏目录内现有 SMAPI 核心文件与官方内置模组，绝不触碰用户第三方模组。</summary>
    public static SmapiBackupSnapshot CreateBackup(string gamePath, string backupRoot, string? previousVersion = null)
    {
        var fullGame = Path.GetFullPath(gamePath);
        Directory.CreateDirectory(backupRoot);
        var filesDir = Path.Combine(backupRoot, "files");
        var dirsDir = Path.Combine(backupRoot, "dirs");

        var backedUpFiles = new List<string>();
        foreach (var file in Directory.EnumerateFiles(fullGame, "StardewModdingAPI.*", SearchOption.TopDirectoryOnly))
        {
            Directory.CreateDirectory(filesDir);
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(filesDir, name), overwrite: true);
            backedUpFiles.Add(name);
        }

        var backedUpDirs = new List<string>();
        foreach (var relDir in BuiltInSmapiDirs)
        {
            var src = Path.Combine(fullGame, relDir);
            if (!Directory.Exists(src)) continue;
            CopyDirectoryRecursive(src, Path.Combine(dirsDir, relDir));
            backedUpDirs.Add(relDir);
        }

        return new SmapiBackupSnapshot(
            backupRoot,
            previousVersion,
            HadExistingFiles: backedUpFiles.Count > 0 || backedUpDirs.Count > 0,
            backedUpFiles,
            backedUpDirs);
    }

    /// <summary>安装失败时把快照精准还原回游戏目录，并清理本次安装留下的残缺 SMAPI 核心文件。</summary>
    public static (bool Restored, string Note) RestoreBackup(SmapiBackupSnapshot snapshot, string gamePath)
    {
        var fullGame = Path.GetFullPath(gamePath);
        var filesDir = Path.Combine(snapshot.BackupRoot, "files");
        var dirsDir = Path.Combine(snapshot.BackupRoot, "dirs");

        // 先清掉本次安装可能产生的残缺/多余 StardewModdingAPI.* 文件
        foreach (var file in Directory.EnumerateFiles(fullGame, "StardewModdingAPI.*", SearchOption.TopDirectoryOnly))
        {
            File.Delete(file);
        }

        foreach (var name in snapshot.BackedUpRootFiles)
        {
            var src = Path.Combine(filesDir, name);
            if (File.Exists(src))
            {
                File.Copy(src, Path.Combine(fullGame, name), overwrite: true);
            }
        }

        foreach (var relDir in BuiltInSmapiDirs)
        {
            var dst = Path.Combine(fullGame, relDir);
            var wasBackedUp = snapshot.BackedUpRelativeDirs.Contains(relDir, StringComparer.OrdinalIgnoreCase);
            if (wasBackedUp)
            {
                if (Directory.Exists(dst)) Directory.Delete(dst, recursive: true);
                var src = Path.Combine(dirsDir, relDir);
                if (Directory.Exists(src)) CopyDirectoryRecursive(src, dst);
            }
            else if (!snapshot.HadExistingFiles && string.Equals(relDir, "smapi-internal", StringComparison.OrdinalIgnoreCase) && Directory.Exists(dst))
            {
                Directory.Delete(dst, recursive: true);
            }
        }

        var note = snapshot.HadExistingFiles
            ? (string.IsNullOrWhiteSpace(snapshot.PreviousVersion) ? "已自动恢复原 SMAPI" : $"已自动恢复原 SMAPI {snapshot.PreviousVersion}")
            : "已自动清理安装残留";
        return (true, note);
    }

    /// <summary>在隔离临时目录内实测“快照备份 → 模拟中途写坏 → 自动回滚恢复”，绝不触碰真实游戏目录。</summary>
    public static (bool Passed, string Summary) RunRollbackSelfTest(string stagingRoot)
    {
        var sandbox = Path.Combine(stagingRoot, $"rollback-selftest-{Guid.NewGuid():N}");
        var fakeGame = Path.Combine(sandbox, "game");
        var backupDir = Path.Combine(sandbox, "backup");
        try
        {
            var smapiInternal = Directory.CreateDirectory(Path.Combine(fakeGame, "smapi-internal")).FullName;
            var userModDir = Directory.CreateDirectory(Path.Combine(fakeGame, "Mods", "MyUserMod")).FullName;
            var builtinModDir = Directory.CreateDirectory(Path.Combine(fakeGame, "Mods", "ConsoleCommands")).FullName;

            File.WriteAllText(Path.Combine(fakeGame, "Stardew Valley.exe"), "VANILLA");
            File.WriteAllText(Path.Combine(fakeGame, "StardewModdingAPI.dll"), "ORIGINAL_4.3.2");
            File.WriteAllText(Path.Combine(smapiInternal, "core.dat"), "ORIGINAL_INTERNAL");
            File.WriteAllText(Path.Combine(builtinModDir, "manifest.json"), "ORIGINAL_BUILTIN");
            File.WriteAllText(Path.Combine(userModDir, "manifest.json"), "USER_MOD_KEEP");

            var snapshot = CreateBackup(fakeGame, backupDir, "4.3.2");

            // 模拟安装写到一半崩掉：核心 DLL 被写坏、内部目录被删、留了半成品文件
            File.WriteAllText(Path.Combine(fakeGame, "StardewModdingAPI.dll"), "CORRUPTED_HALF_WRITE");
            File.WriteAllText(Path.Combine(fakeGame, "StardewModdingAPI.partial.tmp"), "LEFTOVER");
            Directory.Delete(smapiInternal, recursive: true);
            File.WriteAllText(Path.Combine(builtinModDir, "manifest.json"), "BROKEN_BUILTIN");

            var (restored, note) = RestoreBackup(snapshot, fakeGame);
            var ok = restored
                     && File.ReadAllText(Path.Combine(fakeGame, "StardewModdingAPI.dll")) == "ORIGINAL_4.3.2"
                     && File.ReadAllText(Path.Combine(fakeGame, "smapi-internal", "core.dat")) == "ORIGINAL_INTERNAL"
                     && File.ReadAllText(Path.Combine(fakeGame, "Mods", "ConsoleCommands", "manifest.json")) == "ORIGINAL_BUILTIN"
                     && File.ReadAllText(Path.Combine(fakeGame, "Mods", "MyUserMod", "manifest.json")) == "USER_MOD_KEEP"
                     && !File.Exists(Path.Combine(fakeGame, "StardewModdingAPI.partial.tmp"));

            return ok
                ? (true, $"隔离沙箱自检通过（{note}，第三方模组完好）")
                : (false, "隔离沙箱回滚校验未通过");
        }
        catch (Exception ex)
        {
            return (false, $"隔离沙箱自检异常：{ex.Message}");
        }
        finally
        {
            CleanupDirectoryBestEffort(sandbox);
        }
    }

    private static string? TryRestoreBackupNote(SmapiBackupSnapshot? backup, string gamePath)
    {
        if (backup is null) return null;
        try
        {
            var (_, note) = RestoreBackup(backup, gamePath);
            return note;
        }
        catch
        {
            return "自动回滚未完成，可重新点击更新修复";
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectoryRecursive(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
        }
    }

    private static readonly TimeSpan InstallerTimeout = TimeSpan.FromSeconds(45);

    private static async Task<(int ExitCode, string Output, string Error, bool Cancelled, bool TimedOut)> RunInstallerAsync(
        string exePath,
        string workingDirectory,
        string gamePath,
        bool writable)
    {
        var normalizedGamePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath));
        var escapedPath = normalizedGamePath.Replace("\"", "\\\"");

        // 统一使用 UseShellExecute=true + WindowStyle.Hidden：
        // SMAPI 官方安装器即使带 --no-prompt 也会无条件调用 Console.Clear()；
        // 若重定向 stdout 管道会触发 IOException 并掉入官方 catch 的 Console.ReadKey() 永久挂起。
        // ShellExecute+Hidden 会为子进程分配真实隐藏控制台缓冲区，实测 ~1.3 秒完成，且无黑框闪烁。
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDirectory,
            Arguments = $"--no-prompt --install --game-path \"{escapedPath}\"",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (!writable)
        {
            psi.Verb = "runas";
        }

        try
        {
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动 SMAPI 安装程序。");

            using var timeoutCts = new CancellationTokenSource(InstallerTimeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                return (process.ExitCode, string.Empty, string.Empty, false, false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // 提权进程可能无法跨权限强杀，忽略并走超时报错返回
                }

                return (-1, string.Empty, string.Empty, false, true);
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledWin32)
        {
            return (-1, string.Empty, string.Empty, true, false);
        }
    }

    private static bool CanWriteDirectory(string directory)
    {
        var probe = Path.Combine(directory, $".vl-smapi-write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            return false;
        }
    }

    private static void ValidateZipMagic(string zipPath)
    {
        using var fs = File.OpenRead(zipPath);
        Span<byte> header = stackalloc byte[4];
        if (fs.Read(header) < 4 || header[0] != (byte)'P' || header[1] != (byte)'K')
        {
            throw new InvalidDataException("下载文件不是有效的 ZIP 压缩包。");
        }
    }

    private HttpMessageHandler CreateHandler(bool allowAutoRedirect, bool disableDecompression = false)
    {
        if (_handlerFactory is not null)
        {
            return _handlerFactory();
        }

        var handler = new HttpClientHandler { AllowAutoRedirect = allowAutoRedirect };
        if (disableDecompression)
        {
            handler.AutomaticDecompression = DecompressionMethods.None;
        }
        return handler;
    }

    private static HttpClient CreateClient(HttpMessageHandler handler, TimeSpan timeout)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    private static string DescribeNetworkError(string action, Exception ex) => ex switch
    {
        OperationCanceledException => $"{action}超时，请稍后重试",
        HttpRequestException { StatusCode: { } status } => $"{action}失败，GitHub 返回 {(int)status}",
        HttpRequestException => $"{action}失败，无法连接 GitHub",
        Win32Exception win32 => $"{action}失败：{win32.Message}",
        _ => $"{action}失败：{ex.Message}"
    };

    private static void CleanupDirectoryBestEffort(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 暂存目录若被安全软件短暂占用，忽略清理异常，不影响安装结果。
        }
    }

    [GeneratedRegex("^[0-9A-Za-z._-]+$")]
    private static partial Regex SafeTagRegex();
}
