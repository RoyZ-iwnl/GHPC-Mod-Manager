using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using GHPC_Mod_Manager.Resources;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GHPC_Mod_Manager.Models;

// 主题枚举
public enum AppTheme
{
    Light,      // 浅色主题
    Dark,       // 深色主题
    Endfield    // 终末地主题
}

// GitHub代理服务器枚举
public enum GitHubProxyServer
{
    GhDmrGg,          // gh.dmr.gg (Cloudflare 1)
    Gh1DmrGg,         // gh1.dmr.gg (腾讯云 1)
    EdgeOneGhProxyCom, // edgeone.gh-proxy.com (腾讯云 2)
    GhProxyCom,       // gh-proxy.com (Cloudflare 2)
    HkGhProxyCom,     // hk.gh-proxy.com (Hong Kong)
    CdnGhProxyCom     // cdn.gh-proxy.com (Fastly)
}

/// <summary>
/// 代理服务器显示项，用于UI下拉框绑定
/// </summary>
public class ProxyServerItem
{
    public GitHubProxyServer EnumValue { get; set; }
    public string ServerId { get; set; } = string.Empty;  // 远程下发的服务器Id
    public string Domain { get; set; } = string.Empty;    // 代理域名
    public string DisplayName { get; set; } = string.Empty;

    public ProxyServerItem(GitHubProxyServer enumValue, string displayName)
    {
        EnumValue = enumValue;
        ServerId = enumValue.ToString();
        DisplayName = displayName;
        // 从DisplayName提取域名部分
        var parts = displayName.Split(' ');
        if (parts.Length > 0)
            Domain = parts[0];
    }

    public ProxyServerItem(string serverId, string domain, string displayName)
    {
        // 优先尝试解析枚举
        if (Enum.TryParse<GitHubProxyServer>(serverId, out var enumVal))
        {
            EnumValue = enumVal;
        }
        else
        {
            // 无法解析枚举时使用默认值
            EnumValue = GitHubProxyServer.GhDmrGg;
        }
        ServerId = serverId;
        Domain = domain;
        DisplayName = displayName;
    }

    // 本地兜底列表，远程未下发时使用
    public static List<ProxyServerItem> BuildFallback() => new()
    {
        new(GitHubProxyServer.GhDmrGg,           "gh.dmr.gg (Cloudflare 1)"),
        new(GitHubProxyServer.Gh1DmrGg,          "gh1.dmr.gg (腾讯云 1)"),
        new(GitHubProxyServer.EdgeOneGhProxyCom, "edgeone.gh-proxy.com (腾讯云 2)"),
        new(GitHubProxyServer.GhProxyCom,        "gh-proxy.com (Cloudflare 2)"),
        new(GitHubProxyServer.HkGhProxyCom,      "hk.gh-proxy.com (Hong Kong)"),
        new(GitHubProxyServer.CdnGhProxyCom,     "cdn.gh-proxy.com (Fastly)"),
    };

    // 从远程下发列表构建，未知 Id 跳过，空时回退到本地兜底
    public static List<ProxyServerItem> BuildFromRemote(
        List<MainConfigProxyServer> remote, string lang)
    {
        var result = new List<ProxyServerItem>();
        foreach (var ps in remote)
        {
            var name = ps.DisplayName.TryGetValue(lang, out var n) ? n : ps.Domain;
            // 使用新的构造函数，支持任意远程服务器
            result.Add(new ProxyServerItem(ps.Id, ps.Domain, $"{ps.Domain} ({name})"));
        }
        return result.Count > 0 ? result : BuildFallback();
    }
}

/// <summary>
/// 代理服务器测速状态
/// </summary>
public enum SpeedTestStatus
{
    Pending,       // 待测试
    Testing,       // 测试中
    Success,       // 成功
    Failed,        // 失败
    Timeout        // 超时
}

