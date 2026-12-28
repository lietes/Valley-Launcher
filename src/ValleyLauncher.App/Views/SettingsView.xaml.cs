using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class SettingsView : UserControl
{
    private SettingsPageViewModel? _subscribedViewModel;
    private DispatcherOperation? _focusOperation;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as SettingsPageViewModel);
        TryConsumeAndFocusNexus();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelPendingFocus();
        AttachViewModel(null);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        AttachViewModel(e.NewValue as SettingsPageViewModel);
        TryConsumeAndFocusNexus();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            if (IsLoaded)
            {
                AttachViewModel(DataContext as SettingsPageViewModel);
            }

            TryConsumeAndFocusNexus();
        }
        else
        {
            CancelPendingFocus();
        }
    }

    private void AttachViewModel(SettingsPageViewModel? viewModel)
    {
        if (ReferenceEquals(_subscribedViewModel, viewModel))
        {
            return;
        }

        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.FocusNexusRequested -= OnFocusNexusRequested;
        }

        _subscribedViewModel = viewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.FocusNexusRequested += OnFocusNexusRequested;
        }
    }

    private void OnFocusNexusRequested()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(TryConsumeAndFocusNexus, DispatcherPriority.Loaded);
            return;
        }

        TryConsumeAndFocusNexus();
    }

    private void TryConsumeAndFocusNexus()
    {
        if (!IsLoaded || !IsVisible)
        {
            return;
        }

        var vm = _subscribedViewModel ?? DataContext as SettingsPageViewModel;
        if (vm is null || !vm.ConsumePendingFocusNexus())
        {
            return;
        }

        _focusOperation?.Abort();
        _focusOperation = Dispatcher.InvokeAsync(() =>
        {
            _focusOperation = null;
            if (!IsLoaded || !IsVisible)
            {
                return;
            }

            FocusNexusSection(SettingsScroll, NexusSection, NexusFocusCue);
        }, DispatcherPriority.Loaded);
    }

    private void CancelPendingFocus()
    {
        _focusOperation?.Abort();
        _focusOperation = null;
        ClearNexusFocusCue(NexusFocusCue);
    }

    internal static void FocusNexusSection(ScrollViewer scroll, FrameworkElement nexusSection, UIElement focusCue)
    {
        scroll.UpdateLayout();

        var scrolled = false;
        if (scroll.Content is FrameworkElement scrollContent && scrollContent.IsAncestorOf(nexusSection))
        {
            try
            {
                var top = nexusSection.TransformToAncestor(scrollContent).Transform(new Point(0, 0)).Y;
                var targetOffset = Math.Max(0, top + scrollContent.Margin.Top - 16);
                scroll.ScrollToVerticalOffset(targetOffset);
                scrolled = true;
            }
            catch (InvalidOperationException)
            {
                // Fall back to BringIntoView if the visual transform is not ready.
            }
        }

        if (!scrolled)
        {
            nexusSection.BringIntoView();
        }

        PlayNexusFocusCue(nexusSection, focusCue);
    }

    internal static void ClearNexusFocusCue(UIElement focusCue)
    {
        focusCue.BeginAnimation(UIElement.OpacityProperty, null);
        focusCue.Opacity = 0;
    }

    private static void PlayNexusFocusCue(FrameworkElement nexusSection, UIElement focusCue)
    {
        ClearNexusFocusCue(focusCue);
        if (!nexusSection.IsLoaded || !Motion.Enabled || PresentationSource.FromVisual(nexusSection) is null)
        {
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var animation = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(140),
            FillBehavior = FillBehavior.Stop,
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180)), easeOut));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(620))));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1150)), easeInOut));
        focusCue.BeginAnimation(UIElement.OpacityProperty, animation);
    }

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
