using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using ValleyLauncher.App.Views;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

public sealed partial class ShellViewModel
{
    private bool _saveFailed;
    private bool _legacyDirectory;

    // 仅保留本次会话的意图。删除文件已经成功，写方案失败后仍须区分主动删除和暂时缺失。
    private readonly Dictionary<(string Path, string Profile), HashSet<string>> _pendingRemovals = new();

    private static (string Path, string Profile) ProfileKey(ProfileState state, ModProfile profile) =>
        ((state.ModsPath ?? "").ToUpperInvariant(), profile.Id);

    private void MergeSwitches(ProfileState next, ModScanResult scan)
    {
        var active = next.Active!;
        var installed = InstalledIds(scan);
        _pendingRemovals.TryGetValue(ProfileKey(next, active), out var removed);
        var enabled = EnabledIds(scan);
        enabled.UnionWith(active.Enabled.Where(id => !installed.Contains(id) && removed?.Contains(id) != true));
        active.Enabled = enabled;
    }

    public bool HasProfileChanges => _saveFailed
        || (ActiveProfile is { } current && _pendingRemovals.ContainsKey(ProfileKey(_profileState, current)))
        || CurrentModScan() is { } scan
        && ActiveProfile is { } active && !ExpectedEnabledIds(active, scan).SetEquals(EnabledIds(scan));

    public string ProfileLabel => HasProfileChanges ? $"{PlanName}  ·  未保存" : PlanName;

    public int MissingProfileModCount => ModsPage.MissingProfileModCount;

    public bool HasMissingProfileMods => MissingProfileModCount > 0;

    internal Func<string, bool?>? AskSaveChanges { get; set; }
    internal Func<string, string, bool>? ConfirmDeletion { get; set; }
    internal Func<string, bool>? ConfirmInactiveDeletion { get; set; }
    internal Func<string, int, bool>? ConfirmRemoveAllMissing { get; set; }
    internal Action<string>? ReportProfileError { get; set; }

