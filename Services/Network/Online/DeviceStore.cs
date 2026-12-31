using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace GHPC_Mod_Manager.Services;

internal interface IDeviceStore
{
    Task<(DeviceIdentity? Active, DeviceIdentity? Pending)> LoadAsync(CancellationToken token);
    string? PreviousDeviceId => null;
    Task StageAsync(DeviceIdentity device, CancellationToken token);
    Task FinishAsync(DeviceIdentity device, bool accepted);
}

/// <summary>按 Windows 用户保存身份，注册或恢复结果不明时保留待确认密钥。</summary>
internal sealed class DeviceStore(string root) : IDeviceStore
{
    public string? PreviousDeviceId { get; private set; }
    private const string Active = "Device", Pending = "PendingDevice";
    private readonly string _path = root + @"\OnlineService";

    private static DeviceIdentity? Read(RegistryKey key, string name)
    {
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value == null) return null;
        return DeviceIdentity.Parse(value as string ?? throw new InvalidDataException());
    }

    private static void Write(RegistryKey key, string name, DeviceIdentity device)
    {
        key.SetValue(name, JsonSerializer.Serialize(device, DeviceIdentity.Json), RegistryValueKind.String);
        key.Flush();
        if (Read(key, name) != device) throw new IOException();
    }

    public Task<(DeviceIdentity? Active, DeviceIdentity? Pending)> LoadAsync(CancellationToken token) => Task.Run(() =>
    {
        PreviousDeviceId = null;
        using var key = Registry.CurrentUser.OpenSubKey(_path);
        if (key == null) return (null, null);
        DeviceIdentity? active = null, pending = null;
        try { active = Read(key, Active); }
        catch (UnreadableDeviceKeyException ex) { PreviousDeviceId = ex.DeviceId; }
        try { pending = Read(key, Pending); }
        catch (UnreadableDeviceKeyException) { /* 不把丢失的候选身份码当成原身份码 */ }
        if (active != null && pending?.RecoveryPending != true) return (active, null);
        // 正式身份已写入但清理待确认值前退出时，无需再次验证。
        return (active, pending != null && (pending with { RecoveryPending = false }) == active ? null : pending);
    }, token);

    public Task StageAsync(DeviceIdentity device, CancellationToken token) => Task.Run(() =>
    {
        using var key = Registry.CurrentUser.CreateSubKey(_path);
        Write(key, Pending, device);
    }, token);

    public Task FinishAsync(DeviceIdentity device, bool accepted) => Task.Run(() =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(_path, true) ?? throw new IOException();
        if (Read(key, Pending) != device) throw new InvalidDataException();
        if (accepted) Write(key, Active, device with { RecoveryPending = false });
        key.DeleteValue(Pending);
    });
}
