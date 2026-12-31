using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Resources;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GHPC_Mod_Manager.Services.Network;

/// <summary>可选加速线路。不可用时返回 null，由调用方沿用原渠道。</summary>
public interface IEdgeService
{
    bool Enabled { get; }
    string? QuotaScope { get; }
    Task<T?> TryGitHubAsync<T>(string url) where T : class;
    Task<byte[]?> TryDownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken token);
}

/// <summary>由队列延迟调度，不占用下载槽，也不结束调用方的任务。</summary>
internal sealed class EdgeQuotaException(DateTimeOffset until) : Exception
{
    public DateTimeOffset Until { get; } = until;
}

public sealed partial class EdgeService(IOnlineService online, ISettingsService settings, ILoggingService log) : IEdgeService
{
    private readonly SemaphoreSlim _apiGate = new(8);
    private readonly object _statusLock = new();
    private Task<bool>? _checkingStatus;
    private sealed class Backoff
    {
        public long ApiResume;
        public long DownloadResume;
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Backoff> _backoffs = new();
    private Backoff CurrentLimits => _backoffs.GetOrAdd(online.DeviceId ?? string.Empty, _ => new Backoff());
    // 队列历史只保存配额分区，不记录设备身份码。
    public string? QuotaScope => online.DeviceId is { } id
        ? DeviceIdentity.Hex(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id))) : null;
    public bool Enabled => online.EdgeEnabled;

    public async Task<T?> TryGitHubAsync<T>(string url) where T : class
    {
        if (!Enabled || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.Host != "api.github.com" || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "" ||
            !Regex.IsMatch(uri.AbsolutePath, @"\A/repos/[a-zA-Z0-9._-]{1,100}/[a-zA-Z0-9._-]{1,100}/(releases(/latest|/[0-9]{1,20})?|tags|contents/.+|git/refs(/.+)?)\z"))
            return null;

        await _apiGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Enabled || Interlocked.Read(ref CurrentLimits.ApiResume) > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            // 同时发起的检查复用在途请求，不保存服务端开关。
            Task<bool> status;
            lock (_statusLock)
            {
                if (_checkingStatus is not { IsCompleted: false }) _checkingStatus = CheckStatusAsync();
                status = _checkingStatus;
            }
            if (!await status.ConfigureAwait(false) || !Enabled) return null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await online.SendAsync(HttpMethod.Get, "/v1/github" + uri.PathAndQuery,
                cancellationToken: timeout.Token).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var error = JObject.Parse(json);
                    if (error.Value<string>("error") == "GITHUB_PAUSED")
                        Interlocked.Exchange(ref CurrentLimits.ApiResume, error.Value<long?>("until") ?? 0);
                    else if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        Interlocked.Exchange(ref CurrentLimits.ApiResume, RetryAt(response, error).ToUnixTimeSeconds());
                }
                return null;
            }
            var result = JsonConvert.DeserializeObject<T>(json);
            if (result is GitHubRelease one && !Valid(one) || result is List<GitHubRelease> many && !many.All(Valid)) return null;
            return Enabled ? result : null;
        }
        catch (Exception) { return null; } // 代理失败后回原渠道，不记录响应正文或设备头
        finally { _apiGate.Release(); }

        static bool Valid(GitHubRelease? release) => !string.IsNullOrWhiteSpace(release?.TagName) && release.Assets != null;
    }

    private async Task<bool> CheckStatusAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var response = await online.SendAsync(HttpMethod.Get, "/v1/public/status", signed: false,
            cancellationToken: timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return false;
        var status = JObject.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
        if (status.Value<long?>("githubPausedUntil") is long until)
        {
            Interlocked.Exchange(ref CurrentLimits.ApiResume, until);
            return false;
        }
        return status["features"]?.Value<bool?>("gitHubProxyEnabled") != false;
    }

    private static DateTimeOffset RetryAt(HttpResponseMessage response, JObject error) =>
        DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, error.Value<int?>("retryAfterSeconds") ?? response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 60));

    private sealed class RebuildSessionException : Exception { }
    private sealed class RefreshGrantException : Exception { }

    private async Task CheckDownloadResponseAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.OK) return;
        var error = JObject.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        switch (error.Value<string>("error"))
        {
            case "HOURLY_LIMIT_EXCEEDED":
                throw WaitForQuota(RetryAt(response, error));
            case "MONTHLY_BUDGET_EXHAUSTED":
                log.LogWarning(Strings.EdgeMonthlyLimit);
                break;
            case "SESSION_EXPIRED" or "SESSION_REVOKED" or "SESSION_FORBIDDEN" or "SESSION_NOT_FOUND":
                throw new RebuildSessionException();
            case "GRANT_ALREADY_USED" or "GRANT_EXPIRED" or "SOURCE_BUDGET_EXHAUSTED":
                throw new RefreshGrantException();
        }
        throw new HttpRequestException(null, null, response.StatusCode);
    }

    private EdgeQuotaException WaitForQuota(DateTimeOffset until)
    {
        Interlocked.Exchange(ref CurrentLimits.DownloadResume, until.UtcTicks);
        return new EdgeQuotaException(until);
    }

    private async Task<T> ReadAsync<T>(string path, CancellationToken token, object? body = null, bool signed = true)
        where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await online.SendAsync(body == null ? HttpMethod.Get : HttpMethod.Post, path, body,
            signed, timeout.Token).ConfigureAwait(false);
        await CheckDownloadResponseAsync(response, timeout.Token).ConfigureAwait(false);
        return JsonConvert.DeserializeObject<T>(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false))
            ?? throw new InvalidDataException();
    }
}
