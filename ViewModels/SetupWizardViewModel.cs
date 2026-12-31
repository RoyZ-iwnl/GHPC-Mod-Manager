using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Services;
using GHPC_Mod_Manager.Helpers;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using GHPC_Mod_Manager.Resources;

namespace GHPC_Mod_Manager.ViewModels;

public partial class SetupWizardViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly INavigationService _navigationService;
    private readonly INetworkService _networkService;
    private readonly IMelonLoaderService _melonLoaderService;
    private readonly IProcessService _processService;
    private readonly ILoggingService _loggingService;
    private readonly ISteamGameFinderService _steamGameFinder;
    private readonly IMainConfigService _mainConfigService;
    private readonly IUpdateService _updateService;
    private readonly IPreviousInstallationService _previousInstallationService;
    public OnlineConsentViewModel OnlineConsent { get; }
    public bool IsConsentStep => CurrentStep == 2;
    private bool _isInitializing = true;
    private bool _hasShownBepInExWarning;
    private bool _hasShownSteamWarning;
    private bool _autoSearchAttempted;

    [ObservableProperty]
    private int _currentStep = 0;

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsConsentStep));
        if (IsConsentStep) OnlineConsent.RefreshLanguage();

        // 进入网络设置时重新检测
        if (value == 3)
        {
            _loggingService.LogInfo(Strings.EnteringNetworkCheck);
            IsNetworkAvailable = false;
            _ = PerformNetworkDetectionAsync();
        }

        // 当步骤切换到游戏目录选择(步骤4)时，自动触发搜索
        if (value == 4 && !_autoSearchAttempted)
        {
            _autoSearchAttempted = true;
            _ = Task.Run(async () => await AutoSearchGHPCAsync());
        }

        OnPropertyChanged(nameof(ShowMelonLoaderReleaseLoadWarning));
        UpdateNavigationButtons();
    }

    [ObservableProperty]
    private bool _isNextEnabled = true;

    [ObservableProperty]
    private bool _isBackEnabled = false;

    [ObservableProperty]
    private string _selectedLanguage = "zh-CN";

    [ObservableProperty]
    private bool _isNetworkAvailable = true;

    [ObservableProperty]
    private string _gameRootPath = string.Empty;

    [ObservableProperty]
    private bool _isMelonLoaderInstalled;

    [ObservableProperty]
    private bool _areMelonLoaderDirsCreated;

    // 计算属性：只有当MelonLoader已安装但目录未创建时才显示警告
    public bool ShowMelonLoaderDirWarning => IsMelonLoaderInstalled && !AreMelonLoaderDirsCreated;

    // 重写属性设置器以触发计算属性通知
    partial void OnIsMelonLoaderInstalledChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMelonLoaderDirWarning));
    }

    partial void OnAreMelonLoaderDirsCreatedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMelonLoaderDirWarning));
    }

    [ObservableProperty]
    private List<GitHubRelease> _melonLoaderReleases = new();

    [ObservableProperty]
    private GitHubRelease? _selectedMelonLoaderVersion;

    [ObservableProperty]
    private bool _isLoadingMelonLoaderReleases;

    [ObservableProperty]
    private bool _melonLoaderReleasesLoadFailed;

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    private double _installProgress;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isGameRunning;

    [ObservableProperty]
    private bool _isCheckingNetwork;

    [ObservableProperty]
    private string _networkCheckLog = string.Empty;

    [ObservableProperty]
    private bool _showNetworkLog;

    [ObservableProperty]
    private bool _showNetworkFailed;

    [ObservableProperty]
    private bool _useGitHubProxy = false;

    [ObservableProperty]
    private bool _useCustomProxy;

    [ObservableProperty]
    private string _proxyProtocol = "HTTP";

    [ObservableProperty]
    private string _proxyAddress = string.Empty;

    [ObservableProperty]
    private bool _isTestingCustomProxy;

    [ObservableProperty]
    private string _customProxyTestStatus = string.Empty;

    public IReadOnlyList<string> ProxyProtocols { get; } = new[] { "HTTP", "SOCKS5" };

    public bool ShowMelonLoaderReleaseLoadWarning => CurrentStep == 6 && MelonLoaderReleasesLoadFailed && !IsLoadingMelonLoaderReleases;

    public string MelonLoaderReleaseLoadWarningMessage =>
        SelectedLanguage == "zh-CN"
            ? Strings.ResourceManager.GetString("MelonLoaderReleaseLoadWarningZh", Strings.Culture) ?? "MelonLoader 版本列表加载失败，请检查网络连接。可以尝试使用代理加速或切换节点后重试。"
            : Strings.ResourceManager.GetString("MelonLoaderReleaseLoadWarning", Strings.Culture) ?? "Failed to load the MelonLoader version list. Please check your network connection and try again.";

    partial void OnSelectedLanguageChanged(string value)
    {
        OnlineConsent.PreviewEnglish = value != "zh-CN";
        OnPropertyChanged(nameof(MelonLoaderReleaseLoadWarningMessage));
    }

    partial void OnIsLoadingMelonLoaderReleasesChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMelonLoaderReleaseLoadWarning));
    }

    partial void OnMelonLoaderReleasesLoadFailedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowMelonLoaderReleaseLoadWarning));
    }

    partial void OnUseGitHubProxyChanged(bool value)
    {
        // Skip auto-save during initial loading to prevent overwriting settings
        if (_isInitializing)
            return;

        // 启用代理时清空token，并选中第一个节点
        if (value)
        {
            GitHubApiToken = string.Empty;

            if (AvailableProxyServers.Count > 0)
                SelectedProxyServer = AvailableProxyServers[0];
        }

        UpdateNavigationButtons();

        // Automatically save proxy settings when changed
        _ = Task.Run(async () =>
        {
            try
            {
                _settingsService.Settings.UseGitHubProxy = value;
                await _settingsService.SaveSettingsAsync();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var message = value ? Strings.GitHubProxyEnabled : Strings.GitHubProxyDisabled;
                    AddToNetworkLog(message);
                });
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.FailedToSaveProxySettingChange);
            }
        });
    }

    [ObservableProperty]
    private List<ProxyServerItem> _availableProxyServers = ProxyServerItem.BuildFallback();

    [ObservableProperty]
    private ProxyServerItem? _selectedProxyServer;

    [ObservableProperty]
    private List<ProxyServerSpeedTestResult> _proxyServerTestResults = new();

    [ObservableProperty]
    private ProxyServerSpeedTestResult? _selectedSpeedTestResult;

    [ObservableProperty]
    private bool _isSpeedTesting;

    [ObservableProperty]
    private string _speedTestProgress = string.Empty;

    partial void OnSelectedProxyServerChanged(ProxyServerItem? value)
    {
        if (_isInitializing || value == null || SelectedLanguage != "zh-CN")
            return;

        UpdateNavigationButtons();

        if (ProxyServerTestResults.Count > 0)
        {
            SelectedSpeedTestResult = ProxyServerTestResults.FirstOrDefault(r => r.ServerId == value.ServerId)
                ?? ProxyServerTestResults.FirstOrDefault(r => r.Server == value.EnumValue);
        }

        // 同步保存代理服务器到设置
        _ = Task.Run(async () =>
        {
            try
            {
                _settingsService.Settings.GitHubProxyServer = value.EnumValue;
                _settingsService.Settings.GitHubProxyServerId = value.ServerId;
                await _settingsService.SaveSettingsAsync();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var message = string.Format(Strings.ProxyServerChanged, value.DisplayName);
                    AddToNetworkLog(message);
                });
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.FailedToSaveProxyServerChange);
            }
        });
    }

    partial void OnSelectedSpeedTestResultChanged(ProxyServerSpeedTestResult? value)
    {
        if (value == null)
            return;

        foreach (var item in ProxyServerTestResults)
            item.IsSelected = item == value;

        SelectedProxyServer = AvailableProxyServers.FirstOrDefault(p => p.ServerId == value.ServerId)
            ?? AvailableProxyServers.FirstOrDefault(p => p.EnumValue == value.Server);
    }

    private void RefreshSpeedTestResults()
    {
        ProxyServerTestResults = AvailableProxyServers.Select(proxy => new ProxyServerSpeedTestResult
        {
            Server = proxy.EnumValue,
            ServerId = proxy.ServerId,
            Domain = proxy.Domain,
            DisplayName = proxy.DisplayName,
            Status = SpeedTestStatus.Pending
        }).ToList();

        if (SelectedProxyServer != null)
        {
            SelectedSpeedTestResult = ProxyServerTestResults.FirstOrDefault(r => r.ServerId == SelectedProxyServer.ServerId)
                ?? ProxyServerTestResults.FirstOrDefault(r => r.Server == SelectedProxyServer.EnumValue);
        }
    }

    [ObservableProperty]
    private string _gitHubApiToken = string.Empty;

    partial void OnGitHubApiTokenChanged(string value)
    {
        if (_isInitializing)
            return;

        // 配置token时禁用代理（已在UI线程，直接赋值）
        if (!string.IsNullOrWhiteSpace(value))
            UseGitHubProxy = false;

        _ = Task.Run(async () =>
        {
            try
            {
                _settingsService.Settings.GitHubApiToken = value;
                await _settingsService.SaveSettingsAsync();
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.FailedToSaveProxySettingChange);
            }
        });
    }

    public SetupWizardViewModel(
        ISettingsService settingsService,
        INavigationService navigationService,
        INetworkService networkService,
        IMelonLoaderService melonLoaderService,
        IProcessService processService,
        ILoggingService loggingService,
        ISteamGameFinderService steamGameFinder,
        IMainConfigService mainConfigService,
        IUpdateService updateService,
        IPreviousInstallationService previousInstallationService,
        OnlineConsentViewModel onlineConsent)
    {
        _settingsService = settingsService;
        _navigationService = navigationService;
        _networkService = networkService;
        _melonLoaderService = melonLoaderService;
        _processService = processService;
        _loggingService = loggingService;
        _steamGameFinder = steamGameFinder;
        _mainConfigService = mainConfigService;
        _updateService = updateService;
        _previousInstallationService = previousInstallationService;
        OnlineConsent = onlineConsent;
        OnlineConsent.IsWizard = true;
        OnlineConsent.ChoiceSaved += (_, _) =>
        {
            if (IsConsentStep) CurrentStep = 3;
        };
        OnlineConsent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OnlineConsent.Saving)) UpdateNavigationButtons();
        };

        _processService.GameRunningStateChanged += OnGameRunningStateChanged;
        
        InitializeAsync();
    }

    private async void InitializeAsync()
    {
        SelectedLanguage = _settingsService.Settings.Language;

        // Load existing proxy settings
        UseGitHubProxy = _settingsService.Settings.UseGitHubProxy;
        GitHubApiToken = _settingsService.Settings.GitHubApiToken;
        UseCustomProxy = _settingsService.Settings.UseCustomProxy;
        ProxyProtocol = _settingsService.Settings.ProxyProtocol;
        ProxyAddress = _settingsService.Settings.ProxyAddress;

        // 代理列表在进入步骤3时通过 RefreshProxyServersAsync 拉取，这里先用兜底列表
        var fallback = ProxyServerItem.BuildFallback();
        AvailableProxyServers = fallback;
        var savedServerId = _settingsService.Settings.GitHubProxyServerId;
        var savedEnum = _settingsService.Settings.GitHubProxyServer;
        SelectedProxyServer = !string.IsNullOrEmpty(savedServerId)
            ? fallback.FirstOrDefault(p => p.ServerId == savedServerId) ?? fallback.FirstOrDefault(p => p.EnumValue == savedEnum) ?? fallback[0]
            : fallback.FirstOrDefault(p => p.EnumValue == savedEnum) ?? fallback[0];
        RefreshSpeedTestResults();

        // Mark initialization as complete after setting all values
        _isInitializing = false;
    }

    [RelayCommand]
    private async Task TestCustomProxyAsync()
    {
        if (IsTestingCustomProxy)
            return;

        if (!ProxyProtocols.Contains(ProxyProtocol, StringComparer.OrdinalIgnoreCase))
        {
            CustomProxyTestStatus = Strings.InvalidProxyProtocol;
            return;
        }

        if (!ProxyConnector.TryParseEndpoint(ProxyAddress, out _, out _))
        {
            CustomProxyTestStatus = Strings.InvalidProxyAddress;
            return;
        }

        IsTestingCustomProxy = true;
        CustomProxyTestStatus = Strings.TestingCustomProxy;
        try
        {
            await SaveCustomProxySettingsAsync();
            var latency = await ProxyConnectionTester.TestAsync(ProxyProtocol, ProxyAddress);
            CustomProxyTestStatus = string.Format(Strings.CustomProxyTestSucceeded, latency);
            AddToNetworkLog(CustomProxyTestStatus);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "Custom proxy connection test failed");
            CustomProxyTestStatus = string.Format(Strings.CustomProxyTestFailed, ex.Message);
            AddToNetworkLog(CustomProxyTestStatus);
        }
        finally
        {
            IsTestingCustomProxy = false;
        }
    }

    private async Task SaveCustomProxySettingsAsync()
    {
        var settings = _settingsService.Settings;
        settings.UseCustomProxy = UseCustomProxy;
        settings.ProxyProtocol = ProxyProtocol;
        settings.ProxyAddress = ProxyAddress.Trim();
        await _settingsService.SaveSettingsAsync();
    }

    [RelayCommand]
    private async Task ApplyLanguageAsync()
    {
        try
        {
            _loggingService.LogInfo(string.Format(Strings.LanguageSelected, SelectedLanguage));
            _settingsService.Settings.Language = SelectedLanguage;
            await _settingsService.SaveSettingsAsync();
            _settingsService.ApplyLanguageSetting();
            
            // 显示重启提示
            var result = MessageDialogHelper.Confirm(
                Strings.LanguageChangedConfirmRestart,
                Strings.LanguageChanged);

            if (result)
            {
                // 重启应用程序
                RestartApplication();
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ApplyLanguageError);
            StatusMessage = Strings.FailedToApplyLanguageSetting;
        }
    }
    
    private void RestartApplication()
    {
        try
        {
            // 获取当前应用程序的执行文件路径
            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            
            if (!string.IsNullOrEmpty(exePath))
            {
                // 启动新的应用程序实例
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true,
                    WorkingDirectory = Environment.CurrentDirectory
                };
                
                System.Diagnostics.Process.Start(startInfo);
                
                // 关闭当前应用程序
                Application.Current.Shutdown();
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.RestartApplicationError);
            StatusMessage = Strings.FailedToRestartApplication;
        }
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        switch (CurrentStep)
        {
            case 0: // Language Selection
                // 语言选择完成后，进入步骤1前检测旧安装
                if (_settingsService.Settings.IsFirstRun
                    && !CommandLineArgs.ShowLogWindow
                    && _previousInstallationService.HasPreviousInstallation())
                {
                    var previousPath = _previousInstallationService.GetPreviousAppPath()!;
                    var previousExePath = _previousInstallationService.GetPreviousAppExePath();
                    var previousVersion = _previousInstallationService.GetPreviousAppVersion();

                    // 检查旧版本是否 >= 1.3.5（支持IPC单实例切换）
                    bool canLaunchPrevious = false;
                    if (!string.IsNullOrEmpty(previousVersion) && !string.IsNullOrEmpty(previousExePath))
                    {
                        canLaunchPrevious = IsVersionAtLeast(previousVersion, "1.3.5");
                    }

                    if (canLaunchPrevious)
                    {
                        // 旧版本 >= 1.3.5，显示 [启动旧应用] [忽略] 按钮
                        var result = MessageDialogHelper.Show(
                            Strings.PreviousInstallationDetectedMessageNew,
                            Strings.PreviousInstallationDetectedTitle,
                            MessageDialogButton.LaunchAppIgnore,
                            MessageDialogImage.Warning);

                        if (result == MessageDialogResult.LaunchApp)
                        {
                            // 释放Mutex并启动旧版本，然后退出当前实例
                            App.ReleaseMutexAndLaunchPrevious(previousExePath!);
                            return; // 不会执行到这里，App已退出
                        }
                        // Ignore → 继续正常进入步骤1
                    }
                    else
                    {
                        // 旧版本 < 1.3.5 或无法获取版本，保持原有 [打开目录] [忽略] 行为
                        var result = MessageDialogHelper.Show(
                            Strings.PreviousInstallationDetectedMessage,
                            Strings.PreviousInstallationDetectedTitle,
                            MessageDialogButton.OpenFolderIgnore,
                            MessageDialogImage.Warning);

                        if (result == MessageDialogResult.OpenFolder)
                        {
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = previousPath,
                                UseShellExecute = true,
                                Verb = "open"
                            });
                            return; // 不继续跳转
                        }
                        // Ignore → 继续正常进入步骤1
                    }
                }
                // 未点“应用”就继续时，也按所选语言加载配置和线上选项。
                if (_settingsService.Settings.Language != SelectedLanguage)
                {
                    try
                    {
                        _settingsService.Settings.Language = SelectedLanguage;
                        await _settingsService.SaveSettingsAsync();
                        _settingsService.ApplyLanguageSetting();
                    }
                    catch (Exception ex)
                    {
                        _loggingService.LogError(ex, Strings.ApplyLanguageError);
                        StatusMessage = Strings.FailedToApplyLanguageSetting;
                        return;
                    }
                }
                CurrentStep = 1; // Go to Welcome Page
                break;

            case 1: // Welcome Page
                CurrentStep = 2;
                break;

            case 2: // 仅由线上服务选择按钮继续
                break;

            case 3: // Network Check
                CurrentStep = 4;
                break;

            case 4: // Game Directory
                // 验证游戏目录并继续下一步
                if (await ValidateGameDirectoryWithSteamCheckAsync())
                {
                    CurrentStep = 5;
                    // Start preloading MelonLoader releases in background
                    _ = Task.Run(async () => await LoadMelonLoaderReleasesAsync());
                    await CheckMelonLoaderAsync();
                }
                break;

            case 5: // MelonLoader Check
                if (IsMelonLoaderInstalled)
                {
                    if (AreMelonLoaderDirsCreated)
                    {
                        // MelonLoader已安装且必要目录已创建，直接完成设置
                        await CompleteSetupAsync();
                    }
                    else
                    {
                        // MelonLoader已安装但必要目录未创建，需要运行游戏
                        StatusMessage = Strings.NeedRunGameToGenerateDirs;
                        CurrentStep = 7; // Wait for first run
                    }
                }
                else
                {
                    // MelonLoader未安装，进入安装步骤
                    CurrentStep = 6; // Install MelonLoader
                    await LoadMelonLoaderReleasesAsync();
                }
                break;

            case 6: // Install MelonLoader
                await InstallMelonLoaderAsync();
                break;

            case 7: // First Run
                await LaunchGameAsync();
                break;

            case 8: // Waiting for game exit
                break;
        }

        UpdateNavigationButtons();
    }

    [RelayCommand]
    private async Task BackAsync()
    {
        if (CurrentStep > 0)
        {
            CurrentStep--;
            UpdateNavigationButtons();
        }
    }

    [RelayCommand]
    private async Task BrowseGameDirectoryAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "GHPC.exe|GHPC.exe",
            Title = Strings.SelectGHPCExeFile
        };

        if (dialog.ShowDialog() == true)
        {
            var selectedFile = dialog.FileName;
            if (Path.GetFileName(selectedFile).Equals("GHPC.exe", StringComparison.OrdinalIgnoreCase))
            {
                GameRootPath = Path.GetDirectoryName(selectedFile) ?? string.Empty;
                _hasShownBepInExWarning = false;
                _hasShownSteamWarning = false; // 重置Steam版本警告状态
                _settingsService.Settings.GameRootPath = GameRootPath;
                await _settingsService.SaveSettingsAsync();
                // 游戏目录普通权限写不进去时才询问以管理员身份重启（路径已保存）
                if (App.OfferElevationForGameFolder(GameRootPath))
                    return;
                UpdateNavigationButtons();
            }
            else
            {
                MessageDialogHelper.ShowError(Strings.PleaseSelectGHPCExe, Strings.Error);
            }
        }
    }

    [RelayCommand]
    private async Task OpenNetworkHelpAsync()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://GHPC.DMR.gg/github.html",
                UseShellExecute = true
            });
            AddToNetworkLog(Strings.NetworkHelpPageOpened);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.NetworkHelpOpenError);
            AddToNetworkLog(Strings.NetworkHelpPageOpenFailed);
        }
    }

    [RelayCommand]
    private async Task ApplyProxySettingsAsync()
    {
        try
        {
            AddToNetworkLog(Strings.ApplyingProxyAndRetesting);
            await PerformNetworkDetectionAsync();
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.FailedToApplyProxySettings);
            var errorMessage = string.Format(Strings.ApplyProxySettingsFailed, ex.Message);
            AddToNetworkLog(errorMessage);
        }
    }

    [RelayCommand]
    private async Task RetryNetworkCheckAsync()
    {
        AddToNetworkLog(Strings.UserClickedRetryNetworkCheck);
        await PerformNetworkDetectionAsync();
    }

    private async Task<bool> ValidateAndSaveCustomProxySettingsAsync()
    {
        if (UseCustomProxy && !ProxyProtocols.Contains(ProxyProtocol, StringComparer.OrdinalIgnoreCase))
        {
            CustomProxyTestStatus = Strings.InvalidProxyProtocol;
            AddToNetworkLog(CustomProxyTestStatus);
            return false;
        }

        if (UseCustomProxy && !ProxyConnector.TryParseEndpoint(ProxyAddress, out _, out _))
        {
            CustomProxyTestStatus = Strings.InvalidProxyAddress;
            AddToNetworkLog(CustomProxyTestStatus);
            return false;
        }

        await SaveCustomProxySettingsAsync();
        return true;
    }

    private void AddToNetworkLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        NetworkCheckLog += $"[{timestamp}] {message}\n";
        ShowNetworkLog = true;
    }

    private void ClearNetworkLog()
    {
        NetworkCheckLog = string.Empty;
        ShowNetworkLog = false;
    }

    private async Task PerformNetworkDetectionAsync()
    {
        if (IsCheckingNetwork) return;
        IsCheckingNetwork = true;
        IsNetworkAvailable = false;
        UpdateNavigationButtons();
        ShowNetworkFailed = false;
        ClearNetworkLog();
        AddToNetworkLog(Strings.StartingNetworkDetection);

        try
        {
            if (!await ValidateAndSaveCustomProxySettingsAsync()) return;

            // Phase 1: 测试主配置连通性
            AddToNetworkLog(Strings.FetchingMainConfig);
            var mainConfigResult = await _mainConfigService.TestMainConfigConnectivityAsync();

            if (mainConfigResult.Success)
            {
                AddToNetworkLog(string.Format(Strings.MainConfigFetchedFrom, mainConfigResult.SuccessfulUrl));
            }
            else
            {
                AddToNetworkLog(Strings.MainConfigFetchFailed);
                foreach (var failedUrl in mainConfigResult.FailedUrls)
                {
                    AddToNetworkLog($"  ✗ {failedUrl}");
                }
                AddToNetworkLog(Strings.WillUseFallbackProxyList);
            }

            // Phase 2: 更新代理服务器列表
            AddToNetworkLog(Strings.UpdatingProxyServerList);
            await UpdateProxyServerListAsync(mainConfigResult.Config);

            // Phase 3: 测试GitHub连通性
            AddToNetworkLog(Strings.TestingGitHubConnectivity);
            IsNetworkAvailable = await _networkService.CheckGitHubConnectionAsync();

            if (IsNetworkAvailable)
            {
                AddToNetworkLog(Strings.NetworkCheckSuccessful);
                ShowNetworkFailed = false;
            }
            else
            {
                AddToNetworkLog(Strings.GitHubConnectivityTestFailed);
                AddToNetworkLog(Strings.PossibleReasons);
                AddToNetworkLog(Strings.UnstableNetworkConnection);
                AddToNetworkLog(Strings.DNSResolutionProblem);
                AddToNetworkLog(Strings.FirewallBlocking);
                AddToNetworkLog(Strings.ProxyServerConfigProblem);
                ShowNetworkFailed = true;
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.NetworkDetectionException);
            IsNetworkAvailable = false;
            ShowNetworkFailed = true;
            AddToNetworkLog(string.Format(Strings.NetworkDetectionException, ex.Message));
        }
        finally
        {
            IsCheckingNetwork = false;
            AddToNetworkLog(string.Format(Strings.NetworkDetectionComplete,
                IsNetworkAvailable ? Strings.ConnectionNormal : Strings.ConnectionAbnormal));
            UpdateNavigationButtons();
        }
    }

    private async Task UpdateProxyServerListAsync(MainConfig? remoteConfig)
    {
        var remote = remoteConfig?.ProxyServers;
        var lang = _settingsService.Settings.Language;
        var newList = remote != null && remote.Count > 0
            ? ProxyServerItem.BuildFromRemote(remote, lang)
            : ProxyServerItem.BuildFallback();

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            AvailableProxyServers = newList;
            var savedServerId = _settingsService.Settings.GitHubProxyServerId;
            var savedEnum = _settingsService.Settings.GitHubProxyServer;
            SelectedProxyServer = !string.IsNullOrEmpty(savedServerId)
                ? newList.FirstOrDefault(p => p.ServerId == savedServerId) ?? newList.FirstOrDefault(p => p.EnumValue == savedEnum) ?? newList[0]
                : newList.FirstOrDefault(p => p.EnumValue == savedEnum) ?? newList[0];
            RefreshSpeedTestResults();
        });

        AddToNetworkLog(string.Format(Strings.ProxyServerListUpdated, newList.Count));
    }

    private const int SpeedTestTimeoutMs = 10000;

    [RelayCommand]
    private async Task TestAllProxyServersAsync()
    {
        if (IsSpeedTesting || ProxyServerTestResults.Count == 0)
            return;

        try
        {
            IsSpeedTesting = true;
            var total = ProxyServerTestResults.Count;
            var completed = 0;

            foreach (var result in ProxyServerTestResults)
            {
                SpeedTestProgress = string.Format(Strings.SpeedTestProgress, result.DisplayName, completed + 1, total);
                await TestSingleProxyServerAsync(result);
                completed++;
            }

            var bestResult = ProxyServerTestResults
                .Where(r => r.Status == SpeedTestStatus.Success && !r.IsRateLimited)
                .OrderBy(r => r.LatencyMs)
                .FirstOrDefault();

            if (bestResult != null)
                SelectedSpeedTestResult = bestResult;

            SpeedTestProgress = Strings.SpeedTestComplete;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "ProxySpeedTestFailed");
            SpeedTestProgress = Strings.SpeedTestFailed;
        }
        finally
        {
            IsSpeedTesting = false;
        }
    }

    [RelayCommand]
    private async Task TestSingleProxyServerAsync(ProxyServerSpeedTestResult? result)
    {
        if (result == null || result.Status == SpeedTestStatus.Testing)
            return;

        try
        {
            result.Status = SpeedTestStatus.Testing;
            var proxyDomain = GetProxyDomain(result.ServerId);
            var (latency, isRateLimited) = await TestLatencyViaProxyAsync(proxyDomain);
            result.LatencyMs = latency;
            result.IsRateLimited = isRateLimited;
            result.SpeedMbps = await TestDownloadSpeedViaProxyAsync(proxyDomain);
            result.Status = SpeedTestStatus.Success;
            result.TestTime = DateTime.Now;
        }
        catch (TaskCanceledException)
        {
            result.Status = SpeedTestStatus.Timeout;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "SpeedTestError");
            result.Status = SpeedTestStatus.Failed;
        }
    }

    private async Task<(int latency, bool isRateLimited)> TestLatencyViaProxyAsync(string proxyDomain)
    {
        var testUrl = $"https://{proxyDomain}/https://api.github.com/repos/thebeninator/Pact-Increased-Lethality/releases";
        using var client = CreateSpeedTestHttpClient();
        var stopwatch = Stopwatch.StartNew();
        var response = await client.GetAsync(testUrl);
        var statusCode = (int)response.StatusCode;
        var content = await response.Content.ReadAsStringAsync();
        stopwatch.Stop();

        if (statusCode == 200 || statusCode == 404)
            return ((int)stopwatch.ElapsedMilliseconds, false);

        if (statusCode == 403 && (content.Contains("rate limit", StringComparison.OrdinalIgnoreCase) || content.Contains("API rate limit", StringComparison.OrdinalIgnoreCase)))
            return ((int)stopwatch.ElapsedMilliseconds, true);

        throw new Exception($"Proxy API test failed: HTTP {statusCode}");
    }

    private async Task<double> TestDownloadSpeedViaProxyAsync(string proxyDomain)
    {
        var testUrl = $"https://{proxyDomain}/https://raw.githubusercontent.com/microsoft/vscode/main/package.json";
        using var client = CreateSpeedTestHttpClient();
        var response = await client.GetAsync(testUrl, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[8192];
        long totalBytes = 0;
        var startTime = DateTime.Now;

        while (true)
        {
            var bytesRead = await stream.ReadAsync(buffer);
            if (bytesRead == 0)
                break;
            totalBytes += bytesRead;
            if ((DateTime.Now - startTime).TotalSeconds > 10)
                break;
        }

        var elapsed = (DateTime.Now - startTime).TotalSeconds;
        return elapsed > 0 && totalBytes > 0 ? (totalBytes / 1024.0 / 1024.0) / elapsed : 0;
    }

    private HttpClient CreateSpeedTestHttpClient()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(SpeedTestTimeoutMs)
        };
        client.DefaultRequestHeaders.Add("User-Agent", "GHPC-Mod-Manager/1.0");
        return client;
    }

    private string GetProxyDomain(string serverId)
    {
        var remoteServers = _mainConfigService.GetRemoteProxyServers();
        var remote = remoteServers?.FirstOrDefault(p => string.Equals(p.Id, serverId, StringComparison.OrdinalIgnoreCase));
        if (remote != null)
            return remote.Domain;

        return Enum.TryParse<GitHubProxyServer>(serverId, out var enumVal)
            ? enumVal switch
            {
                GitHubProxyServer.GhDmrGg => "gh.dmr.gg",
                GitHubProxyServer.Gh1DmrGg => "gh1.dmr.gg",
                GitHubProxyServer.EdgeOneGhProxyCom => "edgeone.gh-proxy.com",
                GitHubProxyServer.GhProxyCom => "gh-proxy.com",
                GitHubProxyServer.HkGhProxyCom => "hk.gh-proxy.com",
                GitHubProxyServer.CdnGhProxyCom => "cdn.gh-proxy.com",
                _ => "gh.dmr.gg"
            }
            : "gh.dmr.gg";
    }

    private async Task<bool> ValidateGameDirectoryAsync()
    {
        if (string.IsNullOrEmpty(GameRootPath))
        {
            MessageDialogHelper.ShowError(Strings.PleaseSelectGameDirectory, Strings.Error);
            return false;
        }

        var ghpcExe = Path.Combine(GameRootPath, "GHPC.exe");
        if (!File.Exists(ghpcExe))
        {
            MessageDialogHelper.ShowError(Strings.GHPCExeNotFoundInDirectory, Strings.Error);
            return false;
        }

        return true;
    }

    private async Task CheckMelonLoaderAsync()
    {
        IsMelonLoaderInstalled = await _melonLoaderService.IsMelonLoaderInstalledAsync(GameRootPath);

        if (IsMelonLoaderInstalled)
        {
            AreMelonLoaderDirsCreated = await _melonLoaderService.AreMelonLoaderDirectoriesCreatedAsync(GameRootPath);
        }

        await CheckBepInExInstallationAsync();
    }

    private async Task CheckBepInExInstallationAsync()
    {
        if (string.IsNullOrEmpty(GameRootPath))
        {
            return;
        }

        var hasBepInEx = await _melonLoaderService.HasBepInExConflictAsync(GameRootPath);
        if (hasBepInEx)
        {
            if (!_hasShownBepInExWarning)
            {
                _loggingService.LogWarning(Strings.BepInExDetectedLog, GameRootPath);
                MessageDialogHelper.ShowWarning(Strings.BepInExDetectedMessage, Strings.Warning);
                _hasShownBepInExWarning = true;
            }
        }
        else
        {
            _hasShownBepInExWarning = false;
        }
    }

    private async Task LoadMelonLoaderReleasesAsync()
    {
        IsLoadingMelonLoaderReleases = true;
        MelonLoaderReleasesLoadFailed = false;

        try
        {
            MelonLoaderReleases = await _melonLoaderService.GetMelonLoaderReleasesAsync();
            SelectedMelonLoaderVersion = MelonLoaderReleases.FirstOrDefault();

            if (SelectedMelonLoaderVersion == null)
            {
                MelonLoaderReleasesLoadFailed = true;
                StatusMessage = MelonLoaderReleaseLoadWarningMessage;
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderReleasesLoadError);
            MelonLoaderReleasesLoadFailed = true;
            StatusMessage = MelonLoaderReleaseLoadWarningMessage;
        }
        finally
        {
            IsLoadingMelonLoaderReleases = false;
        }
    }

    private async Task InstallMelonLoaderAsync()
    {
        if (SelectedMelonLoaderVersion == null)
        {
            MessageDialogHelper.ShowError(Strings.PleaseSelectMelonLoaderVersion, Strings.Error);
            return;
        }

        try
        {
            IsInstalling = true;
            StatusMessage = Strings.InstallingMelonLoader;

            var progress = new Progress<DownloadProgress>(p =>
            {
                InstallProgress = p.ProgressPercentage;
                StatusMessage = $"{Strings.InstallingMelonLoader} - {p.ProgressPercentage:F1}% ({p.GetFormattedProgress()}) - {p.GetFormattedSpeed()}";
            });

            var success = await _melonLoaderService.InstallMelonLoaderAsync(
                GameRootPath, 
                SelectedMelonLoaderVersion.TagName, 
                progress,
                useDownloadQueue: false);

            if (success)
            {
                StatusMessage = Strings.MelonLoaderInstallSuccessNeedGameRun;
                CurrentStep = 7;
            }
            else
            {
                MessageDialogHelper.ShowError(Strings.MelonLoaderInstallFailed, Strings.Error);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderInstallError);
            MessageDialogHelper.ShowError(Strings.MelonLoaderInstallationError, Strings.Error);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private async Task LaunchGameAsync()
    {
        try
        {
            StatusMessage = Strings.StartingGame;
            var success = await _processService.LaunchGameAsync(GameRootPath);
            
            if (success)
            {
                StatusMessage = Strings.GameStartedRunToMainMenu;
                CurrentStep = 8;
            }
            else
            {
                MessageDialogHelper.ShowError(Strings.GameLaunchFailed, Strings.Error);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.GameLaunchError);
            MessageDialogHelper.ShowError(Strings.GameLaunchErrorOccurred, Strings.Error);
        }
    }

    private void OnGameRunningStateChanged(object? sender, bool isRunning)
    {
        IsGameRunning = isRunning;
        
        if (CurrentStep == 8 && !isRunning)
        {
            Application.Current.Dispatcher.BeginInvoke(async () =>
            {
                StatusMessage = Strings.GameExitedVerifyingInstall;
                await Task.Delay(10000); // Wait for file handles to release
                
                AreMelonLoaderDirsCreated = await _melonLoaderService.AreMelonLoaderDirectoriesCreatedAsync(GameRootPath);
                
                if (AreMelonLoaderDirsCreated)
                {
                    await CompleteSetupAsync();
                }
                else
                {
                    MessageDialogHelper.ShowWarning(Strings.SetupIncompleteWarning, Strings.Warning);
                    StatusMessage = Strings.PleaseRunGameAgain;
                }
            });
        }
    }

    private async Task CompleteSetupAsync()
    {
        _settingsService.Settings.IsFirstRun = false;
        // 初次安装无需清理旧版本文件，跳过清理
        _settingsService.Settings.CleanupDoneForVersion = _updateService.GetCurrentVersion().TrimStart('v');
        await _settingsService.SaveSettingsAsync();

        // 保存当前程序路径到注册表
        _previousInstallationService.SaveCurrentAppPath();

        StatusMessage = Strings.SetupComplete;
        
        await Task.Delay(2000);
        _navigationService.NavigateToMainView();
    }

    private void UpdateNavigationButtons()
    {
        IsBackEnabled = CurrentStep > 0 && !OnlineConsent.Saving && !(CurrentStep == 3 && IsCheckingNetwork);
        IsNextEnabled = CurrentStep switch
        {
            0 => true,
            1 => true,
            2 => false,
            // 步骤3: 必须完成网络检测且GitHub连通性测试通过
            3 => !IsCheckingNetwork && IsNetworkAvailable && (!UseGitHubProxy || SelectedProxyServer != null),
            4 => !string.IsNullOrEmpty(GameRootPath),
            5 => true,
            6 => SelectedMelonLoaderVersion != null && !IsInstalling,
            7 => !IsGameRunning,
            8 => false,
            _ => true
        };
    }

    private async Task AutoSearchGHPCAsync()
    {
        try
        {
            StatusMessage = Strings.AutoSearchingGHPC;
            _loggingService.LogInfo(Strings.AutoSearchStarted);

            var foundPaths = await _steamGameFinder.FindGHPCGamePathsAsync();

            if (foundPaths.Count > 0)
            {
                // 如果找到多个路径，使用第一个（通常是最可能的）
                GameRootPath = foundPaths[0];
                _settingsService.Settings.GameRootPath = GameRootPath;
                await _settingsService.SaveSettingsAsync();
                // 游戏目录普通权限写不进去时才询问以管理员身份重启（路径已保存）
                if (App.OfferElevationForGameFolder(GameRootPath))
                    return;
                UpdateNavigationButtons();

                _loggingService.LogInfo(string.Format(Strings.MultiplePathsFound, foundPaths.Count));
                _loggingService.LogInfo(string.Format(Strings.SteamInstallationPath, GameRootPath));
            }
            else
            {
                _loggingService.LogInfo(Strings.NoPathsFound);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.AutoSearchError);
        }
        finally
        {
            StatusMessage = string.Empty;
        }
    }

    private async Task<bool> ValidateGameDirectoryWithSteamCheckAsync()
    {
        if (string.IsNullOrEmpty(GameRootPath))
        {
            MessageDialogHelper.ShowError(Strings.PleaseSelectGameDirectory, Strings.Error);
            return false;
        }

        var ghpcExe = Path.Combine(GameRootPath, "GHPC.exe");
        if (!File.Exists(ghpcExe))
        {
            MessageDialogHelper.ShowError(Strings.GHPCExeNotFoundInDirectory, Strings.Error);
            return false;
        }

        // 检查是否为Steam版本
        if (!await IsSteamVersionAsync(GameRootPath))
        {
            if (!_hasShownSteamWarning)
            {
                _hasShownSteamWarning = true;
                var result = MessageDialogHelper.ConfirmOK(
                    Strings.NonSteamVersionWarning,
                    Strings.VersionWarningTitle);

                if (!result)
                {
                    return false;
                }

                _loggingService.LogInfo(Strings.NonSteamVersionDetected);
            }
        }
        else
        {
            _loggingService.LogInfo(Strings.SteamVersionDetected);
        }

        return true;
    }

    private async Task<bool> IsSteamVersionAsync(string gamePath)
    {
        try
        {
            // 检查是否存在Steam相关的文件或目录结构
            var gameBinPath = Path.GetDirectoryName(gamePath);
            var gameRootPath = Path.GetDirectoryName(gameBinPath);

            if (string.IsNullOrEmpty(gameRootPath))
                return false;

            // 方法1: 检查是否存在Steam游戏manifest文件
            var steamAppsPath = Path.Combine(gameRootPath, "..", "..", "steamapps");
            if (Directory.Exists(steamAppsPath))
            {
                var manifestPath = Path.Combine(steamAppsPath, "appmanifest_665650.acf");
                if (File.Exists(manifestPath))
                    return true;
            }

            // 方法2: 检查父目录是否包含"steamapps\common"
            if (gameBinPath.Contains("steamapps") && gameBinPath.Contains("common"))
            {
                return true;
            }

            // 方法3: 检查是否为标准Steam安装路径结构
            var typicalSteamPath = Path.Combine(gameRootPath, "steamapps", "common", "Gunner, HEAT, PC!");
            if (Directory.Exists(typicalSteamPath) && typicalSteamPath.Contains("steamapps"))
            {
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.AutoSearchError);
            return false;
        }
    }

    /// <summary>
    /// 检查版本号是否 >= 指定最低版本
    /// 支持格式: "1.3.5"、"1.3.5+commit" 等
    /// </summary>
    private static bool IsVersionAtLeast(string version, string minimumVersion)
    {
        try
        {
            // 去掉 v 前缀和 + 后的构建元数据
            version = version.TrimStart('v');
            minimumVersion = minimumVersion.TrimStart('v');

            var plusIndex = version.IndexOf('+');
            if (plusIndex > 0)
                version = version.Substring(0, plusIndex);

            var verParts = version.Split('.').Select(s =>
            {
                int.TryParse(s, out var n);
                return n;
            }).ToArray();

            var minParts = minimumVersion.Split('.').Select(s =>
            {
                int.TryParse(s, out var n);
                return n;
            }).ToArray();

            for (int i = 0; i < Math.Max(verParts.Length, minParts.Length); i++)
            {
                var ver = i < verParts.Length ? verParts[i] : 0;
                var min = i < minParts.Length ? minParts[i] : 0;

                if (ver > min) return true;
                if (ver < min) return false;
            }
            return true; // 相等
        }
        catch
        {
            return false; // 解析失败视为不满足
        }
    }
}