/// <summary>
/// 代理服务器测速结果
/// </summary>
public class ProxyServerSpeedTestResult : ObservableObject
{
    public GitHubProxyServer Server { get; set; }
    public string ServerId { get; set; } = string.Empty;  // 远程下发的服务器Id
    public string Domain { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;

    private int _latencyMs;
    public int LatencyMs
    {
        get => _latencyMs;
        set
        {
            if (SetProperty(ref _latencyMs, value))
            {
                OnPropertyChanged(nameof(LatencyDisplay));
                OnPropertyChanged(nameof(LatencyColor));
            }
        }
    }

    private double _speedMbps;
    public double SpeedMbps
    {
        get => _speedMbps;
        set
        {
            if (SetProperty(ref _speedMbps, value))
            {
                OnPropertyChanged(nameof(SpeedDisplay));
                OnPropertyChanged(nameof(SpeedColor));
            }
        }
    }

    private SpeedTestStatus _status = SpeedTestStatus.Pending;
    public SpeedTestStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusDisplay));
                OnPropertyChanged(nameof(StatusColor));
                OnPropertyChanged(nameof(TestButtonContent));
                OnPropertyChanged(nameof(IsTestable));
                OnPropertyChanged(nameof(LatencyDisplay));
                OnPropertyChanged(nameof(LatencyColor));
                OnPropertyChanged(nameof(SpeedDisplay));
                OnPropertyChanged(nameof(SpeedColor));
            }
        }
    }

    private bool _isRateLimited;
    public bool IsRateLimited
    {
        get => _isRateLimited;
        set
        {
            if (SetProperty(ref _isRateLimited, value))
            {
                OnPropertyChanged(nameof(StatusDisplay));
                OnPropertyChanged(nameof(StatusColor));
            }
        }
    }

    public DateTime TestTime { get; set; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    // 计算属性
    public string LatencyDisplay => Status == SpeedTestStatus.Success ? $"{LatencyMs} ms" : "—";

    public string SpeedDisplay
    {
        get
        {
            if (Status != SpeedTestStatus.Success) return "—";
            if (SpeedMbps >= 1)
                return $"{SpeedMbps:F1} MB/s";
            return $"{SpeedMbps * 1024:F0} KB/s";
        }
    }

    public string StatusDisplay
    {
        get
        {
            if (IsRateLimited) return Strings.SpeedTestStatusRateLimited;
            return Status switch
            {
                SpeedTestStatus.Pending => Strings.SpeedTestStatusPending,
                SpeedTestStatus.Testing => Strings.SpeedTestStatusTesting,
                SpeedTestStatus.Success => Strings.SpeedTestStatusSuccess,
                SpeedTestStatus.Failed => Strings.SpeedTestStatusFailed,
                SpeedTestStatus.Timeout => Strings.SpeedTestStatusTimeout,
                _ => Strings.SpeedTestStatusUnknown
            };
        }
    }

    public System.Windows.Media.Brush StatusColor => Status switch
    {
        SpeedTestStatus.Success => IsRateLimited
            ? System.Windows.Application.Current.TryFindResource("WarningBrush") as System.Windows.Media.Brush
            : System.Windows.Application.Current.TryFindResource("SuccessBrush") as System.Windows.Media.Brush,
        SpeedTestStatus.Failed or SpeedTestStatus.Timeout => System.Windows.Application.Current.TryFindResource("ErrorBrush") as System.Windows.Media.Brush,
        SpeedTestStatus.Testing => System.Windows.Application.Current.TryFindResource("AccentBrush") as System.Windows.Media.Brush,
        _ => System.Windows.Application.Current.TryFindResource("OnSurfaceVariantBrush") as System.Windows.Media.Brush
    };

    public string TestButtonContent => Status switch
    {
        SpeedTestStatus.Pending => Strings.SpeedTestButtonTest,
        SpeedTestStatus.Testing => Strings.SpeedTestButtonTesting,
        SpeedTestStatus.Success => Strings.SpeedTestButtonRetest,
        SpeedTestStatus.Failed => Strings.SpeedTestButtonRetry,
        SpeedTestStatus.Timeout => Strings.SpeedTestButtonRetry,
        _ => Strings.SpeedTestButtonTest
    };

    public bool IsTestable => Status != SpeedTestStatus.Testing;

    // 颜色根据值动态变化（供Binding使用）
    public System.Windows.Media.Brush LatencyColor => Status != SpeedTestStatus.Success
        ? System.Windows.Application.Current.TryFindResource("OnSurfaceVariantBrush") as System.Windows.Media.Brush
        : LatencyMs switch
        {
            < 200 => System.Windows.Application.Current.TryFindResource("SuccessBrush") as System.Windows.Media.Brush,
            < 400 => System.Windows.Application.Current.TryFindResource("WarningBrush") as System.Windows.Media.Brush,
            _ => System.Windows.Application.Current.TryFindResource("ErrorBrush") as System.Windows.Media.Brush
        };

    public System.Windows.Media.Brush SpeedColor => Status != SpeedTestStatus.Success
        ? System.Windows.Application.Current.TryFindResource("OnSurfaceVariantBrush") as System.Windows.Media.Brush
        : SpeedMbps switch
        {
            >= 5 => System.Windows.Application.Current.TryFindResource("SuccessBrush") as System.Windows.Media.Brush,
            >= 1 => System.Windows.Application.Current.TryFindResource("WarningBrush") as System.Windows.Media.Brush,
            _ => System.Windows.Application.Current.TryFindResource("ErrorBrush") as System.Windows.Media.Brush
        };
}

// 更新通道枚举
public enum UpdateChannel
{
    Stable,  // 稳定版：只包含正式版本（不含任何字母）
    Beta     // 测试版：包含所有版本（正式版+预发布版）
}

public class AppSettings
{
    private static string GetSystemLanguage()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        return culture.StartsWith("zh") ? "zh-CN" : "en-US";
    }

    public string Language { get; set; } = GetSystemLanguage();
    public string GameRootPath { get; set; } = string.Empty;
    public bool IsFirstRun { get; set; } = true;
    public bool? OnlineConsent { get; set; }
    public bool EdgeOptIn { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.Light;
    public bool UseCustomProxy { get; set; } = false;
    public string ProxyProtocol { get; set; } = "HTTP";
    public string ProxyAddress { get; set; } = string.Empty;
    public bool UseGitHubProxy { get; set; } = false;
    public GitHubProxyServer GitHubProxyServer { get; set; } = GitHubProxyServer.GhDmrGg;
    /// <summary>
    /// 远程下发的代理服务器Id（字符串形式，用于支持远程配置的所有服务器）
    /// </summary>
    public string GitHubProxyServerId { get; set; } = string.Empty;
    public bool UseDnsOverHttps { get; set; } = false;
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;
    public string GitHubApiToken { get; set; } = string.Empty;
    /// <summary>
    /// 记录已完成旧版本清理的版本号，空字符串表示需要执行清理
    /// 每次更新前由程序重置为空，下次启动时触发清理
    /// </summary>
    public string CleanupDoneForVersion { get; set; } = string.Empty;
    /// <summary>
    /// 上次显示的公告内容的MD5值
    /// </summary>
    public string LastAnnouncementMd5 { get; set; } = string.Empty;
    /// <summary>
    /// 更新前不再显示公告
    /// </summary>
    public bool DoNotShowAnnouncementBeforeUpdate { get; set; } = false;
    /// <summary>
    /// 已安装MOD列表的自定义顺序
    /// </summary>
    public List<string> InstalledModOrder { get; set; } = new();
    /// <summary>
    /// MOD浏览页筛选：仅显示未安装
    /// </summary>
    public bool ShowUninstalledOnly { get; set; } = false;
    /// <summary>
    /// 启动游戏时跳过冲突检查
    /// </summary>
    public bool SkipConflictCheck { get; set; } = false;
    /// <summary>
    /// 启动游戏时跳过完整性检查
    /// </summary>
    public bool SkipIntegrityCheck { get; set; } = false;
    /// <summary>
    /// 启动游戏时跳过游戏版本兼容性检查
    /// </summary>
    public bool SkipGameVersionCheck { get; set; } = false;
    /// <summary>
    /// 启动游戏时跳过Mod更新检查
    /// </summary>
    public bool SkipModUpdateCheck { get; set; } = false;
    /// <summary>
    /// 启动游戏时跳过Mod管理器版本检查
    /// </summary>
    public bool SkipManagerVersionCheck { get; set; } = false;
    /// <summary>
    /// 启动游戏时进行在线检查（全局开关）
    /// </summary>
    public bool OnlineCheckOnLaunch { get; set; } = true;
    /// <summary>Mod 版本选择是否包含 GitHub 预发布版</summary>
    public bool IncludeModPrereleases { get; set; } = false;
    /// <summary>
    /// 是否已解锁终末地主题（彩蛋）
    /// null 或 false = 未解锁，true = 已解锁
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public bool? IsEndfieldThemeUnlocked { get; set; }
    /// <summary>
    /// 启动时打开官网（默认 true）
    /// </summary>
    public bool OpenWebsiteOnStartup { get; set; } = true;
    public int MaxConcurrentDownloads { get; set; } = 1;
    /// <summary>
    /// 上次记录的游戏版本，用于检测版本更新并自动禁用Mod
    /// </summary>
    public string LastKnownGameVersion { get; set; } = string.Empty;
}

