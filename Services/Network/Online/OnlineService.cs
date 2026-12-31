using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using GHPC_Mod_Manager.Resources;

namespace GHPC_Mod_Manager.Services;

public sealed partial class OnlineService : IOnlineService, IDisposable
{
    private static readonly Uri Origin = new("https://ghpcmod.cn/");
    private readonly ISettingsService _settings;
    private readonly ILoggingService _log;
    private readonly HttpClient _client;
    private readonly IDeviceStore _store;
    private readonly Func<string?> _proof;
    private readonly SemaphoreSlim _registration = new(1, 1);
    private readonly object _initializationLock = new();
    private Task? _initialization;
    private CancellationToken _initializingFor;
    private CancellationTokenSource _lifetime = new();
    private CancellationTokenSource _acceleration = new();
    private volatile DeviceIdentity? _device;
    private volatile bool _authBlocked;
    private DateTimeOffset _retryAt;
    private string? _loggedId;
    private string _status = string.Empty;

    public OnlineService(ISettingsService settings, ILoggingService log)
        : this(settings, log, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
            new DeviceStore(PreviousInstallationService.RegistrySubKey), DeviceIdentity.ReadProof) { }

    internal OnlineService(ISettingsService settings, ILoggingService log, HttpMessageHandler handler, IDeviceStore store, Func<string?> proof)
    {
        _settings = settings;
        _log = log;
        _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 32 * 1024 * 1024 };
        _store = store;
        _proof = proof;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool? Consent => _settings.Settings.OnlineConsent;
    public bool IsReady => Consent == true && _device != null;
    public bool IsBusy { get; private set; }
    public bool NeedsRecovery { get; private set; }
    public string? DeviceId => IsReady ? _device?.DeviceId : null;
    public string StatusText => Consent != true ? Strings.OnlineInactive : IsBusy ? Strings.OnlineConnecting : _status;
    public bool EdgeOptIn => _settings.Settings.EdgeOptIn;
    private bool Chinese => string.Equals(_settings.Settings.Language, "zh-CN", StringComparison.OrdinalIgnoreCase);
    public bool EdgeEnabled => IsReady && !_authBlocked && EdgeOptIn && Chinese;

    private void Notify(params string[] properties)
    {
        void Raise()
        {
            foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
        }
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.InvokeAsync(Raise);
        else Raise();
    }

    private void Refresh() => Notify(nameof(Consent), nameof(DeviceId), nameof(IsReady), nameof(NeedsRecovery),
        nameof(SupportInfo), nameof(CanRetryBinding), nameof(IsBusy), nameof(StatusText), nameof(EdgeOptIn), nameof(EdgeEnabled));

    public async Task SetConsentAsync(bool join, bool edge)
    {
        _settings.Settings.OnlineConsent = join;
        _settings.Settings.EdgeOptIn = join && Chinese && edge;
        if (!join)
        {
            Interlocked.Exchange(ref _lifetime, new()).Cancel();
            _device = null;
            _authBlocked = NeedsRecovery = CanRetryBinding = false;
            SupportInfo = null;
            _status = string.Empty;
        }
        if (!EdgeOptIn) Interlocked.Exchange(ref _acceleration, new()).Cancel();
        Refresh();
        try { await _settings.SaveConsentAsync(); }
        catch
        {
            _settings.Settings.OnlineConsent = null;
            _settings.Settings.EdgeOptIn = false;
            Refresh();
            throw;
        }
        if (join) _ = InitializeAsync();
    }

    public async Task SetEdgeAsync(bool enabled)
    {
        _settings.Settings.EdgeOptIn = enabled && Consent == true && Chinese;
        if (!EdgeOptIn) Interlocked.Exchange(ref _acceleration, new()).Cancel();
        Notify(nameof(EdgeOptIn), nameof(EdgeEnabled));
        try { await _settings.SaveConsentAsync(); }
        catch
        {
            _settings.Settings.EdgeOptIn = false;
            Notify(nameof(EdgeOptIn), nameof(EdgeEnabled));
            throw;
        }
    }

    public Task InitializeAsync()
    {
        lock (_initializationLock)
        {
            if (_initialization is { IsCompleted: false } && _initializingFor == _lifetime.Token) return _initialization;
            _initializingFor = _lifetime.Token;
            return _initialization = ConnectAsync(null, null);
        }
    }
    public Task RecoverAsync(string deviceId, string code) => ConnectAsync(deviceId.Trim(), code.Trim());