    private static HashSet<string> EnabledIds(ModScanResult scan) =>
        scan.Mods.Where(m => !m.IsDisabled && !string.IsNullOrWhiteSpace(m.UniqueId))
            .Select(m => m.UniqueId).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> InstalledIds(ModScanResult scan) =>
        scan.Mods.Where(m => !string.IsNullOrWhiteSpace(m.UniqueId))
            .Select(m => m.UniqueId).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ExpectedEnabledIds(ModProfile profile, ModScanResult scan)
    {
        var installed = InstalledIds(scan);
        return profile.Enabled.Where(installed.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> GetMissingModIds(ModProfile? profile)
    {
        if (profile is null || profile.Enabled.Count == 0 || CurrentModScan() is not { } scan)
            return [];

        var installed = InstalledIds(scan);
        return profile.Enabled
            .Where(id => !string.IsNullOrWhiteSpace(id) && !installed.Contains(id))
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public void OpenMissingModsView()
    {
        ModsPage.OpenMissingMods();
        CurrentPage = ModsPage;
    }

    private void RefreshMissingProfileMods()
    {
        var active = ActiveProfile;
        var missingIds = GetMissingModIds(active);
        if (missingIds.Count == 0)
        {
            ModsPage.UpdateMissingProfileMods(PlanName, active?.Id, []);
        }
        else
        {
            var sourcesById = new Dictionary<string, ModSourceRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in Nexus.Sources.Load())
            {
                if (record is null || string.IsNullOrWhiteSpace(record.UniqueId)) continue;
                if (!string.Equals(record.GameDomain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase)) continue;
                if (!sourcesById.TryGetValue(record.UniqueId, out var existing) || record.InstalledAt >= existing.InstalledAt)
                    sourcesById[record.UniqueId] = record;
            }

            var rows = new List<MissingModRowViewModel>(missingIds.Count);
            foreach (var id in missingIds)
            {
                sourcesById.TryGetValue(id, out var source);
                rows.Add(new MissingModRowViewModel(id, source));
            }
            ModsPage.UpdateMissingProfileMods(PlanName, active?.Id, rows);
        }

        Raise(nameof(MissingProfileModCount));
        Raise(nameof(HasMissingProfileMods));
    }

    private void OnGameChanged()
    {
        TasksPage.InvalidateInstallContext();
        ModsPage.ScanCompleted -= RefreshPlanHeader;
        ModsPage.ResetDirectory();
        InitializeProfiles();
        ModsPage.ScanCompleted += RefreshPlanHeader;
        TasksPage.Refresh();
    }

    private void InitializeProfiles()
    {
        _saveFailed = false;
        var scan = CurrentModScan();
        _legacyDirectory |= scan is not null && !_profileState.IsNew && _profileState.ModsPath is null;
        _profileState = _profileState.ForDirectory(scan?.ModsPath);

        // 空的启用集合也是有效选择。只在这个目录首次建立方案时读取开关。
        if (_profileState.IsNew && scan is not null)
        {
            _profileState.Active!.Enabled = EnabledIds(scan);
            if (!TrySave(_profileState, out var error))
            {
                _saveFailed = true;
                ProfileError(error!);
            }
        }
        Publish(_profileState);
    }

    private bool BindLegacyDirectory()
    {
        if (!_legacyDirectory || _profileState.ModsPath is null) return true;
        if (TrySave(_profileState, out var error)) return true;
        return ProfileError(error!);
    }

    private void Publish(ProfileState state)
    {
        _profileState = state;
        TasksPage.SetTargetProfile(state.Active?.Id);
        Profiles.Clear();
        foreach (var profile in state.Profiles) Profiles.Add(profile);
        RefreshPlanHeader();
    }

    private void RefreshPlanHeader()
    {
        RefreshMissingProfileMods();
        Raise(nameof(PlanName));
        Raise(nameof(PlanCount));
        Raise(nameof(ActiveProfile));
        Raise(nameof(HasProfileChanges));
        Raise(nameof(ProfileLabel));
        DeleteProfileCommand.RaiseCanExecuteChanged();
        if (CurrentPage == HomePage) RefreshHome();
        else HomePage.RefreshMods(PlanName, PlanCount);
    }

    private bool ProfileError(string message)
    {
        ModsPage.ShowFailure(message);
        if (ModsPage.IsMissingModsVisible) ModsPage.ShowMissingViewMessage(message, isError: true);
        if (CurrentPage != ModsPage) ReportProfileError?.Invoke(message);
        return false;
    }

    private bool TrySave(ProfileState next, out string? error)
    {
        try
        {
            _profiles.Save(next);
            error = _profiles.LastError;
            if (error is null)
            {
                _legacyDirectory = false;
                // 已从内存草稿移除，或被用户重新启用。整份方案成功写回后再结束重试。
                if (_pendingRemovals.Count > 0)
                {
                    foreach (var key in _pendingRemovals.Keys.Where(k =>
                        string.Equals(k.Path, next.ModsPath, StringComparison.OrdinalIgnoreCase)).ToArray())
                        _pendingRemovals.Remove(key);
                }
            }
        }
        catch (Exception ex)
        {
            error = $"方案未保存。{ex.Message}";
        }
        return error is null;
    }

    // 只有用户执行开关才自动记录。普通重扫、切换目录和应用方案均不会覆盖原记录；
    // 开关保存时保留当前方案里尚未找回的缺失模组 ID（显式移除由未找到模组页完成）。
    private void SaveSwitches(ModScanResult scan)
    {
        var next = _profileState.Draft();
        string? error = null;
        if (next.Active is not null && ReferenceEquals(scan, CurrentModScan()) &&
            string.Equals(next.ModsPath, Path.TrimEndingDirectorySeparator(scan.ModsPath),
                StringComparison.OrdinalIgnoreCase))
        {
            MergeSwitches(next, scan);
            if (TrySave(next, out error))
            {
                _profileState.Active!.Enabled = next.Active.Enabled;
                _profileState.IsNew = next.IsNew;
                _saveFailed = false;
                return;
            }
        }

        // 目录已经改动，保留实际状态和重试入口。不要盖掉批量操作中的其他错误。
        _saveFailed = true;
        var prefix = ModsPage.ActionFailed ? ModsPage.ActionMessage + " " : "";
        ModsPage.ShowFailure(prefix + (error ?? "方案目录已变化，开关未保存。请检查游戏目录。"));
    }

    // 用户在「我的模组」主动永久删除模组后，仅把已删 ID 从当前方案移除，其它方案保留以便 L2 找回。
    private void OnModsDeleted(IReadOnlyCollection<string> deletedIds)
    {
        if (deletedIds.Count == 0 || ActiveProfile is null) return;
        var next = _profileState.Draft();
        if (next.Active is null) return;
        var removed = 0;
        foreach (var id in deletedIds)
        {
            if (next.Active.Enabled.Remove(id)) removed++;
        }
        if (removed == 0) return;

        if (TrySave(next, out var error))
        {
            _profileState.Active!.Enabled = next.Active.Enabled;
            _profileState.IsNew = next.IsNew;
            _saveFailed = false;
        }
        else
        {
            var key = ProfileKey(next, next.Active);
            if (!_pendingRemovals.TryGetValue(key, out var pending))
                _pendingRemovals[key] = pending = new(StringComparer.OrdinalIgnoreCase);
            pending.UnionWith(deletedIds.Where(ActiveProfile.Enabled.Contains));
            _profileState.Active!.Enabled = next.Active.Enabled;
            _saveFailed = true;
            var prefix = ModsPage.ActionFailed ? ModsPage.ActionMessage + " " : "";
            ModsPage.ShowFailure(prefix + "模组文件已删除，方案尚未保存，请按 Ctrl+S 重试。" + error);
        }
    }

    private bool CheckProfileTarget(bool writeMods)
    {
        if (!ModsPage.CheckTarget(out var error, writeMods)) return ProfileError(error!);
        if (!string.Equals(_profileState.ModsPath, Path.TrimEndingDirectorySeparator(ModsPage.Snapshot().ModsPath),
                StringComparison.OrdinalIgnoreCase))
            return ProfileError("方案与游戏目录不匹配，请重新选择游戏目录。");
        return true;
    }

    // 开关和 profiles.json 必须一起提交。只发布成功写入的草稿，出错恢复操作前的实际开关。
    private bool Commit(ProfileState next, string message, bool apply = false, bool capture = false,
        ModScanResult? verifiedInput = null)
    {
        if (!CheckProfileTarget(apply)) return false;
        var errors = new List<string>();
        var changes = 0;
        ModProfile? before = null;
        ModScanResult? after = null;
        if (apply)
        {
            var scan = verifiedInput ?? ModsPage.ReadScan();
            after = scan;
            before = new ModProfile { Enabled = EnabledIds(scan) };
            changes = _profiles.Apply(next.Active!, scan, errors);
            if (errors.Count == 0 && changes > 0)
            {
                after = ModsPage.ReadScan();
                if (!ExpectedEnabledIds(next.Active!, after).SetEquals(EnabledIds(after)))
                    errors.Add("模组状态发生变化，未能完整应用方案。");
            }
        }
        if (errors.Count == 0 && !TrySave(next, out var error)) errors.Add(error!);
        if (errors.Count > 0)
        {
            if (changes > 0 && before is not null)
            {
                var recovery = new List<string>();
                _profiles.Apply(before, ModsPage.ReadScan(), recovery);
                if (recovery.Count > 0)
                    errors.Add($"恢复开关时遇到问题，请检查当前列表。{recovery[0]}");
            }

            _saveFailed |= capture;
            if (apply) ModsPage.Scan();
            else RefreshPlanHeader();
            return ProfileError(string.Join(" ", errors.Take(2)));
        }

        _saveFailed = false;
        if (after is not null)
        {
            ModsPage.ScanCompleted -= RefreshPlanHeader;
            try { ModsPage.PublishScan(after); }
            finally { ModsPage.ScanCompleted += RefreshPlanHeader; }
        }
        Publish(next);
        ModsPage.ShowMessage(message);
        return true;
    }

    private bool ResolveChanges() => ResolveChanges(out _);

    private bool ResolveChanges(out ModScanResult? reusable)
    {
        reusable = null;
        if (AskSaveChanges is null) return true;
        var scan = ModsPage.ReadScan();
        if (!EnabledIds(ModsPage.Snapshot()).SetEquals(EnabledIds(scan))) ModsPage.PublishScan(scan);
        if (!HasProfileChanges)
        {
            reusable = scan;
            return true;
        }
        // 弹窗可重入，确认后重新读取，不能复用弹窗前的目录。
        return AskSaveChanges(PlanName) switch
        {
            true => SaveCurrent(),
            false => true,
            null => false
        };
    }

    public void ActivateProfile(ModProfile profile)
    {
        if (profile.Id == ActiveProfile?.Id || !_profileState.Profiles.Any(p => p.Id == profile.Id)) return;
        if (!CheckProfileTarget(true) || !ResolveChanges(out var initial)) return;
        var next = _profileState.Draft();
        next.ActiveId = profile.Id;
        var scan = initial ?? ModsPage.ReadScan();
        var presentEnabled = ExpectedEnabledIds(next.Active!, scan).Count;
        var missing = next.Active!.Enabled.Count - presentEnabled;
        var message = missing > 0
            ? $"已切换到「{next.Active.Name}」，启用 {presentEnabled} 个模组（另有 {missing} 个模组未找到）。"
            : $"已切换到「{next.Active.Name}」，启用 {presentEnabled} 个模组。";
        Commit(next, message, apply: true, verifiedInput: scan);
    }

    private string FreshName(string? baseName = null)
    {
        var index = _profileState.Profiles.Count + 1;
        var value = baseName ?? $"方案 {index}";
        if (baseName is not null) index = 1;
        while (ValidateName(value) is not null)
        {
            var suffix = $" {++index}";
            value = (baseName ?? "方案")[..Math.Min((baseName ?? "方案").Length, 32 - suffix.Length)] + suffix;
        }
        return value;
    }

    private string? ValidateName(string name, string? exceptId = null)
    {
        var value = name.Trim();
        if (value.Length == 0) return "请填写方案名称。";
        if (value.Length > 32) return "方案名称最多 32 个字符。";
        return Profiles.Any(p => p.Id != exceptId && string.Equals(p.Name.Trim(), value, StringComparison.OrdinalIgnoreCase))
            ? "这个名称已在使用，请换一个。" : null;
    }

    private void CreateProfileFromPrompt()
    {
        if (!CheckProfileTarget(false)) return;
        var scan = ModsPage.ReadScan();
        var prompt = new TextPromptWindow("新建方案", FreshName(), name => ValidateName(name),
            EnabledIds(scan).Count);
        if (prompt.Ask()) CreateProfile(prompt.Value, prompt.StartEmpty);
    }

    public bool CreateProfile(string name, bool empty = false)
    {
        if (ValidateName(name) is { } error) return ProfileError(error);
        if (!CheckProfileTarget(empty) || (empty && !ResolveChanges())) return false;
        var next = _profileState.Draft();
        var profile = new ModProfile { Name = name.Trim() };
        if (!empty)
        {
            var scan = ModsPage.ReadScan();
            var now = EnabledIds(scan);
            if (!now.SetEquals(EnabledIds(ModsPage.Snapshot()))) ModsPage.PublishScan(scan);
            profile.Enabled = now;
        }
        next.Profiles.Add(profile);
        next.ActiveId = profile.Id;
        return Commit(next, $"已创建并使用「{profile.Name}」，启用 {profile.Enabled.Count} 个模组。", apply: empty);
    }

    private void DuplicateActiveProfile()
    {
        if (ActiveProfile is not { } active) return;
        var name = active.Name[..Math.Min(28, active.Name.Length)] + " 副本";
        var prompt = new TextPromptWindow("复制已保存的方案", FreshName(name), text => ValidateName(text));
        if (!prompt.Ask() || !ResolveChanges()) return;
        var next = _profileState.Draft();
        var copy = next.Active!.Clone(prompt.Value);
        next.Profiles.Add(copy);
        next.ActiveId = copy.Id;
        Commit(next, $"已复制并使用「{copy.Name}」。", apply: true);
    }

    private void RenameActiveProfile()
    {
        if (ActiveProfile is not { } active) return;
        var prompt = new TextPromptWindow("重命名方案", active.Name, name => ValidateName(name, active.Id));
        if (!prompt.Ask() || prompt.Value == active.Name) return;
        var next = _profileState.Draft();
        next.Active!.Name = prompt.Value;
        Commit(next, $"已重命名为「{prompt.Value}」。");
    }

    public void DeleteProfile(ModProfile profile)
    {
        if (profile is null || Profiles.Count <= 1) return;
        if (profile.Id == ActiveProfile?.Id)
        {
            DeleteActiveProfile();
            return;
        }

        if (!_profileState.Profiles.Any(p => p.Id == profile.Id) || !CheckProfileTarget(false)) return;
        if (ConfirmInactiveDeletion?.Invoke(profile.Name) == false) return;
        var next = _profileState.Draft();
        var index = next.Profiles.FindIndex(p => p.Id == profile.Id);
        if (index < 0) return;
        next.Profiles.RemoveAt(index);
        Commit(next, $"已删除方案「{profile.Name}」。模组文件均已保留。", apply: false);
    }

    private void DeleteActiveProfile()
    {
        if (ActiveProfile is not { } active || Profiles.Count <= 1 || !CheckProfileTarget(true)) return;
        var next = _profileState.Draft();
        var index = next.Profiles.IndexOf(next.Active!);
        next.Profiles.RemoveAt(index);
        var target = next.Profiles[Math.Min(index, next.Profiles.Count - 1)];
        if (ConfirmDeletion?.Invoke(active.Name, target.Name) == false) return;
        next.ActiveId = target.Id;
        var scan = ModsPage.ReadScan();
        var missing = target.Enabled.Count - ExpectedEnabledIds(target, scan).Count;
        var message = missing > 0
            ? $"已删除方案「{active.Name}」，并切换到「{target.Name}」（另有 {missing} 个模组未找到）。模组文件均已保留。"
            : $"已删除方案「{active.Name}」，并切换到「{target.Name}」。模组文件均已保留。";
        Commit(next, message, apply: true, verifiedInput: scan);
    }

    private void CaptureActiveProfile() => SaveCurrent();

    private bool SaveCurrent()
    {
        if (ActiveProfile is null || !CheckProfileTarget(false)) return false;
        var next = _profileState.Draft();
        var scan = ModsPage.ReadScan();
        var enabledNow = EnabledIds(scan);
        MergeSwitches(next, scan);
        var missingCount = next.Active!.Enabled.Count - enabledNow.Count;
        var message = missingCount > 0
            ? $"已保存「{next.Active.Name}」，启用 {enabledNow.Count} 个模组（保留 {missingCount} 个未找到的记录）。"
            : $"已保存「{next.Active.Name}」，启用 {enabledNow.Count} 个模组。";
        var saved = Commit(next, message, capture: true);
        if (!enabledNow.SetEquals(EnabledIds(ModsPage.Snapshot()))) ModsPage.PublishScan(scan);
        return saved;
    }

    public bool RemoveMissingModFromActiveProfile(string uniqueId)
    {
        if (ActiveProfile is null || string.IsNullOrWhiteSpace(uniqueId)) return false;
        if (!CheckProfileTarget(false)) return false;
        var next = _profileState.Draft();
        if (next.Active is null || !next.Active.Enabled.Remove(uniqueId)) return false;
        var ok = Commit(next, $"已从「{next.Active.Name}」移除未找到的模组 {uniqueId}。", apply: false);
        if (ok && ModsPage.IsMissingModsVisible)
            ModsPage.ShowMissingViewMessage($"已从「{next.Active.Name}」移除记录：{uniqueId}", isError: false);
        return ok;
    }

    public bool RemoveAllMissingModsFromActiveProfile()
    {
        if (ActiveProfile is null) return false;
        if (!CheckProfileTarget(false)) return false;
        var missing = GetMissingModIds(ActiveProfile);
        if (missing.Count == 0) return false;
        if (ConfirmRemoveAllMissing?.Invoke(ActiveProfile.Name, missing.Count) == false) return false;
        var next = _profileState.Draft();
        if (next.Active is null) return false;
        var removed = 0;
        foreach (var id in missing)
        {
            if (next.Active.Enabled.Remove(id)) removed++;
        }
        if (removed == 0) return false;
        var ok = Commit(next, $"已从「{next.Active.Name}」移除 {removed} 条未找到的模组记录。", apply: false);
        if (ok && ModsPage.IsMissingModsVisible)
            ModsPage.ShowMissingViewMessage($"已从「{next.Active.Name}」移除全部 {removed} 条未找到的模组记录。", isError: false);
        return ok;
    }

    private void InspectMissingMod(MissingModRowViewModel row)
    {
        if (row.NexusModId is not long modId || modId <= 0) return;
        _returnToMissingModsAfterEnqueue = true;
        CurrentPage = _discoverPage;
        _ = _discoverPage.OpenModAsync(modId, row);
    }

    private async Task DownloadMissingModAsync(MissingModRowViewModel row)
    {
        if (row.IsBusy) return;

        // 没有记录 Nexus 来源：带关键词去发现页查找，入队后自动回到未找到模组页看进度。
        if (row.NexusModId is not long modId || modId <= 0)
        {
            _returnToMissingModsAfterEnqueue = true;
            CurrentPage = _discoverPage;
            await _discoverPage.SearchForTextAsync(row.SearchKeyword);
            return;
        }

        // 未连接 Nexus 账户：先带去发现页详情，方便查看说明、连接账户或在网页打开。
        if (Nexus.Connection.State != NexusConnectionState.Connected)
        {
            _returnToMissingModsAfterEnqueue = true;
            CurrentPage = _discoverPage;
            await _discoverPage.OpenModAsync(modId, row);
            return;
        }

        var isPremium = Nexus.Connection.User?.IsPremium == true;
        if (isPremium)
        {
            row.IsBusy = true;
            ModsPage.RaiseMissingCommandsCanExecute();
            row.SetStatus("正在获取最新文件信息…", isError: false);
            var target = Nexus.Downloads.Target;
            try
            {
                var detail = await Task.Run(() => Nexus.Catalog.GetModAsync(modId));
                var file = PickBestZipFile(detail.Files, row.LastFileId);
                if (file is null)
                {
                    row.SetStatus("原文件不可用或有多个候选，请在详情中选择。", isError: false);
                    if (target == Nexus.Downloads.Target && ModsPage.IsMissingModsVisible)
                        InspectMissingMod(row);
                    return;
                }

                var duplicate = Nexus.Downloads.Jobs.FirstOrDefault(job =>
                    job.ModId == detail.ModId && job.FileId == file.FileId
                    && (job.IsActive || job.CanInstall));
                if (duplicate is not null)
                {
                    row.SetStatus("该文件已在下方下载队列中。", isError: false);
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
                    file.Extension) { Target = target, ExpectedUniqueId = row.UniqueId };
                await Nexus.Downloads.EnqueueAsync(request);
                row.SetStatus("已加入下方下载队列，完成后将自动刷新。", isError: false);
            }
            catch (Exception ex)
            {
                row.SetStatus("下载准备失败：" + DescribeMissingNexusError(ex), isError: true);
            }
            finally
            {
                row.IsBusy = false;
                ModsPage.RaiseMissingCommandsCanExecute();
            }
            return;
        }

        // 免费账号在网页确认。原文件下架或查询失败时不把过期的文件号带回网页。
        row.IsBusy = true;
        ModsPage.RaiseMissingCommandsCanExecute();
        row.SetStatus("正在核对原文件…", isError: false);
        var originalTarget = Nexus.Downloads.Target;
        try
        {
            var detail = await Task.Run(() => Nexus.Catalog.GetModAsync(modId));
            if (originalTarget != Nexus.Downloads.Target) return;
            var best = PickBestZipFile(detail.Files, row.LastFileId);
            if (best is null)
            {
                row.SetStatus("请在详情中选择要恢复的版本。", isError: false);
                if (ModsPage.IsMissingModsVisible) InspectMissingMod(row);
                return;
            }
            OpenExternal(NexusConstants.ModFilesPage(modId, best.FileId));
            row.SetStatus("已在浏览器打开 Nexus 下载页，点击「Mod Manager 下载」后下方队列将自动开始下载。", isError: false);
        }
        catch (Exception ex)
        {
            row.SetStatus("无法核对原文件，请打开详情选择。" + DescribeMissingNexusError(ex), isError: true);
        }
        finally
        {
            row.IsBusy = false;
            ModsPage.RaiseMissingCommandsCanExecute();
        }
    }

    private async Task HandleMissingModNxmLinkAsync(NxmLink link)
    {
        var matchingRows = ModsPage.MissingProfileMods.Where(m => m.NexusModId == link.ModId).ToList();
        var target = Nexus.Downloads.Target;
        var isPremium = Nexus.Connection.User?.IsPremium == true;

        if (link.IsExpired(DateTimeOffset.UtcNow) && !isPremium)
        {
            foreach (var row in matchingRows)
                row.SetStatus("nxm 下载授权已过期，请回到 Nexus 网页重新点击「Mod Manager 下载」。", isError: true);
            if (_settings.NxmBringToFront) BringToFrontRequested?.Invoke();
            return;
        }

        if (!link.HasCredentials && !isPremium)
        {
            foreach (var row in matchingRows)
                row.SetStatus("该 nxm 链接缺少有效下载授权，请在 Nexus 网页点击「Mod Manager 下载」。", isError: true);
            if (_settings.NxmBringToFront) BringToFrontRequested?.Invoke();
            return;
        }

        foreach (var row in matchingRows)
        {
            row.IsBusy = true;
            row.SetStatus("收到 Nexus 授权，正在加入下载队列…", isError: false);
        }
        ModsPage.RaiseMissingCommandsCanExecute();

        try
        {
            var detail = await Task.Run(() => Nexus.Catalog.GetModAsync(link.ModId));
            var file = detail.Files.FirstOrDefault(f => f.FileId == link.FileId);
            if (file is null)
            {
                foreach (var row in matchingRows)
                    row.SetStatus($"找不到 nxm 链接对应的文件（#{link.FileId}），请在 Nexus 重新选择。", isError: true);
                return;
            }

            if (!file.CanDownloadFromLink)
            {
                foreach (var row in matchingRows)
                    row.SetStatus("此文件已不可用或格式不受支持，请在详情中选择可用的 ZIP 文件。", isError: true);
                return;
            }

            var duplicate = Nexus.Downloads.Jobs.FirstOrDefault(job =>
                job.ModId == detail.ModId && job.FileId == file.FileId
                && (job.IsActive || job.CanInstall));
            if (duplicate is not null)
            {
                foreach (var row in matchingRows)
                    row.SetStatus("该文件已在下方下载队列中。", isError: false);
                return;
            }

            var matched = matchingRows.FirstOrDefault(r => r.LastFileId == file.FileId);
            var request = new NexusDownloadRequest(
                detail.ModId,
                file.FileId,
                detail.Name,
                file.Name,
                file.Version,
                file.Category,
                file.SizeIsEstimate ? 0 : file.SizeBytes,
                file.Extension,
                link.Key,
                link.Expires)
            {
                Target = target,
                ExpectedUniqueId = matched?.UniqueId ?? (matchingRows.Count == 1 ? matchingRows[0].UniqueId : null),
                RequiresFileConfirmation = matched is null &&
                    (matchingRows.Count != 1 || matchingRows[0].LastFileId is > 0)
            };
            await Nexus.Downloads.EnqueueAsync(request);
            foreach (var row in matchingRows)
                row.SetStatus("已加入下方下载队列，完成后将自动刷新。", isError: false);
        }
        catch (Exception ex)
        {
            var reason = "加入下载队列失败：" + DescribeMissingNexusError(ex);
            foreach (var row in matchingRows)
                row.SetStatus(reason, isError: true);
        }
        finally
        {
            foreach (var row in matchingRows)
                row.IsBusy = false;
            ModsPage.RaiseMissingCommandsCanExecute();
            if (_settings.NxmBringToFront) BringToFrontRequested?.Invoke();
        }
    }

    private void HandleDiscoverDownloadEnqueued()
    {
        if (!_returnToMissingModsAfterEnqueue) return;
        _returnToMissingModsAfterEnqueue = false;
        ModsPage.OpenMissingMods();
        CurrentPage = ModsPage;
    }

    private void OnDownloadQueueJobChanged(object? sender, DownloadJob job)
    {
        if (job.State != DownloadState.Done) return;
        _dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            if (HasMissingProfileMods)
            {
                RefreshMissingProfileMods();
            }
        }));
    }

    private static bool IsRecoveryFile(NexusModFile file) => file.IsZip && file.Category is
        NexusFileCategory.Main or NexusFileCategory.Update or
        NexusFileCategory.Optional or NexusFileCategory.Miscellaneous;

    private static NexusModFile? PickBestZipFile(IReadOnlyList<NexusModFile> files, long? lastFileId)
    {
        var candidates = files.Where(IsRecoveryFile).ToArray();
        if (lastFileId is > 0)
            return candidates.FirstOrDefault(f => f.FileId == lastFileId);
        // 没有来源文件号时，只有唯一的主包可以直接找回。补丁和其他变体留给用户选择。
        return candidates is [{ Category: NexusFileCategory.Main } only] ? only : null;
    }

    private static string DescribeMissingNexusError(Exception ex)
    {
        if (ex is NexusException nexus)
        {
            return nexus.Kind switch
            {
                NexusErrorKind.RateLimited => "请求过于频繁，请稍等片刻再试。",
                NexusErrorKind.Unauthorized => "Nexus 拒绝了请求（API Key 无效或未授权）。",
                NexusErrorKind.Forbidden => "当前账户没有权限下载该文件。",
                NexusErrorKind.NotFound => "Nexus 上找不到这个模组或文件。",
                NexusErrorKind.Gone => "下载链接已过期。",
                NexusErrorKind.Timeout => "连接超时，请检查网络后重试。",
                NexusErrorKind.Offline => "网络不可用，请检查连接。",
                NexusErrorKind.ServerError => "Nexus 服务暂时不可用。",
                _ => nexus.Message
            };
        }

        return ex is HttpRequestException ? "网络不可用，请检查连接。" : ex.Message;
    }
}