public sealed class DownloadRequest
{
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    /// <summary>队列 UI 显示名称（如 "Mod名称 v1.0.0"），为空时回退到 FileName</summary>
    public string? DisplayName { get; set; }
    /// <summary>队列 UI 副标题（如 "正在更新 Mod..."），为空时回退到 SourceText</summary>
    public string? SourceText { get; set; }
    public long? ExpectedSize { get; set; }
    public string? ExpectedDigest { get; set; }
    public string? AssetName { get; set; }
    /// <summary>已选版本的原始标签及发布渠道；旧记录仍可用完整下载地址精确匹配。</summary>
    public string? ReleaseTag { get; set; }
    public bool? PreRelease { get; set; }
}

public enum DownloadTaskStatus
{
    Pending,
    Downloading,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public enum ChunkSegmentStatus
{
    Pending,
    Downloading,
    Completed
}

public sealed class ChunkSegmentInfo
{
    public long StartByte { get; set; }
    public long EndByte { get; set; }
    public long BytesDownloaded { get; set; }
    public ChunkSegmentStatus SegmentStatus { get; set; }
    public long TotalSize => EndByte - StartByte + 1;
    public double Progress => TotalSize > 0 ? (double)BytesDownloaded / TotalSize : 0;
}

public sealed class DownloadTaskItem : ObservableObject
{
    private static string Text(string key) =>
        Strings.ResourceManager.GetString(key, Strings.Culture) ?? key;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;

    private string? _displayName;
    /// <summary>队列显示标题，为空时回退到 FileName</summary>
    public string? DisplayName
    {
        get => _displayName;
        set
        {
            if (SetProperty(ref _displayName, value))
                OnPropertyChanged(nameof(DisplayTitle));
        }
    }

    /// <summary>实际显示的标题：DisplayName 不为空时使用 DisplayName，否则使用 FileName</summary>
    public string DisplayTitle => string.IsNullOrWhiteSpace(DisplayName) ? FileName : DisplayName;

    private string? _sourceTextOverride;
    /// <summary>队列显示副标题，为空时回退到默认 Source 映射</summary>
    public string? SourceTextOverride
    {
        get => _sourceTextOverride;
        set => SetProperty(ref _sourceTextOverride, value);
    }

    public string SourceText => !string.IsNullOrWhiteSpace(SourceTextOverride) ? SourceTextOverride : Source switch
    {
        "MOD" => Text("DownloadSourceMod"),
        "MelonLoader" => Text("DownloadSourceMelonLoader"),
        "Translation" => Text("DownloadSourceTranslation"),
        "Application update" => Text("DownloadSourceUpdate"),
        "Background maintenance" => Text("DownloadSourceMaintenance"),
        "Resource" => Text("DownloadSourceResource"),
        "MOD / resource" => Text("DownloadSourceResource"),
        _ => Source
    };
    public long? ExpectedSize { get; set; }
    public string? ExpectedDigest { get; set; }
    public string? AssetName { get; set; }
    public DateTime EnqueuedAt { get; set; } = DateTime.UtcNow;

