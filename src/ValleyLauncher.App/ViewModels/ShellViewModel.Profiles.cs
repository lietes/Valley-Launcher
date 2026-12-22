using System.IO;
using ValleyLauncher.App.Views;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.App.ViewModels;

public sealed partial class ShellViewModel
{
    private bool _saveFailed;
    private bool _legacyDirectory;

    public bool HasProfileChanges => _saveFailed || CurrentModScan() is { } scan
        && ActiveProfile is { } active && !active.Enabled.SetEquals(EnabledIds(scan));

    public string ProfileLabel => HasProfileChanges ? $"{PlanName}  ·  未保存" : PlanName;

    internal Func<string, bool?>? AskSaveChanges { get; set; }
    internal Func<string, string, bool>? ConfirmDeletion { get; set; }
    internal Action<string>? ReportProfileError { get; set; }

    private static HashSet<string> EnabledIds(ModScanResult scan) =>
        scan.Mods.Where(m => !m.IsDisabled && !string.IsNullOrWhiteSpace(m.UniqueId))
            .Select(m => m.UniqueId).ToHashSet(StringComparer.OrdinalIgnoreCase);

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
        Profiles.Clear();
        foreach (var profile in state.Profiles) Profiles.Add(profile);
        RefreshPlanHeader();
    }

    private void RefreshPlanHeader()
    {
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
        if (CurrentPage != ModsPage) ReportProfileError?.Invoke(message);
        return false;
    }

    private bool TrySave(ProfileState next, out string? error)
    {
        try
        {
            _profiles.Save(next);
            error = _profiles.LastError;
            if (error is null) _legacyDirectory = false;
        }
        catch (Exception ex)
        {
            error = $"方案未保存。{ex.Message}";
        }
        return error is null;
    }

    // 只有用户执行开关才自动记录。普通重扫、切换目录和应用方案均不会覆盖原记录。
    private void SaveSwitches(ModScanResult scan)
    {
        var next = _profileState.Draft();
        string? error = null;
        if (next.Active is not null && ReferenceEquals(scan, CurrentModScan()) &&
            string.Equals(next.ModsPath, Path.TrimEndingDirectorySeparator(scan.ModsPath),
                StringComparison.OrdinalIgnoreCase))
        {
            next.Active.Enabled = EnabledIds(scan);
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

    private bool CheckProfileTarget(bool writeMods)
    {
        if (!ModsPage.CheckTarget(out var error, writeMods)) return ProfileError(error!);
        if (!string.Equals(_profileState.ModsPath, Path.TrimEndingDirectorySeparator(ModsPage.Snapshot().ModsPath),
                StringComparison.OrdinalIgnoreCase))
            return ProfileError("方案与游戏目录不匹配，请重新选择游戏目录。");
        return true;
    }

    // 开关和 profiles.json 必须一起提交。只发布成功写入的草稿，出错恢复操作前的实际开关。
    private bool Commit(ProfileState next, string message, bool apply = false, bool capture = false)
    {
        if (!CheckProfileTarget(apply)) return false;
        var errors = new List<string>();
        var changes = 0;
        ModProfile? before = null;
        if (apply)
        {
            var scan = _scanner.Scan(_settings.ModsPath);
            before = new ModProfile { Enabled = EnabledIds(scan) };
            changes = _profiles.Apply(next.Active!, scan, errors);
            if (errors.Count == 0 && changes > 0 &&
                !next.Active!.Enabled.SetEquals(EnabledIds(_scanner.Scan(_settings.ModsPath))))
                errors.Add("模组状态发生变化，未能完整应用方案。");
        }
        if (errors.Count == 0 && !TrySave(next, out var error)) errors.Add(error!);
        if (errors.Count > 0)
        {
            if (changes > 0 && before is not null)
            {
                var recovery = new List<string>();
                _profiles.Apply(before, _scanner.Scan(_settings.ModsPath), recovery);
                if (recovery.Count > 0)
                    errors.Add($"恢复开关时遇到问题，请检查当前列表。{recovery[0]}");
            }

            _saveFailed |= capture;
            if (apply) ModsPage.Scan();
            else RefreshPlanHeader();
            return ProfileError(string.Join(" ", errors.Take(2)));
        }

        _saveFailed = false;
        if (apply)
        {
            ModsPage.ScanCompleted -= RefreshPlanHeader;
            ModsPage.Scan();
            ModsPage.ScanCompleted += RefreshPlanHeader;
        }
        Publish(next);
        ModsPage.ShowMessage(message);
        return true;
    }

    private bool ResolveChanges()
    {
        // 包括在启动器以外改过的目录。目标方案切换前重新确认一次，不在关闭程序时覆盖。
        if (AskSaveChanges is null) return true;
        if (!EnabledIds(ModsPage.Snapshot()).SetEquals(EnabledIds(_scanner.Scan(_settings.ModsPath)))) ModsPage.Scan();
        if (!HasProfileChanges) return true;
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
        if (!CheckProfileTarget(true) || !ResolveChanges()) return;
        var next = _profileState.Draft();
        next.ActiveId = profile.Id;
        Commit(next, $"已切换到「{next.Active!.Name}」，启用 {next.Active.Enabled.Count} 个模组。", apply: true);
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
        var scan = _scanner.Scan(_settings.ModsPath);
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
            var now = EnabledIds(_scanner.Scan(_settings.ModsPath));
            if (!now.SetEquals(EnabledIds(ModsPage.Snapshot()))) ModsPage.Scan();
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

    private void DeleteActiveProfile()
    {
        if (ActiveProfile is not { } active || Profiles.Count <= 1 || !CheckProfileTarget(true)) return;
        var next = _profileState.Draft();
        var index = next.Profiles.IndexOf(next.Active!);
        next.Profiles.RemoveAt(index);
        var target = next.Profiles[Math.Min(index, next.Profiles.Count - 1)];
        if (ConfirmDeletion?.Invoke(active.Name, target.Name) == false) return;
        next.ActiveId = target.Id;
        Commit(next, $"已删除方案「{active.Name}」，并切换到「{target.Name}」。模组文件均已保留。", apply: true);
    }

    private void CaptureActiveProfile() => SaveCurrent();

    private bool SaveCurrent()
    {
        if (ActiveProfile is null || !CheckProfileTarget(false)) return false;
        var next = _profileState.Draft();
        next.Active!.Enabled = EnabledIds(_scanner.Scan(_settings.ModsPath));
        var saved = Commit(next, $"已保存「{next.Active.Name}」，启用 {next.Active.Enabled.Count} 个模组。", capture: true);
        if (!next.Active.Enabled.SetEquals(EnabledIds(ModsPage.Snapshot()))) ModsPage.Scan();
        return saved;
    }
}
