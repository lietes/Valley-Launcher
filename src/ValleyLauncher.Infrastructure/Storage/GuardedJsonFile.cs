using System.Text.Json;

namespace ValleyLauncher.Infrastructure.Storage;

/// <summary>调用方串行访问。首次无文件可以初始化，读取失败只能通过重新读取解除保护。</summary>
internal sealed class GuardedJsonFile<T>(string path, JsonSerializerOptions options, Action<T>? validate = null)
    where T : class
{
    private string? _snapshot;
    private bool _loaded;
    public string? ReadError { get; private set; }
    public string? LastError { get; private set; }

    private string? ReadText()
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private T Parse(string text)
    {
        var model = JsonSerializer.Deserialize<T>(text, options) ?? throw new JsonException("内容为空。");
        validate?.Invoke(model);
        return model;
    }

    public T? Read()
    {
        try
        {
            var text = ReadText();
            var model = text is null ? null : Parse(text);
            _snapshot = text;
            _loaded = true;
            LastError = ReadError = null;
            return model;
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            LastError = ReadError = $"无法读取 {Path.GetFileName(path)}，已暂停覆盖。{ex.Message}";
            return null;
        }
    }

    public bool Write(T model)
    {
        if (ReadError is not null) return false;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var json = JsonSerializer.Serialize(model, options);
            File.WriteAllText(temp, json);
            var written = File.ReadAllText(temp);
            if (written != json) throw new IOException("临时文件校验失败。");
            Parse(written);
            var previous = ReadText();
            if ((!_loaded && previous is not null) || previous != _snapshot)
                throw new IOException("原文件已更改，请重新加载后再保存。");
            if (previous is null) File.Move(temp, path);
            else File.Replace(temp, path, path + ".bak");
            _snapshot = json;
            _loaded = true;
            LastError = null;
            return true;
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            LastError = $"无法保存 {Path.GetFileName(path)}。{ex.Message}";
            return false;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (IsDataError(ex)) { }
        }
    }

    private static bool IsDataError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or JsonException or NotSupportedException or ArgumentException or System.Security.SecurityException;
}
