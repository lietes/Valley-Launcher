using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.App.Views;

namespace ValleyLauncher.App;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _viewModel;

    internal System.Windows.Controls.ScrollViewer? FindHomeScroll()
    {
        return Visit(this);
        static System.Windows.Controls.ScrollViewer? Visit(DependencyObject parent)
        {
            if (parent is FrameworkElement { IsVisible: false }) return null;
            if (parent is JournalHomeView or HomeView)
                return ((System.Windows.Controls.UserControl)parent).Content as System.Windows.Controls.ScrollViewer;
            for(int i=0; i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
                if(Visit(System.Windows.Media.VisualTreeHelper.GetChild(parent,i)) is { } found) return found;
            return null;
        }
    }

    public MainWindow(ShellViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject target &&
                FindSettingsItem(target) is { } settings)
                settings.RegisterSettingsClick();
        };
        viewModel.ModsPage.AcceptInstallNotice = viewModel.DiscoverPage.AcceptInstallNotice =
            () => viewModel.AcceptFirstInstall(() => ConfirmDialog.ShowConfirm(this,
                "首次安装模组", "支持解压后可直接放入 Mods 文件夹的模组。",
                "需要覆盖原文件的汉化包或补丁，请按作者说明手动安装。", "继续", "取消"));
        // 先提交导航动画和新页面，再读取游戏状态、下载记录等信息。
        Loaded += (_, _) => viewModel.ScheduleRefresh = action =>
            Dispatcher.InvokeAsync(action, DispatcherPriority.ContextIdle);
        Closing += (_, e) =>
        {
            if (!viewModel.ModsPage.IsImportBusy) return;
            e.Cancel = true;
            ConfirmDialog.ShowNotice(this, "正在安装模组", "正在处理模组安装，请在完成后关闭启动器。");
        };
        Closed += (_, _) =>
        {
            viewModel.ScheduleRefresh = null;
            viewModel.DownloadTray.Dispose();
        };
        viewModel.AskSaveChanges = name => ConfirmDialog.ShowThreeWay(
            this,
            "有未保存的开关",
            $"要把当前改动保存到「{name}」吗？",
            "若不保存，将直接切换到目标方案，原方案保持不变。",
            primaryText: "保存并切换",
            secondaryText: "不保存",
            cancelText: "取消") switch
            {
                ConfirmDialogResult.Primary => true,
                ConfirmDialogResult.Secondary => false,
                _ => null
            };
        viewModel.ConfirmDeletion = (name, target) => ConfirmDialog.ShowConfirm(
            this,
            "删除方案",
            $"确定删除「{name}」并切换到「{target}」吗？",
            "只删除方案记录，模组文件会保留。" +
            (viewModel.HasProfileChanges ? "\n当前未保存的开关将被替换。" : ""),
            confirmText: "删除方案",
            isDanger: true);
        viewModel.ConfirmInactiveDeletion = name => ConfirmDialog.ShowConfirm(
            this,
            "删除方案",
            $"确定删除方案「{name}」吗？",
            "只删除方案记录，模组文件会保留。",
            confirmText: "删除方案",
            isDanger: true);
        viewModel.ConfirmRemoveAllMissing = (name, count) => ConfirmDialog.ShowConfirm(
            this,
            "移除缺失模组记录",
            $"从方案「{name}」中移除全部 {count} 条缺失模组记录？",
            "后续重新安装这些模组后需手动启用。",
            confirmText: "全部移除");
        viewModel.ModsPage.ConfirmPermanentDelete = mods =>
        {
            const string dangerNote = "文件夹将直接删除（不进入回收站）且无法撤销；当前方案中的对应记录也会同步移除。";
            if (mods.Count == 1)
            {
                var mod = mods[0];
                return ConfirmDialog.ShowConfirm(
                    this,
                    "永久删除模组",
                    $"确定要永久删除「{mod.DisplayName}」吗？",
                    dangerNote,
                    confirmText: "永久删除",
                    isDanger: true,
                    highlightNoteAsDanger: true,
                    detailText: $"目录：{mod.RelativePath}");
            }

            var preview = string.Join("\n", mods.Take(6).Select(m => $"· {m.DisplayName}（{m.RelativePath}）"));
            if (mods.Count > 6) preview += $"\n…等共 {mods.Count} 个模组";
            return ConfirmDialog.ShowConfirm(
                this,
                "永久删除模组",
                $"确定要永久删除选中的 {mods.Count} 个模组吗？",
                dangerNote,
                confirmText: "永久删除",
                isDanger: true,
                highlightNoteAsDanger: true,
                detailText: preview);
        };
        viewModel.ModsPage.PromptRenameFolder = (currentName, validate) =>
        {
            var prompt = new TextPromptWindow(
                "重命名文件夹",
                currentName,
                validate,
                fieldLabel: "文件夹名称",
                confirmText: "重命名");
            return prompt.Ask() ? prompt.Value : null;
        };
        viewModel.ModsPage.ConfirmDeleteFolder = (folderName, relativePath, mods) =>
        {
            if (mods.Count == 0)
            {
                return ConfirmDialog.ShowConfirm(
                    this,
                    "删除文件夹",
                    $"确定要删除文件夹「{folderName}」吗？",
                    "文件夹和其中的所有文件将永久删除，不进入回收站。",
                    confirmText: "删除文件夹",
                    isDanger: true,
                    highlightNoteAsDanger: true,
                    detailText: $"目录：{relativePath}");
            }

            var preview = string.Join("\n", mods.Take(6).Select(m => $"· {m.DisplayName}"));
            if (mods.Count > 6) preview += $"\n…等共 {mods.Count} 个模组";
            return ConfirmDialog.ShowConfirm(
                this,
                "删除文件夹",
                $"确定要删除文件夹「{folderName}」（含 {mods.Count} 个模组）吗？",
                "整个文件夹及内部全部模组与配置将直接删除（不进入回收站）且无法撤销；当前方案中的对应记录也会同步移除。",
                confirmText: "永久删除",
                isDanger: true,
                highlightNoteAsDanger: true,
                detailText: $"目录：{relativePath}\n{preview}");
        };
        viewModel.ReportProfileError = message => ConfirmDialog.ShowNotice(this, "模组方案", message);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.S &&
                System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control &&
                viewModel.IsOnModsPage)
            {
                if (!e.IsRepeat && viewModel.HasProfileChanges) viewModel.CaptureProfileCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Escape)
            {
                if (viewModel.DownloadTray.IsPopoverOpen)
                {
                    viewModel.DownloadTray.ClosePopoverCommand.Execute(null);
                    e.Handled = true;
                }
                else if (viewModel.IsOnModsPage && viewModel.ModsPage.HasActiveModInfo)
                {
                    viewModel.ModsPage.CloseModInfo();
                    e.Handled = true;
                }
                else if (viewModel.IsOnModsPage && viewModel.ModsPage.IsMissingModsVisible)
                {
                    viewModel.ModsPage.CloseMissingMods();
                    e.Handled = true;
                }
            }
        };
        SourceInitialized += (_, _) =>
        {
            EnableSystemWindowTransitions();
            RoundWindowCorners();
            UpdateMaximizedPadding();
        };
        StateChanged += (_, _) => UpdateMaximizedPadding();
    }

    private static SettingsPageViewModel? FindSettingsItem(DependencyObject? source)
    {
        while (source is System.Windows.Media.Visual)
        {
            if (source is System.Windows.Controls.ListBoxItem item)
                return item.DataContext as SettingsPageViewModel;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    internal void ShowWelcome()
    {
        var page = _viewModel.SettingsPage;
        var found = page.Game.IsValid;
        var ready = found && page.Game.HasSmapi;
        var dialog = new ConfirmDialog("欢迎使用 ValleyKit",
            ready ? "已找到星露谷和 SMAPI，可以开始管理模组了。" :
            found ? "已找到星露谷。使用模组前，请先在设置中安装 SMAPI。" :
                    "先选择星露谷的安装目录，启动器会自动识别 Mods 和 SMAPI。",
            found ? page.GamePath : "选择包含 Stardew Valley.exe 的文件夹。",
            primaryText: ready ? "管理模组" : found ? "前往设置" : "选择目录",
            secondaryText: ready ? "更改目录" : null, cancelText: "稍后");
        var choice = dialog.ShowModal(this);
        if (choice == ConfirmDialogResult.Primary && ready)
            _viewModel.ShowMods();
        else if (choice != ConfirmDialogResult.Cancel)
        {
            _viewModel.CurrentPage = page;
            if (!found || choice == ConfirmDialogResult.Secondary) page.BrowseGameCommand.Execute(null);
        }
        _viewModel.FinishWelcome();
    }

    // Windows 11 的圆角偏好：DWMWA_WINDOW_CORNER_PREFERENCE = 33，DWMWCP_ROUND = 2
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    // 系统的最小化/还原过渡只对「带标题栏」的窗口播放，而 WindowStyle="None" 会把 WS_CAPTION 去掉。
    // 这里在建好窗口后把它补回来：系统就重新走自己的动画，窗口外观不变（WindowChrome 自己画客户区）。
    private const int GwlStyle = -16;
    private const int WsCaption = 0x00C00000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newValue);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;

    /// <summary>无边框窗口补回 WS_CAPTION 后，最大化时系统会把尺寸框外扩到工作区外，这里用内边距补偿防止裁掉标题栏和 8px 细滚动条。</summary>
    private void UpdateMaximizedPadding()
    {
        if (WindowState != WindowState.Maximized)
        {
            ShellFrame.Padding = new Thickness(0);
            return;
        }

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        var padX = (GetSystemMetrics(SmCxSizeFrame) + GetSystemMetrics(SmCxPaddedBorder)) / scaleX;
        var padY = (GetSystemMetrics(SmCySizeFrame) + GetSystemMetrics(SmCxPaddedBorder)) / scaleY;
        if (padX <= 0) padX = 7;
        if (padY <= 0) padY = 7;
        ShellFrame.Padding = new Thickness(padX, padY, padX, padY);
    }

    /// <summary>补回 WS_CAPTION，让最小化/还原/最大化重新走系统动画（不影响布局：客户区由 WindowChrome 铺满）。</summary>
    private void EnableSystemWindowTransitions()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLong(handle, GwlStyle);
        if ((style & WsCaption) == WsCaption)
        {
            return;
        }

        _ = SetWindowLong(handle, GwlStyle, style | WsCaption);
        _ = SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder);
    }

    /// <summary>让系统把窗口四角切成小圆角（Win11 才有；旧系统静默忽略）。</summary>
    private void RoundWindowCorners()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // 老系统没有 dwmapi 的这个属性，忽略即可。
        }
        catch (EntryPointNotFoundException)
        {
            // 同上。
        }
    }

    /// <summary>三个布局共用方案菜单。</summary>
    private void OnPlanButtonClick(object sender, RoutedEventArgs e)
        => OpenProfileMenu((FrameworkElement)sender);

    private ProfileMenu? _profileMenu;

    public void OpenProfileMenu(FrameworkElement source)
    {
        if (_profileMenu is { IsOpen: true } current)
        {
            if (!current.IsClosing)
            {
                current.CloseAnimated();
                if (ReferenceEquals(current.PlacementTarget, source)) return;
            }
            else
            {
                current.IsOpen = false;
            }
        }
        var menu = new ProfileMenu(this, source, _viewModel);
        _profileMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_profileMenu, menu)) _profileMenu = null;
        };
        menu.IsOpen = true;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>标题栏空白处：双击切换最大化（拖动由 WindowChrome 的 CaptionHeight 负责）。</summary>
    private void OnTitleBarMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2)
        {
            return;
        }

        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
}
