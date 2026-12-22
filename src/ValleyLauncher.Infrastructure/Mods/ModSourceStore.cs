using System.Text.Json;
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
    private readonly string _filePath;

    public ModSourceStore(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public string? LastError { get; private set; }

    public IReadOnlyList<ModSourceRecord> Load()
    {
        lock (_sync)
        {
            return LoadCore();
        }
    }

    public void Record(IEnumerable<ModSourceRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (_sync)
        {
            var stored = LoadCore().ToList();
            foreach (var record in records)
            {
                if (string.IsNullOrWhiteSpace(record.UniqueId) || string.IsNullOrWhiteSpace(record.TargetFolder))
                {
                    continue;
                }

                var index = stored.FindIndex(item =>
                    string.Equals(item.UniqueId, record.UniqueId, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    stored[index] = record;
                }
                else
                {
                    stored.Add(record);
                }
            }

            if (stored.Count > MaxRecords)
            {
                stored = stored.OrderByDescending(item => item.InstalledAt).Take(MaxRecords).ToList();
            }

            SaveCore(stored);
        }
    }

    public ModSourceRecord? Find(string? uniqueId)
    {
        if (string.IsNullOrWhiteSpace(uniqueId))
        {
            return null;
        }

        lock (_sync)
        {
            return LoadCore().FirstOrDefault(item =>
                string.Equals(item.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase));
        }
    }

    private List<ModSourceRecord> LoadCore()
    {
        LastError = null;
        try
        {
            if (!File.Exists(_filePath))
            {
                return [];
            }

            var json = File.ReadAllText(_filePath);
            var model = JsonSerializer.Deserialize<FileModel>(json, JsonOptions);
            return model?.Records ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LastError = "读取模组来源记录失败：" + ex.Message;
            return [];
        }
    }

    private void SaveCore(List<ModSourceRecord> records)
    {
        LastError = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(new FileModel { Records = records }, JsonOptions);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = "保存模组来源记录失败：" + ex.Message;
        }
    }

    private sealed class FileModel
    {
        public int Version { get; set; } = 1;

        public List<ModSourceRecord> Records { get; set; } = [];
    }
}