    private async Task ConnectAsync(string? id, string? code)
    {
        var token = _lifetime.Token;
        if (Consent != true) return;
        await _registration.WaitAsync();
        try
        {
            if (token.IsCancellationRequested || Consent != true || (IsReady && !_authBlocked)) return;
            if (id == null && (IsReady || DateTimeOffset.UtcNow < _retryAt)) return;
            bool retryBinding = CanRetryBinding;
            if (id == null)
            {
                NeedsRecovery = CanRetryBinding = false;
                SupportInfo = null;
            }
            IsBusy = true;
            Notify(nameof(IsBusy), nameof(StatusText));
            DeviceIdentity? identity = null;
            DeviceIdentity? pending = null;
            if (id == null)
            {
                (identity, pending) = await _store.LoadAsync(token);
            }
            else if (!DeviceIdentity.ValidId(id) || string.IsNullOrEmpty(code))
            {
                NeedsRecovery = true;
                _status = Strings.OnlineRecoveryRequired;
                return;
            }
            if (pending != null)
            {
                if (pending.RequiresAdministrator && !retryBinding && pending.Failure != null)
                {
                    RequireHelp(pending.Failure, pending.FailedAt);
                    return;
                }
                if (pending.RebindPending || pending.RequiresAdministrator)
                {
                    // 旧版的人工恢复标记也可能来自无效恢复码，不能据此自动换钥。
                    if (!pending.RebindPending)
                    {
                        RequireHelp("MACHINE_ALREADY_REGISTERED");
                        return;
                    }
                    identity = await RebindAsync(pending, token);
                }
                else
                {
                    using var check = await RequestAsync(HttpMethod.Get, "/v1/quota", null, pending, null, token);
                    if (check.StatusCode != HttpStatusCode.OK)
                    {
                        if (check.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                            RequireHelp(await ErrorAsync(check, token), originalId: pending.VerifyQuota ? pending.DeviceId : null);
                        else await RegistrationErrorAsync(check, token);
                        return;
                    }
                    identity = pending with { VerifyQuota = false, RecoveryPending = false };
                    if (identity != pending) await _store.StageAsync(identity, token);
                    await _store.FinishAsync(identity, true);
                }
            }
            else if (identity?.VerifyQuota == true) identity = await VerifyBoundAsync(identity, token);
            else if (identity == null) identity = await RegisterAsync(id, code, token);
            token.ThrowIfCancellationRequested();
            if (identity == null) return;
            if (id != null && _device != null)
            {
                // 人工恢复保留设备 ID，但需释放旧密钥对应的会话和临时限制。
                Interlocked.Exchange(ref _acceleration, new()).Cancel();
                _device = null;
                Refresh();
            }
            _device = identity;
            NeedsRecovery = _authBlocked = CanRetryBinding = false;
            SupportInfo = null;
            _status = Strings.OnlineReady;
            if (_loggedId != identity.DeviceId)
            {
                _log.LogInfo(Strings.OnlineIdentityLog, identity.DeviceId);
                _loggedId = identity.DeviceId;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _status = NeedsRecovery ? Strings.OnlineRecoveryRequired : Strings.OnlineConnectionFailed;
            // 只记录参数名和调用位置，不记录请求正文、密钥或机器凭据。
            var frame = new System.Diagnostics.StackTrace(ex, true).GetFrames()
                .FirstOrDefault(f => f.GetMethod()?.DeclaringType?.Assembly == typeof(OnlineService).Assembly);
            var method = frame?.GetMethod();
            var parameter = (ex as ArgumentNullException)?.ParamName;
            _log.LogWarning(Strings.OnlineDiagnostic,
                $"{ex.GetType().Name} {parameter} @ {method?.DeclaringType?.Name}.{method?.Name}:{frame?.GetFileLineNumber()}");
        }
        finally
        {
            IsBusy = false;
            _registration.Release();
            Refresh();
        }
    }

    private async Task<DeviceIdentity?> RegisterAsync(string? id, string? code, CancellationToken token)
    {
        var machineProof = await Task.Run(_proof, token).WaitAsync(TimeSpan.FromSeconds(8), token);
        if (machineProof == null)
        {
            _status = Strings.OnlineNoMachine;
            return null;
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var candidate = DeviceIdentity.Create(id) with { RecoveryPending = id != null };
            var deviceId = candidate.DeviceId;
            var publicKeySpki = candidate.PublicKeySpki;
            object body;
            if (id == null)
            {
                using var challenge = await RequestAsync(HttpMethod.Post, "/v1/challenges", new { purpose = "register" }, null, null, token);
                if (!challenge.IsSuccessStatusCode)
                {
                    await RegistrationErrorAsync(challenge, token);
                    return null;
                }
                var json = await ReadAsync(challenge, token);
                string challengeId = json.GetProperty("challengeId").GetString() ?? throw new InvalidDataException();
                string nonce = json.GetProperty("nonce").GetString() ?? throw new InvalidDataException();
                var signature = candidate.Sign($"ghpc-mirror-register-v1\n{challengeId}\n{nonce}\n{deviceId}\n{publicKeySpki}\n{machineProof}");
                body = new { challengeId, nonce, deviceId, publicKeySpki, machineProof, signature };
            }
            else
            {
                var signature = candidate.Sign($"ghpc-mirror-recover-v1\n{deviceId}\n{publicKeySpki}\n{machineProof}");
                body = new { machineProof, deviceId, newPublicKeySpki = publicKeySpki, recoveryCode = code, signature };
            }
            await _store.StageAsync(candidate, token);
            using var result = await RequestAsync(HttpMethod.Post, id == null ? "/v1/devices/register" : "/v1/devices/recover", body, null, null, token);
            if (result.IsSuccessStatusCode)
            {
                if (result.StatusCode != (id == null ? HttpStatusCode.Created : HttpStatusCode.OK)) throw new InvalidDataException();
                var json = await ReadAsync(result, token);
                if (id == null ? json.GetProperty("deviceId").GetString() != deviceId : json.GetProperty("status").GetString() != "RECOVERED")
                    throw new InvalidDataException();
                await _store.FinishAsync(candidate, true);
                return candidate;
            }
            var error = await RegistrationErrorAsync(result, token);
            if (id == null && result.StatusCode == HttpStatusCode.Conflict && error == "MACHINE_ALREADY_REGISTERED")
                return await RebindAsync(candidate, token, machineProof);
            if (id != null)
            {
                if (result.StatusCode == HttpStatusCode.BadRequest && error == "RECOVERY_INVALID")
                    return await ManualAsync(candidate, "RECOVERY_INVALID");
                if ((int)result.StatusCode < 500) return await ManualAsync(candidate, "DEVICE_CONFIRMATION_FAILED");
                return null;
            }
            if ((int)result.StatusCode < 500 || error == "REGISTRATION_DISABLED") await _store.FinishAsync(candidate, false);
            if (result.StatusCode == HttpStatusCode.Forbidden)
                RequireHelp(error);
            if (result.StatusCode != HttpStatusCode.Conflict || error != "DEVICE_ID_IN_USE") break;
        }
        return null;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken token) =>
        JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync(token));

    private static async Task<string?> ErrorAsync(HttpResponseMessage response, CancellationToken token)
    {
        try { return (await ReadAsync(response, token)).GetProperty("error").GetString(); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private async Task<string?> RegistrationErrorAsync(HttpResponseMessage response, CancellationToken token)
    {
        var error = await ErrorAsync(response, token);
        _status = NeedsRecovery ? Strings.OnlineRecoveryRequired : Strings.OnlineConnectionFailed;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var delay = response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 60;
            if (error != null && (await ReadAsync(response, token)).TryGetProperty("retryAfterSeconds", out var retry) && retry.TryGetInt32(out int seconds)) delay = seconds;
            _retryAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(delay, 1, int.MaxValue));
            _status = string.Format(Strings.OnlineRetryTime, _retryAt.LocalDateTime);
        }
        if (error is not ("REGISTRATION_DISABLED" or "MACHINE_ALREADY_REGISTERED" or "REBIND_DISABLED")) _log.LogWarning(Strings.OnlineDiagnostic, (int)response.StatusCode);
        return error;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool signed = true,
        CancellationToken cancellationToken = default, string? grant = null)
    {
        bool rating = path.StartsWith("/v1/ratings/", StringComparison.Ordinal);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token,
            rating ? CancellationToken.None : _acceleration.Token);
        var device = _device;
        if (device == null || Consent != true || (!rating && !EdgeEnabled) || (signed && _authBlocked))
            throw new InvalidOperationException();
        var response = await RequestAsync(method, path, body, signed ? device : null, grant, linked.Token);
        if (signed && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            var error = await ErrorAsync(response, linked.Token);
            if (!linked.IsCancellationRequested && (response.StatusCode == HttpStatusCode.Unauthorized || error == "DEVICE_DISABLED"))
            {
                _authBlocked = true;
                if (error is "AUTH_INVALID" or "DEVICE_DISABLED") RequireHelp(error);
                else _status = error == "AUTH_CLOCK_SKEW" ? Strings.OnlineClock : Strings.OnlineAuthFailed;
                _log.LogWarning(Strings.OnlineDiagnostic, (int)response.StatusCode);
                Notify(nameof(StatusText), nameof(NeedsRecovery), nameof(SupportInfo), nameof(EdgeEnabled));
            }
        }
        return response;
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, object? body, DeviceIdentity? device, string? grant, CancellationToken token)
    {
        var uri = new Uri(Origin, path);
        if (!Origin.IsBaseOf(uri) || uri.PathAndQuery != path || uri.Fragment.Length != 0) throw new ArgumentException(nameof(path));
        using var request = new HttpRequestMessage(method, uri);
        var bytes = body == null ? Array.Empty<byte>() : JsonSerializer.SerializeToUtf8Bytes(body, DeviceIdentity.Json);
        if (body != null) request.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("application/json") } };
        if (device != null)
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');
            var hash = DeviceIdentity.Hex(SHA256.HashData(bytes));
            var signature = device.Sign($"ghpc-mirror-request-v1\n{method.Method.ToUpperInvariant()}\n{uri.PathAndQuery}\n{timestamp}\n{nonce}\n{hash}");
            request.Headers.Add("X-Device-Id", device.DeviceId);
            request.Headers.Add("X-Timestamp", timestamp);
            request.Headers.Add("X-Nonce", nonce);
            request.Headers.Add("X-Signature", signature);
        }
        if (grant != null) request.Headers.Add("X-Download-Grant", grant);
        token.ThrowIfCancellationRequested();
        if (Consent != true) throw new InvalidOperationException();
        return await _client.SendAsync(request, grant == null ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead, token);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _acceleration.Cancel();
        _client.Dispose();
        _lifetime.Dispose();
        _acceleration.Dispose();
    }
}
