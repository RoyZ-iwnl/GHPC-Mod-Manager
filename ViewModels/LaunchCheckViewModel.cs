using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GHPC_Mod_Manager.Helpers;
using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Resources;
using GHPC_Mod_Manager.Services;
using System.Collections.ObjectModel;

namespace GHPC_Mod_Manager.ViewModels;

/// <summary>
/// 启动检查步骤状态
/// </summary>
public enum LaunchCheckStepStatus
{
    Pending,
    InProgress,
    Passed,
    Warning,
    Failed,
    Skipped
}

/// <summary>
/// 启动检查步骤数据模型
/// </summary>
public partial class LaunchCheckStep : ObservableObject
{
    public string Id { get; }
    public string TitleKey { get; }
    public string? DescriptionKey { get; }
    // 警告/失败时显示的影响提示文案 Key
    public string? HintKey { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalizedHint))]
    private LaunchCheckStepStatus _status = LaunchCheckStepStatus.Pending;

    [ObservableProperty]
    private ObservableCollection<string> _details = new();

    public bool RequiresOnline { get; }

    public LaunchCheckStep(string id, string titleKey, string? descriptionKey = null, bool requiresOnline = false,
        string? hintKey = null)
    {
        Id = id;
        TitleKey = titleKey;
        DescriptionKey = descriptionKey;
        RequiresOnline = requiresOnline;
        HintKey = hintKey;
    }

    public string LocalizedTitle => Strings.ResourceManager.GetString(TitleKey, Strings.Culture) ?? TitleKey;

    // 当前步骤存在警告/失败时的本地化影响提示，无问题返回空
    public string LocalizedHint
    {
        get
        {
            if (Status is not (LaunchCheckStepStatus.Warning or LaunchCheckStepStatus.Failed)
                || string.IsNullOrEmpty(HintKey))
                return string.Empty;
            return Strings.ResourceManager.GetString(HintKey, Strings.Culture) ?? string.Empty;
        }
    }
}

/// <summary>
/// 启动检查完成事件参数
/// </summary>
public class LaunchCheckCompletedEventArgs : EventArgs
{
    public bool CanLaunch { get; set; }
    public bool UserConfirmed { get; set; }
    public List<LaunchCheckStep> Results { get; set; } = new();
}

