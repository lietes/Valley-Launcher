using System.Text.Json;
using System.Text.Json.Serialization;
using ValleyLauncher.Infrastructure.Storage;
using ValleyLauncher.Core.Downloads;

namespace ValleyLauncher.Infrastructure.Downloads;

/// <summary>
/// Persists the download queue. Jobs never contain download URLs, auth keys or nxm tickets,
/// so a saved queue cannot leak reusable credentials.
/// </summary>
public sealed class QueueStore
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly GuardedJsonFile<QueueFile> _json;
    // 首次读取失败后才恢复出来的任务，从未交给当前会话，不能当作用户已经删除。
    private readonly Dictionary<Guid, DownloadJob> _recovered = [];
    public string FilePath { get; }
    public string? LastError { get; private set; }

    public QueueStore(string filePath)
    {
        FilePath = filePath;
        _json = new(filePath, JsonOptions, file =>
        {
            if (file.Version != CurrentVersion || file.Jobs is null ||
                file.Jobs.Any(j => j is null || j.Id == Guid.Empty || j.ModId <= 0 || j.FileId <= 0 ||
                    !Enum.IsDefined(j.State)) || file.Jobs.DistinctBy(j => j.Id).Count() != file.Jobs.Count)
                throw new JsonException("不支持的队列版本或任务格式。");
        });
    }

    public IReadOnlyList<DownloadJob> Load()
    {
        lock (_sync)
        {
            var file = _json.Read();
            LastError = _json.LastError;
            if (LastError is null) _recovered.Clear();
            return file?.Jobs ?? [];
        }
    }

    public bool Save(IEnumerable<DownloadJob> jobs)
    {
        lock (_sync)
        {
            var current = jobs.ToList();
            if (_json.ReadError is not null)
            {
                var restored = _json.Read();
                LastError = _json.LastError;
                if (LastError is not null) return false;
                foreach (var job in restored?.Jobs ?? []) _recovered[job.Id] = job;
            }
            foreach (var job in current)
            {
                if (!_recovered.TryGetValue(job.Id, out var old)) continue;
                if (old != job)
                {
                    LastError = "下载任务与恢复的记录冲突，未覆盖原文件。";
                    return false;
                }
                _recovered.Remove(job.Id);
            }
            current.AddRange(_recovered.Values);
            var saved = _json.Write(new QueueFile(CurrentVersion, current));
            LastError = _json.LastError;
            return saved;
        }
    }

    private sealed record QueueFile(int Version, List<DownloadJob> Jobs);
}