    private DownloadTaskStatus _status;
    public DownloadTaskStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(SpeedText));
                OnPropertyChanged(nameof(CanPause));
                OnPropertyChanged(nameof(CanResume));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(CanMove));
                OnPropertyChanged(nameof(CanRemove));
            }
        }
    }

    private double _progress;
    public double Progress
    {
        get => _progress;
        set
        {
            if (SetProperty(ref _progress, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    private long _bytesReceived;
    public long BytesReceived
    {
        get => _bytesReceived;
        set
        {
            if (SetProperty(ref _bytesReceived, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    private long _totalBytes;
    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (SetProperty(ref _totalBytes, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    private double _speedBytesPerSecond;
    public double SpeedBytesPerSecond
    {
        get => _speedBytesPerSecond;
        set
        {
            if (SetProperty(ref _speedBytesPerSecond, value))
                OnPropertyChanged(nameof(SpeedText));
        }
    }

    private string _errorMessage = string.Empty;
    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    private int _priority;
    public int Priority
    {
        get => _priority;
        set => SetProperty(ref _priority, value);
    }

    public string StatusText => Status switch
    {
        DownloadTaskStatus.Pending => Text("DownloadPending"),
        DownloadTaskStatus.Downloading => Text("DownloadRunning"),
        DownloadTaskStatus.Paused => Text("DownloadPaused"),
        DownloadTaskStatus.Completed => Text("DownloadCompletedStatus"),
        DownloadTaskStatus.Failed => Text("DownloadFailed"),
        DownloadTaskStatus.Cancelled => Text("DownloadCancelled"),
        _ => string.Empty
    };

    public string ProgressText => TotalBytes > 0
        ? $"{FormatBytes(BytesReceived)} / {FormatBytes(TotalBytes)}"
        : BytesReceived > 0 ? FormatBytes(BytesReceived) : string.Empty;

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024d * 1024 * 1024):0.0} GB";
        if (bytes >= 1024 * 1024)
            return $"{bytes / (1024d * 1024):0.0} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024d:0} KB";
        return $"{bytes} B";
    }

    public string SpeedText
    {
        get
        {
            // 仅下载中时显示速度，其他状态不显示
            if (Status != DownloadTaskStatus.Downloading) return string.Empty;
            if (SpeedBytesPerSecond <= 0) return string.Empty;
            if (SpeedBytesPerSecond >= 1024 * 1024)
                return $"{SpeedBytesPerSecond / (1024 * 1024):0.0} MB/s";
            if (SpeedBytesPerSecond >= 1024)
                return $"{SpeedBytesPerSecond / 1024:0} KB/s";
            return $"{SpeedBytesPerSecond:0} B/s";
        }
    }

    public bool CanPause => Status == DownloadTaskStatus.Pending || Status == DownloadTaskStatus.Downloading;
    public bool CanResume => Status == DownloadTaskStatus.Paused;
    public bool CanRetry => Status == DownloadTaskStatus.Failed || Status == DownloadTaskStatus.Cancelled;
    public bool CanMove => Status != DownloadTaskStatus.Completed && Status != DownloadTaskStatus.Cancelled;
    public bool CanRemove => Status == DownloadTaskStatus.Completed || Status == DownloadTaskStatus.Cancelled || Status == DownloadTaskStatus.Failed;

    private IReadOnlyList<ChunkSegmentInfo>? _chunkSegments;
    public IReadOnlyList<ChunkSegmentInfo>? ChunkSegments
    {
        get => _chunkSegments;
        set
        {
            if (SetProperty(ref _chunkSegments, value))
                OnPropertyChanged(nameof(HasChunkSegments));
        }
    }

    // 多线程下载时有多个分块，显示IDM风格进度条
    public bool HasChunkSegments => _chunkSegments?.Count > 1;
}

/// <summary>
/// 主配置文件模型，从远程下发
/// </summary>
public class MainConfig
{
    public string? ModConfigUrl { get; set; }
    [JsonProperty("ModConfigUrlfallback")]
    public string? ModConfigUrlFallback { get; set; }
    [JsonProperty("ModConfigUrlfallback2")]
    public string? ModConfigUrlFallback2 { get; set; }
    public string? TranslationConfigUrl { get; set; }
    public string? ModI18nUrl { get; set; }
    [JsonProperty("ModI18nUrlfallback")]
    public string? ModI18nUrlFallback { get; set; }
    [JsonProperty("ModI18nUrlfallback2")]
    public string? ModI18nUrlFallback2 { get; set; }

    // 获取最新版本的来源及顺序（可选）："feed"(releases.atom)、"latest"(releases/latest跳转)
    // 例如 ["latest"] 或 [] 可远程关闭订阅源；API 始终作为最后的回退；未下发时两者都用
    public List<string>? LatestVersionSources { get; set; }

    // 赞助者ID列表地址（纯文本，每行一个ID），三级回退同 ModConfig
    public string? FundingIdsUrl { get; set; }
    [JsonProperty("FundingIdsUrlfallback")]
    public string? FundingIdsUrlFallback { get; set; }
    [JsonProperty("FundingIdsUrlfallback2")]
    public string? FundingIdsUrlFallback2 { get; set; }

    public List<MainConfigProxyServer>? ProxyServers { get; set; }

    // 社区Discord邀请链接（可选），未下发时使用内置地址
    public string? DiscordUrl { get; set; }
}

/// <summary>
/// 主配置下发的代理服务器条目
/// </summary>
public class MainConfigProxyServer
{
    public string Id { get; set; } = string.Empty;   // 对应 GitHubProxyServer 枚举名
    public string Domain { get; set; } = string.Empty;
    public Dictionary<string, string> DisplayName { get; set; } = new(); // zh-CN / en-US
}

public class ModConfig
{
    public string Id { get; set; } = string.Empty;
    public string? Author { get; set; }
    public Dictionary<string, string> Name { get; set; } = new();
    public string ReleaseUrl { get; set; } = string.Empty;
    public string TargetFileNameKeyword { get; set; } = ".zip";
    public string MainBinaryFileName { get; set; } = string.Empty;

    // 配置段名称：支持单个字符串或字符串数组
    // JSON 格式: "ConfigSectionName": "Section1" 或 "ConfigSectionName": ["Section1", "Section2"]
    [JsonProperty("ConfigSectionName")]
    [JsonConverter(typeof(ConfigSectionNameConverter))]
    public List<string> ConfigSectionNames { get; set; } = new();

    // 向后兼容：返回第一个段落名称
    [JsonIgnore]
    public string ConfigSectionName => ConfigSectionNames.Count > 0 ? ConfigSectionNames[0] : string.Empty;
    public InstallMethod InstallMethod { get; set; } = InstallMethod.DirectRelease;
    /// <summary>
    /// Replace 模式的目标目录（相对于 GameRoot）。
    /// </summary>
    public string? ReplaceTargetPath { get; set; }
    /// <summary>
    /// Replace 模式单文件下载时的目标文件名（可选）。
    /// </summary>
    public string? ReplaceFileName { get; set; }
    public List<string> Conflicts { get; set; } = new();
    public List<string> Requirements { get; set; } = new();

    // 作者推荐搭配的Mod（可选，不是依赖）："Recommends": ["ModId 或 GitHub链接", {"Id": "...", "Note": {"en-US": "...", "zh-CN": "..."}}]
    [JsonProperty("Recommends")]
    [JsonConverter(typeof(ModRecommendationListConverter))]
    public List<ModRecommendation> Recommends { get; set; } = new();

    // 可选扩展字段（向后兼容，缺失时为null/空集合）
    [JsonProperty("Description")]
    public Dictionary<string, string>? Description { get; set; }

    [JsonProperty("Tags")]
    public Dictionary<string, Dictionary<string, string>> Tags { get; set; } = new();

    [JsonProperty("SupportedGameVersions")]
    public List<string> SupportedGameVersions { get; set; } = new();

    // 已下架：为true时列表不显示，但已安装的仍提供信息提示和启动检查
    [JsonProperty("Delisted")]
    public bool Delisted { get; set; } = false;

    // 所需最低管理器版本：可选字段，指定时会在安装前检查版本是否满足要求
    [JsonProperty("RequiredManagerVersion")]
    public string? RequiredManagerVersion { get; set; }

    // 未知字段存储（用于检测新版本添加的字段）
    [JsonExtensionData]
    public Dictionary<string, object>? UnknownFields { get; set; }

    // 是否含有未知字段
    [JsonIgnore]
    public bool HasUnknownFields => UnknownFields != null && UnknownFields.Count > 0;
}

public enum InstallMethod
{
    DirectRelease,
    Replace
}

public class ModInstallManifest
{
    public const int CurrentSchemaVersion = 2;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Dictionary<string, ModInstallInfo> InstalledMods { get; set; } = new();
}

public class InstalledFileInfo
{
    public string RelativePath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long FileSize { get; set; }
}

public sealed class InstalledFileInfoJsonConverter : JsonConverter<InstalledFileInfo>
{
    public override InstalledFileInfo? ReadJson(JsonReader reader, Type objectType, InstalledFileInfo? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.String)
        {
            return new InstalledFileInfo
            {
                RelativePath = (reader.Value?.ToString() ?? string.Empty).Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)
            };
        }

        if (reader.TokenType == JsonToken.StartObject)
        {
            var obj = JObject.Load(reader);
            return obj.ToObject<InstalledFileInfo>(serializer);
        }

        if (reader.TokenType == JsonToken.Null)
        {
            return null;
        }

        throw new JsonSerializationException($"Unexpected token {reader.TokenType} when reading InstalledFileInfo.");
    }

    public override void WriteJson(JsonWriter writer, InstalledFileInfo? value, JsonSerializer serializer)
    {
        serializer.Serialize(writer, value);
    }
}

public class ModInstallInfo
{
    public string ModId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    [JsonProperty(ItemConverterType = typeof(InstalledFileInfoJsonConverter))]
    public List<InstalledFileInfo> InstalledFiles { get; set; } = new();
    public List<string> BackupFiles { get; set; } = new();
    public DateTime InstallDate { get; set; } = DateTime.Now;

    // 由手动安装登记而来：更新后保留旧文件备份，不自动删除
    public bool IsAdoptedManualInstall { get; set; }

    [JsonIgnore]
    public bool HasStructuredInstalledFiles => InstalledFiles.Any(f => !string.IsNullOrWhiteSpace(f.Sha256) || f.FileSize > 0);
}

public enum ModIntegrityIssueType
{
    Missing,
    Modified
}

public class ModIntegrityIssue
{
    public string ModId { get; set; } = string.Empty;
    public string ModDisplayName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public ModIntegrityIssueType IssueType { get; set; }
    public string ExpectedSha256 { get; set; } = string.Empty;
    public string ActualSha256 { get; set; } = string.Empty;
}

public class TranslationInstallManifest
{
    public List<string> XUnityAutoTranslatorFiles { get; set; } = new();
    public List<string> TranslationRepoFiles { get; set; } = new();
    public DateTime InstallDate { get; set; } = DateTime.Now;
    public string XUnityVersion { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
}

public class GitHubRelease
{
    [JsonProperty("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;

    [JsonProperty("body")]
    public string Body { get; set; } = string.Empty;

    [JsonProperty("assets")]
    public List<GitHubAsset> Assets { get; set; } = new();

    [JsonProperty("prerelease")]
    public bool PreRelease { get; set; }

    [JsonProperty("published_at")]
    public DateTime PublishedAt { get; set; }

    public override string ToString()
    {
        return TagName;
    }
}

public class GitHubAsset
{
    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;
    
    [JsonProperty("browser_download_url")]
    public string DownloadUrl { get; set; } = string.Empty;

    [JsonProperty("digest")]
    public string Digest { get; set; } = string.Empty;
    
    [JsonProperty("size")]
    public long Size { get; set; }
}

public class ModI18nConfig
{
    public string ModId { get; set; } = string.Empty;
    public Dictionary<string, Dictionary<string, string>> ConfigLabels { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> ConfigComments { get; set; } = new();

    // 多选配置：key = 逗号分隔的配置键列表，value = 可选项列表
    // 例如: "ammopool1,ammopool2" -> ["3BM32", "3BM26", ...]
    [JsonProperty("multiplechoice")]
    public Dictionary<string, List<string>>? MultipleChoice { get; set; }

    // 单选配置：key = 逗号分隔的配置键列表，value = 可选项列表
    // 例如: "ammo,ammo2" -> ["3BM32", "3BM26", ...]
    [JsonProperty("singlechoice")]
    public Dictionary<string, List<string>>? SingleChoice { get; set; }
}

public class ModI18nManager
{
    public Dictionary<string, ModI18nConfig> ModConfigs { get; set; } = new();
}

// MOD依赖状态枚举
public enum DependencyStatus
{
    Unknown,    // 未检查
    Satisfied,  // 所有依赖已安装且启用
    Missing     // 存在缺失或禁用的依赖
}

public class ModViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string InstalledListAuthorDisplay => !IsManuallyInstalled && !string.IsNullOrWhiteSpace(Config?.Author)
        ? Config.Author
        : Id;

    private string? _installedVersion;
    public string? InstalledVersion
    {
        get => _installedVersion;
        set
        {
            if (_installedVersion != value)
            {
                _installedVersion = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUpdate));
                OnPropertyChanged(nameof(CanReinstall));
            }
        }
    }

    private string? _latestVersion;
    public string? LatestVersion
    {
        get => _latestVersion;
        set
        {
            if (_latestVersion != value)
            {
                _latestVersion = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUpdate));
                OnPropertyChanged(nameof(CanReinstall));
                OnPropertyChanged(nameof(LatestVersionWithDate));
            }
        }
    }

    private bool _isInstalled;
    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled != value)
            {
                _isInstalled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUpdate));
                OnPropertyChanged(nameof(CanReinstall));
                OnPropertyChanged(nameof(CanUninstall));
                OnPropertyChanged(nameof(CanQuickReinstall));
                OnPropertyChanged(nameof(CanInstallFresh));
                OnPropertyChanged(nameof(CanDownloadInstall));
                OnPropertyChanged(nameof(HasConfiguration));
            }
        }
    }

    private bool _isEnabled;
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUpdate));
                OnPropertyChanged(nameof(CanUninstall));
            }
        }
    }

    private bool _isManuallyInstalled;
    public bool IsManuallyInstalled
    {
        get => _isManuallyInstalled;
        set
        {
            if (_isManuallyInstalled != value)
            {
                _isManuallyInstalled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUpdate));
                OnPropertyChanged(nameof(CanReinstall));
                OnPropertyChanged(nameof(HasConfiguration));
            }
        }
    }

    private bool _isTranslationPlugin;
    public bool IsTranslationPlugin
    {
        get => _isTranslationPlugin;
        set
        {
            if (_isTranslationPlugin != value)
            {
                _isTranslationPlugin = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUpdate));
                OnPropertyChanged(nameof(CanReinstall));
                OnPropertyChanged(nameof(CanUninstall));
                OnPropertyChanged(nameof(CanQuickReinstall));
                OnPropertyChanged(nameof(CanInstallFresh));
                OnPropertyChanged(nameof(CanDownloadInstall));
                OnPropertyChanged(nameof(HasConfiguration));
            }
        }
    }

    private bool _isSupportedManualMod;
    public bool IsSupportedManualMod
    {
        get => _isSupportedManualMod;
        set
        {
            if (_isSupportedManualMod != value)
            {
                _isSupportedManualMod = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanReinstall));
                OnPropertyChanged(nameof(HasConfiguration));
            }
        }
    }

    public bool IsUnsupportedManualMod { get; set; }

    // 已下架：来自Config.Delisted，用于UI显示判断
    public bool IsDelisted => Config?.Delisted == true;

    // 含有未知配置字段：来自Config.HasUnknownFields，用于UI警告
    public bool HasUnknownConfigFields => Config?.HasUnknownFields == true;

    private bool _hasBackup;
    public bool HasBackup
    {
        get => _hasBackup;
        set
        {
            if (_hasBackup != value)
            {
                _hasBackup = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanQuickReinstall));
                OnPropertyChanged(nameof(CanInstallFresh));
            }
        }
    }
    private ModConfig _config = new();
    public ModConfig Config
    {
        get => _config;
        set
        {
            _config = value;
            // Config变更时通知WPF重新读取所有本地化属性
            OnPropertyChanged(nameof(LocalizedTags));
            OnPropertyChanged(nameof(LocalizedDescription));
            OnPropertyChanged(nameof(LocalizedTagsText));
            OnPropertyChanged(nameof(Tags));
            OnPropertyChanged(nameof(SupportedGameVersions));
            OnPropertyChanged(nameof(SupportedVersionsText));
            OnPropertyChanged(nameof(IsDelisted));
            OnPropertyChanged(nameof(HasUnknownConfigFields));
        }
    }

    public ModViewModel()
    {
    }
    public DateTime? UpdateDate { get; set; }  // MOD更新日期

    // 新增：按需加载的历史版本列表（用于版本选择下拉）
    public List<GitHubRelease>? AvailableReleases { get; set; }

    // 新增：依赖状态（在InstalledModsView中内联显示图标）
    public DependencyStatus DependencyStatus { get; set; } = DependencyStatus.Unknown;

    // Tags原始字典
    public Dictionary<string, Dictionary<string, string>> Tags => _config?.Tags ?? new();

    // 缓存当前语言，由RefreshLocalization设置，避免依赖异步上下文中不可靠的CultureInfo
    private string _cachedLang = "en-US";

    // 本地化Tag显示名列表——使用缓存语言计算
    public List<string> LocalizedTags => ComputeLocalizedTags(_cachedLang);

    // 本地化简介——使用缓存语言计算
    public string? LocalizedDescription => ComputeLocalizedDescription(_cachedLang);

    // 支持的游戏版本列表
    public List<string> SupportedGameVersions => _config?.SupportedGameVersions ?? new();

    // 更新缓存语言并通知WPF重新读取本地化属性
    public void RefreshLocalization(string lang)
    {
        _cachedLang = lang;
        OnPropertyChanged(nameof(LocalizedTags));
        OnPropertyChanged(nameof(LocalizedDescription));
        OnPropertyChanged(nameof(LocalizedTagsText));
    }

    private string? ComputeLocalizedDescription(string lang)
    {
        if (_config?.Description == null || _config.Description.Count == 0)
            return null;

        // 精确匹配
        if (_config.Description.TryGetValue(lang, out var desc) && !string.IsNullOrWhiteSpace(desc))
            return desc;

        // 前缀匹配，处理 zh-Hans-CN / zh-CN 等变体（取语言代码前2段）
        var prefix = lang.Length >= 2 ? lang.Substring(0, 2) : lang;
        var prefixMatch = _config.Description
            .FirstOrDefault(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value));
        if (prefixMatch.Value != null)
            return prefixMatch.Value;

        if (_config.Description.TryGetValue("en-US", out var enDesc) && !string.IsNullOrWhiteSpace(enDesc))
            return enDesc;
        return _config.Description.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    }

    private List<string> ComputeLocalizedTags(string lang)
    {
        if (_config?.Tags == null || _config.Tags.Count == 0)
            return new();

        var prefix = lang.Length >= 2 ? lang.Substring(0, 2) : lang;
        return _config.Tags.Select(kv =>
        {
            var names = kv.Value;
            if (names == null || names.Count == 0) return kv.Key;

            // 精确匹配
            if (names.TryGetValue(lang, out var n) && !string.IsNullOrWhiteSpace(n)) return n;

            // 前缀匹配，处理语言变体
            var prefixMatch = names.FirstOrDefault(p => p.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Value));
            if (prefixMatch.Value != null) return prefixMatch.Value;

            if (names.TryGetValue("en-US", out var en) && !string.IsNullOrWhiteSpace(en)) return en;
            return names.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? kv.Key;
        }).ToList();
    }

    // Tags逗号拼接字符串（用于列表页单行显示）
    public string LocalizedTagsText => LocalizedTags.Count > 0 ? string.Join(", ", LocalizedTags) : string.Empty;

    // 支持版本逗号拼接字符串（用于列表页单行显示）
    public string SupportedVersionsText => SupportedGameVersions.Count > 0 ? string.Join(", ", SupportedGameVersions) : string.Empty;

    // 格式化更新日期为"XX天前"格式
    private string GetUpdateDateDisplay()
    {
        if (!UpdateDate.HasValue)
            return "";

        var days = (DateTime.Now - UpdateDate.Value).Days;
        if (days == 0)
            return GHPC_Mod_Manager.Resources.Strings.Today;
        if (days == 1)
            return GHPC_Mod_Manager.Resources.Strings.Yesterday;
        return string.Format(GHPC_Mod_Manager.Resources.Strings.DaysAgo, days);
    }

    // 显示版本号和更新日期: "1.2.3 (XX天前)"
    public string LatestVersionWithDate
    {
        get
        {
            if (string.IsNullOrEmpty(LatestVersion))
                return GHPC_Mod_Manager.Resources.Strings.Unknown;

            var dateDisplay = GetUpdateDateDisplay();
            if (string.IsNullOrEmpty(dateDisplay))
                return LatestVersion;

            return $"{LatestVersion} ({dateDisplay})";
        }
    }
    
    // 未安装且有备份：可快速重装
    public bool CanQuickReinstall => !IsInstalled && HasBackup && !IsTranslationPlugin;

    // 未安装且无备份：正常安装
    public bool CanInstallFresh => !IsInstalled && !HasBackup && !IsTranslationPlugin;

    // 未安装时允许强制重新下载并安装（即使存在备份）
    public bool CanDownloadInstall => !IsInstalled && !IsTranslationPlugin;

    // Property to determine if this mod has configuration options
    public bool HasConfiguration => IsInstalled && 
                                    !IsTranslationPlugin && 
                                    (IsSupportedManualMod || !IsManuallyInstalled) &&
                                    !string.IsNullOrEmpty(Config.ConfigSectionName);

    // Property to determine if this mod can be updated
    public bool CanUpdate
    {
        get
        {
            var installedVer = InstalledVersion?.TrimStart('v') ?? "";
            var latestVer = LatestVersion?.TrimStart('v') ?? "";

            // 列表内的手动安装Mod读到版本号后也可以更新（会先登记到清单并备份旧文件）
            var result = IsInstalled &&
                        !IsTranslationPlugin &&
                        (!IsManuallyInstalled || IsSupportedManualMod) &&
                        !string.IsNullOrEmpty(latestVer) &&
                        latestVer != GHPC_Mod_Manager.Resources.Strings.Unknown &&
                        installedVer != latestVer &&
                        InstalledVersion != GHPC_Mod_Manager.Resources.Strings.Manual;

            if (result)
            {
                System.Diagnostics.Debug.WriteLine($"[CanUpdate=TRUE] {DisplayName}: Installed={InstalledVersion}, Latest={LatestVersion}");
            }

            return result;
        }
    }
    
    // Property to determine if this mod can be reinstalled (for supported manual mods)
    // 已显示"更新"时不再显示"重新安装"，两者做的是同一件事
    public bool CanReinstall => IsInstalled &&
                                IsManuallyInstalled &&
                                IsSupportedManualMod &&
                                !IsTranslationPlugin &&
                                !CanUpdate;

    // 已安装的普通Mod无论启用状态都允许卸载
    public bool CanUninstall => IsInstalled && !IsTranslationPlugin;

    // Property to extract GitHub repository URL from ReleaseUrl
    public string? GitHubRepositoryUrl => ExtractGitHubRepositoryUrl();
    
    private string? ExtractGitHubRepositoryUrl()
    {
        if (string.IsNullOrEmpty(Config.ReleaseUrl))
            return null;

        try
        {
            var uri = new Uri(Config.ReleaseUrl);
            
            // Only handle GitHub URLs
            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
                return null;

            // Parse different GitHub URL formats:
            // - https://github.com/owner/repo/releases/tag/v1.0.0
            // - https://api.github.com/repos/owner/repo/releases/latest
            // - https://api.github.com/repos/owner/repo/releases
            var pathParts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            
            if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                // API format: /repos/owner/repo/releases[/latest]
                if (pathParts.Length >= 3 && pathParts[0] == "repos")
                {
                    var owner = pathParts[1];
                    var repo = pathParts[2];
                    return $"https://github.com/{owner}/{repo}";
                }
            }
            else
            {
                // Regular GitHub format: /owner/repo/releases/...
                if (pathParts.Length >= 2)
                {
                    var owner = pathParts[0];
                    var repo = pathParts[1];
                    return $"https://github.com/{owner}/{repo}";
                }
            }
        }
        catch
        {
            // Ignore URL parsing errors
        }
        
        return null;
    }
}