/// <summary>
/// 启动检查窗口 ViewModel
/// </summary>
public partial class LaunchCheckViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly ILaunchCheckService _launchCheckService;
    private readonly IModManagerService _modManagerService;
    private readonly ILoggingService _loggingService;

    private List<ModViewModel> _allMods = new();
    // 兼容性步骤中：已是最新但仍不兼容的 Mod ID，可一键禁用
    private List<string> _compatibilityActionableModIds = new();

    [ObservableProperty]
    private ObservableCollection<LaunchCheckStep> _steps = new();

    [ObservableProperty]
    private int _currentStepIndex = -1;

    [ObservableProperty]
    private bool _isOnlineMode = true;

    [ObservableProperty]
    private bool _isChecking;

    [ObservableProperty]
    private string _currentStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _canContinue;

    [ObservableProperty]
    private bool _showContinueButton;

    [ObservableProperty]
    private bool _showCancelButton = true;

    // 是否显示一键禁用按钮（仅兼容性步骤 + 存在可操作 Mod）
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowDisableIncompatibleButton))]
    private bool _hasCompatibilityActionableMods;

    public bool CanShowDisableIncompatibleButton
        => HasCompatibilityActionableMods && CurrentStep?.Id == "compatibility";

    public LaunchCheckStep? CurrentStep
        => CurrentStepIndex >= 0 && CurrentStepIndex < Steps.Count ? Steps[CurrentStepIndex] : null;

    public string CurrentStepTitle
        => CurrentStep?.LocalizedTitle ?? Strings.LaunchCheckTitle;

    public string CurrentStepStatusText
        => CurrentStep?.Status switch
        {
            LaunchCheckStepStatus.InProgress => Strings.LaunchCheckInProgress,
            LaunchCheckStepStatus.Passed => Strings.LaunchCheckPassed,
            LaunchCheckStepStatus.Warning => Strings.Warning,
            LaunchCheckStepStatus.Failed => Strings.LaunchCheckFailed,
            LaunchCheckStepStatus.Skipped => Strings.LaunchCheckSkipped,
            _ => string.Empty
        };

    public ObservableCollection<string> CurrentStepDetails
        => CurrentStep?.Details ?? new ObservableCollection<string>();

    // 当前步骤的影响提示（Warning/Failed 时有值）
    public string CurrentStepHint
        => CurrentStep?.LocalizedHint ?? string.Empty;

    public ObservableCollection<string> IssueSummary
        => new(
            Steps.Where(step => step.Status is LaunchCheckStepStatus.Warning or LaunchCheckStepStatus.Failed)
                 .Select(step => $"{step.LocalizedTitle}: {step.Details.FirstOrDefault() ?? GetStatusText(step.Status)}"));

    public bool HasIssueSummary
        => Steps.Any(step => step.Status is LaunchCheckStepStatus.Warning or LaunchCheckStepStatus.Failed);

    public event EventHandler<LaunchCheckCompletedEventArgs>? CheckCompleted;

    public LaunchCheckViewModel(
        ISettingsService settingsService,
        ILaunchCheckService launchCheckService,
        IModManagerService modManagerService,
        ILoggingService loggingService)
    {
        _settingsService = settingsService;
        _launchCheckService = launchCheckService;
        _modManagerService = modManagerService;
        _loggingService = loggingService;
    }

    /// <summary>
    /// 初始化检查步骤
    /// </summary>
    public void Initialize(List<ModViewModel> allMods)
    {
        _allMods = allMods;
        IsOnlineMode = _settingsService.Settings.OnlineCheckOnLaunch;

        Steps.Clear();
        Steps.Add(new LaunchCheckStep("gamePath", "LaunchCheckGamePath",
            hintKey: "LaunchCheckHintGamePath"));

        if (!_settingsService.Settings.SkipModUpdateCheck)
            Steps.Add(new LaunchCheckStep("modUpdate", "LaunchCheckModUpdate", "ModUpdatesAvailableOnLaunch", requiresOnline: true,
                hintKey: "LaunchCheckHintModUpdate"));

        if (!_settingsService.Settings.SkipConflictCheck)
            Steps.Add(new LaunchCheckStep("conflict", "LaunchCheckConflict",
                hintKey: "LaunchCheckHintConflict"));

        Steps.Add(new LaunchCheckStep("dependency", "LaunchCheckDependency",
            hintKey: "LaunchCheckHintDependency"));
        Steps.Add(new LaunchCheckStep("delisted", "LaunchCheckDelisted",
            hintKey: "LaunchCheckHintDelisted"));

        if (!_settingsService.Settings.SkipIntegrityCheck)
            Steps.Add(new LaunchCheckStep("integrity", "LaunchCheckIntegrity",
                hintKey: "LaunchCheckHintIntegrity"));

        if (!_settingsService.Settings.SkipGameVersionCheck)
            Steps.Add(new LaunchCheckStep("compatibility", "LaunchCheckCompatibility",
                hintKey: "LaunchCheckHintCompatibility"));

        if (!_settingsService.Settings.SkipManagerVersionCheck)
            Steps.Add(new LaunchCheckStep("managerVersion", "LaunchCheckManagerVersion", "ManagerUpdateAvailable", requiresOnline: true,
                hintKey: "LaunchCheckHintManagerVersion"));

        CurrentStepIndex = Steps.Count > 0 ? 0 : -1;
        CanContinue = false;
        ShowContinueButton = false;
        ShowCancelButton = true;
        HasCompatibilityActionableMods = false;
        _compatibilityActionableModIds.Clear();
        RefreshCurrentStepState();
    }

    [RelayCommand]
    public async Task StartCheckingAsync()
    {
        IsChecking = true;
        ShowCancelButton = true;
        ShowContinueButton = false;
        CanContinue = false;
        CurrentStatusMessage = string.Empty;

        for (int i = 0; i < Steps.Count; i++)
        {
            if (!IsChecking)
                break;

            CurrentStepIndex = i;
            var step = Steps[i];
            step.Details.Clear();
            step.Status = LaunchCheckStepStatus.InProgress;
            CurrentStatusMessage = Strings.LaunchCheckInProgress;
            RefreshCurrentStepState();

            await ExecuteStepAsync(step);
            RefreshCurrentStepState();
        }

        IsChecking = false;

        var hasIssues = Steps.Any(step => step.Status is LaunchCheckStepStatus.Warning or LaunchCheckStepStatus.Failed);
        if (!hasIssues)
        {
            CheckCompleted?.Invoke(this, new LaunchCheckCompletedEventArgs
            {
                CanLaunch = true,
                UserConfirmed = true,
                Results = Steps.ToList()
            });
            return;
        }

        FocusMostRelevantStep();
        CurrentStatusMessage = string.Empty;
        ShowContinueButton = true;
        RefreshCurrentStepState();
    }

    private async Task ExecuteStepAsync(LaunchCheckStep step)
    {
        try
        {
            var evaluation = step.Id switch
            {
                "gamePath" => await _launchCheckService.CheckGamePathAsync(_settingsService.Settings.GameRootPath),
                "modUpdate" => await _launchCheckService.CheckModUpdatesAsync(_allMods, IsOnlineMode),
                "conflict" => await _launchCheckService.CheckConflictsAsync(_allMods),
                "dependency" => await _launchCheckService.CheckDependenciesAsync(_allMods),
                "delisted" => await _launchCheckService.CheckDelistedModsAsync(_allMods),
                "integrity" => await _launchCheckService.CheckIntegrityAsync(),
                "compatibility" => await _launchCheckService.CheckGameVersionCompatibilityAsync(_settingsService.Settings.GameRootPath, _allMods),
                "managerVersion" => await _launchCheckService.CheckManagerVersionAsync(IsOnlineMode),
                _ => new LaunchCheckEvaluation { Status = LaunchCheckStepStatus.Passed }
            };

            step.Status = evaluation.Status;
            foreach (var detail in evaluation.Details)
                step.Details.Add(detail);

            // 兼容性步骤：保存可操作 Mod ID，供一键禁用按钮使用
            if (step.Id == "compatibility" && evaluation.ActionableModIds.Count > 0)
            {
                _compatibilityActionableModIds = evaluation.ActionableModIds;
                HasCompatibilityActionableMods = true;
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "Launch check step failed: {0}", step.Id);
            step.Status = LaunchCheckStepStatus.Failed;
            step.Details.Add(ex.Message);
        }
    }

    [RelayCommand]
    public async Task DisableIncompatibleModsAsync()
    {
        if (_compatibilityActionableModIds.Count == 0 || IsChecking)
            return;

        var modNames = _allMods
            .Where(m => _compatibilityActionableModIds.Contains(m.Id))
            .Select(m => m.DisplayName)
            .ToList();

        // 二次确认，避免误操作
        var result = MessageDialogHelper.Confirm(
            string.Format(Strings.DisableIncompatibleModsConfirm, string.Join(", ", modNames)),
            Strings.LaunchCheckCompatibility);

        if (!result)
            return;

        var successCount = 0;
        var failedCount = 0;
        foreach (var modId in _compatibilityActionableModIds)
        {
            try
            {
                if (await _modManagerService.DisableModAsync(modId))
                {
                    successCount++;
                    // 同步 UI 状态
                    var mod = _allMods.FirstOrDefault(m => m.Id == modId);
                    if (mod != null)
                        mod.IsEnabled = false;
                }
                else
                {
                    failedCount++;
                }
            }
            catch (Exception ex)
            {
                failedCount++;
                _loggingService.LogError(ex, "Disable incompatible mod failed: {0}", modId);
            }
        }

        if (failedCount == 0)
        {
            MessageDialogHelper.ShowInformation(
                string.Format(Strings.DisableIncompatibleModsSuccess, successCount),
                Strings.LaunchCheckCompatibility);

            // 禁用成功后重新执行兼容性检查，刷新步骤状态
            HasCompatibilityActionableMods = false;
            _compatibilityActionableModIds.Clear();

            var step = Steps.FirstOrDefault(s => s.Id == "compatibility");
            if (step != null)
            {
                step.Details.Clear();
                step.Status = LaunchCheckStepStatus.InProgress;
                RefreshCurrentStepState();
                await ExecuteStepAsync(step);
                RefreshCurrentStepState();
            }
        }
        else
        {
            MessageDialogHelper.ShowError(
                string.Format(Strings.DisableIncompatibleModsFailed, failedCount, successCount),
                Strings.LaunchCheckCompatibility);
        }
    }

    [RelayCommand]
    public void Continue()
    {
        CheckCompleted?.Invoke(this, new LaunchCheckCompletedEventArgs
        {
            CanLaunch = true,
            UserConfirmed = true,
            Results = Steps.ToList()
        });
    }

    [RelayCommand]
    public void SelectStep(LaunchCheckStep? step)
    {
        if (step == null)
            return;

        var index = Steps.IndexOf(step);
        if (index < 0)
            return;

        CurrentStepIndex = index;
        RefreshCurrentStepState();
    }

    [RelayCommand]
    public void Cancel()
    {
        IsChecking = false;
        CheckCompleted?.Invoke(this, new LaunchCheckCompletedEventArgs
        {
            CanLaunch = false,
            UserConfirmed = false,
            Results = Steps.ToList()
        });
    }

    private void FocusMostRelevantStep()
    {
        if (Steps.Count == 0)
        {
            CurrentStepIndex = -1;
            return;
        }

        var failedIndex = Steps.ToList().FindIndex(step => step.Status == LaunchCheckStepStatus.Failed);
        if (failedIndex >= 0)
        {
            CurrentStepIndex = failedIndex;
            return;
        }

        var warningIndex = Steps.ToList().FindIndex(step => step.Status == LaunchCheckStepStatus.Warning);
        if (warningIndex >= 0)
        {
            CurrentStepIndex = warningIndex;
            return;
        }

        CurrentStepIndex = Math.Clamp(CurrentStepIndex, 0, Steps.Count - 1);
    }

    private void RefreshCurrentStepState()
    {
        OnPropertyChanged(nameof(CurrentStep));
        OnPropertyChanged(nameof(CurrentStepTitle));
        OnPropertyChanged(nameof(CurrentStepStatusText));
        OnPropertyChanged(nameof(CurrentStepDetails));
        OnPropertyChanged(nameof(CurrentStepHint));
        OnPropertyChanged(nameof(CanShowDisableIncompatibleButton));
        OnPropertyChanged(nameof(IssueSummary));
        OnPropertyChanged(nameof(HasIssueSummary));
    }

    private static string GetStatusText(LaunchCheckStepStatus status)
        => status switch
        {
            LaunchCheckStepStatus.InProgress => Strings.LaunchCheckInProgress,
            LaunchCheckStepStatus.Passed => Strings.LaunchCheckPassed,
            LaunchCheckStepStatus.Warning => Strings.Warning,
            LaunchCheckStepStatus.Failed => Strings.LaunchCheckFailed,
            LaunchCheckStepStatus.Skipped => Strings.LaunchCheckSkipped,
            _ => string.Empty
        };
}
