using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GHPC_Mod_Manager.Resources;
using GHPC_Mod_Manager.Services;
using System.ComponentModel;
using System.Windows;

namespace GHPC_Mod_Manager.ViewModels;

/// <summary>向导、升级提示和设置页共用的线上服务选择。</summary>
public partial class OnlineConsentViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ILoggingService _log;
    public IOnlineService Service { get; }
    public event EventHandler? ChoiceSaved;

    public bool IsSettings { get; set; }
    public bool IsWizard { get; set; }
    public string Title => IsWizard ? Strings.Step2OnlineServices : Strings.ConsentTitle;
    public System.Windows.Input.ICommand? FundingCommand { get; set; }
    public bool IsEmbedded => IsWizard || IsSettings;
    public bool IsChinese => string.Equals(_settings.Settings.Language, "zh-CN", StringComparison.OrdinalIgnoreCase);
    // 选中英文就隐藏加速；反向切换需保存中文设置后才能启用。
    public bool ShowEdgeOptions => IsChinese && !PreviewEnglish;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEdgeOptions))]
    private bool _previewEnglish;
    public bool Joined => Service.Consent == true;
    public bool CanRetry => Joined && !Service.IsReady && (!Service.NeedsRecovery || Service.CanRetryBinding) && !Service.IsBusy;
    public bool HasDeviceId => Joined && !string.IsNullOrEmpty(Service.DeviceId);

    [ObservableProperty] private bool _edgeSelected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanChoose))] private bool _saving;
    public bool CanChoose => !Saving;
    [ObservableProperty] private string _feedback = string.Empty;
    [ObservableProperty] private string _originalDeviceId = string.Empty;

    public OnlineConsentViewModel(IOnlineService service, ISettingsService settings, ILoggingService log)
    {
        Service = service;
        _settings = settings;
        _log = log;
        EdgeSelected = service.EdgeOptIn;
        OriginalDeviceId = service.DeviceId ?? string.Empty;
        PropertyChangedEventManager.AddHandler(service, OnServiceChanged, string.Empty);
    }

    public string Purpose => Strings.ConsentPurpose;
    public string Choice => Strings.ConsentChoice;
    public string DataTitle => Strings.ConsentDataTitle;
    public string Machine => Strings.ConsentMachine;
    public string Privacy => Strings.ConsentPrivacy;
    public string JoinLabel => Strings.ConsentJoin;
    public string DeclineLabel => Strings.ConsentDecline;
    public string EdgeOption => Strings.ConsentEdgeOption;
    public string EdgeDetails => Strings.ConsentEdgeDetails;
    public string FundingNote => Strings.ConsentFundingNote;
    public string SponsorLabel => Strings.ConsentSponsor;
    public string RecoveryHelp => Strings.ConsentRecoveryHelp;

    // 向导内可不重启直接切换语言，静态资源不会自动刷新。
    public void RefreshLanguage() => OnPropertyChanged(string.Empty);

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(() => OnServiceChanged(sender, e));
            return;
        }

        OnPropertyChanged(nameof(Joined));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(HasDeviceId));
        if (e.PropertyName == nameof(Service.EdgeOptIn) || string.IsNullOrEmpty(e.PropertyName))
            EdgeSelected = Service.EdgeOptIn;
        if (Service.NeedsRecovery && string.IsNullOrEmpty(OriginalDeviceId))
            OriginalDeviceId = Service.DeviceId ?? string.Empty;
    }

    [RelayCommand]
    private Task JoinAsync() => ChooseAsync(true);

    [RelayCommand]
    private Task DeclineAsync() => ChooseAsync(false);

    private async Task ChooseAsync(bool join)
    {
        if (Saving) return;
        // 返回上一步或重启向导时，已保存的选择无需再次触发注册。
        if (await SaveAsync(async () =>
        {
            if (Service.Consent != join)
                await Service.SetConsentAsync(join, join && ShowEdgeOptions && EdgeSelected);
            else if (join && ShowEdgeOptions && Service.EdgeOptIn != EdgeSelected)
                await Service.SetEdgeAsync(EdgeSelected);
        }))
        {
            EdgeSelected = Service.EdgeOptIn;
            ChoiceSaved?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task ToggleEdgeAsync()
    {
        if (!ShowEdgeOptions || Saving) return;
        if (IsSettings && Joined)
        {
            await SaveAsync(() => Service.SetEdgeAsync(!Service.EdgeOptIn));
            EdgeSelected = Service.EdgeOptIn;
            OnPropertyChanged(nameof(EdgeSelected));
        }
        else
        {
            EdgeSelected = !EdgeSelected;
        }
    }

    private async Task<bool> SaveAsync(Func<Task> save)
    {
        Saving = true;
        Feedback = string.Empty;
        try
        {
            await save();
            return true;
        }
        catch (Exception)
        {
            ReportError();
            return false;
        }
        finally { Saving = false; }
    }

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!CanRetry) return;
        Feedback = string.Empty;
        try { await Service.InitializeAsync(); }
        catch (Exception) { ReportError(); }
    }

    /// <summary>恢复码只在本次调用期间使用，不保存在绑定属性中。</summary>
    public async Task RecoverAsync(string code)
    {
        if (!Joined || !Service.NeedsRecovery || Service.IsBusy) return;
        var id = OriginalDeviceId.Trim().ToLowerInvariant();
        if (id.Length != 32 || !id.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(code))
        {
            Feedback = Strings.ConsentInvalidRecovery;
            return;
        }
        Feedback = string.Empty;
        try { await Service.RecoverAsync(id, code.Trim()); }
        catch (Exception) { ReportError(); }
    }

    [RelayCommand]
    private void CopySupportInfo()
    {
        if (!Joined || !Service.NeedsRecovery || Service.SupportInfo is not { Length: > 0 } info) return;
        try
        {
            Clipboard.SetText(info);
            Feedback = Strings.CopySuccess;
        }
        catch (Exception) { ReportError(); }
    }

    [RelayCommand]
    private void CopyDeviceId()
    {
        if (!HasDeviceId) return;
        try
        {
            Clipboard.SetText(Service.DeviceId!);
            Feedback = Strings.CopySuccess;
        }
        catch (Exception) { ReportError(); }
    }

    private void ReportError()
    {
        // 不记录异常详情，避免泄露恢复码或请求内容。
        Feedback = Strings.ConsentActionFailed;
        _log.LogError(nameof(Strings.ConsentActionFailed));
    }
}
