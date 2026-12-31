using GHPC_Mod_Manager.Models;
using System.IO;
using System.IO.Compression;
using GHPC_Mod_Manager.Resources;
using GHPC_Mod_Manager.Helpers;

namespace GHPC_Mod_Manager.Services.Mod;

public interface IMelonLoaderService
{
    Task<bool> IsMelonLoaderInstalledAsync(string gameRootPath);
    /// <summary>检查 BepInEx 目录或其他框架占用的 winhttp.dll</summary>
    Task<bool> HasBepInExConflictAsync(string gameRootPath);
    Task<bool> AreMelonLoaderDirectoriesCreatedAsync(string gameRootPath);
    Task<List<GitHubRelease>> GetMelonLoaderReleasesAsync();
    Task<bool> InstallMelonLoaderAsync(string gameRootPath, string version, IProgress<DownloadProgress>? progress = null, bool useDownloadQueue = true, string? replaceVersion = null);
    /// <summary>从 MelonLoader/Latest.log 解析当前安装版本号</summary>
    Task<string?> GetInstalledVersionAsync(string gameRootPath);
    /// <summary>禁用 MelonLoader（重命名入口 DLL）</summary>
    Task<bool> DisableMelonLoaderAsync(string gameRootPath);
    /// <summary>启用 MelonLoader（还原入口 DLL）</summary>
    Task<bool> EnableMelonLoaderAsync(string gameRootPath);
    /// <summary>检查 MelonLoader 是否被禁用</summary>
    bool IsMelonLoaderDisabled(string gameRootPath);
    /// <summary>通过下载当前版本ZIP建立索引，删除旧版本文件</summary>
    Task<bool> UninstallCurrentVersionAsync(string gameRootPath, string currentVersion, IProgress<DownloadProgress>? progress = null);
    /// <summary>完整卸载：按清单/原版ZIP索引删除文件，清理空目录，删除清单</summary>
    Task<bool> UninstallMelonLoaderAsync(string gameRootPath, IProgress<DownloadProgress>? progress = null);
    /// <summary>从 sharedassets0.assets 读取游戏版本号，匹配格式如 20260618 或 20260618.1</summary>
    Task<string?> GetCurrentGameVersionAsync(string gameRootPath);
}

public class MelonLoaderService : IMelonLoaderService
{
    private readonly INetworkService _networkService;
    private readonly ILoggingService _loggingService;
    private readonly ISettingsService _settingsService;

    public MelonLoaderService(INetworkService networkService, ILoggingService loggingService, ISettingsService settingsService)
    {
        _networkService = networkService;
        _loggingService = loggingService;
        _settingsService = settingsService;
    }

