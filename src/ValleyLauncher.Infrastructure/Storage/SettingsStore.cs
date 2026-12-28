using System.Text.Json;
using System.Text.Json.Serialization;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Theming;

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
        // 兼容旧版枚举名（Window / Pine / Field / Plain / Sage）与新版（Journal / Page / Autumn / Mono）。
        Converters =
        {
            new LayoutKindCompatConverter(),
            new PaletteKindCompatConverter(),
            new IntroStyleConverter(),
            new JsonStringEnumConverter(),
        },
    };

    private readonly string _directory;
    private readonly string _file;
    private readonly GuardedJsonFile<AppSettings> _json;
    public string? ReadError => _json.ReadError;

    /// <summary>便携模式：把这个环境变量指向一个目录，设置就写到那儿而不是 %APPDATA%。</summary>
    public const string DataDirectoryVariable = "VALLEYLAUNCHER_DATA";

    public SettingsStore(string? directory = null)
    {
        string? note = null;
        _directory = directory ?? ResolveDataDirectory(out note);
        LastError = note;
        _file = Path.Combine(_directory, "settings.json");
        _json = new(_file, Options);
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
        var settings = _json.Read();
        LastError = _json.LastError;
        if (ReadError is null) return settings ?? new AppSettings();
        // 设置不可读时，不按默认值注册协议或执行自动安装。
        return new AppSettings { NxmProtocolEnabled = false, NxmAutoInstall = false, NxmBringToFront = false };
    }

    public void Save(AppSettings settings)
    {
        _json.Write(settings);
        LastError = _json.LastError;
    }

    private sealed class IntroStyleConverter : JsonConverter<IntroStyle>
    {
        public override IntroStyle Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String &&
                Enum.TryParse<IntroStyle>(reader.GetString(), true, out var style) && Enum.IsDefined(style))
                return style;
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int index)
                && Enum.IsDefined((IntroStyle)index)) return (IntroStyle)index;
            reader.Skip();
            return AppSettings.DefaultStartupIntro;
        }

        public override void Write(Utf8JsonWriter writer, IntroStyle value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }

    private sealed class LayoutKindCompatConverter : JsonConverter<LayoutKind>
    {
        public override LayoutKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var value = reader.GetString()?.Trim();
                if (string.Equals(value, "Page", StringComparison.OrdinalIgnoreCase))
                {
                    return LayoutKind.Page;
                }

                // "Journal" / "Default" / 已移除的 "Window" 以及未知值均安全回退到默认布局。
                return LayoutKind.Journal;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var num))
            {
                return num == (int)LayoutKind.Page ? LayoutKind.Page : LayoutKind.Journal;
            }

            return LayoutKind.Journal;
        }

        public override void Write(Utf8JsonWriter writer, LayoutKind value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }

    private sealed class PaletteKindCompatConverter : JsonConverter<PaletteKind>
    {
        public override PaletteKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var value = reader.GetString()?.Trim();
                if (string.Equals(value, "Mono", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "Plain", StringComparison.OrdinalIgnoreCase))
                {
                    return PaletteKind.Mono;
                }

                // "Autumn" / 旧版 "Field" / 已移除的 "Pine"、"Sage" 以及尚未启用的春/夏/冬均安全落回默认「秋」。
                return PaletteKind.Autumn;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var num))
            {
                return num == (int)PaletteKind.Mono ? PaletteKind.Mono : PaletteKind.Autumn;
            }

            return PaletteKind.Autumn;
        }

        public override void Write(Utf8JsonWriter writer, PaletteKind value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }
}
