using System.Text.Json;
using ValleyLauncher.Core.Models;

namespace ValleyLauncher.Infrastructure.Storage;

/// <summary>
/// settings.json 的读写。写入走「临时文件 + 替换」，避免半截文件把设置写坏。
/// 数据目录不可写时不会抛异常：换一个能写的位置，并把原因留在 <see cref="LastError"/>。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // 允许 "pine" / "light" 这样的字符串枚举，手写或旧版设置文件不会把整份设置读废。
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly string _directory;
    private readonly string _file;

    /// <summary>便携模式：把这个环境变量指向一个目录，设置就写到那儿而不是 %APPDATA%。</summary>
    public const string DataDirectoryVariable = "VALLEYLAUNCHER_DATA";

    public SettingsStore(string? directory = null)
    {
        var resolved = ResolveDataDirectory(out var note);
        _directory = directory ?? resolved;
        LastError = directory is null ? note : null;
        _file = Path.Combine(_directory, "settings.json");
    }

    public string FilePath => _file;

    /// <summary>实际使用的数据目录（settings.json 所在目录）。</summary>
    public string DataDirectory => _directory;

    /// <summary>最近一次写盘失败的原因；写成功时为 null。</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// 挑一个能写的目录：便携模式环境变量 → %APPDATA%\ValleyLauncher →
    /// %LOCALAPPDATA%\ValleyLauncher → exe 旁边的 data\。
    /// </summary>
    public static string ResolveDataDirectory(out string? note)
    {
        note = null;

        var portable = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(portable))
        {
            return portable;
        }

        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ValleyLauncher");
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ValleyLauncher");
        var beside = Path.Combine(AppContext.BaseDirectory, "data");

        foreach (var candidate in new[] { roaming, local, beside })
        {
            if (IsWritable(candidate))
            {
                return candidate;
            }
        }

        note = "数据目录都写不了，这次的改动只会留在内存里（关掉就丢）。";
        return roaming;
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_file))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(_file);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch (Exception)
        {
            // 设置文件坏了不该让程序打不开：退回默认值，下次保存时覆盖。
            return new AppSettings();
        }
    }

    /// <summary>写设置；失败只记 <see cref="LastError"/>，不影响界面继续用。</summary>
    public void Save(AppSettings settings)
    {
        try
        {
            System.IO.Directory.CreateDirectory(_directory);
            var json = JsonSerializer.Serialize(settings, Options);
            var temp = _file + ".tmp";

            File.WriteAllText(temp, json);
            if (File.Exists(_file))
            {
                File.Replace(temp, _file, null);
            }
            else
            {
                File.Move(temp, _file);
            }

            LastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"设置写不进 {_directory}：{ex.Message}";
        }
    }
}
