using System.ComponentModel;
using System.Net.Http;

namespace GHPC_Mod_Manager.Services;

/// <summary>管理用户同意、设备身份及线上请求。未加入时不访问线上服务。</summary>
public interface IOnlineService : INotifyPropertyChanged
{
    bool? Consent { get; }
    bool IsReady { get; }
    bool IsBusy { get; }
    bool NeedsRecovery { get; }
    string? DeviceId { get; }
    string? SupportInfo { get; }
    bool CanRetryBinding { get; }
    string StatusText { get; }
    bool EdgeOptIn { get; }
    bool EdgeEnabled { get; }
    Task SetConsentAsync(bool join, bool edge);
    Task SetEdgeAsync(bool enabled);
    Task InitializeAsync();
    Task RecoverAsync(string deviceId, string code);

    /// <summary>仅接受本站相对路径。返回的响应由调用方释放。</summary>
    Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool signed = true,
        CancellationToken cancellationToken = default, string? grant = null);
}
