using System.Windows.Controls;
using System.Windows.Input;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnGamePathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (DataContext is SettingsPageViewModel vm && vm.ApplyGamePathCommand.CanExecute(null))
        {
            vm.ApplyGamePathCommand.Execute(null);
        }

        e.Handled = true;
    }
}
