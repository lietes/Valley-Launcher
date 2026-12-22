using System.Text.Json;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Profiles;

namespace ValleyLauncher.Infrastructure.Profiles;

/// <summary>
/// profiles.json 的读写（与 settings.json 同目录），外加把方案落成磁盘状态。
/// 写入同样走「临时文件 + 替换」。
/// </summary>
public sealed class ProfileService : IProfileService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _file;
    private readonly IModEnabler _enabler;

    public ProfileService(string directory, IModEnabler enabler)
    {
        try
        {
            Directory.CreateDirectory(directory);
            LastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 目录建不出来也别让程序起不来：方案留在内存里，界面照常用。
            LastError = $"方案目录建不出来：{directory}（{ex.Message}）";
        }

        _file = Path.Combine(directory, "profiles.json");
        _enabler = enabler;
    }

    public string FilePath => _file;

    /// <summary>最近一次写盘失败的原因；写成功时为 null。</summary>
    public string? LastError { get; private set; }

    private string? _loadedJson;
    private string? _loadError;

    public ProfileState Load()
    {
        _loadError = null;
        _loadedJson = null;
        try
        {
            if (File.Exists(_file))
            {
                var json = File.ReadAllText(_file);
                var state = JsonSerializer.Deserialize<ProfileState>(json, Options);
                if (state is not { Profiles.Count: > 0, OtherDirectories: not null })
                    throw new JsonException("方案列表为空或格式不正确。");

                foreach (var group in state.OtherDirectories.Prepend(state))
                {
                    if (group?.Profiles is not { Count: > 0 }
                        || group.Profiles.Any(p => p?.Enabled is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name))
                        || group.Profiles.DistinctBy(p => p.Id).Count() != group.Profiles.Count)
                        throw new JsonException("方案内容有缺失或重复。");
                    foreach (var profile in group.Profiles)
                        profile.Enabled = new HashSet<string>(profile.Enabled, StringComparer.OrdinalIgnoreCase);
                }

                _loadedJson = json;
                LastError = null;
                return state;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LastError = _loadError = $"无法读取方案，已保护原文件。检查 profiles.json 后重新启动。{ex.Message}";
        }

        var first = new ModProfile();
        return new ProfileState { Profiles = [first], ActiveId = first.Id, IsNew = true };
    }

    public void Save(ProfileState state)
    {
        if (_loadError is not null)
        {
            LastError = _loadError;
            return;
        }
        var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (_loadedJson != (File.Exists(_file) ? File.ReadAllText(_file) : null))
                throw new IOException("文件已在别处更改，请重启后再试。");

            var json = JsonSerializer.Serialize(state, Options);
            File.WriteAllText(temp, json);
            if (_loadedJson is null) File.Move(temp, _file);
            else File.Replace(temp, _file, null);
            _loadedJson = json;
            LastError = null;
            state.IsNew = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"方案未保存，请检查文件是否被占用或目录是否可写。{ex.Message}";
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Capture(ProfileState state, ModProfile profile, IEnumerable<ScannedMod> mods)
    {
        var previous = profile.Enabled;
        profile.Enabled = new HashSet<string>(
            mods.Where(m => !m.IsDisabled && !string.IsNullOrEmpty(m.UniqueId)).Select(m => m.UniqueId),
            StringComparer.OrdinalIgnoreCase);
        Save(state);
        if (LastError is not null) profile.Enabled = previous;
    }

    public int Apply(ModProfile profile, ModScanResult scan, ICollection<string> errors)
    {
        var changed = 0;

        var groups = scan.Mods.Where(m => !string.IsNullOrWhiteSpace(m.UniqueId))
            .ToLookup(m => m.UniqueId, StringComparer.OrdinalIgnoreCase);
        foreach (var id in profile.Enabled.Where(id => !groups.Contains(id)))
            errors.Add($"找不到方案需要的模组 {id}，请先安装。");

        var changes = new List<ScannedMod>();
        foreach (var group in groups)
        {
            var wanted = profile.Enabled.Contains(group.Key);
            var activeCount = group.Count(m => !m.IsDisabled);
            if (activeCount == (wanted ? 1 : 0)) continue;
            if (group.Count() != 1)
            {
                errors.Add($"发现多个 {group.Key}，请先确定使用哪一份。");
                continue;
            }
            changes.Add(group.Single());
        }
        if (errors.Count > 0) return 0;

        foreach (var mod in changes)
        {
            var shouldEnable = profile.Enabled.Contains(mod.UniqueId);
            var ok = _enabler.TrySetEnabled(mod, shouldEnable, out var error);
            if (ok)
            {
                changed++;
            }
            else
            {
                errors.Add($"{mod.DisplayName}：{error ?? "切换失败"}");
                break;
            }
        }

        return changed;
    }
}
