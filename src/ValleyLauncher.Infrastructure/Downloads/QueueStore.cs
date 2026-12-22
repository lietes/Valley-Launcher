using System.Text.Json;
using System.Text.Json.Serialization;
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

    private readonly string _filePath;
    private readonly object _sync = new();

    public QueueStore(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public string? LastError { get; private set; }

    public IReadOnlyList<DownloadJob> Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return [];
                }

                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return [];
                }

                var file = JsonSerializer.Deserialize<QueueFile>(json, JsonOptions);
                if (file is null || file.Version != CurrentVersion || file.Jobs is null)
                {
                    return [];
                }

                return file.Jobs
                    .Where(j => j is not null && j.Id != Guid.Empty && j.ModId > 0 && j.FileId > 0)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                LastError = "读取下载队列失败：" + ex.Message;
                return [];
            }
        }
    }

    public bool Save(IEnumerable<DownloadJob> jobs)
    {
        lock (_sync)
        {
            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var file = new QueueFile
                {
                    Version = CurrentVersion,
                    Jobs = jobs.ToList()
                };

                var json = JsonSerializer.Serialize(file, JsonOptions);
                var temp = _filePath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, _filePath, overwrite: true);
                LastError = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                LastError = "保存下载队列失败：" + ex.Message;
                return false;
            }
        }
    }

    private sealed class QueueFile
    {
        public int Version { get; set; }

        public List<DownloadJob>? Jobs { get; set; }
    }
}
