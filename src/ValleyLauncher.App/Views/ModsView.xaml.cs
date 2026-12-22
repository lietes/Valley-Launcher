using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class ModsView : UserControl
{
    private ModsPageViewModel? _observedPage;

    public ModsView()
    {
        InitializeComponent();

        // 拖 zip 进来也能导入；整个页面都可以放。
        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;

        // ListBox 的滚动条是模板里生成的，XAML 挂不上附加属性，等布局好了再找出来。
        Loaded += (_, _) =>
        {
            AttachSmoothScroll();
            SubscribePage(DataContext as ModsPageViewModel);
        };
        Unloaded += (_, _) => SubscribePage(null);
        DataContextChanged += (_, e) => SubscribePage(IsLoaded ? e.NewValue as ModsPageViewModel : null);
    }

    private void SubscribePage(ModsPageViewModel? page)
    {
        if (ReferenceEquals(_observedPage, page)) return;
        if (_observedPage is not null)
            _observedPage.PropertyChanged -= OnPagePropertyChanged;
        _observedPage = page;
        if (_observedPage is not null)
            _observedPage.PropertyChanged += OnPagePropertyChanged;
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModsPageViewModel.FilterIndex) && IsVisible)
            Motion.FadeIn(PageScroll, 0.78, 125);
    }

    private void AttachSmoothScroll()
    {
        if (FindDescendant<ScrollViewer>(PageScroll) is { } viewer)
        {
            SmoothScroll.SetIsEnabled(viewer, true);
        }
    }

    /// <summary>标题右边的方案胶囊：菜单和侧栏那个按钮完全一样，都走 MainWindow.OpenProfileMenu。</summary>
    private void OnPlanPillClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
        {
            window.OpenProfileMenu((FrameworkElement)sender);
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private ModsPageViewModel? Page => DataContext as ModsPageViewModel;

    /// <summary>「导入模组」：选 zip → 预览 → 确认后写入。</summary>
    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要安装的模组压缩包",
                Filter = "模组压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                Multiselect = true,
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            RunImport(dialog.FileNames);
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasArchives(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!HasArchives(e))
        {
            return;
        }

        string[] paths;
        try
        {
            paths = ((string[])e.Data.GetData(DataFormats.FileDrop))
                .Where(p => p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        catch (Exception ex)
        {
            Report(ex);
            e.Handled = true;
            return;
        }

        e.Handled = true;
        // 脱离 OLE Drop 回调再解压与弹模态预览框，避免阻塞资源管理器等拖放源进程。
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                RunImport(paths);
            }
            catch (Exception ex)
            {
                Report(ex);
            }
        });
    }

    private static bool HasArchives(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        return e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && paths.Any(p => p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>预览 → 用户确认 → 写磁盘 → 重扫（与下载队列共用同一套流程）。</summary>
    private void RunImport(IReadOnlyList<string> archives)
    {
        if (Page is not { } page || archives.Count == 0)
        {
            return;
        }

        InstallFlow.RunArchives(Window.GetWindow(this), page, archives);
    }

    /// <summary>解压/写入过程中的意外一律落成页面上的红字，不要把整个程序带走。</summary>
    private void Report(Exception ex)
    {
        if (Page is { } page)
        {
            page.CancelImportSafely();
            page.ShowFailure("导入失败：" + ex.Message);
        }

        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "vl-import-error.log"),
                DateTimeOffset.Now + Environment.NewLine + ex + Environment.NewLine,
                System.Text.Encoding.UTF8);
        }
        catch
        {
            // 诊断写不出去也没别的办法了。
        }
    }
}
