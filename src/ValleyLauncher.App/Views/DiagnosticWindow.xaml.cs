using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using ValleyLauncher.App.Behaviors;

namespace ValleyLauncher.App.Views;

internal partial class DiagnosticWindow : Window
{
    internal DiagnosticWindow(string report)
    {
        InitializeComponent();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        Summary.Text = report;
        Loaded += (_, _) => Motion.EnterDialog(RootPanel);
    }

    private void Copy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Summary.Text);
            CopyStatus.Text = "已复制到剪贴板";
        }
        catch (ExternalException)
        {
            CopyStatus.Text = "剪贴板正忙，请重试或手动选择文本。";
        }
        Motion.RevealElement(CopyStatus, fromY: 4, ms: 165);
    }

    private void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F12 || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        Close();
    }
}
