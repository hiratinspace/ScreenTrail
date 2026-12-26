using System.Runtime.Versioning;
using System.Security.Cryptography;
using ScreenTrail.Core.Net;

namespace ScreenTrail.Service.Store;

/// <summary>
/// The device's refresh token on disk (ST-010), under DPAPI for this Windows user the way the store key
/// is (<see cref="DpapiKeyProvider"/>): a copied file is useless to anyone else. A file that cannot be
/// read is treated as no credential, so a profile moved between machines asks to be activated again
/// rather than failing every backend call forever. How it is written, and when the one before it is used,
/// is <see cref="DeviceCredentialFile"/>'s (ST-182).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiDeviceCredentials(string path) : IDeviceCredentials
{
    private static readonly byte[] Entropy = "ScreenTail.device.credential.v1"u8.ToArray();

    private readonly DeviceCredentialFile _file = new(
        path,
        plain => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser),
        contents => ProtectedData.Unprotect(contents, Entropy, DataProtectionScope.CurrentUser));

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenTrail",
        "device.cred");

    public DeviceCredential? Load() => _file.Load();

    public void Save(DeviceCredential credential) => _file.Save(credential);

    public void Clear() => _file.Clear();
}
