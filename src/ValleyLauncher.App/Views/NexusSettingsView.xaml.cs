using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class NexusSettingsView : UserControl
{
    private SettingsPageViewModel? _viewModel;

    public NexusSettingsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => SyncApiKeyBox();
    }

    private void SyncApiKeyBox()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_viewModel.IsApiKeyMasked)
        {
            if (ApiKeyBox.Password != SettingsPageViewModel.ApiKeyMask)
            {
                ApiKeyBox.Password = SettingsPageViewModel.ApiKeyMask;
            }
            return;
        }

        if (ApiKeyBox.Password != _viewModel.ApiKeyInput)
        {
            ApiKeyBox.Password = _viewModel.ApiKeyInput;
        }
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            PropertyChangedEventManager.RemoveHandler(_viewModel, OnViewModelChanged, string.Empty);
        }

        _viewModel = e.NewValue as SettingsPageViewModel;
        if (_viewModel is not null)
        {
            PropertyChangedEventManager.AddHandler(_viewModel, OnViewModelChanged, string.Empty);
            if (IsLoaded)
            {
                SyncApiKeyBox();
            }
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsPageViewModel.ApiKeyInput) || _viewModel is null)
        {
            return;
        }

        if (_viewModel.IsApiKeyMasked)
        {
            if (ApiKeyBox.Password != SettingsPageViewModel.ApiKeyMask)
            {
                ApiKeyBox.Password = SettingsPageViewModel.ApiKeyMask;
            }

            return;
        }

        if (string.IsNullOrEmpty(_viewModel.ApiKeyInput) && ApiKeyBox.Password.Length > 0)
        {
            ApiKeyBox.Clear();
        }
    }

    private void OnApiKeyChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_viewModel is not null && !_viewModel.IsApiKeyMasked)
        {
            _viewModel.ApiKeyInput = ApiKeyBox.Password;
        }
    }

    private void OnApiKeyGotFocus(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_viewModel is not null && _viewModel.IsApiKeyMasked)
        {
            _viewModel.ClearApiKeyInputForEditing();
            ApiKeyBox.Clear();
        }
    }

    private void OnApiKeyLostFocus(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_viewModel is not null
            && _viewModel.NexusConnected
            && string.IsNullOrEmpty(_viewModel.ApiKeyInput))
        {
            _viewModel.RestoreApiKeyMask();
        }
    }
}
