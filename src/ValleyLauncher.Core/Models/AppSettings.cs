using System.Text.Json.Serialization;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.Core.Models;

/// <summary>应用设置。序列化为 %APPDATA%\ValleyLauncher\settings.json。</summary>
public sealed class AppSettings
{
    // ── 路径 ────────────────────────────────────────────────
    public string? GamePath { get; set; }
    public string? ModsPath { get; set; }

    // ── 外观（四个维度互相正交）────────────────────────────
    public LayoutKind Layout { get; set; } = LayoutKind.Journal;
    public PaletteKind Palette { get; set; } = PaletteKind.Autumn;
    public AppearanceMode Theme { get; set; } = AppearanceMode.Light;
    public BackgroundMode Background { get; set; } = BackgroundMode.Solid;

    /// <summary>
    /// 经典侧边栏排版：「当前方案」选择器和「工作空间」标签放回左侧栏（默认关闭，
    /// 关闭时方案选择器在「我的模组」标题右边）。只影响「默认」布局。
    /// </summary>
    public bool ClassicSidebar { get; set; }

    public bool ModFolderView { get; set; }
    public bool FoldSingleModFolders { get; set; }

    /// <summary>允许本窗口使用动画与性能调试工具。实时采样按需开启，不跨会话保留。</summary>
    public bool DebugMode { get; set; }

    public bool InstallNoticeAccepted { get; set; }
    public bool? WelcomeCompleted { get; set; }

    /// <summary>
    /// 实验性功能：未安装模组在发现页查看详情时，额外尝试从 Nexus 前置备注文本中解析最低版本要求（默认关闭）。
    /// 已安装模组始终读取本地 manifest.json 的结构化依赖版本，不受此开关影响。
    /// </summary>
    public bool ExperimentalParseRequirementNotes { get; set; }

    public const IntroStyle DefaultStartupIntro = IntroStyle.Circle;
    private IntroStyle? _startupIntro;
    public IntroStyle StartupIntro
    {
        get => _startupIntro ?? DefaultStartupIntro;
        set => _startupIntro = Enum.IsDefined(value) ? value : DefaultStartupIntro;
    }

    // 旧预览只有开关。新字段优先，后续保存只写 startupIntro。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowStartupIntro
    {
        get => null;
        set { if (value == false) _startupIntro ??= IntroStyle.Off; }
    }

    // ── 下载与协议（第二阶段）──────────────────────────────
    /// <summary>下载文件保存目录；为空时使用用户下载目录下的 ValleyLauncher。</summary>
    public string? DownloadDirectory { get; set; }

    /// <summary>是否注册本程序为 nxm:// 链接的处理程序（默认开启，免费账号下载需要它）。</summary>
    public bool NxmProtocolEnabled { get; set; } = true;

    /// <summary>收到 nxm 授权后自动下载并安装到 Mods（默认开启）。</summary>
    public bool NxmAutoInstall { get; set; } = true;

    /// <summary>收到 nxm 时把启动器切回前台（默认开启）。</summary>
    public bool NxmBringToFront { get; set; } = true;

    /// <summary>启用 nxm 关联前用户原有的处理程序命令；用于关闭时恢复。</summary>
    public string? NxmPreviousHandlerCommand { get; set; }

    // 注意：Nexus API Key 永不保存在这里；它使用 DPAPI 加密存放在 credentials.dat。

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
