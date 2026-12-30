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
    // 默认文件随程序集分发；用户文件只写差异。仍通过 GuardedJsonFile 保护原文件与外部更改。
    private readonly GuardedJsonFile<Dictionary<string, JsonElement>> _json;
    private readonly Dictionary<string, JsonElement> _defaults;
    public bool NeedsWelcome { get; private set; }

    public static AppSettings DistributionDefaults()
    {
        using var stream = typeof(SettingsStore).Assembly.GetManifestResourceStream("settings.defaults.json")
            ?? throw new InvalidOperationException("缺少默认设置。");
        return JsonSerializer.Deserialize<AppSettings>(stream, Options) ?? throw new JsonException();
    }

    private AppSettings Merge(Dictionary<string, JsonElement> overrides)
    {
        var values = new Dictionary<string, JsonElement>(_defaults, StringComparer.OrdinalIgnoreCase);
        if (overrides.Keys.Any(k => k.Equals("showStartupIntro", StringComparison.OrdinalIgnoreCase)))
            values.Remove("startupIntro");
        foreach (var (key, value) in overrides) values[key] = value;
        return JsonSerializer.SerializeToElement(values, Options).Deserialize<AppSettings>(Options)
            ?? throw new JsonException();
    }
    public string? ReadError => _json.ReadError;

    /// <summary>便携模式：把这个环境变量指向一个目录，设置就写到那儿而不是 %APPDATA%。</summary>
    public const string DataDirectoryVariable = "VALLEYLAUNCHER_DATA";

    public SettingsStore(string? directory = null)
    {
        string? note = null;
        _directory = directory ?? ResolveDataDirectory(out note);
        LastError = note;
        _file = Path.Combine(_directory, "settings.json");
        _defaults = JsonSerializer.SerializeToElement(DistributionDefaults(), Options)
            .Deserialize<Dictionary<string, JsonElement>>(Options)!;
        _json = new(_file, Options, values => Merge(values));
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

        note = "无法保存设置，退出后更改将丢失";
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
        var values = _json.Read();
        LastError = _json.LastError;
        NeedsWelcome = false;
        if (ReadError is null)
        {
            var settings = values is null ? DistributionDefaults() : Merge(values);
            // 旧用户没有此字段。新用户在自动探测路径引发保存后仍应看到引导。
            settings.WelcomeCompleted ??= values is not null;
            NeedsWelcome = settings.WelcomeCompleted == false;
            return settings;
        }
        // 设置不可读时，不按默认值注册协议或执行自动安装。
        return new AppSettings { NxmProtocolEnabled = false, NxmAutoInstall = false, NxmBringToFront = false };
    }

    public void Save(AppSettings settings)
    {
        var overrides = new Dictionary<string, JsonElement>();
        foreach (var field in JsonSerializer.SerializeToElement(settings, Options).EnumerateObject())
        {
            if (!_defaults.TryGetValue(field.Name, out var baseline) || !JsonElement.DeepEquals(field.Value, baseline))
                overrides[field.Name] = field.Value;
        }
        _json.Write(overrides);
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
