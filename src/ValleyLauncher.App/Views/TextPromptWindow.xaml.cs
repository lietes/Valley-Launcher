using System.Windows;
using ValleyLauncher.App.Behaviors;

namespace ValleyLauncher.App.Views;

public partial class TextPromptWindow : Window
{
    private readonly Func<string, string?> _validate;

    public TextPromptWindow(
        string title,
        string value,
        Func<string, string?> validate,
        int? currentCount = null,
        string? fieldLabel = null,
        string? confirmText = null)
    {
        InitializeComponent();
        Title = title;
        _validate = validate;
        if (!string.IsNullOrWhiteSpace(fieldLabel))
        {
            FieldLabel.Text = fieldLabel;
            System.Windows.Automation.AutomationProperties.SetName(Input, fieldLabel);
        }
        Input.Text = value;
        Input.TextChanged += (_, _) => ValidateInput();
        if (currentCount.HasValue)
        {
            FromCurrentLabel.Text = $"沿用当前开关  ·  {currentCount} 个已启用";
            Confirm.Content = "创建并使用";
        }
        else
        {
            Options.Visibility = Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(confirmText))
            {
                Confirm.Content = confirmText;
            }
        }

        ValidateInput();
        Loaded += (_, _) => { Motion.EnterDialog(RootPanel); Input.Focus(); Input.SelectAll(); };
    }

    public string Value => Input.Text.Trim();
    public bool StartEmpty => Empty.IsChecked == true;

    public bool Ask()
    {
        if (Application.Current?.MainWindow is { } owner && owner != this) Owner = owner;
        return ShowDialog() == true;
    }

    private bool ValidateInput()
    {
        var error = _validate(Value);
        ErrorText.Text = error;
        ErrorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        return Confirm.IsEnabled = error is null;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (ValidateInput()) DialogResult = true;
    }
}
