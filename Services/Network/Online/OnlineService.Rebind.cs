using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using GHPC_Mod_Manager.Resources;

namespace GHPC_Mod_Manager.Services;

public sealed partial class OnlineService
{
    public string? SupportInfo { get; private set; }
    public bool CanRetryBinding { get; private set; }

    private void RequireHelp(string? reason, DateTimeOffset? time = null, string? originalId = null)
    {
        // 仅复制白名单错误和正式身份，绝不复制服务器原文、候选 ID、证明或恢复码。
        var error = reason switch
        {
            "CLIENT_IDENTITY_REQUIRED" or "REBIND_NOT_ALLOWED" or "REBIND_DISABLED" or "REGISTRATION_DISABLED"
                or "UNSUPPORTED_PURPOSE" or "RECOVERY_INVALID" or "AUTH_INVALID" or "DEVICE_DISABLED"
                or "MACHINE_ALREADY_REGISTERED" or "REBIND_UNSUPPORTED" => reason,
            _ => "DEVICE_CONFIRMATION_FAILED"
        };
        var id = originalId ?? DeviceId ?? _store.PreviousDeviceId;
        SupportInfo = string.Format(Strings.OnlineSupportDetails, typeof(OnlineService).Assembly.GetName().Version,
            DeviceIdentity.ValidId(id) ? id : Strings.OnlineUnknownDevice, error, (time ?? DateTimeOffset.UtcNow).UtcDateTime);
        NeedsRecovery = true;
        CanRetryBinding = error is "REBIND_DISABLED" or "REGISTRATION_DISABLED" or "REBIND_UNSUPPORTED" or "UNSUPPORTED_PURPOSE";
        _status = error == "RECOVERY_INVALID" ? Strings.OnlineRecoveryRejected : Strings.OnlineRecoveryRequired;
    }

    private async Task<DeviceIdentity?> ManualAsync(DeviceIdentity candidate, string reason)
    {
        var failed = candidate with { RequiresAdministrator = true, Failure = reason, FailedAt = DateTimeOffset.UtcNow, RetryAt = null };
        await _store.StageAsync(failed, CancellationToken.None);
        RequireHelp(reason, failed.FailedAt);
        return null;
    }

    private async Task<DeviceIdentity?> RebindErrorAsync(HttpResponseMessage response, DeviceIdentity candidate, CancellationToken token)
    {
        var error = await RegistrationErrorAsync(response, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            await _store.StageAsync(candidate with { RetryAt = _retryAt }, CancellationToken.None);
        if (response.StatusCode == HttpStatusCode.NotFound) return await ManualAsync(candidate, "REBIND_UNSUPPORTED");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            return await ManualAsync(candidate, error == "CLIENT_IDENTITY_REQUIRED" ? error : "REBIND_NOT_ALLOWED");
        if (error is "REBIND_DISABLED" or "REGISTRATION_DISABLED" or "UNSUPPORTED_PURPOSE") return await ManualAsync(candidate, error);
        return null;
    }

    private static bool Enabled(JsonElement features, string name) => features.ValueKind == JsonValueKind.Object &&
        features.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private async Task<DeviceIdentity?> RebindAsync(DeviceIdentity pending, CancellationToken token, string? machineProof = null)
    {
        if (pending.RetryAt is { } retry && retry > DateTimeOffset.UtcNow)
        {
            _retryAt = retry;
            _status = string.Format(Strings.OnlineRetryTime, retry.LocalDateTime);
            return null;
        }
        var candidate = pending with { RebindPending = true, RequiresAdministrator = false, RetryAt = null, Failure = null, FailedAt = null };
        // 在请求前标记阶段，响应丢失后只能复用这把密钥重新申请重绑挑战。
        if (candidate != pending) await _store.StageAsync(candidate, CancellationToken.None);
        using var status = await RequestAsync(HttpMethod.Get, "/v1/public/status", null, null, null, token);
        if (!status.IsSuccessStatusCode) return await RebindErrorAsync(status, candidate, token);
        var info = await ReadAsync(status, token);
        if (!info.TryGetProperty("features", out var features) || !Enabled(features, "deviceRegistrationEnabled") || !Enabled(features, "deviceRebindEnabled"))
            return await ManualAsync(candidate, "REBIND_DISABLED");

        machineProof ??= await Task.Run(_proof, token).WaitAsync(TimeSpan.FromSeconds(8), token);
        if (machineProof == null) { _status = Strings.OnlineNoMachine; return null; }
        using var challenge = await RequestAsync(HttpMethod.Post, "/v1/challenges", new { purpose = "rebind" }, null, null, token);
        if (!challenge.IsSuccessStatusCode) return await RebindErrorAsync(challenge, candidate, token);
        var json = await ReadAsync(challenge, token);
        var challengeId = json.GetProperty("challengeId").GetString();
        var nonce = json.GetProperty("nonce").GetString();
        static bool Valid(string? field, int length) => field?.Length == length && field.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
        if (!Valid(challengeId, 22) || !Valid(nonce, 43)) throw new InvalidDataException();
        var newPublicKeySpki = candidate.PublicKeySpki;
        var signature = candidate.Sign($"ghpc-mirror-rebind-v1\n{challengeId}\n{nonce}\n{newPublicKeySpki}\n{machineProof}");
        using var response = await RequestAsync(HttpMethod.Post, "/v1/devices/rebind",
            new { challengeId, nonce, newPublicKeySpki, machineProof, signature }, null, null, token);
        if (response.StatusCode != HttpStatusCode.OK) return await RebindErrorAsync(response, candidate, token);
        var result = await ReadAsync(response, token);
        var originalId = result.GetProperty("deviceId").GetString();
        if (result.GetProperty("status").GetString() != "REBOUND" || !DeviceIdentity.ValidId(originalId) ||
            result.GetProperty("keyChanged").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException();

        // 先持久化原 ID 与新密钥，配额验证失败时只需重试验证，不重复换钥。
        var bound = new DeviceIdentity(originalId!, newPublicKeySpki, candidate.EncryptedPrivateKey) { VerifyQuota = true };
        await _store.StageAsync(bound, CancellationToken.None);
        await _store.FinishAsync(bound, true);
        return await VerifyBoundAsync(bound, token);
    }

    private async Task<DeviceIdentity?> VerifyBoundAsync(DeviceIdentity bound, CancellationToken token)
    {
        using var check = await RequestAsync(HttpMethod.Get, "/v1/quota", null, bound, null, token);
        if (check.StatusCode != HttpStatusCode.OK)
        {
            if (check.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                RequireHelp(await ErrorAsync(check, token), originalId: bound.DeviceId);
            else await RegistrationErrorAsync(check, token);
            return null;
        }
        var verified = bound with { VerifyQuota = false };
        await _store.StageAsync(verified, token);
        await _store.FinishAsync(verified, true);
        return verified;
    }
}
