using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ValleyLauncher.App.Behaviors;

namespace ValleyLauncher.App.Views;

public enum ConfirmDialogResult
{
    Cancel = 0,
    Primary = 1,
    Secondary = 2
}

/// <summary>
/// 统一的无边框主题确认弹窗：替代系统原生 MessageBox，支持单/双/三按钮、危险操作强调与对称开合动效。
/// </summary>
public partial class ConfirmDialog : Window
{
    private readonly Button _initialFocusButton;
    private bool _isClosing;
    private bool _allowClose;

    public ConfirmDialogResult Result { get; private set; } = ConfirmDialogResult.Cancel;

    internal bool IsClosingAnimated => _isClosing;

    public ConfirmDialog(
        string title,
        string message,
        string? note = null,
        string primaryText = "确定",
        string? secondaryText = null,
        string? cancelText = null,
        bool isDanger = false,
        bool highlightNoteAsDanger = false,
        string? detailText = null)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;

        if (!string.IsNullOrWhiteSpace(detailText))
        {
            DetailText.Text = detailText.Trim();
            DetailContainer.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            NoteText.Text = note.Trim();
            NoteText.Visibility = Visibility.Visible;
            if (highlightNoteAsDanger)
            {
                NoteText.SetResourceReference(TextBlock.ForegroundProperty, "ErrBrush");
            }
        }

        PrimaryButton.Content = primaryText;
        if (isDanger)
        {
            PrimaryButton.Style = (Style)Resources["DangerButton"];
        }

        var hasSecondary = !string.IsNullOrWhiteSpace(secondaryText);
        var hasCancel = !string.IsNullOrWhiteSpace(cancelText);

        if (hasSecondary)
        {
            SecondaryButton.Content = secondaryText;
            SecondaryButton.Visibility = Visibility.Visible;
        }

        if (hasCancel && hasSecondary)
        {
            // 三按钮布局：将「取消」放到左侧，与右侧两个执行动作拉开距离，防止误点。
            CancelLeftButton.Content = cancelText;
            CancelLeftButton.Visibility = Visibility.Visible;
        }
        else if (hasCancel)
        {
            CancelRightButton.Content = cancelText;
            CancelRightButton.Visibility = Visibility.Visible;
        }

        // 危险操作默认聚焦「取消」，避免手快按回车误删；常规操作默认聚焦主按钮。
        if (isDanger && hasCancel)
        {
            _initialFocusButton = hasSecondary ? CancelLeftButton : CancelRightButton;
        }
        else
        {
            PrimaryButton.IsDefault = true;
            _initialFocusButton = PrimaryButton;
        }

        if (Motion.Enabled)
        {
            CardRoot.Opacity = 0;
            CardScale.ScaleX = 0.94;
            CardScale.ScaleY = 0.94;
            CardShift.Y = 12;
        }

