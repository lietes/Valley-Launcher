using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

/// <summary>本轮扫描的只读来源。由界面线程在发布扫描结果之前统一更新。</summary>
internal sealed class ModSourceIndex : IModSourceReader
{
    private readonly Dictionary<string, ModSourceRecord> _byId = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ModSourceRecord> _records = [];

    internal void Refresh(IReadOnlyList<ModSourceRecord> records)
    {
        _byId.Clear();
        foreach (var record in records)
        {
            if (record is null || string.IsNullOrWhiteSpace(record.UniqueId) ||
                !string.Equals(record.GameDomain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!_byId.TryGetValue(record.UniqueId, out var old) || record.InstalledAt >= old.InstalledAt)
                _byId[record.UniqueId] = record;
        }
        _records = _byId.Values.ToArray();
    }

    public IReadOnlyList<ModSourceRecord> Load() => _records;

    public ModSourceRecord? Find(string? uniqueId) =>
        string.IsNullOrWhiteSpace(uniqueId) ? null : _byId.GetValueOrDefault(uniqueId);
}
