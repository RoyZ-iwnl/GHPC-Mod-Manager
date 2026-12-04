using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.ViewModels;
using Newtonsoft.Json;
using System.IO;
using System.Windows;
using GHPC_Mod_Manager.Resources;
using GHPC_Mod_Manager.Helpers;
using GHPC_Mod_Manager.Services.Infrastructure;

namespace GHPC_Mod_Manager.Services.Mod;

public interface IModManagerService
{
    Task<List<ModViewModel>> GetModListAsync(bool forceRefresh = false);
    Task<bool> InstallModAsync(ModConfig modConfig, string version, IProgress<DownloadProgress>? progress = null, bool skipDependencyCheck = false, bool skipConflictCheck = false, bool preferBackup = true, string? operationText = null);
    Task<bool> UpdateModAsync(string modId, string newVersion, IProgress<DownloadProgress>? progress = null, string? operationText = null);
    Task<bool> UninstallModAsync(string modId);
    Task<bool> UninstallManualModAsync(string modId);
    /// <summary>
    /// 删除某个Mod的全部卸载/禁用备份（"彻底删除"时在卸载成功后调用）
    /// </summary>
    Task<bool> DeleteAllModBackupsAsync(string modId);
    Task<bool> EnableModAsync(string modId);
    Task<bool> DisableModAsync(string modId);
    Task<Dictionary<string, object>> GetModConfigurationAsync(string modId);
    Task<Dictionary<string, string>> GetModConfigurationCommentsAsync(string modId);
    Task<List<string>> GetModConfigurationStandaloneCommentsAsync(string modId);
    Task<List<ConfigurationItemViewModel>> GetModConfigurationOrderedAsync(string modId);
    Task<bool> SaveModConfigurationAsync(string modId, Dictionary<string, object> configuration);
    Task RefreshModListAsync();
    string GetLocalizedConfigLabel(string modId, string configKey);
    string GetLocalizedConfigComment(string modId, string commentKey);
    Task<(bool HasConflicts, List<(string ModId, string ConflictsWith)> Conflicts)> CheckEnabledModsConflictsAsync();
    Task<(bool HasMissingDependencies, List<(string ModId, string RequiredMod)> MissingDependencies)> CheckEnabledModsDependenciesAsync();

    // 新增：获取指定MOD的所有GitHub Releases（用于版本选择）
    Task<List<GitHubRelease>> GetModReleasesAsync(string modId, bool forceRefresh = false);

    // 新增：检查单个MOD的依赖状态（供详情页和列表图标使用）
    Task<(bool AllSatisfied, List<string> MissingModIds)> CheckSingleModDependenciesAsync(string modId);

    // 重置MOD配置段
    Task<bool> ResetModConfigurationAsync(string modId);

    // 检查配置段是否存在
    Task<bool> ConfigSectionExistsAsync(string modId);
    Task<List<ModIntegrityIssue>> CheckManagedModsIntegrityAsync();

    // 清理该 Mod 不是最新版本的过期 uninstalled 备份
    Task CleanupStaleVersionBackupsAsync(string modId, string latestVersion);
}

public partial class ModManagerService : IModManagerService
{
    private readonly ISettingsService _settingsService;
    private readonly INetworkService _networkService;
    private readonly ILoggingService _loggingService;
    private readonly IModI18nService _modI18nService;
    private readonly IModBackupService _modBackupService;
    private readonly IProcessService _processService;
    private readonly IMainConfigService _mainConfigService;
    private readonly IDialogService _dialogService;
    private readonly SemaphoreSlim _manifestLock = new(1, 1);
    private readonly SemaphoreSlim _availableModsLock = new(1, 1);
    // 每个 modId 的安装/更新互斥锁，防止同一 Mod 被并发操作导致 Manifest 覆盖
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _modOpLocks = new();
    private List<ModConfig> _availableMods = new();
    private ModInstallManifest _installManifest = new();
    private Dictionary<string, Dictionary<string, string>> _configComments = new(); // Store comments for each mod
    private Dictionary<string, List<string>> _standaloneComments = new(); // Store standalone comments for each mod

    public ModManagerService(ISettingsService settingsService, INetworkService networkService, ILoggingService loggingService, IModI18nService modI18nService, IModBackupService modBackupService, IProcessService processService, IMainConfigService mainConfigService, IDialogService dialogService)
    {
        _settingsService = settingsService;
        _networkService = networkService;
        _loggingService = loggingService;
        _modI18nService = modI18nService;
        _modBackupService = modBackupService;
        _processService = processService;
        _mainConfigService = mainConfigService;
        _dialogService = dialogService;
    }

    public async Task<List<ModViewModel>> GetModListAsync(bool forceRefresh = false)
    {
        await LoadManifestAsync();
        await LoadAvailableModsAsync(forceRefresh);

        var result = new List<ModViewModel>();
        var gameRootPath = _settingsService.Settings.GameRootPath;
        var modsPath = Path.Combine(gameRootPath, "Mods");

        // 清理残留的 disabled 目录（无清单记录）
        await CleanupOrphanedDisabledDirectoriesAsync(gameRootPath);

        // 先创建所有ModViewModel（不包含GitHub版本信息）
        foreach (var modConfig in _availableMods)
        {
            var viewModel = new ModViewModel
            {
                Id = modConfig.Id,
                DisplayName = GetLocalizedName(modConfig),
                Config = modConfig
            };

            var installInfo = _installManifest.InstalledMods.GetValueOrDefault(modConfig.Id);
            if (installInfo != null)
            {
                // 已有安装清单时以实际记录文件为准，避免配置中的旧DLL名称导致状态误判
                bool useManifestState = true;
                bool modFilesExist = useManifestState
                    ? IsModActuallyInstalledFromManifest(installInfo)
                    : IsModActuallyInstalled(modConfig.MainBinaryFileName, modsPath, installInfo);

                if (modFilesExist)
                {
                    viewModel.IsInstalled = true;
                    viewModel.InstalledVersion = installInfo.Version;
                    viewModel.IsEnabled = useManifestState
                        ? IsModEnabledFromManifest(installInfo)
                        : IsModEnabled(modConfig.MainBinaryFileName, modsPath);
                }
                else
                {
                    _loggingService.LogWarning(Strings.ModInManifestButFilesNotFound, modConfig.Id);
                    await RemoveManifestEntryAsync(modConfig.Id);
                }
            }
            else
            {
                // 无清单记录时，只有 MainBinaryFileName 非空才能检测手动安装
                if (!string.IsNullOrEmpty(modConfig.MainBinaryFileName) && await IsModInstalledAsync(modConfig.MainBinaryFileName, modsPath))
                {
                    viewModel.IsInstalled = true;
                    viewModel.IsManuallyInstalled = true;
                    viewModel.IsSupportedManualMod = true;
                    // 从DLL读取实际版本，读不到时仍显示"手动"
                    var manualMainFile = FindManualModMainFile(modConfig);
                    viewModel.InstalledVersion = (manualMainFile != null ? ModAssemblyVersionReader.TryReadVersion(manualMainFile) : null)
                        ?? GHPC_Mod_Manager.Resources.Strings.Manual;
                    viewModel.IsEnabled = IsModEnabled(modConfig.MainBinaryFileName, modsPath);
                }
            }

            result.Add(viewModel);
        }

        // 并行检查备份状态 + 获取GitHub版本信息
        var uninstalledBackupRoot = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "uninstalled");
        var versionTasks = result.Select(async vm =>
        {
            // 检查是否有卸载备份（用于快速重装提示）
            var hasAnyBackup = false;
            if (Directory.Exists(uninstalledBackupRoot))
            {
                hasAnyBackup = Directory.GetDirectories(uninstalledBackupRoot, $"{vm.Id}_v*").Any();
            }
            try
            {
                // 区分 GitHub 源和直接下载源
                if (IsGitHubApiUrl(vm.Config.ReleaseUrl))
                {
                    // GitHub 模式：只取最新版本，优先走不占API额度的订阅源
                    var latestRelease = await _networkService.GetLatestGitHubReleaseAsync(
                        GetRepoOwner(vm.Config.ReleaseUrl),
                        GetRepoName(vm.Config.ReleaseUrl),
                        forceRefresh
                    );
                    vm.LatestVersion = latestRelease?.TagName ?? GHPC_Mod_Manager.Resources.Strings.Unknown;
                    // 备用跳转方式拿不到发布时间
                    vm.UpdateDate = latestRelease != null && latestRelease.PublishedAt != default ? latestRelease.PublishedAt : null;
                }
                else
                {
                    // 直接下载模式：从 URL 解析版本
                    vm.LatestVersion = ParseVersionFromUrl(vm.Config.ReleaseUrl);
                    vm.UpdateDate = null;  // 非 GitHub 源无发布日期
                }

                vm.HasBackup = !string.IsNullOrWhiteSpace(vm.LatestVersion) &&
                               vm.LatestVersion != GHPC_Mod_Manager.Resources.Strings.Unknown &&
                               await _modBackupService.CheckModBackupExistsAsync(vm.Id, vm.LatestVersion);

                // 最新版本已确认，清理不再匹配的旧版本备份（无法用于快速重装，占用空间无意义）
                if (vm.LatestVersion != GHPC_Mod_Manager.Resources.Strings.Unknown)
                {
                    try { await _modBackupService.CleanupStaleVersionBackupsAsync(vm.Id, vm.LatestVersion); }
                    catch { /* 清理失败不影响主流程 */ }
                }
            }
            catch
            {
                vm.LatestVersion = GHPC_Mod_Manager.Resources.Strings.Unknown;
                vm.UpdateDate = null;
                vm.HasBackup = hasAnyBackup;
            }
        }).ToList();

        await Task.WhenAll(versionTasks);

        await ScanManualModsAsync(result, modsPath);

