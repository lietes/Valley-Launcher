using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ValleyLauncher.App.Theme;

/// <summary>true → Collapsed，false → Visible。用于「有内容时才显示」的反向绑定。</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility.Collapsed;
}
