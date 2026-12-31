using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GHPC_Mod_Manager.Services;

internal sealed record DeviceIdentity(string DeviceId, string PublicKeySpki, string EncryptedPrivateKey)
{
    public bool RequiresAdministrator { get; init; }
    public bool RebindPending { get; init; }
    public bool RecoveryPending { get; init; }
    public bool VerifyQuota { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    public string? Failure { get; init; }
    public DateTimeOffset? FailedAt { get; init; }
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\A[a-f0-9]{32}\z");
    internal static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    internal static string? ProofOf(string? source)
    {
        if (!Guid.TryParse(source?.Trim().Trim('{', '}'), out var guid)) return null;
        var uuid = guid.ToString("D");
        if (uuid is "00000000-0000-0000-0000-000000000000" or "ffffffff-ffff-ffff-ffff-ffffffffffff"
            or "03000200-0400-0500-0006-000700080009" or "00020003-0004-0005-0006-000700080009") return null;
        return Hex(SHA256.HashData(Encoding.UTF8.GetBytes("ghpc-mirror-machine-v1\n" + uuid)));
    }

    internal static string? ReadProof()
    {
        try
        {
            using var query = new ManagementObjectSearcher("SELECT UUID FROM Win32_ComputerSystemProduct");
            using var products = query.Get();
            foreach (ManagementBaseObject product in products)
            {
                using (product)
                    if (ProofOf(product["UUID"] as string) is { } proof) return proof;
            }
        }
        catch (Exception) { /* 无 WMI 权限时改用注册表，不记录设备原文 */ }
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return ProofOf(key?.GetValue("MachineGuid") as string);
    }

    internal static DeviceIdentity Create(string? id = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = key.ExportPkcs8PrivateKey();
        try
        {
            return new(id ?? Hex(RandomNumberGenerator.GetBytes(16)), Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal string Sign(string text)
    {
        using var key = ECDsa.Create();
        byte[] bytes;
        try { bytes = ProtectedData.Unprotect(Convert.FromBase64String(EncryptedPrivateKey), null, DataProtectionScope.CurrentUser); }
        catch (CryptographicException ex) when (ex.HResult is 13 or unchecked((int)0x8007000D) or unchecked((int)0x80090005))
        {
            // 仅确认密文无效时视为丢钥，权限和用户配置错误保留原记录等待重试。
            throw new UnreadableDeviceKeyException(DeviceId, ex);
        }
        try { key.ImportPkcs8PrivateKey(bytes, out _); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        if (!ValidId(DeviceId) || key.KeySize != 256 || Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) != PublicKeySpki)
            throw new InvalidDataException();
        return Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    internal static DeviceIdentity Parse(string json)
    {
        var identity = JsonSerializer.Deserialize<DeviceIdentity>(json, Json) ?? throw new InvalidDataException();
        if (!ValidId(identity.DeviceId) || string.IsNullOrWhiteSpace(identity.PublicKeySpki))
            throw new InvalidDataException(nameof(DeviceId));
        if (string.IsNullOrWhiteSpace(identity.EncryptedPrivateKey)) throw new InvalidDataException(nameof(EncryptedPrivateKey));
        identity.Sign(string.Empty);
        return identity;
    }
}

internal sealed class UnreadableDeviceKeyException(string deviceId, Exception cause) : Exception(null, cause)
{
    public string DeviceId { get; } = deviceId;
}