public class MelonLoaderManifest
{
    [Newtonsoft.Json.JsonProperty("version")]
    public string Version { get; set; } = string.Empty;

    [Newtonsoft.Json.JsonProperty("files")]
    public List<string> Files { get; set; } = new();
}

public class MainConfigTestResult
{
    public bool Success { get; set; }
    public MainConfig? Config { get; set; }
    public string? SuccessfulUrl { get; set; }
    public List<string> FailedUrls { get; set; } = new();
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// ConfigSectionName 自定义 JSON 转换器，支持字符串或字符串数组
/// </summary>
/// <summary>
/// 作者推荐搭配的Mod：Id + 可选的多语言说明
/// </summary>
public class ModRecommendation
{
    // 指向被推荐的Mod：Mod列表ID、GitHub仓库链接（或 owner/repo）、或Mod名称
    public string Id { get; set; } = string.Empty;
    public Dictionary<string, string>? Note { get; set; }
}

/// <summary>
/// Recommends 字段兼容两种写法：纯ID字符串，或 {"Id": "...", "Note": "..." 或 {"en-US": "..."}}
/// </summary>
public sealed class ModRecommendationListConverter : JsonConverter<List<ModRecommendation>>
{
    public override List<ModRecommendation>? ReadJson(JsonReader reader, Type objectType, List<ModRecommendation>? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        var result = new List<ModRecommendation>();
        if (reader.TokenType != JsonToken.StartArray)
        {
            // 写错格式时忽略，不影响整个Mod列表加载
            JToken.Load(reader);
            return result;
        }

        foreach (var item in JArray.Load(reader))
        {
            if (item.Type == JTokenType.String)
            {
                var id = item.ToString();
                if (!string.IsNullOrWhiteSpace(id))
                    result.Add(new ModRecommendation { Id = id });
                continue;
            }

            if (item is not JObject obj)
                continue;

            // 作者文件里可以用 "Mod" 或 "Repo" 写GitHub链接，含义同 Id
            var modId = (obj["Id"] ?? obj["Mod"] ?? obj["Repo"])?.ToString();
            if (string.IsNullOrWhiteSpace(modId))
                continue;

            // Note 可以是单个字符串（所有语言共用）或按语言的字典
            Dictionary<string, string>? note = obj["Note"] switch
            {
                JValue v when v.Type == JTokenType.String => new Dictionary<string, string> { ["en-US"] = v.ToString() },
                JObject n => n.Properties().ToDictionary(p => p.Name, p => p.Value.ToString()),
                _ => null
            };
            result.Add(new ModRecommendation { Id = modId, Note = note });
        }

        return result;
    }

