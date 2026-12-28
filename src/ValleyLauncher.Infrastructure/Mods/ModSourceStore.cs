using System.Text.Json;
using ValleyLauncher.Infrastructure.Storage;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>Persists which Nexus file produced each installed mod folder.</summary>
public sealed class ModSourceStore : IModSourceStore
{
    private const int MaxRecords = 500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly GuardedJsonFile<FileModel> _json;
    private readonly Dictionary<string, ModSourceRecord> _pending = new(StringComparer.OrdinalIgnoreCase);

    public ModSourceStore(string filePath)
    {
        FilePath = filePath;
        _json = new(filePath, JsonOptions, model =>
        {
            if (model.Version != 1 || model.Records is null ||
                model.Records.Any(r => r is null || string.IsNullOrWhiteSpace(r.UniqueId)))
                throw new JsonException("不支持的来源记录版本或格式。");
        });
    }

    public string FilePath { get; }
    public string? LastError { get; private set; }

    public IReadOnlyList<ModSourceRecord> Load()
    {
        lock (_sync) return MergePending();
    }

    public void Record(IEnumerable<ModSourceRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (_sync)
        {
            foreach (var record in records)
            {
                if (string.IsNullOrWhiteSpace(record.UniqueId) || string.IsNullOrWhiteSpace(record.TargetFolder))
                    continue;
                if (_pending.TryGetValue(record.UniqueId, out var pending) && pending.InstalledAt > record.InstalledAt)
                    continue;
                _pending[record.UniqueId] = record;
            }
            MergePending();
        }
    }

    public ModSourceRecord? Find(string? uniqueId) => string.IsNullOrWhiteSpace(uniqueId) ? null :
        Load().FirstOrDefault(item => string.Equals(item.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<ModSourceRecord> MergePending()
    {
        var disk = _json.Read()?.Records ?? [];
        LastError = _json.LastError;
        if (_pending.Count == 0) return disk;
        if (LastError is not null) return _pending.Values.OrderByDescending(r => r.InstalledAt).ToList();

        // 按 ID 化解冲突。仅丢弃已保存或被更新的磁盘记录取代的待写项，其余项写成功后再清空。
        foreach (var old in disk)
        {
            if (_pending.TryGetValue(old.UniqueId, out var next) &&
                (old == next || old.InstalledAt > next.InstalledAt))
                _pending.Remove(old.UniqueId);
        }
        if (_pending.Count == 0) return disk;
        var merged = disk.Where(r => !_pending.ContainsKey(r.UniqueId)).Concat(_pending.Values)
            .OrderByDescending(r => r.InstalledAt).Take(MaxRecords).ToList();
        if (_json.Write(new FileModel(1, merged))) _pending.Clear();
        LastError = _json.LastError;
        return merged;
    }

    private sealed record FileModel(int Version, List<ModSourceRecord> Records);
}
