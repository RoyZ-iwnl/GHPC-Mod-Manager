using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Services;
using GHPC_Mod_Manager.ViewModels;
using System.Windows;
using System.Collections.Generic;

namespace GHPC_Mod_Manager.Views;

public partial class LaunchCheckWindow : Window
{
    private readonly LaunchCheckViewModel _viewModel;

    public LaunchCheckWindow(
        ISettingsService settingsService,
        ILaunchCheckService launchCheckService,
        IModManagerService modManagerService,
        ILoggingService loggingService,
        List<ModViewModel> allMods)
    {
        InitializeComponent();
        DialogBounds.Attach(this);
        SizeChanged += (_, e) => PageHeading.Visibility = e.NewSize.Height < 500 ? Visibility.Collapsed : Visibility.Visible;

        _viewModel = new LaunchCheckViewModel(
            settingsService,
            launchCheckService,
            modManagerService,
            loggingService);

        _viewModel.Initialize(allMods);
        _viewModel.CheckCompleted += OnCheckCompleted;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LaunchCheckViewModel.CurrentStepIndex))
                StepScroll.ScrollToTop();
        };

        DataContext = _viewModel;
    }

    private void OnCheckCompleted(object? sender, LaunchCheckCompletedEventArgs e)
    {
        if (e.UserConfirmed)
        {
            DialogResult = e.CanLaunch;
        }
        else
        {
            DialogResult = false;
        }
        Close();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        // 自动开始检查
        _viewModel.StartCheckingCommand.Execute(null);
    }
}