    public async Task<bool> IsMelonLoaderInstalledAsync(string gameRootPath)
    {
        return await Task.Run(() =>
        {
            try
            {
                if (string.IsNullOrEmpty(gameRootPath) || !Directory.Exists(gameRootPath))
                    return false;

                var melonLoaderDir = Path.Combine(gameRootPath, "MelonLoader");
                var hasProxyDll = FindActiveProxyDll(gameRootPath) != null
                    || FindDisabledProxyDll(gameRootPath) != null;

                var hasMelonLoaderDir = Directory.Exists(melonLoaderDir);
                // 禁用状态下入口 DLL 被重命名为 {dll}GHPCMM，仍应识别为已安装
                return hasMelonLoaderDir && hasProxyDll;
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.MelonLoaderCheckError);
                return false;
            }
        });
    }

    public async Task<bool> AreMelonLoaderDirectoriesCreatedAsync(string gameRootPath)
    {
        return await Task.Run(() =>
        {
            try
            {
                var userDataDir = Path.Combine(gameRootPath, "UserData");
                var modsDir = Path.Combine(gameRootPath, "Mods");

                return Directory.Exists(userDataDir) && Directory.Exists(modsDir);
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.MelonLoaderDirCheckError);
                return false;
            }
        });
    }

    public async Task<List<GitHubRelease>> GetMelonLoaderReleasesAsync()
    {
        try
        {
            return await _networkService.GetGitHubReleasesAsync("LavaGang", "MelonLoader");
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderReleasesFetchError);
            return new List<GitHubRelease>();
        }
    }

    public async Task<bool> InstallMelonLoaderAsync(string gameRootPath, string version, IProgress<DownloadProgress>? progress = null, bool useDownloadQueue = true, string? replaceVersion = null)
    {
        try
        {
            _loggingService.LogInfo(Strings.InstallingMelonLoader, version);
            _loggingService.LogInfo(Strings.GameRootDirectoryPath, gameRootPath);

            var releases = await GetMelonLoaderReleasesAsync();
            var targetRelease = releases.FirstOrDefault(r => r.TagName == version);
            
            if (targetRelease == null)
            {
                _loggingService.LogError(Strings.MelonLoaderVersionNotFound, version);
                return false;
            }

            var asset = targetRelease.Assets.FirstOrDefault(a => a.Name.Contains("MelonLoader.x64.zip"));
            if (asset == null)
            {
                _loggingService.LogError(Strings.MelonLoaderAssetNotFound, version);
                return false;
            }

            var tempFile = Path.Combine(_settingsService.TempPath, $"MelonLoader_{version}.zip");
            _loggingService.LogInfo(Strings.TempFilePath, tempFile);
            
            // 确保临时目录存在
            Directory.CreateDirectory(_settingsService.TempPath);
            
            var downloadData = useDownloadQueue
                ? await _networkService.DownloadFileAsync(asset.DownloadUrl, progress, expectedSize: asset.Size, expectedDigest: asset.Digest, assetName: asset.Name, releaseTag: targetRelease.TagName, preRelease: targetRelease.PreRelease)
                : await _networkService.DownloadFileDirectAsync(asset.DownloadUrl, progress, expectedSize: asset.Size, expectedDigest: asset.Digest, assetName: asset.Name);
            _loggingService.LogInfo(Strings.FileDownloadCompleted, downloadData.Length);
            
            // 验证下载的数据不为空
            if (downloadData == null || downloadData.Length == 0)
            {
                _loggingService.LogError(Strings.DownloadedFileDataEmpty);
                return false;
            }
            
            // 检查是否是有效的 ZIP 文件头
            if (downloadData.Length < 4 || downloadData[0] != 0x50 || downloadData[1] != 0x4B)
            {
                _loggingService.LogError(Strings.InvalidZipFileHeader, BitConverter.ToString(downloadData.Take(8).ToArray()));
                return false;
            }
            
            await File.WriteAllBytesAsync(tempFile, downloadData);
            
            if (!File.Exists(tempFile))
            {
                _loggingService.LogError(Strings.TempFileNotExists, tempFile);
                return false;
            }
            
            // 验证写入的文件大小
            var fileInfo = new System.IO.FileInfo(tempFile);
            if (fileInfo.Length != downloadData.Length)
            {
                _loggingService.LogError(Strings.FileSizeMismatch, downloadData.Length, fileInfo.Length);
                return false;
            }
            
            _loggingService.LogInfo(Strings.FileVerificationSuccess, fileInfo.Length);

            string? packageProxy;
            try
            {
                using (var archive = ZipFile.OpenRead(tempFile))
                {
                    _loggingService.LogInfo(Strings.ZipFileOpenSuccess, archive.Entries.Count);

                    if (archive.Entries.Count == 0)
                    {
                        _loggingService.LogError(Strings.ZipFileEmpty);
                        return false;
                    }

                    // 先检查目标入口，再卸载旧版本，避免冲突时破坏现有安装
                    packageProxy = ProxyDllCandidates.FirstOrDefault(name => archive.Entries.Any(entry =>
                        string.Equals(entry.FullName, name, StringComparison.OrdinalIgnoreCase)));
                    if (packageProxy == null)
                    {
                        _loggingService.LogError(Strings.MelonLoaderInstallVerificationFailed);
                        return false;
                    }
                    if (packageProxy == "winhttp.dll" && await HasBepInExConflictAsync(gameRootPath))
                    {
                        _loggingService.LogError(Strings.BepInExDetectedMessage);
                        return false;
                    }
                    if (replaceVersion != null && !await UninstallCurrentVersionAsync(gameRootPath, replaceVersion, progress))
                        return false;

                    // 收集文件列表，安装后保存为 manifest
                    var installedFiles = new List<string>();

                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            _loggingService.LogInfo(Strings.SkippingDirectory, entry.FullName);
                            continue;
                        }

                        var destinationPath = Path.Combine(gameRootPath, entry.FullName);
                        // 校验目标路径未越界,防止 zip-slip 路径遍历
                        destinationPath = PathSecurityHelper.EnsurePathInsideDirectory(destinationPath, gameRootPath);
                        _loggingService.LogInfo(Strings.ExtractingFile, entry.FullName, destinationPath);

                        var destinationDir = Path.GetDirectoryName(destinationPath);
                        if (!string.IsNullOrEmpty(destinationDir))
                        {
                            Directory.CreateDirectory(destinationDir);
                        }

                        try
                        {
                            entry.ExtractToFile(destinationPath, true);
                            _loggingService.LogInfo(Strings.FileExtractionSuccess, Path.GetFileName(destinationPath));
                            installedFiles.Add(entry.FullName);
                        }
                        catch (Exception fileEx)
                        {
                            _loggingService.LogError(fileEx, Strings.FileExtractionFailed, entry.FullName);
                            throw;
                        }
                    }

                    // 安装完成后保存文件索引
                    await SaveManifestAsync(version, installedFiles);
                }
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.ZipProcessingError, ex.Message);
                return false;
            }

            finally
            {
                // 清理临时文件
                try
                {
                    File.Delete(tempFile);
                    _loggingService.LogInfo(Strings.TempFileDeleted);
                }
                catch (Exception cleanupEx)
                {
                    _loggingService.LogWarning(Strings.CleanupTempFileFailed, cleanupEx.Message);
                }
            }

            // 验证安装结果
            var melonLoaderDir = Path.Combine(gameRootPath, "MelonLoader");
            var proxyFound = IsLoaderProxy(Path.Combine(gameRootPath, packageProxy));
            _loggingService.LogInfo(Strings.VerifyingInstallationResult);
            _loggingService.LogInfo(Strings.MelonLoaderDirectoryExists, Directory.Exists(melonLoaderDir));
            _loggingService.LogInfo(Strings.MelonLoaderProxyExists, packageProxy, proxyFound);

            // 验证安装是否成功
            var installSuccess = Directory.Exists(melonLoaderDir) && proxyFound;
            
            if (installSuccess)
            {
                _loggingService.LogInfo(Strings.MelonLoaderInstalled, version);
                return true;
            }
            else
            {
                _loggingService.LogError(Strings.MelonLoaderInstallVerificationFailed);
                return false;
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderInstallError, version);
            return false;
        }
    }

    public async Task<string?> GetInstalledVersionAsync(string gameRootPath)
    {
        return await Task.Run(() =>
        {
            try
            {
                // 优先从 MelonLoader.dll 的 FileVersion 读取，net6 和 net35 都有，取第一个存在的
                var dllCandidates = new[]
                {
                    Path.Combine(gameRootPath, "MelonLoader", "net6", "MelonLoader.dll"),
                    Path.Combine(gameRootPath, "MelonLoader", "net35", "MelonLoader.dll"),
                };

                foreach (var dllPath in dllCandidates)
                {
                    if (!File.Exists(dllPath)) continue;

                    var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(dllPath);
                    if (string.IsNullOrEmpty(fvi.FileVersion)) continue;

                    // FileVersion 格式: "0.7.1.0" → 去掉末尾 ".0" → "v0.7.1"
                    var ver = fvi.FileVersion.Trim();
                    if (ver.EndsWith(".0")) ver = ver[..^2];
                    var result = "v" + ver;
                    _loggingService.LogInfo(Strings.MelonLoaderVersionDetected, Path.GetFileName(Path.GetDirectoryName(dllPath)), result);
                    return result;
                }

                // 兜底：从 Latest.log 解析
                var logPath = Path.Combine(gameRootPath, "MelonLoader", "Latest.log");
                if (!File.Exists(logPath))
                {
                    _loggingService.LogInfo(Strings.MelonLoaderVersionNotDetectable);
                    return null;
                }

                foreach (var line in File.ReadLines(logPath))
                {
                    var idx = line.IndexOf("MelonLoader v", StringComparison.Ordinal);
                    if (idx >= 0)
                    {
                        var start = idx + "MelonLoader v".Length;
                        var end = line.IndexOf(' ', start);
                        var result = "v" + (end > start ? line[start..end] : line[start..]);
                        _loggingService.LogInfo(Strings.MelonLoaderVersionFromLog, result);
                        return result;
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.MelonLoaderCheckError);
                return null;
            }
        });
    }

    // 不删除这些目录下的文件，避免误删用户数据
    private static readonly HashSet<string> _protectedPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mods/", "Mods\\",
        "UserData/", "UserData\\",
        "Plugins/", "Plugins\\",
        "Translation/", "Translation\\",
    };

    public async Task<bool> UninstallCurrentVersionAsync(string gameRootPath, string currentVersion, IProgress<DownloadProgress>? progress = null)
    {
        try
        {
            _loggingService.LogInfo(Strings.MelonLoaderUninstallingCurrentVersion, currentVersion);

            List<string> filesToDelete;

            // 优先读本地 manifest
            var manifest = await LoadManifestAsync();
            if (manifest != null)
            {
                _loggingService.LogInfo(Strings.MelonLoaderManifestLoaded, manifest.Files.Count);
                filesToDelete = manifest.Files
                    .Where(f =>
                    {
                        var p = f.Replace('\\', '/');
                        return !_protectedPrefixes.Any(prefix => p.StartsWith(prefix.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
                    })
                    .Select(f => Path.Combine(gameRootPath, f))
                    .ToList();
            }
            else
            {
                // 没有本地 manifest，下载当前版本 ZIP 建立临时索引
                _loggingService.LogInfo(Strings.MelonLoaderManifestNotFound);

                var releases = await GetMelonLoaderReleasesAsync();
                var targetRelease = releases.FirstOrDefault(r => r.TagName == currentVersion);
                if (targetRelease == null)
                {
                    _loggingService.LogWarning(Strings.MelonLoaderCurrentVersionAssetNotFound, currentVersion);
                    return false;
                }

                var asset = targetRelease.Assets.FirstOrDefault(a => a.Name.Contains("MelonLoader.x64.zip"));
                if (asset == null)
                {
                    _loggingService.LogWarning(Strings.MelonLoaderCurrentVersionAssetNotFound, currentVersion);
                    return false;
                }

                _loggingService.LogInfo(Strings.MelonLoaderDownloadingIndexZip);
                Directory.CreateDirectory(_settingsService.TempPath);
                var indexZipPath = Path.Combine(_settingsService.TempPath, $"MelonLoader_{currentVersion}_index.zip");

                var zipData = await _networkService.DownloadFileAsync(asset.DownloadUrl, progress, expectedSize: asset.Size, expectedDigest: asset.Digest, assetName: asset.Name, releaseTag: targetRelease.TagName, preRelease: targetRelease.PreRelease);
                if (zipData == null || zipData.Length < 4 || zipData[0] != 0x50 || zipData[1] != 0x4B)
                {
                    _loggingService.LogError(Strings.MelonLoaderUninstallFailed);
                    return false;
                }
                await File.WriteAllBytesAsync(indexZipPath, zipData);

                filesToDelete = new List<string>();
                using (var archive = ZipFile.OpenRead(indexZipPath))
                {
                    _loggingService.LogInfo(Strings.MelonLoaderIndexFileCount, archive.Entries.Count);
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        var entryPath = entry.FullName.Replace('\\', '/');
                        if (_protectedPrefixes.Any(p => entryPath.StartsWith(p.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                            continue;
                        filesToDelete.Add(Path.Combine(gameRootPath, entry.FullName));
                    }
                }

                try { File.Delete(indexZipPath); } catch { }
            }

            // 仅处理清单中的入口，兼容已禁用时的文件名。其他框架可能已替换同名文件。
            foreach (var dll in ProxyDllCandidates)
            {
                var path = Path.Combine(gameRootPath, dll);
                if (!filesToDelete.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                if (!IsLoaderProxy(path)) filesToDelete.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (IsLoaderProxy(path + DisabledDllSuffix)) filesToDelete.Add(path + DisabledDllSuffix);
            }

            // 按索引删除文件
            int deleted = 0;
            foreach (var filePath in filesToDelete)
            {
                try
                {
                    if (File.Exists(filePath))
                    {
                        _loggingService.LogInfo(Strings.MelonLoaderDeletingFile, Path.GetRelativePath(gameRootPath, filePath));
                        File.Delete(filePath);
                        deleted++;
                    }
                }
                catch (Exception ex)
                {
                    _loggingService.LogWarning(Strings.FileExtractionFailed, filePath, ex.Message);
                }
            }

            _loggingService.LogInfo(Strings.MelonLoaderUninstallComplete, deleted);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderUninstallFailed);
            return false;
        }
    }

    private string ManifestPath => Path.Combine(_settingsService.AppDataPath, "melonloader_manifest.json");

    private async Task SaveManifestAsync(string version, List<string> files)
    {
        try
        {
            var manifest = new MelonLoaderManifest { Version = version, Files = files };
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(manifest, Newtonsoft.Json.Formatting.Indented);
            await File.WriteAllTextAsync(ManifestPath, json);
            _loggingService.LogInfo(Strings.MelonLoaderManifestSaved, files.Count);
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderManifestSaveError);
        }
    }

    private async Task<MelonLoaderManifest?> LoadManifestAsync()
    {
        try
        {
            if (!File.Exists(ManifestPath)) return null;
            var json = await File.ReadAllTextAsync(ManifestPath);
            return Newtonsoft.Json.JsonConvert.DeserializeObject<MelonLoaderManifest>(json);
        }
        catch
        {
            return null;
        }
    }

    // v0.7.3 及更早用 version.dll，v0.7.4 起改为 winhttp.dll；dobby.dll 是旧版兼容项
    private static readonly string[] ProxyDllCandidates = ["winhttp.dll", "version.dll", "dobby.dll"];
    private const string DisabledDllSuffix = "GHPCMM";

    // winhttp.dll 也可能属于 BepInEx，不能仅凭文件名或残留目录判断
    private static bool IsLoaderProxy(string path)
    {
        if (!File.Exists(path)) return false;
        var name = Path.GetFileName(path);
        if (!name.Equals("winhttp.dll", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("winhttp.dll" + DisabledDllSuffix, StringComparison.OrdinalIgnoreCase))
            return true;

        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        return string.Equals(info.ProductName, "MelonLoader.Bootstrap", StringComparison.OrdinalIgnoreCase);
    }

    public Task<bool> HasBepInExConflictAsync(string gameRootPath) => Task.Run(() =>
    {
        try
        {
            var path = Path.Combine(gameRootPath, "winhttp.dll");
            return Directory.Exists(Path.Combine(gameRootPath, "BepInEx")) || (File.Exists(path) && !IsLoaderProxy(path));
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderCheckError);
            return true;
        }
    });

    /// <summary>返回游戏根目录下实际存在的入口 DLL 文件名，找不到返回 null</summary>
    private static string? FindActiveProxyDll(string gameRootPath) =>
        ProxyDllCandidates.FirstOrDefault(dll => IsLoaderProxy(Path.Combine(gameRootPath, dll)));

    /// <summary>返回游戏根目录下实际存在的"已禁用"入口 DLL 文件名，找不到返回 null</summary>
    private static string? FindDisabledProxyDll(string gameRootPath) =>
        ProxyDllCandidates
            .Select(dll => dll + DisabledDllSuffix)
            .FirstOrDefault(dll => IsLoaderProxy(Path.Combine(gameRootPath, dll)));

    public async Task<bool> UninstallMelonLoaderAsync(string gameRootPath, IProgress<DownloadProgress>? progress = null)
    {
        try
        {
            // 优先读本地清单以获取版本，无清单则检测已安装版本
            var manifest = await LoadManifestAsync();
            var currentVersion = await GetInstalledVersionAsync(gameRootPath);

            if (manifest == null && string.IsNullOrEmpty(currentVersion))
            {
                // 无清单且无法识别版本，不知道要删哪些文件
                _loggingService.LogError(Strings.MelonLoaderUninstallVersionUndetected);
                return false;
            }

            // 用已识别版本（优先）或清单记录版本作为下载索引依据
            var version = currentVersion ?? manifest!.Version;
            var ok = await UninstallCurrentVersionAsync(gameRootPath, version, progress);
            if (!ok) return false;

            // 自底向上清理因文件删除而产生的空目录
            CleanupEmptyDirectories(gameRootPath);

            // 卸载完成后删除本地清单
            try
            {
                if (File.Exists(ManifestPath))
                    File.Delete(ManifestPath);
            }
            catch (Exception ex)
            {
                _loggingService.LogWarning(Strings.MelonLoaderManifestSaveError, ex.Message);
            }

            _loggingService.LogInfo(Strings.MelonLoaderUninstallSuccess);
            return true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderUninstallFailed);
            return false;
        }
    }

    private void CleanupEmptyDirectories(string gameRootPath)
    {
        try
        {
            // 受保护目录不删除（即使为空）
            var protectedTopDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Mods", "UserData", "Plugins", "Translation", "GHPCMM", "AutoTranslator", "GHPC_Data"
            };

            // 自底向上遍历（路径越长越靠前），仅删除空目录
            var dirs = Directory.GetDirectories(gameRootPath, "*", SearchOption.AllDirectories)
                .OrderByDescending(d => d.Length);

            foreach (var dir in dirs)
            {
                var rel = Path.GetRelativePath(gameRootPath, dir);
                var topSegment = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (protectedTopDirs.Contains(topSegment))
                    continue;

                try
                {
                    if (Directory.GetFiles(dir).Length == 0 && Directory.GetDirectories(dir).Length == 0)
                    {
                        Directory.Delete(dir);
                        _loggingService.LogInfo(Strings.MelonLoaderDeletingFile, rel);
                    }
                }
                catch { /* 有文件锁或无权限时跳过 */ }
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogWarning(Strings.MelonLoaderManifestSaveError, ex.Message);
        }
    }



    public bool IsMelonLoaderDisabled(string gameRootPath)
    {
        try
        {
            return Directory.Exists(Path.Combine(gameRootPath, "MelonLoader")) && FindDisabledProxyDll(gameRootPath) != null;
        }
        catch (Exception ex)
        {
            _loggingService.LogError(ex, Strings.MelonLoaderCheckError);
            return false;
        }
    }

    public async Task<string?> GetCurrentGameVersionAsync(string gameRootPath)
    {
        return await Task.Run(() =>
        {
            try
            {
                // 方法1: 从 sharedassets0.assets 读取（无需 MelonLoader）
                // 版本格式: BuildData之后的 20260618 或 20260618.1
                var assetsPath = Path.Combine(gameRootPath, "GHPC_Data", "sharedassets0.assets");
                if (File.Exists(assetsPath))
                {
                    var data = File.ReadAllBytes(assetsPath);
                    var text = System.Text.Encoding.UTF8.GetString(data);
                    var buildDataIdx = text.IndexOf("BuildData", StringComparison.Ordinal);

                    if (buildDataIdx >= 0)
                    {
                        // 在BuildData之后200字符内搜索版本号
                        var searchText = text.Substring(buildDataIdx, Math.Min(500, text.Length - buildDataIdx));
                        var pattern = new System.Text.RegularExpressions.Regex(@"20\d{6}(?:\.\d+)?");
                        var match = pattern.Match(searchText);

                        if (match.Success)
                        {
                            var version = match.Value;
                            _loggingService.LogInfo(Strings.GameVersionFromAssets, version);
                            return version;
                        }
                    }
                }

                // 方法2: Fallback - 从 MelonLoader/Latest.log 读取
                var logPath = Path.Combine(gameRootPath, "MelonLoader", "Latest.log");
                if (!File.Exists(logPath))
                {
                    _loggingService.LogInfo(Strings.GameVersionNotFound);
                    return null;
                }

                foreach (var line in File.ReadLines(logPath))
                {
                    // 匹配 "Game Version: 20260618" 或 "Game Version: 20260618.1"
                    var idx = line.IndexOf("Game Version: ", StringComparison.Ordinal);
                    if (idx < 0) continue;

                    var versionStr = line[(idx + "Game Version: ".Length)..].Trim();
                    // 直接匹配日期版本格式 20XXXXXX 或 20XXXXXX.X
                    var logPattern = new System.Text.RegularExpressions.Regex(@"20\d{6}(?:\.\d+)?");
                    var logMatch = logPattern.Match(versionStr);
                    var version = logMatch.Success ? logMatch.Value : null;
                    if (version != null)
                    {
                        _loggingService.LogInfo(Strings.GameVersionFromLog, version);
                    }
                    return version;
                }

                _loggingService.LogInfo(Strings.GameVersionNotFound);
                return null;
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.GameVersionReadError);
                return null;
            }
        });
    }

    public async Task<bool> DisableMelonLoaderAsync(string gameRootPath)
    {
        return await Task.Run(() =>
        {
            try
            {
                // 找到实际存在的入口DLL（v0.7.4 是 winhttp.dll，旧版是 version.dll）
                var activeDll = FindActiveProxyDll(gameRootPath);
                if (activeDll == null) return false;
                var src = Path.Combine(gameRootPath, activeDll);
                var dst = Path.Combine(gameRootPath, activeDll + DisabledDllSuffix);
                File.Move(src, dst);
                return true;
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.MelonLoaderCheckError);
                return false;
            }
        });
    }

    public async Task<bool> EnableMelonLoaderAsync(string gameRootPath)
    {
        return await Task.Run(() =>
        {
            try
            {
                // 找到实际存在的已禁用入口DLL并还原
                var disabledDll = FindDisabledProxyDll(gameRootPath);
                if (disabledDll == null) return false;
                var src = Path.Combine(gameRootPath, disabledDll);
                // 去掉 GHPCMM 后缀还原为原始文件名
                var originalDll = disabledDll[..^DisabledDllSuffix.Length];
                var dst = Path.Combine(gameRootPath, originalDll);
                File.Move(src, dst);
                return true;
            }
            catch (Exception ex)
            {
                _loggingService.LogError(ex, Strings.MelonLoaderCheckError);
                return false;
            }
        });
    }
}
