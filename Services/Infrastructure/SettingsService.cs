using GHPC_Mod_Manager.Models;
using Newtonsoft.Json;
using System.Globalization;
using System.IO;
using GHPC_Mod_Manager.Resources;

namespace GHPC_Mod_Manager.Services.Infrastructure;

public interface ISettingsService
{
    AppSettings Settings { get; }
    Task LoadSettingsAsync();
    Task SaveSettingsAsync();
    /// <summary>保存加入选择时将失败通知界面，避免用户误认为已停用。</summary>
    Task SaveConsentAsync() => SaveSettingsAsync();
    void ApplyLanguageSetting();
    string AppDataPath { get; }
    string TempPath { get; }
}

public class SettingsService : ISettingsService
{
    private readonly ILoggingService _loggingService;
    private readonly ISecureStorageService _secureStorage;
    private AppSettings _settings = new();

    public AppSettings Settings => _settings;

    public string AppDataPath { get; }
    public string TempPath { get; }

    public SettingsService(ILoggingService loggingService, ISecureStorageService secureStorage)
    {
        _loggingService = loggingService;
        _secureStorage = secureStorage;

        var appPath = AppDomain.CurrentDomain.BaseDirectory;
        AppDataPath = Path.Combine(appPath, "app_data");
        TempPath = Path.Combine(appPath, "temp");

        Directory.CreateDirectory(AppDataPath);
        Directory.CreateDirectory(TempPath);
    }

    public async Task LoadSettingsAsync()
    {
        try
        {
            var settingsPath = Path.Combine(AppDataPath, "settings.json");

            if (File.Exists(settingsPath))
            {
                var json = await File.ReadAllTextAsync(settingsPath);
                var loadedSettings = JsonConvert.DeserializeObject<AppSettings>(json);
                if (loadedSettings != null)
                {
                    // 旧版本settings.json可能存有已删除的枚举值，回退到默认节点
                    if (!Enum.IsDefined(typeof(GitHubProxyServer), loadedSettings.GitHubProxyServer))
                        loadedSettings.GitHubProxyServer = GitHubProxyServer.GhDmrGg;

                    // 解密 Token（兼容明文旧版）
                    if (!string.IsNullOrEmpty(loadedSettings.GitHubApiToken))
                    {
                        var (decrypted, wasMigrated) = _secureStorage.UnprotectWithMigrationDetection(loadedSettings.GitHubApiToken);
                        loadedSettings.GitHubApiToken = decrypted;

                        // 如果从明文迁移，立即保存加密版本
                        if (wasMigrated)
                        {
                            _settings = loadedSettings;
                            await SaveSettingsAsync();
                            _loggingService.LogInfo(Strings.GitHubTokenMigratedToEncrypted);
                            return;
                        }
                    }

                    _settings = loadedSettings;
                    ApplyLanguageSetting();
                    _loggingService.LogInfo(Strings.SettingsLoaded);
                }
            }
            else
            {
                _loggingService.LogInfo(Strings.SettingsNotFound);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.SettingsLoadError);
        }
    }

    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public Task SaveSettingsAsync() => SaveAsync(false);
    public Task SaveConsentAsync() => SaveAsync(true);

    private async Task SaveAsync(bool reportFailure)
    {
        await _saveLock.WaitAsync();
        try
        {
            var settingsPath = Path.Combine(AppDataPath, "settings.json");

            // 克隆设置对象，加密 Token 后保存
            var settingsToSave = new AppSettings
            {
                Language = _settings.Language,
                GameRootPath = _settings.GameRootPath,
                IsFirstRun = _settings.IsFirstRun,
                OnlineConsent = _settings.OnlineConsent,
                EdgeOptIn = _settings.EdgeOptIn,
                Theme = _settings.Theme,
                UseCustomProxy = _settings.UseCustomProxy,
                ProxyProtocol = _settings.ProxyProtocol,
                ProxyAddress = _settings.ProxyAddress,
                UseGitHubProxy = _settings.UseGitHubProxy,
                GitHubProxyServer = _settings.GitHubProxyServer,
                GitHubProxyServerId = _settings.GitHubProxyServerId,
                UseDnsOverHttps = _settings.UseDnsOverHttps,
                UpdateChannel = _settings.UpdateChannel,
                GitHubApiToken = string.IsNullOrEmpty(_settings.GitHubApiToken)
                    ? string.Empty
                    : _secureStorage.Protect(_settings.GitHubApiToken),
                CleanupDoneForVersion = _settings.CleanupDoneForVersion,
                LastAnnouncementMd5 = _settings.LastAnnouncementMd5,
                DoNotShowAnnouncementBeforeUpdate = _settings.DoNotShowAnnouncementBeforeUpdate,
                InstalledModOrder = _settings.InstalledModOrder,
                ShowUninstalledOnly = _settings.ShowUninstalledOnly,
                SkipConflictCheck = _settings.SkipConflictCheck,
                SkipIntegrityCheck = _settings.SkipIntegrityCheck,
                SkipGameVersionCheck = _settings.SkipGameVersionCheck,
                SkipModUpdateCheck = _settings.SkipModUpdateCheck,
                SkipManagerVersionCheck = _settings.SkipManagerVersionCheck,
                OnlineCheckOnLaunch = _settings.OnlineCheckOnLaunch,
                IncludeModPrereleases = _settings.IncludeModPrereleases,
                OpenWebsiteOnStartup = _settings.OpenWebsiteOnStartup,
                MaxConcurrentDownloads = Math.Clamp(_settings.MaxConcurrentDownloads, 1, 3),
                IsEndfieldThemeUnlocked = _settings.IsEndfieldThemeUnlocked,
                LastKnownGameVersion = _settings.LastKnownGameVersion
            };

            var json = JsonConvert.SerializeObject(settingsToSave, Formatting.Indented);
            await File.WriteAllTextAsync(settingsPath + ".tmp", json);
            File.Move(settingsPath + ".tmp", settingsPath, overwrite: true);
            ApplyLanguageSetting();
            _loggingService.LogInfo(Strings.SettingsSaved);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.SettingsSaveError);
            if (reportFailure) throw;
        }
        finally { _saveLock.Release(); }
    }

    public void ApplyLanguageSetting()
    {
        try
        {
            var culture = new CultureInfo(_settings.Language);
            Thread.CurrentThread.CurrentUICulture = culture;
            Thread.CurrentThread.CurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            
            // Also set the resource culture
            GHPC_Mod_Manager.Resources.Strings.Culture = culture;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.LanguageSettingError);
            // Fallback to English culture if there's an error
            var fallbackCulture = new CultureInfo("en-US");
            Thread.CurrentThread.CurrentUICulture = fallbackCulture;
            Thread.CurrentThread.CurrentCulture = fallbackCulture;
            CultureInfo.DefaultThreadCurrentUICulture = fallbackCulture;
            CultureInfo.DefaultThreadCurrentCulture = fallbackCulture;
            GHPC_Mod_Manager.Resources.Strings.Culture = fallbackCulture;
        }
    }
}