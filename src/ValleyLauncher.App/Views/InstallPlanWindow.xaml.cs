using System.Windows;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.App.Views;

/// <summary>安装预览：把所有要发生的事摆出来，用户点「安装」才真的写磁盘。</summary>
public partial class InstallPlanWindow : Window
{
    public InstallPlanWindow(InstallPlan plan)
    {
        Plan = plan;
        DataContext = new InstallPlanViewModel(plan);
        InitializeComponent();
        Loaded += (_, _) => Motion.EnterDialog(RootPanel);
    }

    public InstallPlan Plan { get; }

    public bool Confirmed { get; private set; }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        DialogResult = false;
        Close();
    }
}