        return result;
    }


    private string GetLanguageSpecificName(string chineseName, string englishName)
    {
        var language = _settingsService.Settings.Language;
        return language == "zh-CN" ? chineseName : englishName;
    }

    private async Task ScanManualModsAsync(List<ModViewModel> modList, string modsPath)
    {
        if (!Directory.Exists(modsPath)) return;

        try
        {
            var gameRootPath = _settingsService.Settings.GameRootPath;
            var ghpcmmPath = Path.Combine(gameRootPath, "GHPCMM");
            var disabledPath = Path.Combine(ghpcmmPath, "modbackup", "disabled");
            
            // Scan active mods in Mods folder
            var dllFiles = Directory.GetFiles(modsPath, "*.dll", SearchOption.AllDirectories);
            
            // Use only active mod files for scanning (no .bak files)
            var allModFiles = new List<string>();
            allModFiles.AddRange(dllFiles);
            
            var uniqueModFiles = allModFiles.Distinct().ToList();
            
            // Also scan disabled mods in GHPCMM backup folder
            var disabledModFiles = new List<string>();
            if (Directory.Exists(disabledPath))
            {
                var disabledModDirs = Directory.GetDirectories(disabledPath);
                foreach (var disabledModDir in disabledModDirs)
                {
                    // 获取 disabled 目录对应的 modId
                    var modId = Path.GetFileName(disabledModDir);

                    // 检查是否是 Replace 模式的 mod
                    // Replace 模式禁用后，目标路径是恢复的游戏原文件，不应扫描
                    var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
                    if (modConfig != null && IsReplaceMode(modConfig))
                    {
                        continue;  // 跳过 Replace 模式的 disabled 备份
                    }

                    var manifestPath = Path.Combine(disabledModDir, "backup_paths.json");
                    if (File.Exists(manifestPath))
                    {
                        try
                        {
                            var manifestJson = await File.ReadAllTextAsync(manifestPath);
                            var backupManifest = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(manifestJson);
                            if (backupManifest != null)
                            {
                                // 只添加Mods根目录的dll文件，跳过子目录中的资源文件
                                foreach (var relativePath in backupManifest.Values)
                                {
                                    var fullPath = Path.Combine(gameRootPath, relativePath);

                                    // 检查是否是Mods目录下的文件
                                    if (!relativePath.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase) &&
                                        !relativePath.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase))
                                        continue;

                                    // 获取相对于Mods目录的路径
                                    var relativeToMods = relativePath.Substring(5); // 去掉 "Mods\" 或 "Mods/"

                                    // 跳过子目录中的文件（资源文件）
                                    if (relativeToMods.Contains('\\') || relativeToMods.Contains('/'))
                                        continue;

                                    // 只添加根目录的dll文件
                                    if (Path.GetExtension(relativePath).Equals(".dll", StringComparison.OrdinalIgnoreCase))
                                    {
                                        disabledModFiles.Add(fullPath);
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // Fallback: decode from directory name
                            var backupFiles = Directory.GetFiles(disabledModDir, "*.dll", SearchOption.TopDirectoryOnly);
                            foreach (var backupFile in backupFiles)
                            {
                                var fileName = Path.GetFileName(backupFile);
                                var decodedPath = fileName.Replace('_', Path.DirectorySeparatorChar);
                                disabledModFiles.Add(Path.Combine(gameRootPath, decodedPath));
                            }
                        }
                    }
                }
            }
            
            // Combine active and disabled mods for scanning
            var allFoundMods = uniqueModFiles.Concat(disabledModFiles).Distinct().ToList();
            
            foreach (var modFile in allFoundMods)
            {
                var fileName = Path.GetFileName(modFile);
                
                // Skip if already in available mods list
                // 文件名大小写不一致时也要匹配，否则会重复显示为不受支持的手动Mod
                if (modList.Any(m => string.Equals(m.Config.MainBinaryFileName, fileName, StringComparison.OrdinalIgnoreCase)))
                    continue;

                // Skip if already in install manifest
                // 统一用正斜杠比较，避免Windows路径分隔符不一致导致匹配失败
                var relativeModPath = Path.GetRelativePath(_settingsService.Settings.GameRootPath, modFile).Replace('\\', '/');
                if (_installManifest.InstalledMods.Values.Any(m =>
                    m.InstalledFiles.Any(f => f.RelativePath.Replace('\\', '/') == relativeModPath)))
                    continue;

                // Skip XUnity AutoTranslator (translation plugin) and its backup (新旧后缀都跳过)
                if (fileName == "XUnity.AutoTranslator.Plugin.MelonMod.dll" ||
                    fileName == "XUnity.AutoTranslator.Plugin.MelonMod.GHPCMMBAK" ||
                    fileName == "XUnity.AutoTranslator.Plugin.MelonMod.dllbak")
                    continue;

                // Check if this manual mod matches any supported mod configuration
                var matchingConfig = _availableMods.FirstOrDefault(m => string.Equals(m.MainBinaryFileName, fileName, StringComparison.OrdinalIgnoreCase));
                
                // Determine if mod is currently enabled (exists in Mods folder)
                var isEnabled = uniqueModFiles.Contains(modFile);
                
                if (matchingConfig != null)
                {
                    // This is a supported manual mod - create with full config
                    var supportedManualMod = new ModViewModel
                    {
                        Id = matchingConfig.Id,
                        DisplayName = GetLocalizedName(matchingConfig),
                        Config = matchingConfig,
                        IsInstalled = true,
                        IsManuallyInstalled = true,
                        IsSupportedManualMod = true,
                        IsUnsupportedManualMod = false,
                        IsEnabled = isEnabled,
                        InstalledVersion = GHPC_Mod_Manager.Resources.Strings.Manual,
                        LatestVersion = GHPC_Mod_Manager.Resources.Strings.Unknown
                    };

                    // Try to get latest version (支持 GitHub 和直接下载源)
                    try
                    {
                        if (IsGitHubApiUrl(matchingConfig.ReleaseUrl))
                        {
                            var latestRelease = await _networkService.GetLatestGitHubReleaseAsync(
                                GetRepoOwner(matchingConfig.ReleaseUrl),
                                GetRepoName(matchingConfig.ReleaseUrl)
                            );
                            supportedManualMod.LatestVersion = latestRelease?.TagName ?? GHPC_Mod_Manager.Resources.Strings.Unknown;
                        }
                        else
                        {
                            supportedManualMod.LatestVersion = ParseVersionFromUrl(matchingConfig.ReleaseUrl);
                        }
                    }
                    catch
                    {
                        supportedManualMod.LatestVersion = GHPC_Mod_Manager.Resources.Strings.Unknown;
                    }
                    
                    modList.Add(supportedManualMod);
                }
                else
                {
                    // This is an unsupported manual mod - create basic entry
                    modList.Add(new ModViewModel
                    {
                        Id = $"manual_{Path.GetFileNameWithoutExtension(fileName)}",
                        DisplayName = Path.GetFileNameWithoutExtension(fileName),
                        IsInstalled = true,
                        IsManuallyInstalled = true,
                        IsSupportedManualMod = false,
                        IsUnsupportedManualMod = true,
                        IsEnabled = isEnabled,
                        InstalledVersion = GHPC_Mod_Manager.Resources.Strings.Manual,
                        LatestVersion = GHPC_Mod_Manager.Resources.Strings.Unknown
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ManualModScanError);
        }
    }

    /// <summary>
    /// 清理残留的 disabled 目录（无清单记录的目录）
    /// 将它们移动到 uninstalled 目录以避免误判
    /// </summary>
    private async Task CleanupOrphanedDisabledDirectoriesAsync(string gameRootPath)
    {
        var disabledPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "disabled");
        var uninstalledPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "uninstalled");

        // 清单为空时，清空所有备份（保留手动 Mod）
        if (_installManifest.InstalledMods.Count == 0)
        {
            await CleanAllBackupsPreservingManualModsAsync(disabledPath, uninstalledPath);
            return;
        }

        // 清单正常，清理无记录的残留目录
        if (!Directory.Exists(disabledPath))
            return;

        Directory.CreateDirectory(uninstalledPath);

        var disabledDirs = Directory.GetDirectories(disabledPath);
        foreach (var disabledDir in disabledDirs)
        {
            var modId = Path.GetFileName(disabledDir);

            // 如果有清单记录，跳过
            if (_installManifest.InstalledMods.ContainsKey(modId))
                continue;

            // 跳过手动 Mod 备份（包括受支持的和不受支持的）
            if (IsManualModBackup(disabledDir) || IsSupportedManualModBackup(modId))
            {
                _loggingService.LogInfo(Strings.PreservingManualModBackup, modId);
                continue;
            }

            // 无清单记录，是残留目录，删除
            _loggingService.LogInfo(Strings.CleaningOrphanedDisabledBackup, modId);

            try
            {
                Directory.Delete(disabledDir, true);
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.FailedToMoveOrphanedBackup, modId);
            }
        }

        // 清理 uninstalled 中无清单记录的目录（保留手动 Mod）
        if (Directory.Exists(uninstalledPath))
        {
            var uninstalledDirs = Directory.GetDirectories(uninstalledPath);
            foreach (var dir in uninstalledDirs)
            {
                // 从目录名提取 modId（格式：{modId}_v{version} 或 {modId}_orphaned_xxx）
                var dirName = Path.GetFileName(dir);
                var underscoreIndex = dirName.IndexOf('_');
                var modId = underscoreIndex > 0 ? dirName.Substring(0, underscoreIndex) : dirName;

                if (_installManifest.InstalledMods.ContainsKey(modId))
                    continue;

                if (IsManualModBackup(dir) || IsSupportedManualModBackup(modId))
                {
                    _loggingService.LogInfo(Strings.PreservingManualModBackup, dirName);
                    continue;
                }

                try
                {
                    Directory.Delete(dir, true);
                    _loggingService.LogInfo(Strings.CleaningOrphanedDisabledBackup, dirName);
                }
                catch (Exception ex)
                {
                    _loggingService.LogError(ex, Strings.FailedToMoveOrphanedBackup, dirName);
                }
            }
        }
    }

    /// <summary>
    /// 清单丢失时清空所有备份目录（保留手动 Mod 备份）
    /// </summary>
    private Task CleanAllBackupsPreservingManualModsAsync(string disabledPath, string uninstalledPath)
    {
        // 清空 disabled 目录，但保留手动 Mod 备份
        if (Directory.Exists(disabledPath))
        {
            var disabledDirs = Directory.GetDirectories(disabledPath);
            foreach (var dir in disabledDirs)
            {
                var modId = Path.GetFileName(dir);
                if (IsManualModBackup(dir) || IsSupportedManualModBackup(modId))
                {
                    _loggingService.LogInfo(Strings.PreservingManualModBackup, modId);
                    continue;
                }
                Directory.Delete(dir, true);
            }
            _loggingService.LogInfo(Strings.BackupsCleanedDueToMissingManifest, "disabled");
        }

        // 清空 uninstalled 目录，但保留手动 Mod 备份
        if (Directory.Exists(uninstalledPath))
        {
            var dirs = Directory.GetDirectories(uninstalledPath);
            foreach (var dir in dirs)
            {
                if (IsManualModBackup(dir))
                {
                    _loggingService.LogInfo(Strings.PreservingManualModBackup, Path.GetFileName(dir));
                    continue;
                }

                // 检查是否是受支持的手动 Mod
                var dirName = Path.GetFileName(dir);
                var underscoreIndex = dirName.IndexOf('_');
                var modId = underscoreIndex > 0 ? dirName.Substring(0, underscoreIndex) : dirName;
                if (IsSupportedManualModBackup(modId))
                {
                    _loggingService.LogInfo(Strings.PreservingManualModBackup, dirName);
                    continue;
                }
                Directory.Delete(dir, true);
            }
            _loggingService.LogInfo(Strings.BackupsCleanedDueToMissingManifest, "uninstalled");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 判断备份目录是否属于手动 Mod（通过目录名判断）
    /// </summary>
    private bool IsManualModBackup(string directoryPath)
    {
        var dirName = Path.GetFileName(directoryPath);

        // 检查目录名是否以 manual_ 开头（不受支持的手动 Mod）
        if (dirName.StartsWith("manual_", StringComparison.OrdinalIgnoreCase))
            return true;

        // 检查 backup_manifest.json 中的 IsManualMod 字段
        var manifestPath = Path.Combine(directoryPath, "backup_manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                var json = File.ReadAllText(manifestPath);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("IsManualMod", out var prop))
                {
                    return prop.ValueKind == System.Text.Json.JsonValueKind.True;
                }
            }
            catch { }
        }

        return false;
    }

    /// <summary>
    /// 判断 modId 是否对应受支持的手动 Mod（在 _availableMods 中但不在清单中）
    /// </summary>
    private bool IsSupportedManualModBackup(string modId)
    {
        // 检查是否在 _availableMods 中
        var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
        if (modConfig == null)
            return false;

        // 检查是否不在清单中（手动安装）
        return !_installManifest.InstalledMods.ContainsKey(modId);
    }

    /// <summary>
    /// 找到手动安装Mod的主DLL：启用时在Mods根目录，禁用时在disabled备份目录
    /// </summary>
    private string? FindManualModMainFile(ModConfig modConfig)
    {
        if (string.IsNullOrEmpty(modConfig.MainBinaryFileName))
            return null;

        var gameRootPath = _settingsService.Settings.GameRootPath;
        var modFile = Path.Combine(gameRootPath, "Mods", modConfig.MainBinaryFileName);
        if (File.Exists(modFile))
            return modFile;

        // 禁用备份文件名是编码后的相对路径，例如 Mods_XXX.dll
        var disabledDir = GetDisabledBackupPath(modConfig.Id);
        if (!Directory.Exists(disabledDir))
            return null;

        return Directory.GetFiles(disabledDir, "*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f => Path.GetFileName(f).EndsWith(modConfig.MainBinaryFileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 把手动放进Mods的列表内Mod登记到安装清单，之后更新/卸载走普通流程（先备份，失败回滚）
    /// </summary>
    /// <param name="modId">Mod ID</param>
    /// <returns>本次登记成功返回true；已在清单中或找不到文件返回false</returns>
    private async Task<bool> AdoptManualModAsync(string modId)
    {
        if (_installManifest.InstalledMods.ContainsKey(modId))
            return false;

        var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
        // Replace 模式会覆盖游戏原文件，无法判断哪些是原文件，不登记
        if (modConfig == null || string.IsNullOrEmpty(modConfig.MainBinaryFileName) || IsReplaceMode(modConfig))
            return false;

        var gameRootPath = _settingsService.Settings.GameRootPath;
        if (string.IsNullOrWhiteSpace(gameRootPath))
            return false;

        var modsPath = Path.Combine(gameRootPath, "Mods");
        var mainFile = Path.Combine(modsPath, modConfig.MainBinaryFileName);
        var wasDisabled = false;

        if (!File.Exists(mainFile))
        {
            // 禁用中的手动Mod：先按手动方式启用，登记后再禁用回去，保持用户原来的状态
            if (!await IsModInstalledAsync(modConfig.MainBinaryFileName, modsPath))
                return false;
            if (!await ToggleModAsync(modId, true) || !File.Exists(mainFile))
                return false;
            wasDisabled = true;
        }

        var version = await ResolveManualModVersionAsync(modConfig, mainFile);
        var installInfo = await BuildInstallInfoAsync(modId, version, new[] { Path.GetRelativePath(gameRootPath, mainFile) });
        if (installInfo == null)
            return false;
        installInfo.IsAdoptedManualInstall = true;

        await LoadManifestAsync();
        await WriteManifestEntryAsync(modId, installInfo);
        _loggingService.LogInfo(Strings.ManualModAdopted, modId, version);

        if (wasDisabled && !await DisableModAsync(modId))
            _loggingService.LogError(Strings.ModToggleError, modId, false);

        return true;
    }

    // 读DLL版本并尽量对上GitHub的TagName（如 1.2.3 -> v1.2.3），这样备份能按Tag找到
    private async Task<string> ResolveManualModVersionAsync(ModConfig modConfig, string mainFile)
    {
        var detected = ModAssemblyVersionReader.TryReadVersion(mainFile);
        if (string.IsNullOrWhiteSpace(detected))
            return "manual";

        try
        {
            var releases = await GetModReleasesAsync(modConfig.Id);
            var match = releases.FirstOrDefault(r =>
                string.Equals(r.TagName.Trim().TrimStart('v', 'V'), detected.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return match.TagName;
        }
        catch
        {
            // 离线时直接用DLL里的版本
        }

        return detected;
    }

    public async Task<bool> InstallModAsync(ModConfig modConfig, string version, IProgress<DownloadProgress>? progress = null, bool skipDependencyCheck = false, bool skipConflictCheck = false, bool preferBackup = true, string? operationText = null)
    {
        // 同一 Mod 同时只允许一个安装/更新操作，防止并发导致 Manifest 互相覆盖
        var modLock = _modOpLocks.GetOrAdd(modConfig.Id, _ => new SemaphoreSlim(1, 1));
        if (!await modLock.WaitAsync(0))
        {
            _loggingService.LogWarning("Mod {0} 已有操作进行中，跳过重复请求", modConfig.Id);
            return false;
        }
        try
        {
            _loggingService.LogInfo(Strings.Installing, modConfig.Id, version);

            // 校验游戏根目录已配置且存在,避免向程序工作目录误写 Mods/GHPCMM
            var gameRootPath = _settingsService.Settings.GameRootPath;
            if (string.IsNullOrWhiteSpace(gameRootPath) || !Directory.Exists(gameRootPath))
            {
                _loggingService.LogError(Strings.GamePathNotSet);
                return false;
            }

            if (!ShowReplaceInstallWarningIfNeeded(modConfig))
                return false;

            // 手动放入 Mods 的同一 Mod 先登记到清单,再走更新流程(旧文件先备份,失败可回滚)
            await AdoptManualModAsync(modConfig.Id);

            // 已安装的 Mod 走更新流程,避免 Replace 模式活动备份被误删
            if (_installManifest.InstalledMods.ContainsKey(modConfig.Id))
            {
                _loggingService.LogInfo("Mod 已安装,转为更新流程: {0}", modConfig.Id);
                // 已持有 modLock，直接调内部实现（跳过外层的锁检查）
                return await UpdateModCoreAsync(modConfig.Id, version, progress, operationText);
            }

            // Check if we can reinstall from backup first (quick install)
            var hasBackup = await _modBackupService.CheckModBackupExistsAsync(modConfig.Id, version);
            if (hasBackup && preferBackup)
            {
                _loggingService.LogInfo(Strings.AttemptingQuickReinstallFromBackup, modConfig.Id, version);

                var quickReinstallResult = await TryQuickReinstallAsync(modConfig, version);
                var quickInstallInfo = quickReinstallResult.InstallInfo;
                if (quickInstallInfo != null)
                {
                    // 快速重装也需依赖/冲突检查(本地内存操作,不影响性能),与标准安装路径一致
                    if (!await CheckDependenciesAndConflictsAsync(modConfig, skipDependencyCheck, skipConflictCheck))
                        return false;

                    await LoadManifestAsync();
                    await WriteManifestEntryAsync(modConfig.Id, quickInstallInfo);

                    _loggingService.LogInfo(Strings.ModReinstalledFromBackup, modConfig.Id, version);
                    return true;
                }

                if (quickReinstallResult.ShouldAbortInstall)
                    return false;
            }

            // Standard installation process continues if backup installation fails or doesn't exist
            // 依赖与冲突检查(快速重装未命中或失败时在此执行;快速重装命中时已在上方检查)
            if (!await CheckDependenciesAndConflictsAsync(modConfig, skipDependencyCheck, skipConflictCheck))
                return false;

            // 下载前检查游戏是否已启动
            if (_processService.IsGameRunning)
            {
                _loggingService.LogError(Strings.GameRunningCannotOperate);
                return false;
            }

            var downloadResult = await DownloadModPackageAsync(modConfig, version, progress, operationText);
            if (downloadResult == null)
                return false;

            // 写入前复查游戏状态,避免下载期间用户启动游戏导致 TOCTOU
            if (_processService.IsGameRunning)
            {
                _loggingService.LogError(Strings.GameRunningCannotOperate);
                return false;
            }

            ModInstallInfo? installInfo = IsReplaceMode(modConfig)
                ? await InstallReplaceModeAsync(modConfig, version, downloadResult.Value.Data, downloadResult.Value.FileName)
                : await InstallDirectReleaseModeAsync(modConfig, version, downloadResult.Value.Data, downloadResult.Value.FileName);

            if (installInfo == null || !installInfo.InstalledFiles.Any())
            {
                _loggingService.LogError(Strings.NoFilesProcessedDuringInstallation, modConfig.Id);
                return false;
            }

            if (!await RefreshUninstalledBackupAsync(installInfo))
            {
                _loggingService.LogWarning("Failed to refresh uninstalled backup after install: {0} {1}", modConfig.Id, version);
            }

            await WriteManifestEntryAsync(modConfig.Id, installInfo);

            _loggingService.LogInfo(Strings.ModInstalled, modConfig.Id, version);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModInstallError, modConfig.Id, version);
            return false;
        }
        finally
        {
            modLock.Release();
        }
    }

    public async Task<bool> UpdateModAsync(string modId, string newVersion, IProgress<DownloadProgress>? progress = null, string? operationText = null)
    {
        var modLock = _modOpLocks.GetOrAdd(modId, _ => new SemaphoreSlim(1, 1));
        if (!await modLock.WaitAsync(0))
        {
            _loggingService.LogWarning("Mod {0} 已有操作进行中，跳过重复更新请求", modId);
            return false;
        }
        try
        {
            return await UpdateModCoreAsync(modId, newVersion, progress, operationText);
        }
        finally
        {
            modLock.Release();
        }
    }

    private async Task<bool> UpdateModCoreAsync(string modId, string newVersion, IProgress<DownloadProgress>? progress, string? operationText)
    {
        string previousVersion = string.Empty;
        var wasDisabled = false;
        // 追踪旧文件是否已被删除：只有到达 DeleteManagedFilesAsync 之后的异常，
        // 才需要在 catch 中清理可能残留的部分新文件；
        // 若异常发生在此之前（如下载失败），旧文件仍在磁盘上，不能误删。
        var oldFilesDeleted = false;
        try
        {
            _loggingService.LogInfo(Strings.UpdatingMod, modId, "current", newVersion);

            // 校验游戏根目录已配置且存在,避免向程序工作目录误写 Mods/GHPCMM
            var gameRootPath = _settingsService.Settings.GameRootPath;
            if (string.IsNullOrWhiteSpace(gameRootPath) || !Directory.Exists(gameRootPath))
            {
                _loggingService.LogError(Strings.GamePathNotSet);
                return false;
            }

            // Get the mod configuration
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null)
            {
                _loggingService.LogError(Strings.ModConfigNotFoundForUpdate, modId);
                return false;
            }

            // 手动安装的 Mod 先登记到清单,之后与普通 Mod 一样更新
            await AdoptManualModAsync(modId);

            // Check if mod is currently installed
            if (!_installManifest.InstalledMods.TryGetValue(modId, out var currentInstallInfo))
            {
                _loggingService.LogError(Strings.ModNotInstalledCannotUpdate, modId);
                return false;
            }
            previousVersion = currentInstallInfo.Version;
            wasDisabled = !IsModEnabledFromManifest(currentInstallInfo);

            // 下载前检查游戏是否已启动
            if (_processService.IsGameRunning)
            {
                _loggingService.LogError(Strings.GameRunningCannotOperate);
                return false;
            }

            var resolvedOperationText = operationText ?? string.Format(
                _settingsService.Settings.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    ? "正在更新 {0}"
                    : "Updating {0}",
                GetLocalizedName(modConfig));
            var downloadResult = await DownloadModPackageAsync(modConfig, newVersion, progress, resolvedOperationText);
            if (downloadResult == null)
                return false;

            if (wasDisabled)
            {
                if (!await EnableModAsync(modId))
                    return false;
                await LoadManifestAsync();
                if (!_installManifest.InstalledMods.TryGetValue(modId, out currentInstallInfo))
                    throw new InvalidOperationException($"Install manifest entry disappeared for {modId}.");
            }

            // 写入前复查游戏状态,避免下载期间用户启动游戏导致 TOCTOU
            if (_processService.IsGameRunning)
            {
                _loggingService.LogError(Strings.GameRunningCannotOperate);
                if (wasDisabled && !await DisableModAsync(modId))
                    _loggingService.LogError(Strings.ModToggleError, modId, false);
                return false;
            }

            var currentPaths = GetInstalledRelativePaths(currentInstallInfo);
            var backupCreated = await _modBackupService.UninstallModWithBackupAsync(modId, currentInstallInfo.Version, currentPaths);
            if (!backupCreated)
            {
                ShowManagedBackupFailureMessage(modId);
                return false;
            }

            await DeleteManagedFilesAsync(currentPaths);
            oldFilesDeleted = true;

            if (IsReplaceMode(modConfig))
            {
                await RestoreImmediateBackupFilesAsync(modId, currentInstallInfo.BackupFiles);
                await ShowReplaceEmptyDirectoryWarningIfNeededAsync(modConfig);
            }

            var newInstallInfo = IsReplaceMode(modConfig)
                ? await InstallReplaceModeAsync(modConfig, newVersion, downloadResult.Value.Data, downloadResult.Value.FileName)
                : await InstallDirectReleaseModeAsync(modConfig, newVersion, downloadResult.Value.Data, downloadResult.Value.FileName);

            if (newInstallInfo == null)
                throw new InvalidOperationException($"No files were installed for {modId}.");

            if (wasDisabled)
            {
                await WriteManifestEntryAsync(modId, newInstallInfo);
                if (!await DisableModAsync(modId))
                    throw new InvalidOperationException($"Failed to preserve disabled state for {modId}.");
                await LoadManifestAsync();
                if (!_installManifest.InstalledMods.TryGetValue(modId, out newInstallInfo))
                    throw new InvalidOperationException($"Install manifest entry disappeared after disabling {modId}.");
            }

            if (!await RefreshUninstalledBackupAsync(newInstallInfo))
            {
                _loggingService.LogWarning("Failed to refresh uninstalled backup after update: {0} {1}", modId, newVersion);
            }

            await WriteManifestEntryAsync(modId, newInstallInfo);

            // 手动安装的旧文件可能是自编译版本，GitHub上不一定能重新下载，保留其备份
            if (currentInstallInfo.IsAdoptedManualInstall)
            {
                _loggingService.LogInfo(Strings.ManualModBackupKept, modId, previousVersion);
            }
            else
            {
                try
                {
                    await _modBackupService.DeleteModBackupAsync(modId, previousVersion);
                }
                catch (Exception cleanupEx)
                {
                    _loggingService.LogWarning("Failed to clean previous mod backup after update: {0}", cleanupEx.Message);
                }
            }

            _loggingService.LogInfo(Strings.ModUpdatedSuccessfully, modId);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModUpdateFailed, modId);
            
            // Try to restore from backup if update failed
            try
            {
                await LoadManifestAsync();
                var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
                if (modConfig != null)
                {
                    // Direct 模式更新失败时,Step5(安装新版)可能已部分写入新文件到旧文件路径。
                    // 仅当旧文件已被删除（即已进入安装阶段）时才清理残留，
                    // 否则旧文件仍在磁盘上（下载失败、游戏运行检查失败等），不能误删。
                    if (!IsReplaceMode(modConfig) && oldFilesDeleted && _installManifest.InstalledMods.TryGetValue(modId, out var failedInstallInfo))
                    {
                        try
                        {
                            await DeleteManagedFilesAsync(GetInstalledRelativePaths(failedInstallInfo));
                        }
                        catch (Exception cleanEx)
                        {
                            _loggingService.LogWarning("Failed to clean partial files before restore: {0}", cleanEx.Message);
                        }
                    }

                    var restoredInstallInfo = (await TryQuickReinstallAsync(modConfig, previousVersion)).InstallInfo;
                    if (restoredInstallInfo != null)
                    {
                        await WriteManifestEntryAsync(modId, restoredInstallInfo);
                        if (wasDisabled && !await DisableModAsync(modId))
                            _loggingService.LogError(Strings.ModToggleError, modId, false);
                        await LoadManifestAsync();
                        _loggingService.LogInfo(Strings.RestoredModFromBackupAfterFailedUpdate, modId);
                    }
                }
            }
            catch (Exception restoreEx)
            {
                _loggingService.LogError(restoreEx, "Failed to restore mod from backup after failed update: {0}", modId);
            }

            return false;
        }
    }

    public async Task<bool> UninstallModAsync(string modId)
    {
        try
        {
            // 游戏运行时禁止卸载,避免运行时修改文件导致崩溃
            if (_processService.IsGameRunning)
            {
                _loggingService.LogError(Strings.GameRunningCannotOperate);
                return false;
            }

            // 手动安装的 Mod 先登记到清单,卸载时同样留备份
            await AdoptManualModAsync(modId);

            if (!_installManifest.InstalledMods.TryGetValue(modId, out var installInfo))
            {
                _loggingService.LogError(Strings.ModNotInstalled, modId);
                return false;
            }

            _loggingService.LogInfo(Strings.UninstallingMod, modId);

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);

            if (HasDisabledBackup(installInfo))
            {
                _loggingService.LogInfo(Strings.ModDisabledMovingBackupToUninstalled, modId);
                if (!await MoveDisabledBackupToUninstalledAsync(installInfo))
                {
                    ShowManagedBackupFailureMessage(modId);
                    return false;
                }

                _loggingService.LogInfo(Strings.MovedDisabledBackupToUninstalled, modId);
            }
            else
            {
                var currentPaths = GetInstalledRelativePaths(installInfo);
                var backupCreated = await _modBackupService.UninstallModWithBackupAsync(modId, installInfo.Version, currentPaths);
                if (!backupCreated)
                {
                    ShowManagedBackupFailureMessage(modId);
                    return false;
                }

                await DeleteManagedFilesAsync(currentPaths);

                if (modConfig != null && IsReplaceMode(modConfig))
                {
                    await RestoreImmediateBackupFilesAsync(modId, installInfo.BackupFiles);
                    await ShowReplaceEmptyDirectoryWarningIfNeededAsync(modConfig);
                }
            }

            await RemoveManifestEntryAsync(modId);

            _loggingService.LogInfo(Strings.ModUninstalled, modId);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModUninstallError, modId);
            return false;
        }
    }

    public async Task<bool> UninstallManualModAsync(string modId)
    {
        // 列表内的 Mod 能登记到清单时走普通卸载流程（按版本备份，可快速重装）
        if (!modId.StartsWith("manual_") && await AdoptManualModAsync(modId))
            return await UninstallModAsync(modId);

        try
        {
            _loggingService.LogInfo(Strings.UninstallingMod, modId);

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var modsPath = Path.Combine(gameRootPath, "Mods");
            var disabledBackupPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "disabled", modId);
            var uninstalledBackupPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "uninstalled", $"{modId}_manual");
            
            // Check if mod is currently disabled (has backup in disabled folder)
            if (Directory.Exists(disabledBackupPath))
            {
                _loggingService.LogInfo(Strings.ManualModDisabledMovingBackup, modId);
                
                // Create uninstalled backup directory
                Directory.CreateDirectory(Path.GetDirectoryName(uninstalledBackupPath)!);
                
                // Move disabled backup to uninstalled backup
                if (Directory.Exists(uninstalledBackupPath))
                {
                    Directory.Delete(uninstalledBackupPath, true);
                }
                Directory.Move(disabledBackupPath, uninstalledBackupPath);
                
                // Create proper uninstalled backup manifest for manual mod
                var backupManifest = new
                {
                    ModId = modId,
                    Version = "manual",
                    BackupDate = DateTime.Now,
                    IsManualMod = true
                };
                
                var manifestPath = Path.Combine(uninstalledBackupPath, "backup_manifest.json");
                var manifestJson = System.Text.Json.JsonSerializer.Serialize(backupManifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(manifestPath, manifestJson);
                
                _loggingService.LogInfo(Strings.MovedDisabledManualModBackup, modId);
            }
            else
            {
                // Mod is currently enabled, need to find and delete active files
                List<string> filesToDelete = new();
                
                // Handle different types of manual mods
                if (modId.StartsWith("manual_"))
                {
                    // Unsupported manual mod
                    var fileName = modId.Substring("manual_".Length) + ".dll";
                    
                    // Check for files in subdirectories
                    var foundFiles = Directory.GetFiles(modsPath, fileName, SearchOption.AllDirectories);
                    
                    filesToDelete.AddRange(foundFiles);
                }
                else
                {
                    // Supported manual mod - use MainBinaryFileName from config
                    var matchingConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
                    if (matchingConfig != null)
                    {
                        // MainBinaryFileName 为空时无法处理手动安装（无标识文件）
                        if (string.IsNullOrEmpty(matchingConfig.MainBinaryFileName))
                        {
                            _loggingService.LogError(Strings.CannotUninstallManualModWithoutBinaryName, modId);
                            return false;
                        }

                        var fileName = matchingConfig.MainBinaryFileName;
                        var foundFiles = Directory.GetFiles(modsPath, fileName, SearchOption.AllDirectories);

                        filesToDelete.AddRange(foundFiles);
                    }
                }

                if (!filesToDelete.Any())
                {
                    _loggingService.LogError(Strings.ModNotFound, modId);
                    return false;
                }

                // Create backup before deletion for manual mods
                if (filesToDelete.Any())
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(uninstalledBackupPath)!);
                    Directory.CreateDirectory(uninstalledBackupPath);
                    
                    // Create backup manifest
                    var backupManifest = new Dictionary<string, string>();
                    
                    // Copy files to backup before deletion
                    foreach (var filePath in filesToDelete)
                    {
                        if (File.Exists(filePath))
                        {
                            var relativePath = Path.GetRelativePath(gameRootPath, filePath);
                            var backupFileName = relativePath.Replace('\\', '_').Replace('/', '_');
                            var backupFilePath = Path.Combine(uninstalledBackupPath, backupFileName);
                            
                            File.Copy(filePath, backupFilePath, true);
                            backupManifest[backupFileName] = relativePath;
                        }
                    }
                    
                    // Save backup manifest
                    var manifestPath = Path.Combine(uninstalledBackupPath, "backup_paths.json");
                    var manifestJson = System.Text.Json.JsonSerializer.Serialize(backupManifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    await File.WriteAllTextAsync(manifestPath, manifestJson);
                    
                    // Also save general backup manifest
                    var generalManifest = new
                    {
                        ModId = modId,
                        Version = "manual",
                        BackupDate = DateTime.Now,
                        IsManualMod = true
                    };
                    
                    var generalManifestPath = Path.Combine(uninstalledBackupPath, "backup_manifest.json");
                    var generalManifestJson = System.Text.Json.JsonSerializer.Serialize(generalManifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    await File.WriteAllTextAsync(generalManifestPath, generalManifestJson);
                }

                // Delete all found files after backup
                var deletedDirectories = new HashSet<string>();
                foreach (var filePath in filesToDelete)
                {
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                        _loggingService.LogInfo(GHPC_Mod_Manager.Resources.Strings.ManualModDeleted, filePath);
                        
                        // Track directory for cleanup
                        var directory = Path.GetDirectoryName(filePath);
                        if (!string.IsNullOrEmpty(directory) && directory != modsPath)
                        {
                            deletedDirectories.Add(directory);
                        }
                    }
                }

                // Clean up empty directories
                foreach (var directory in deletedDirectories.OrderByDescending(d => d.Length))
                {
                    try
                    {
                        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        {
                            Directory.Delete(directory);
                            _loggingService.LogInfo(Strings.RemovedEmptyDirectory, directory);
                        }
                    }
                    catch (Exception ex)
                    {
                        _loggingService.LogWarning(Strings.CouldNotRemoveDirectory, directory, ex.Message);
                    }
                }
            }

            _loggingService.LogInfo(Strings.ModUninstalled, modId);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModUninstallError, modId);
            return false;
        }
    }

    public Task<bool> DeleteAllModBackupsAsync(string modId)
    {
        try
        {
            var backupRoot = Path.Combine(_settingsService.Settings.GameRootPath, "GHPCMM", "modbackup");
            var uninstalledPath = Path.Combine(backupRoot, "uninstalled");
            var targets = new List<string>();

            // 卸载备份目录名: {modId}_v{version} 或 {modId}_manual
            // 带上 "_v" 前缀匹配，避免 GHPCCO 误删 GHPCCOOP 的备份
            if (Directory.Exists(uninstalledPath))
            {
                targets.AddRange(Directory.GetDirectories(uninstalledPath).Where(dir =>
                {
                    var name = Path.GetFileName(dir);
                    return name.StartsWith($"{modId}_v", StringComparison.OrdinalIgnoreCase) ||
                           name.Equals($"{modId}_manual", StringComparison.OrdinalIgnoreCase);
                }));
            }

            var disabledPath = Path.Combine(backupRoot, "disabled", modId);
            if (Directory.Exists(disabledPath))
                targets.Add(disabledPath);

            foreach (var dir in targets)
            {
                PathSecurityHelper.EnsurePathInsideDirectory(dir, backupRoot);
                Directory.Delete(dir, true);
                _loggingService.LogInfo(Strings.ModBackupDeletedCompletely, modId, Path.GetFileName(dir));
            }

            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModUninstallError, modId);
            return Task.FromResult(false);
        }
    }

    public async Task<bool> EnableModAsync(string modId)
    {
        return await ToggleModAsync(modId, true);
    }

    public async Task<bool> DisableModAsync(string modId)
    {
        return await ToggleModAsync(modId, false);
    }

    private async Task<bool> ToggleModAsync(string modId, bool enable)
    {
        try
        {
            // 游戏运行时禁止启用/禁用,避免运行时修改文件导致崩溃
            if (_processService.IsGameRunning)
            {
                _loggingService.LogError(Strings.GameRunningCannotOperate);
                return false;
            }

            await LoadManifestAsync();

            // Get mod files from install manifest
            List<string> modFiles = new();

            // Check if this is a manual mod (either unsupported "manual_" or supported but manually installed)
            bool isManualMod = modId.StartsWith("manual_") ||
                              (!_installManifest.InstalledMods.ContainsKey(modId) &&
                               _availableMods.Any(m => m.Id == modId));

            // 获取 mod 配置，用于判断 Replace 模式
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);

            // For managed mods, get files from install manifest
            if (_installManifest.InstalledMods.TryGetValue(modId, out var installInfo))
            {
                modFiles = GetInstalledRelativePaths(installInfo);
            }
            // For manual mods, try to find the actual files based on mod type
            else if (isManualMod)
            {
                _loggingService.LogInfo(Strings.ProcessingManualModToggle, modId);

                var gameRootPath = _settingsService.Settings.GameRootPath;
                var modsPath = Path.Combine(gameRootPath, "Mods");

                if (modId.StartsWith("manual_"))
                {
                    // Unsupported manual mod: manual_231 -> 231.dll
                    var fileName = modId.Substring("manual_".Length) + ".dll";
                    var foundFiles = Directory.GetFiles(modsPath, fileName, SearchOption.AllDirectories);

                    foreach (var file in foundFiles)
                    {
                        var relativePath = Path.GetRelativePath(gameRootPath, file);
                        modFiles.Add(relativePath);
                    }
                }
                else
                {
                    // Supported manual mod - use MainBinaryFileName from config
                    if (modConfig != null)
                    {
                        var fileName = modConfig.MainBinaryFileName;
                        var foundFiles = Directory.GetFiles(modsPath, fileName, SearchOption.AllDirectories);

                        foreach (var file in foundFiles)
                        {
                            var relativePath = Path.GetRelativePath(gameRootPath, file);
                            modFiles.Add(relativePath);
                        }
                    }
                }
            }

            // 特殊处理：Replace 模式但无清单记录
            // 由于清单丢失时 disabled 目录已被清理，这种情况不应该发生
            // 如果发生，说明 disabled 目录是手动创建的或清理失败，直接返回失败
            if (modConfig != null && IsReplaceMode(modConfig) && installInfo == null)
            {
                _loggingService.LogError(Strings.ModNotFound, modId);
                return false;
            }

            if (!modFiles.Any())
            {
                // For manual mods, if we can't find files here, let backup service try
                if (!isManualMod)
                {
                    _loggingService.LogError(Strings.ModNotFound, modId);
                    return false;
                }
                // For manual mods, the backup service will handle finding the files or restoring from backup
            }

            // Use backup service for enable/disable operations
            if (enable)
            {
                if (modConfig != null && installInfo != null && IsReplaceMode(modConfig))
                {
                    var enabledInstallInfo = await EnableReplaceModAsync(modConfig, installInfo);
                    if (enabledInstallInfo == null)
                        return false;

                    await WriteManifestEntryAsync(modId, enabledInstallInfo);
                    return true;
                }

                return await _modBackupService.EnableModFromBackupAsync(modId);
            }
            else
            {
                if (installInfo != null)
                {
                    if (modConfig != null && IsReplaceMode(modConfig))
                    {
                        var replaceDisabled = await DisableReplaceModAsync(installInfo);
                        if (!replaceDisabled)
                            return false;

                        installInfo.BackupFiles.Clear();
                        await WriteManifestEntryAsync(modId, installInfo);
                        return true;
                    }
                }

                return await _modBackupService.DisableModWithBackupAsync(modId, modFiles);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModToggleError, modId, enable);
            return false;
        }
    }


    public async Task<Dictionary<string, object>> GetModConfigurationAsync(string modId)
    {
        var result = new Dictionary<string, object>();
        var comments = new Dictionary<string, string>();
        var standaloneComments = new List<string>();

        try
        {
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || modConfig.ConfigSectionNames.Count == 0)
            {
                _loggingService.LogInfo(Strings.ModConfigReadFailedNoSection, modId);
                return result;
            }

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var configPath = Path.Combine(gameRootPath, "UserData", "MelonPreferences.cfg");

            _loggingService.LogInfo(Strings.TryingToReadConfigFile, configPath);

            if (!File.Exists(configPath))
            {
                _loggingService.LogInfo(Strings.ConfigFileNotExists, configPath);
                return result;
            }

            var lines = await File.ReadAllLinesAsync(configPath);
            var inTargetSection = false;
            // 支持多个配置段落
            var targetSectionNames = modConfig.ConfigSectionNames.Select(s => $"[{s}]").ToHashSet();

            _loggingService.LogInfo(Strings.SearchingForConfigSection, string.Join(", ", targetSectionNames));

            foreach (var line in lines)
            {
                var trimmed = line.Trim();

                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    inTargetSection = targetSectionNames.Contains(trimmed);
                    if (inTargetSection)
                    {
                        _loggingService.LogInfo(Strings.FoundConfigSection, trimmed);
                    }
                    continue;
                }

                if (inTargetSection)
                {
                    // 处理单独的注释行
                    if (trimmed.StartsWith("#") && !trimmed.Contains("="))
                    {
                        var standaloneComment = trimmed.Substring(1).Trim(); // 移除#号
                        if (!string.IsNullOrEmpty(standaloneComment))
                        {
                            standaloneComments.Add(standaloneComment);
                            if (CommandLineArgs.DevModeEnabled)
                                _loggingService.LogInfo(Strings.FoundStandaloneComment, standaloneComment);
                        }
                        continue;
                    }
                    
                    // 处理配置项
                    if (trimmed.Contains("="))
                    {
                        var parts = trimmed.Split('=', 2);
                        if (parts.Length == 2)
                        {
                            var key = parts[0].Trim().Trim('"');
                            var valueAndComment = parts[1];
                            
                            // Extract comment (everything after #)
                            var comment = "";
                            var commentIndex = valueAndComment.IndexOf('#');
                            if (commentIndex >= 0)
                            {
                                comment = valueAndComment.Substring(commentIndex + 1).Trim();
                                valueAndComment = valueAndComment.Substring(0, commentIndex);
                            }
                            
                            var value = valueAndComment.Trim();
                            
                            // Check if this is a TOML array - starts with [ and ends with ]
                            if (value.StartsWith("[") && value.EndsWith("]"))
                            {
                                // Keep arrays as-is, don't remove quotes
                                // Arrays should not have outer quotes in TOML
                            }
                            else
                            {
                                // Remove quotes from regular string values
                                value = value.Trim('"');
                            }

                            if (bool.TryParse(value, out var boolValue))
                            {
                                result[key] = boolValue;
                            }
                            else
                            {
                                result[key] = value;
                            }
                            
                            if (!string.IsNullOrEmpty(comment))
                            {
                                comments[key] = comment;
                            }
                            
                            var commentSuffix = string.IsNullOrEmpty(comment) ? "" : $" # {comment}";
                            if (CommandLineArgs.DevModeEnabled)
                                _loggingService.LogInfo(Strings.ReadConfigItem, key, value, commentSuffix);
                        }
                    }
                }
            }

            // Store comments and standalone comments for later use
            _configComments[modId] = comments;
            _standaloneComments[modId] = standaloneComments;

            _loggingService.LogInfo(Strings.ConfigReadComplete, modId, result.Count);
            return result;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModConfigReadError, modId);
            return result;
        }
    }

    public async Task<Dictionary<string, string>> GetModConfigurationCommentsAsync(string modId)
    {
        return _configComments.GetValueOrDefault(modId) ?? new Dictionary<string, string>();
    }

    public async Task<List<string>> GetModConfigurationStandaloneCommentsAsync(string modId)
    {
        return _standaloneComments.GetValueOrDefault(modId) ?? new List<string>();
    }

    public async Task<List<ConfigurationItemViewModel>> GetModConfigurationOrderedAsync(string modId)
    {
        var result = new List<ConfigurationItemViewModel>();

        try
        {
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || modConfig.ConfigSectionNames.Count == 0)
            {
                _loggingService.LogInfo(Strings.ModConfigReadFailedNoSection, modId);
                return result;
            }

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var configPath = Path.Combine(gameRootPath, "UserData", "MelonPreferences.cfg");

            if (!File.Exists(configPath))
            {
                _loggingService.LogInfo(Strings.ConfigFileNotExists, configPath);
                return result;
            }

            var lines = await File.ReadAllLinesAsync(configPath);
            var inTargetSection = false;
            var currentSectionName = string.Empty;
            // 支持多个配置段落
            var targetSectionNames = modConfig.ConfigSectionNames.Select(s => $"[{s}]").ToHashSet();

            _loggingService.LogInfo(Strings.SearchingForConfigSection, string.Join(", ", targetSectionNames));

            foreach (var line in lines)
            {
                var trimmed = line.Trim();

                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    currentSectionName = trimmed[1..^1];
                    inTargetSection = targetSectionNames.Contains(trimmed);
                    if (inTargetSection)
                    {
                        _loggingService.LogInfo(Strings.FoundConfigSection, trimmed);
                    }
                    continue;
                }

                if (inTargetSection)
                {
                    // 处理单独的注释行（以#开头，即使包含=也是注释）
                    if (trimmed.StartsWith("#"))
                    {
                        var standaloneComment = trimmed.Substring(1).Trim();
                        if (!string.IsNullOrEmpty(standaloneComment))
                        {
                            var localizedComment = GetLocalizedConfigComment(modId, standaloneComment);
                            var commentItem = new ConfigurationItemViewModel(localizedComment);
                            result.Add(commentItem);
                            if (CommandLineArgs.DevModeEnabled)
                                _loggingService.LogInfo(Strings.FoundStandaloneComment, standaloneComment);
                        }
                        continue;
                    }

                    // 处理配置项（必须包含=且不以#开头）
                    if (trimmed.Contains("="))
                    {
                        var parts = trimmed.Split('=', 2);
                        if (parts.Length == 2)
                        {
                            var key = parts[0].Trim().Trim('"');
                            var valueAndComment = parts[1];
                            
                            // Extract comment (everything after #)
                            var comment = "";
                            var commentIndex = valueAndComment.IndexOf('#');
                            if (commentIndex >= 0)
                            {
                                comment = valueAndComment.Substring(commentIndex + 1).Trim();
                                valueAndComment = valueAndComment.Substring(0, commentIndex);
                            }
                            
                            var value = valueAndComment.Trim();
                            
                            // Check if this is a TOML array - starts with [ and ends with ]
                            if (value.StartsWith("[") && value.EndsWith("]"))
                            {
                                // Keep arrays as-is, don't remove quotes
                                // Arrays should not have outer quotes in TOML
                            }
                            else
                            {
                                // Remove quotes from regular string values
                                value = value.Trim('"');
                            }

                            object typedValue;
                            if (bool.TryParse(value, out var boolValue))
                            {
                                typedValue = boolValue;
                            }
                            else
                            {
                                typedValue = value;
                            }
                            
                            var localizedLabel = GetLocalizedConfigLabel(modId, key);
                            var localizedComment = string.IsNullOrEmpty(comment) ? "" :
                                GetLocalizedConfigComment(modId, comment);

                            var configItem = new ConfigurationItemViewModel(key, localizedLabel, typedValue, "", localizedComment)
                            {
                                SectionName = currentSectionName
                            };

                            // 检查是否为多选类型
                            var multipleChoiceOptions = _modI18nService.GetMultipleChoiceOptions(modId, key);
                            if (multipleChoiceOptions != null && multipleChoiceOptions.Count > 0)
                            {
                                configItem.IsMultipleChoiceType = true;
                                configItem.IsStringType = false;

                                // 解析当前值（数组格式）
                                var selectedValues = new List<string>();
                                if (value.StartsWith("[") && value.EndsWith("]"))
                                {
                                    var arrayContent = value.Substring(1, value.Length - 2);
                                    selectedValues = arrayContent.Split(',')
                                        .Select(v => v.Trim().Trim('"').Trim())
                                        .Where(v => !string.IsNullOrEmpty(v))
                                        .ToList();
                                }

                                // 创建多选选项
                                foreach (var option in multipleChoiceOptions)
                                {
                                    var isSelected = selectedValues.Contains(option);
                                    configItem.MultipleChoiceOptions.Add(new MultipleChoiceOption(option, isSelected));
                                }
                            }
                            // 检查是否为单选类型
                            else
                            {
                                var singleChoiceOptions = _modI18nService.GetSingleChoiceOptions(modId, key);
                                if (singleChoiceOptions != null && singleChoiceOptions.Count > 0)
                                {
                                    configItem.IsChoiceType = true;
                                    configItem.IsStringType = false;
                                    configItem.ChoiceOptions = singleChoiceOptions;
                                }
                            }

                            result.Add(configItem);
                            
                            var commentSuffix = string.IsNullOrEmpty(comment) ? "" : $" # {comment}";
                            if (CommandLineArgs.DevModeEnabled)
                                _loggingService.LogInfo(Strings.ReadConfigItem, key, value, commentSuffix);
                        }
                    }
                }
            }

            _loggingService.LogInfo(Strings.ConfigReadOrderedComplete, modId, result.Count);
            return result;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModConfigReadOrderedError, modId);
            return result;
        }
    }

    public async Task<bool> SaveModConfigurationAsync(string modId, Dictionary<string, object> configuration)
    {
        try
        {
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || modConfig.ConfigSectionNames.Count == 0)
                return false;

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var configPath = Path.Combine(gameRootPath, "UserData", "MelonPreferences.cfg");

            if (!File.Exists(configPath))
                return false;

            var lines = await File.ReadAllLinesAsync(configPath);
            var newLines = new List<string>();
            var inTargetSection = false;
            var currentSectionName = string.Empty;
            // 支持多个配置段落
            var targetSectionNames = modConfig.ConfigSectionNames.Select(s => $"[{s}]").ToHashSet();

            foreach (var line in lines)
            {
                var trimmed = line.Trim();

                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    currentSectionName = trimmed[1..^1];
                    inTargetSection = targetSectionNames.Contains(trimmed);
                    newLines.Add(line);
                    continue;
                }

                if (inTargetSection && trimmed.Contains("="))
                {
                    var parts = trimmed.Split('=', 2);
                    if (parts.Length == 2)
                    {
                        var key = parts[0].Trim().Trim('"');
                        var configurationKey = ConfigurationItemViewModel.CreateConfigurationKey(currentSectionName, key);

                        if (configuration.TryGetValue(configurationKey, out var newValue) ||
                            configuration.TryGetValue(key, out newValue))
                        {
                            var comment = "";
                            var valuePart = parts[1];
                            var commentIndex = valuePart.IndexOf('#');
                            if (commentIndex >= 0)
                            {
                                comment = valuePart.Substring(commentIndex);
                            }

                            string formattedValue;
                            if (newValue is bool boolVal)
                            {
                                formattedValue = boolVal.ToString().ToLower();
                            }
                            else if (newValue is List<string> listVal)
                            {
                                // 多选类型：格式化为 TOML 数组
                                var items = listVal.Select(item => $"\"{item}\"");
                                formattedValue = $"[ {string.Join(", ", items)} ]";
                            }
                            else if (newValue is int || newValue is long || newValue is float || newValue is double)
                            {
                                // Keep numeric values as-is without quotes
                                formattedValue = newValue.ToString();
                            }
                            else
                            {
                                var valueStr = newValue.ToString();

                                // Try to determine if the original value was numeric
                                var originalValue = parts[1].Substring(0, commentIndex >= 0 ? commentIndex : parts[1].Length).Trim();
                                var wasNumeric = IsNumericValue(originalValue.Trim('"') ?? "");

                                if (wasNumeric && IsNumericValue(valueStr ?? ""))
                                {
                                    // Keep as numeric without quotes
                                    formattedValue = valueStr;
                                }
                                else if (valueStr?.Trim().StartsWith("[") == true && valueStr?.Trim().EndsWith("]") == true)
                                {
                                    // Keep arrays as-is, no quotes
                                    formattedValue = valueStr.Trim();
                                }
                                else
                                {
                                    // Wrap strings in quotes
                                    formattedValue = $"\"{valueStr}\"";
                                }
                            }
                            newLines.Add($"\"{key}\" = {formattedValue} {comment}".Trim());
                            continue;
                        }
                    }
                }

                newLines.Add(line);
            }

            await File.WriteAllLinesAsync(configPath, newLines);
            _loggingService.LogInfo(Strings.ModConfigSaved, modId);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ModConfigSaveError, modId);
            return false;
        }
    }

    public async Task RefreshModListAsync()
    {
        await LoadAvailableModsAsync();
    }

    private async Task LoadManifestAsync()
    {
        await _manifestLock.WaitAsync();
        try
        {
            var manifestPath = Path.Combine(_settingsService.AppDataPath, "mod_install_manifest.json");
            ModInstallManifest? loaded = null;
            if (File.Exists(manifestPath))
            {
                var json = await File.ReadAllTextAsync(manifestPath);
                loaded = JsonConvert.DeserializeObject<ModInstallManifest>(json);
            }
            // 反序列化成功后再替换字段,避免读异常期间字段被置空后被后续 SaveManifestAsync 覆盖磁盘为空清单
            _installManifest = loaded ?? new ModInstallManifest();
            // MigrateManifestIfNeededAsync 内部调 SaveManifestCoreAsync(已持锁,避免重入死锁)
            await MigrateManifestIfNeededAsync();
        }
        catch (Exception ex)
        {
            // 读失败时保留旧引用,仅首次启动字段为 null 时才置空,防止空清单覆盖磁盘
            _installManifest ??= new ModInstallManifest();
            _loggingService.LogError(ex, Strings.ManifestLoadError);
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    private async Task SaveManifestAsync()
    {
        await _manifestLock.WaitAsync();
        try
        {
            await SaveManifestCoreAsync();
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    /// 原子写入清单条目并保存，写入与保存在同一次锁内完成。
    /// 避免并发 LoadManifestAsync 替换 _installManifest 引用后，
    /// 后续 SaveManifestAsync 把已替换的新对象（不含本次条目）写回磁盘，
    /// 导致刚安装/更新的 Mod 条目在并发场景下丢失。
    /// </summary>
    private async Task WriteManifestEntryAsync(string modId, ModInstallInfo info)
    {
        await _manifestLock.WaitAsync();
        try
        {
            _installManifest.InstalledMods[modId] = info;
            await SaveManifestCoreAsync();
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    /// 原子移除清单条目并保存，同 WriteManifestEntryAsync 保证写-存原子性。
    /// </summary>
    private async Task RemoveManifestEntryAsync(string modId)
    {
        await _manifestLock.WaitAsync();
        try
        {
            _installManifest.InstalledMods.Remove(modId);
            await SaveManifestCoreAsync();
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    /// 实际保存逻辑(不持锁)。调用方必须已持有 _manifestLock。
    /// LoadManifestAsync 持锁时通过此方法保存迁移结果,避免 SemaphoreSlim 不可重入导致的死锁。
    /// 原子写:先写临时文件再 File.Move 替换,避免并发 Load 读到半写文件。
    /// </summary>
    private async Task SaveManifestCoreAsync()
    {
        try
        {
            var manifestPath = Path.Combine(_settingsService.AppDataPath, "mod_install_manifest.json");
            var tempPath = manifestPath + ".tmp";
            var json = JsonConvert.SerializeObject(_installManifest, Formatting.Indented);
            await File.WriteAllTextAsync(tempPath, json);
            if (File.Exists(manifestPath))
                File.Move(tempPath, manifestPath, overwrite: true);
            else
                File.Move(tempPath, manifestPath);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ManifestSaveError);
        }
    }

    private async Task LoadAvailableModsAsync(bool forceRefresh = false)
    {
        await _availableModsLock.WaitAsync();
        try
        {
            _availableMods = await GetModConfigsWithFallbackAsync(forceRefresh);
            NormalizeModConfigs(_availableMods);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.AvailableModsLoadError);
        }
        finally
        {
            _availableModsLock.Release();
        }
    }

    private async Task<List<ModConfig>> GetModConfigsWithFallbackAsync(bool forceRefresh = false)
    {
        var urls = _mainConfigService.GetModConfigUrlCandidates();
        var lastResult = new List<ModConfig>();

        for (var i = 0; i < urls.Count; i++)
        {
            var url = urls[i];
            var configs = await _networkService.GetModConfigAsync(url, forceRefresh);
            if (configs.Count > 0)
            {
                NormalizeModConfigs(configs);
                return configs;
            }

            lastResult = configs;
            var hasNext = i < urls.Count - 1;
            if (hasNext)
                _loggingService.LogWarning("Mod配置为空或不可访问，触发fallback，尝试下一个渠道。当前渠道: {0}", url);
            else
                _loggingService.LogWarning("Mod配置为空或不可访问，且已无可用fallback。最后渠道: {0}", url);
        }

        return lastResult;
    }

    private string GetLocalizedName(ModConfig modConfig)
    {
        var language = _settingsService.Settings.Language;
        return modConfig.Name.GetValueOrDefault(language) ?? 
               modConfig.Name.GetValueOrDefault("en-US") ?? 
               modConfig.Id;
    }

    private bool IsModEnabled(string binaryFileName, string modsPath)
    {
        var modFile = Path.Combine(modsPath, binaryFileName);
        
        // If the original file exists, mod is enabled
        return File.Exists(modFile);
    }

    private async Task<bool> IsModInstalledAsync(string binaryFileName, string modsPath)
    {
        var modFile = Path.Combine(modsPath, binaryFileName);

        // 检查 Mods 根目录下是否存在该二进制文件
        if (File.Exists(modFile))
            return true;

        // 检查 disabled 备份目录是否存在该二进制文件
        var gameRootPath = _settingsService.Settings.GameRootPath;
        var disabledPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "disabled");

        if (!Directory.Exists(disabledPath))
            return false;

        var disabledModDirs = Directory.GetDirectories(disabledPath);
        foreach (var disabledModDir in disabledModDirs)
        {
            // 优先读 backup_paths.json 精确匹配原始路径
            // 备份文件名编码用 Replace('\\','_').Replace('/','_')（见 ModBackupService.DisableModWithBackupAsync），
            // 文件名含下划线时 LastIndexOf('_') 解码会得到错误结果，必须用 manifest 还原
            var manifestPath = Path.Combine(disabledModDir, "backup_paths.json");
            bool manifestParsed = false;
            if (File.Exists(manifestPath))
            {
                try
                {
                    var manifestJson = await File.ReadAllTextAsync(manifestPath);
                    var backupManifest = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(manifestJson);
                    if (backupManifest != null)
                    {
                        manifestParsed = true;
                        // 仅检测 Mods 根目录二进制（与上方 modFile 检查一致），
                        // 子目录资源文件不参与匹配（与 ScanManualModsAsync 过滤逻辑一致）
                        foreach (var relativePath in backupManifest.Values)
                        {
                            if (!relativePath.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase) &&
                                !relativePath.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase))
                                continue;

                            var relativeToMods = relativePath.Substring(5); // 去掉 "Mods\" 或 "Mods/"
                            if (relativeToMods.Contains('\\') || relativeToMods.Contains('/'))
                                continue; // 跳过子目录资源文件

                            if (Path.GetFileName(relativePath).Equals(binaryFileName, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
                catch
                {
                    // manifest 解析失败，回退到旧 LastIndexOf 逻辑
                }
            }

            // manifest 已成功解析但未命中，跳过旧逻辑避免重复解码错误
            if (manifestParsed)
                continue;

            // 回退：无 manifest 或解析失败时用 LastIndexOf 解码（向后兼容，文件名含下划线时不准确）
            var backupFiles = Directory.GetFiles(disabledModDir, "*", SearchOption.TopDirectoryOnly)
                .Where(f => Path.GetFileName(f) != "backup_paths.json");

            foreach (var backupFile in backupFiles)
            {
                // 从备份文件名提取原始文件名 (Mods_SubFolder_File.dll -> File.dll)
                var backupFileName = Path.GetFileName(backupFile);
                var lastUnderscoreIndex = backupFileName.LastIndexOf('_');
                var originalFileName = lastUnderscoreIndex >= 0
                    ? backupFileName.Substring(lastUnderscoreIndex + 1)
                    : backupFileName;

                if (originalFileName.Equals(binaryFileName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 验证manifest中记录的MOD是否实际存在（文件或备份）
    /// </summary>
    private bool IsModActuallyInstalled(string binaryFileName, string modsPath, ModInstallInfo installInfo)
    {
        var gameRootPath = _settingsService.Settings.GameRootPath;

        // 检查manifest中记录的任意一个文件是否存在
        foreach (var relativePath in GetInstalledRelativePaths(installInfo))
        {
            var fullPath = Path.Combine(gameRootPath, relativePath);
            if (File.Exists(fullPath))
            {
                return true; // 至少有一个文件存在
            }
        }

        // 检查是否在disabled备份中
        var disabledPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "disabled", installInfo.ModId);
        if (Directory.Exists(disabledPath) &&
            Directory.GetFiles(disabledPath, "*", SearchOption.TopDirectoryOnly)
                .Any(f => Path.GetFileName(f) != "backup_paths.json"))
            return true;

        // uninstalled备份不代表已安装，不在此检查
        return false;
    }

    /// <summary>
    /// 仅依赖清单判断MOD是否实际存在（用于 Replace 等清单托管安装）
    /// </summary>
    private bool IsModActuallyInstalledFromManifest(ModInstallInfo installInfo)
    {
        var gameRootPath = _settingsService.Settings.GameRootPath;

        // 检查清单中记录的任意一个文件是否存在
        foreach (var relativePath in GetInstalledRelativePaths(installInfo))
        {
            var fullPath = Path.Combine(gameRootPath, relativePath);
            if (File.Exists(fullPath))
            {
                return true;
            }
        }

        // 检查是否在 disabled 备份中
        var disabledPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "disabled", installInfo.ModId);
        if (Directory.Exists(disabledPath) &&
            Directory.GetFiles(disabledPath, "*", SearchOption.TopDirectoryOnly)
                .Any(f => Path.GetFileName(f) != "backup_paths.json"))
            return true;

        return false;
    }

    /// <summary>
    /// 仅依赖清单判断MOD是否启用（用于 Replace 等清单托管安装）
    /// 启用状态：清单文件中至少有一个存在且不在 disabled 备份中
    /// </summary>
    private bool IsModEnabledFromManifest(ModInstallInfo installInfo)
    {
        var gameRootPath = _settingsService.Settings.GameRootPath;

        // 如果在 disabled 备份中，则禁用
        var disabledPath = Path.Combine(gameRootPath, "GHPCMM", "modbackup", "disabled", installInfo.ModId);
        if (Directory.Exists(disabledPath) &&
            Directory.GetFiles(disabledPath, "*", SearchOption.TopDirectoryOnly)
                .Any(f => Path.GetFileName(f) != "backup_paths.json"))
            return false;

        // 检查清单文件中是否有存在的文件
        foreach (var relativePath in GetInstalledRelativePaths(installInfo))
        {
            var fullPath = Path.Combine(gameRootPath, relativePath);
            if (File.Exists(fullPath))
            {
                return true;
            }
        }

        return false;
    }

    private string GetRepoOwner(string repoUrl)
    {
        var uri = new Uri(repoUrl);
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        // For URLs like https://api.github.com/repos/owner/repo/releases/latest
        // segments = ["repos", "owner", "repo", "releases", "latest"]
        // We want segments[1] for the owner
        return segments.Length >= 2 ? segments[1] : "";
    }

    private string GetRepoName(string repoUrl)
    {
        var uri = new Uri(repoUrl);
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        // For URLs like https://api.github.com/repos/owner/repo/releases/latest
        // segments = ["repos", "owner", "repo", "releases", "latest"]
        // We want segments[2] for the repo name
        return segments.Length >= 3 ? segments[2] : "";
    }

    /// <summary>
    /// 检测 ReleaseUrl 是否为 GitHub API URL
    /// GitHub API URL 格式: https://api.github.com/repos/owner/repo/...
    /// </summary>
    private bool IsGitHubApiUrl(string url)
    {
        return url.Contains("api.github.com/repos");
    }

    /// <summary>
    /// 从 URL 提取文件名
    /// </summary>
    private string GetFileNameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            return Path.GetFileName(uri.AbsolutePath);
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 从 URL 文件名中解析版本号
    ///
    /// 支持的格式示例:
    ///   - mod_v1.2.3.zip → v1.2.3
    ///   - mod-1.2.3.zip → 1.2.3
    ///   - v2.0/file.zip → v2.0
    ///   - MyMod_2.5.1_beta.zip → 2.5.1
    ///
    /// 以后可扩展:
    ///   - 自定义版本解析规则（通过 ModConfig 配置 VersionPattern 字段）
    ///   - 支持更多版本格式（日期版本如 20240101、自定义命名）
    ///   - 从外部版本检查 API/文件获取（通过 ModConfig 配置 VersionCheckUrl 字段）
    ///   - 从 HTTP 响应头获取版本信息
    /// </summary>
    private string ParseVersionFromUrl(string url)
    {
        var fileName = GetFileNameFromUrl(url);
        if (string.IsNullOrEmpty(fileName))
            return Strings.Unknown;

        // 正则匹配常见版本格式
        // 匹配: v1.2.3, v1.2, 1.2.3, 1.2（支持可选的 v/V 前缀）
        var versionPattern = @"[vV]?(\d+\.\d+(\.\d+)?)";
        var match = System.Text.RegularExpressions.Regex.Match(fileName, versionPattern);

        if (match.Success)
        {
            // 保留原始格式（包括 v 前缀）
            return match.Value;
        }

        return Strings.Unknown;
    }

    private async Task<string> SaveTempDownloadFileAsync(byte[] downloadData, string originalFileName)
    {
        var tempFilePath = Path.Combine(_settingsService.TempPath, $"download_{Guid.NewGuid()}_{originalFileName}");
        await File.WriteAllBytesAsync(tempFilePath, downloadData);
        return tempFilePath;
    }

    public string GetLocalizedConfigLabel(string modId, string configKey)
    {
        return _modI18nService.GetLocalizedLabel(modId, configKey, configKey);
    }

    public string GetLocalizedConfigComment(string modId, string commentKey)
    {
        return _modI18nService.GetLocalizedComment(modId, commentKey, commentKey);
    }

    /// <summary>
    /// 依赖与冲突检查(本地内存操作,不影响快速重装性能)。
    /// 缺失依赖时弹警告返回 false;有冲突时弹确认,用户取消返回 false。全通过返回 true。
    /// 快速重装与标准安装路径共用,确保 preferBackup 命中时不漏检。
    /// </summary>
    private async Task<bool> CheckDependenciesAndConflictsAsync(ModConfig modConfig, bool skipDependencyCheck, bool skipConflictCheck)
    {
        // 依赖检查：skipDependencyCheck=true时跳过（ViewModel已在调用前处理依赖对话框）
        if (!skipDependencyCheck)
        {
            var (hasMissingRequirements, missingMods) = await CheckModDependenciesAsync(modConfig);
            if (hasMissingRequirements)
            {
                var missingModNames = missingMods.Select(GetModDisplayName).ToList();
                var currentModName = GetModDisplayName(modConfig.Id);
                var message = string.Format(Strings.ModDependencyMessage, currentModName, string.Join(", ", missingModNames));

                await MessageDialogHelper.ShowWarningAsync(message, Strings.ModDependencyMissing);
                return false;
            }
        }

        // 冲突检查：skipConflictCheck=true时跳过（ViewModel已在调用前处理冲突对话框）
        if (!skipConflictCheck)
        {
            var (hasConflicts, conflictingMods) = await CheckModConflictsAsync(modConfig);
            if (hasConflicts)
            {
                var conflictingModNames = conflictingMods.Select(GetModDisplayName).ToList();
                var currentModName = GetModDisplayName(modConfig.Id);
                var message = string.Format(Strings.ModConflictMessage, currentModName, string.Join(", ", conflictingModNames));

                if (!await MessageDialogHelper.ConfirmAsync(message, Strings.ModConflictDetected))
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Check for mod conflicts before installation (双向检测)
    /// </summary>
    public async Task<(bool HasConflicts, List<string> ConflictingMods)> CheckModConflictsAsync(ModConfig modConfig)
    {
        var conflictingMods = new List<string>();

        _loggingService.LogInfo(Strings.CheckingModConflicts, modConfig.Id);

        // 检查当前MOD的Conflicts列表
        if (modConfig.Conflicts?.Any() == true)
        {
            foreach (var conflictId in modConfig.Conflicts)
            {
                if (_installManifest.InstalledMods.ContainsKey(conflictId))
                {
                    conflictingMods.Add(conflictId);
                    _loggingService.LogWarning(Strings.ConflictFound, conflictId);
                }
            }
        }

        // 双向检测:检查已安装的MOD是否将当前MOD列为冲突
        foreach (var installedMod in _installManifest.InstalledMods.Keys)
        {
            var installedModConfig = _availableMods.FirstOrDefault(m => m.Id == installedMod);
            if (installedModConfig?.Conflicts?.Contains(modConfig.Id) == true)
            {
                if (!conflictingMods.Contains(installedMod))
                {
                    conflictingMods.Add(installedMod);
                    _loggingService.LogWarning(Strings.ConflictFound, installedMod);
                }
            }
        }

        _loggingService.LogInfo(Strings.ModConflictCheckComplete, modConfig.Id);
        return (conflictingMods.Any(), conflictingMods);
    }

    /// <summary>
    /// 检查已启用MOD之间的冲突(用于启动游戏时)
    /// </summary>
    public async Task<(bool HasConflicts, List<(string ModId, string ConflictsWith)> Conflicts)> CheckEnabledModsConflictsAsync()
    {
        var conflicts = new List<(string ModId, string ConflictsWith)>();

        try
        {
            var gameRootPath = _settingsService.Settings.GameRootPath;
            if (string.IsNullOrEmpty(gameRootPath))
            {
                return (false, conflicts);
            }

            var modsPath = Path.Combine(gameRootPath, "Mods");

            // 获取所有已安装且已启用的MOD
            var enabledMods = new List<string>();
            foreach (var kvp in _installManifest.InstalledMods)
            {
                var installInfo = kvp.Value;
                var modConfig = _availableMods.FirstOrDefault(m => m.Id == kvp.Key);
                if (modConfig != null && IsModEnabledFromManifest(installInfo))
                {
                    enabledMods.Add(kvp.Key);
                }
            }

            // 检查每个已启用MOD的冲突
            foreach (var modId in enabledMods)
            {
                var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
                if (modConfig?.Conflicts?.Any() == true)
                {
                    foreach (var conflictId in modConfig.Conflicts)
                    {
                        // 如果冲突的MOD也已启用,记录冲突
                        if (enabledMods.Contains(conflictId))
                        {
                            // 避免重复记录(A冲突B,B冲突A只记录一次)
                            if (!conflicts.Any(c => c.ModId == conflictId && c.ConflictsWith == modId))
                            {
                                conflicts.Add((modId, conflictId));
                            }
                        }
                    }
                }
            }

            return (conflicts.Any(), conflicts);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "CheckEnabledModsConflictsAsync failed");
            return (false, conflicts);
        }
    }

    /// <summary>
    /// Check for missing mod dependencies before installation
    /// </summary>
    public async Task<(bool HasMissingRequirements, List<string> MissingMods)> CheckModDependenciesAsync(ModConfig modConfig)
    {
        var missingMods = new List<string>();

        _loggingService.LogInfo(Strings.CheckingModDependencies, modConfig.Id);

        if (modConfig.Requirements?.Any() == true)
        {
            foreach (var requiredId in modConfig.Requirements)
            {
                if (!_installManifest.InstalledMods.ContainsKey(requiredId))
                {
                    missingMods.Add(requiredId);
                    _loggingService.LogWarning(Strings.MissingRequirement, requiredId);
                }
            }
        }

        _loggingService.LogInfo(Strings.ModDependencyCheckComplete, modConfig.Id);
        return (missingMods.Any(), missingMods);
    }

    /// <summary>
    /// 检查已启用MOD的依赖是否已安装且已启用(用于启动游戏时)
    /// </summary>
    public async Task<(bool HasMissingDependencies, List<(string ModId, string RequiredMod)> MissingDependencies)> CheckEnabledModsDependenciesAsync()
    {
        var missingDependencies = new List<(string ModId, string RequiredMod)>();

        try
        {
            var gameRootPath = _settingsService.Settings.GameRootPath;
            if (string.IsNullOrEmpty(gameRootPath))
            {
                return (false, missingDependencies);
            }

            var modsPath = Path.Combine(gameRootPath, "Mods");

            // 获取所有已安装且已启用的MOD
            var enabledMods = new List<string>();
            foreach (var kvp in _installManifest.InstalledMods)
            {
                var installInfo = kvp.Value;
                var modConfig = _availableMods.FirstOrDefault(m => m.Id == kvp.Key);
                if (modConfig != null && IsModEnabledFromManifest(installInfo))
                {
                    enabledMods.Add(kvp.Key);
                }
            }

            // 检查每个已启用MOD的依赖
            foreach (var modId in enabledMods)
            {
                var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
                if (modConfig?.Requirements?.Any() == true)
                {
                    foreach (var requiredId in modConfig.Requirements)
                    {
                        // 检查依赖的MOD是否已安装且已启用
                        if (!enabledMods.Contains(requiredId))
                        {
                            missingDependencies.Add((modId, requiredId));
                            _loggingService.LogWarning(Strings.MissingRequirement, requiredId);
                        }
                    }
                }
            }

            return (missingDependencies.Any(), missingDependencies);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "CheckEnabledModsDependenciesAsync failed");
            return (false, missingDependencies);
        }
    }

    /// <summary>
    /// Get display name for a mod by ID
    /// </summary>
    private string GetModDisplayName(string modId)
    {
        // 直接使用已缓存的 _availableMods，避免同步阻塞
        var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);

        if (modConfig?.Name != null)
        {
            var currentLanguage = _settingsService.Settings.Language;
            return modConfig.Name.TryGetValue(currentLanguage, out var name) ? name :
                   modConfig.Name.TryGetValue("en-US", out var enName) ? enName : modId;
        }

        return modId;
    }

    private bool IsNumericValue(string value)
    {
        return int.TryParse(value, out _) ||
               long.TryParse(value, out _) ||
               float.TryParse(value, out _) ||
               double.TryParse(value, out _);
    }

    /// <summary>
    /// 获取指定MOD的所有GitHub Releases（用于版本选择下拉）
    /// 非 GitHub 源返回解析的版本作为虚拟 Release
    /// </summary>
    public async Task<List<GitHubRelease>> GetModReleasesAsync(string modId, bool forceRefresh = false)
    {
        try
        {
            // 从已缓存的mod列表中找到对应配置
            var modConfigs = await GetModConfigsWithFallbackAsync();
            var modConfig = modConfigs.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || string.IsNullOrEmpty(modConfig.ReleaseUrl))
                return new List<GitHubRelease>();

            if (IsGitHubApiUrl(modConfig.ReleaseUrl))
            {
                // GitHub 模式：获取所有 releases
                var owner = GetRepoOwner(modConfig.ReleaseUrl);
                var repo = GetRepoName(modConfig.ReleaseUrl);
                if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
                    return new List<GitHubRelease>();

                return await _networkService.GetGitHubReleasesAsync(owner, repo, forceRefresh);
            }
            else
            {
                // 直接下载模式：返回解析的版本作为虚拟 Release
                var parsedVersion = ParseVersionFromUrl(modConfig.ReleaseUrl);
                if (parsedVersion == Strings.Unknown)
                    return new List<GitHubRelease>();

                return new List<GitHubRelease>
                {
                    new GitHubRelease
                    {
                        TagName = parsedVersion,
                        Name = parsedVersion,
                        PublishedAt = DateTime.Now
                    }
                };
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "GetModReleasesAsync failed for mod: {0}", modId);
            return new List<GitHubRelease>();
        }
    }

    /// <summary>
    /// 检查单个MOD的依赖状态（供详情页和列表图标使用）
    /// </summary>
    public async Task<(bool AllSatisfied, List<string> MissingModIds)> CheckSingleModDependenciesAsync(string modId)
    {
        try
        {
            var modConfigs = await GetModConfigsWithFallbackAsync();
            var modConfig = modConfigs.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || modConfig.Requirements?.Any() != true)
                return (true, new List<string>());

            var (hasMissing, missingMods) = await CheckModDependenciesAsync(modConfig);
            return (!hasMissing, missingMods);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "CheckSingleModDependenciesAsync failed for mod: {0}", modId);
            return (true, new List<string>());
        }
    }

    public async Task<bool> ConfigSectionExistsAsync(string modId)
    {
        try
        {
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || modConfig.ConfigSectionNames.Count == 0)
                return false;

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var configPath = Path.Combine(gameRootPath, "UserData", "MelonPreferences.cfg");

            if (!File.Exists(configPath))
                return false;

            var lines = await File.ReadAllLinesAsync(configPath);
            // 支持多个配置段落，只要存在任意一个即返回 true
            var targetSections = modConfig.ConfigSectionNames.Select(s => $"[{s}]").ToHashSet(StringComparer.OrdinalIgnoreCase);

            return lines.Any(line => targetSections.Contains(line.Trim()));
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, "ConfigSectionExistsAsync failed for mod: {0}", modId);
            return false;
        }
    }

    public async Task<bool> ResetModConfigurationAsync(string modId)
    {
        try
        {
            var modConfig = _availableMods.FirstOrDefault(m => m.Id == modId);
            if (modConfig == null || modConfig.ConfigSectionNames.Count == 0)
                return false;

            var gameRootPath = _settingsService.Settings.GameRootPath;
            var configPath = Path.Combine(gameRootPath, "UserData", "MelonPreferences.cfg");

            if (!File.Exists(configPath))
                return false;

            var lines = await File.ReadAllLinesAsync(configPath);
            var newLines = new List<string>();
            // 支持多个配置段落
            var targetSections = modConfig.ConfigSectionNames.Select(s => $"[{s}]").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var inTargetSection = false;

            foreach (var line in lines)
            {
                var trimmed = line.Trim();

                // 检测到目标配置段开始
                if (targetSections.Contains(trimmed))
                {
                    inTargetSection = true;
                    continue; // 跳过配置段标题行
                }

                // 检测到新的配置段开始
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    inTargetSection = false;
                }

                // 不在目标配置段内，保留该行
                if (!inTargetSection)
                {
                    newLines.Add(line);
                }
            }

            await File.WriteAllLinesAsync(configPath, newLines);
            _loggingService.LogInfo(Strings.ConfigurationReset, string.Join(", ", modConfig.ConfigSectionNames));
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.ConfigurationResetFailed);
            return false;
        }
    }

    // IModManagerService wrapper，供 ViewModel 调用
    public Task CleanupStaleVersionBackupsAsync(string modId, string latestVersion)
        => _modBackupService.CleanupStaleVersionBackupsAsync(modId, latestVersion);
}