        ContentRendered += OnContentRendered;
    }

    public static ConfirmDialogResult ShowThreeWay(
        Window? owner,
        string title,
        string message,
        string? note,
        string primaryText,
        string secondaryText,
        string cancelText = "取消")
    {
        var dialog = new ConfirmDialog(
            title, message, note,
            primaryText: primaryText,
            secondaryText: secondaryText,
            cancelText: cancelText);
        return dialog.ShowModal(owner);
    }

    public static bool ShowConfirm(
        Window? owner,
        string title,
        string message,
        string? note = null,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false,
        bool highlightNoteAsDanger = false,
        string? detailText = null)
    {
        var dialog = new ConfirmDialog(
            title, message, note,
            primaryText: confirmText,
            cancelText: cancelText,
            isDanger: isDanger,
            highlightNoteAsDanger: highlightNoteAsDanger,
            detailText: detailText);
        return dialog.ShowModal(owner) == ConfirmDialogResult.Primary;
    }

    public static void ShowNotice(
        Window? owner,
        string title,
        string message,
        string? note = null,
        string okText = "知道了")
    {
        var dialog = new ConfirmDialog(title, message, note, primaryText: okText);
        dialog.ShowModal(owner);
    }

    public ConfirmDialogResult ShowModal(Window? owner)
    {
        var resolvedOwner = owner ?? Application.Current?.MainWindow;
        if (resolvedOwner is not null && resolvedOwner != this && resolvedOwner.IsVisible)
        {
            Owner = resolvedOwner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        ShowDialog();
        return Result;
    }

    private void OnContentRendered(object? sender, EventArgs e)
    {
        PlayEnter();
        _initialFocusButton.Focus();
    }

    private void PlayEnter()
    {
        CardRoot.BeginAnimation(OpacityProperty, null);
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CardShift.BeginAnimation(TranslateTransform.YProperty, null);

        CardRoot.Opacity = 1;
        CardScale.ScaleX = 1;
        CardScale.ScaleY = 1;
        CardShift.Y = 0;

        if (!Motion.Enabled)
        {
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        CardRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(175))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = easeOut
        });
        var scaleAnim = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(225))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = easeOut
        };
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        CardShift.BeginAnimation(TranslateTransform.YProperty, Motion.Settle(12, 0, 1.0, 225));
    }

    internal void CloseAnimated(ConfirmDialogResult result)
    {
        if (_isClosing)
        {
            return;
        }

        Result = result;
        _isClosing = true;
        CardRoot.IsHitTestVisible = false;

        if (!Motion.Enabled || !IsLoaded || !IsVisible)
        {
            _allowClose = true;
            Close();
            return;
        }

        var currentOpacity = CardRoot.Opacity;
        var currentScaleX = CardScale.ScaleX;
        var currentScaleY = CardScale.ScaleY;
        var currentY = CardShift.Y;

        CardRoot.BeginAnimation(OpacityProperty, null);
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CardShift.BeginAnimation(TranslateTransform.YProperty, null);

        CardRoot.Opacity = currentOpacity;
        CardScale.ScaleX = currentScaleX;
        CardScale.ScaleY = currentScaleY;
        CardShift.Y = currentY;

        var easeIn = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var duration = TimeSpan.FromMilliseconds(130);
        var fadeOut = new DoubleAnimation(currentOpacity, 0, duration) { EasingFunction = easeIn };
        fadeOut.Completed += (_, _) =>
        {
            _allowClose = true;
            Close();
        };

        CardRoot.BeginAnimation(OpacityProperty, fadeOut);
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(currentScaleX, 0.96, duration) { EasingFunction = easeIn });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(currentScaleY, 0.96, duration) { EasingFunction = easeIn });
        CardShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(currentY, 8, duration) { EasingFunction = easeIn });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            CloseAnimated(ConfirmDialogResult.Cancel);
            return;
        }

        base.OnClosing(e);
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e) => CloseAnimated(ConfirmDialogResult.Primary);

    private void OnSecondaryClick(object sender, RoutedEventArgs e) => CloseAnimated(ConfirmDialogResult.Secondary);

    private void OnCancelClick(object sender, RoutedEventArgs e) => CloseAnimated(ConfirmDialogResult.Cancel);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        CloseAnimated(ConfirmDialogResult.Cancel);
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        // 点击按钮或滚动内容区时不抢拖拽，其余空白区域允许拖动弹窗位置。
        if (e.OriginalSource is DependencyObject source && IsInteractiveAncestor(source))
        {
            return;
        }

        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private static bool IsInteractiveAncestor(DependencyObject node)
    {
        var current = node;
        while (current is not null)
        {
            if (current is Button or System.Windows.Controls.Primitives.ScrollBar or ScrollViewer)
            {
                return true;
            }

            var parent = current is Visual ? VisualTreeHelper.GetParent(current) : null;
            current = parent ?? LogicalTreeHelper.GetParent(current);
        }

        return false;
    }
}
