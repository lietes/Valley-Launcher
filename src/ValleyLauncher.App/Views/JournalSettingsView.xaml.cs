using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class JournalSettingsView : UserControl
{
    private SettingsPageViewModel? _subscribedViewModel;
    private DispatcherOperation? _focusOperation;

    public JournalSettingsView()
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

            SettingsView.FocusNexusSection(SettingsScroll, NexusSection, NexusFocusCue);
        }, DispatcherPriority.Loaded);
    }

    private void CancelPendingFocus()
    {
        _focusOperation?.Abort();
        _focusOperation = null;
        SettingsView.ClearNexusFocusCue(NexusFocusCue);
    }

    private void OnGamePathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsPageViewModel vm && vm.ApplyGamePathCommand.CanExecute(null))
        {
            vm.ApplyGamePathCommand.Execute(null);
            e.Handled = true;
        }
    }
}
