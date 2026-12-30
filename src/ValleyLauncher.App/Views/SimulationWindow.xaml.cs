using System.Windows;
using System.Windows.Controls;
using ValleyLauncher.App.Diagnostics;

namespace ValleyLauncher.App.Views;

public partial class SimulationWindow : Window
{
    private SimulationSession? _session;

    internal SimulationWindow(string group)
    {
        InitializeComponent();
        Groups.ItemsSource = new[] { "发现模组", "模组详情", "下载队列" };
        Groups.SelectedIndex = group switch { "detail" => 1, "queue" => 2, _ => 0 };
        Closed += (_,_) => { _session?.Dispose(); _session = null; };
    }

    private void OnGroupChanged(object sender, SelectionChangedEventArgs e)
    {
        int group = Groups.SelectedIndex;
        if (group < 0) return;
        Choices.Children.Clear();
        foreach (var option in SimulationSession.Scenarios[group])
        {
            var button = new Button { Content = option, Margin = new Thickness(0,6,7,0),
                Height = 31, Padding = new Thickness(12,0,12,0) };
            button.Click += (_,_) => Preview(option);
            Choices.Children.Add(button);
        }
        Preview(SimulationSession.Scenarios[group][0]);
    }

    private async void Preview(string option)
    {
        _session?.Dispose();
        var session = _session = new SimulationSession(option);
        foreach (Button button in Choices.Children)
            button.Style = (Style)FindResource(Equals(button.Content,option) ? "PrimaryButton" : "SecondaryButton");
        Result.Text = option;
        Result.Visibility = Visibility.Collapsed;
        try
        {
            if (Groups.SelectedIndex == 2)
            {
                var card = new DownloadQueueCard { DataContext = session.CreateQueuePage(), Margin = new Thickness(24) };
                Host.Content = new ScrollViewer { Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                // 仅用于查看快照，历史记录可展开。命令层同时禁用会访问本机的操作。
                card.Loaded += (_,_) =>
                {
                    if (option is "完成" or "已取消" or "全部")
                        foreach (var expander in Descendants<Expander>(card)) expander.IsExpanded = true;
                };
                return;
            }
            var page = session.CreateDiscoverPage();
            Host.Content = new DiscoverView { DataContext = page };
            await session.ShowAsync(page, Groups.SelectedIndex == 1);
            if (session == _session && session.Result != option)
            {
                Result.Text = session.Result;
                Result.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_session != session) return;
            Result.Text = ex.Message;
            Result.Visibility = Visibility.Visible;
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i=0; i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }
}
