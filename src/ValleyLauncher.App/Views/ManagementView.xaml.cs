using System.Windows;
using System.Windows.Controls;

namespace ValleyLauncher.App.Views;

public partial class ManagementView : UserControl
{
    public ManagementView() => InitializeComponent();

    private void OnPlanPillClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
            window.OpenProfileMenu((FrameworkElement)sender);
    }

    private async void OnImportClick(object sender, RoutedEventArgs e) =>
        await InstalledMods.ChooseArchivesAsync();
}
