using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class DebugModeSetting : UserControl
{
    public DebugModeSetting()
    {
        InitializeComponent();
        Loaded += (_, _) => RevealIfRequested();
        IsVisibleChanged += (_, _) => RevealIfRequested();
    }

    private void RevealIfRequested()
    {
        if (!IsLoaded || !IsVisible || DataContext is not SettingsPageViewModel { RevealDebugTools:true } page) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible || DataContext != page || !page.RevealDebugTools) return;
            page.RevealDebugTools = false;
            BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void OpenPreview(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel { DebugMode: true } ||
            sender is not Button { Tag: string group }) return;
        new SimulationWindow(group) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private async void UseDataTool(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel { DebugMode: true } page ||
            sender is not Button { Tag: string action } button) return;
        var owner = Window.GetWindow(this);
        button.IsEnabled = false;
        try
        {
            if (action == "export")
            {
                var dialog = new SaveFileDialog { Filter = "文本文件|*.txt", DefaultExt = ".txt",
                    FileName = $"ValleyKit-{DateTime.Now:yyyyMMdd-HHmmss}.txt" };
                if (dialog.ShowDialog(owner) != true) return;
                await page.ExportDiagnosticLogAsync(dialog.FileName);
                return;
            }
            var text = action switch
            {
                "queue" => "移除全部下载记录和待安装任务，保留已下载的文件。正在下载或安装时无法重置。",
                "settings" => "恢复外观、模组视图、实验选项、下载行为和首次安装提示。自动安装将开启。保留账号、路径、协议关联、调试模式、模组和方案。",
                "cache" => "删除本机的模组图片缓存，后续浏览时将重新下载。",
                _ => null
            };
            if (text == null || !ConfirmDialog.ShowConfirm(owner, button.Content.ToString()!, text,
                confirmText: "确认", isDanger: true)) return;
            var message = await page.RunDataToolAsync(action);
            if (owner?.IsVisible == true) ConfirmDialog.ShowNotice(owner, "本机数据", message);
        }
        catch (Exception ex)
        {
            if (owner?.IsVisible == true) ConfirmDialog.ShowNotice(owner, "操作失败", ex.Message);
        }
        finally { button.IsEnabled = true; }
    }
}
