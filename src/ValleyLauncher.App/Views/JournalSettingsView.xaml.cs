using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ValleyLauncher.App.ViewModels;
namespace ValleyLauncher.App.Views;
public partial class JournalSettingsView : UserControl
{
    public JournalSettingsView() => InitializeComponent();

    private void OnGamePathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsPageViewModel vm && vm.ApplyGamePathCommand.CanExecute(null))
        {
            vm.ApplyGamePathCommand.Execute(null);
            e.Handled = true;
        }
    }
}