    public override void WriteJson(JsonWriter writer, List<ModRecommendation>? value, JsonSerializer serializer)
    {
        writer.WriteStartArray();
        foreach (var rec in value ?? new List<ModRecommendation>())
        {
            writer.WriteStartObject();
            writer.WritePropertyName("Id");
            writer.WriteValue(rec.Id);
            if (rec.Note != null)
            {
                writer.WritePropertyName("Note");
                serializer.Serialize(writer, rec.Note);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}

public sealed class ConfigSectionNameConverter : JsonConverter<List<string>>
{
    public override List<string>? ReadJson(JsonReader reader, Type objectType, List<string>? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
        {
            return new List<string>();
        }

        // 单个字符串：转为单元素列表
        if (reader.TokenType == JsonToken.String)
        {
            var singleValue = reader.Value?.ToString();
            return string.IsNullOrWhiteSpace(singleValue)
                ? new List<string>()
                : new List<string> { singleValue };
        }

        // 字符串数组：直接反序列化
        if (reader.TokenType == JsonToken.StartArray)
        {
            var array = JArray.Load(reader);
            return array.Select(t => t.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        }

        throw new JsonSerializationException($"Unexpected token {reader.TokenType} when reading ConfigSectionName.");
    }

    public override void WriteJson(JsonWriter writer, List<string>? value, JsonSerializer serializer)
    {
        if (value == null || value.Count == 0)
        {
            writer.WriteValue(string.Empty);
            return;
        }

        // 单个元素：写为字符串（保持向后兼容）
        if (value.Count == 1)
        {
            writer.WriteValue(value[0]);
            return;
        }

        // 多个元素：写为数组
        writer.WriteStartArray();
        foreach (var item in value)
        {
            writer.WriteValue(item);
        }
        writer.WriteEndArray();
    }
}
