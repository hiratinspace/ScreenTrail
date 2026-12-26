using System.Runtime.Versioning;
using ScreenTrail.Core.Net;
using ScreenTrail.Service.Store;

namespace ScreenTrail.Tests.Windows.Store;

/// <summary>The refresh token on disk, under DPAPI for this Windows user (ST-010), the way the store key is.</summary>
[SupportedOSPlatform("windows")]
public sealed class DeviceCredentialsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "screentrail-tests", $"{Guid.NewGuid():N}.cred");

    [Fact]
    public void TheCredentialRoundTripsAndIsNotPlainOnDisk()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var credentials = new DpapiDeviceCredentials(_path);
        var saved = new DeviceCredential("refresh-secret-1234", "Acme IT", Guid.NewGuid(), DateTimeOffset.UnixEpoch);

        credentials.Save(saved);
        var loaded = credentials.Load();

        Assert.Equal(saved, loaded);
        Assert.DoesNotContain("refresh-secret", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(_path)), StringComparison.Ordinal);
        credentials.Clear();
        Assert.Null(credentials.Load());
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void ADamagedFileFallsBackToTheCredentialBeforeItWhichIsNotPlainOnDiskEither()
    {
        // Real DPAPI: bytes it did not make are what a power loss leaves (ST-182).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var credentials = new DpapiDeviceCredentials(_path);
        var before = new DeviceCredential("refresh-secret-1", "Acme IT", Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        credentials.Save(before);
        credentials.Save(before with { RefreshToken = "refresh-secret-2" });
        Assert.Equal("refresh-secret-2", credentials.Load()!.RefreshToken);
        Assert.DoesNotContain("refresh-secret", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(_path + ".bak")), StringComparison.Ordinal);

        File.WriteAllBytes(_path, new byte[File.ReadAllBytes(_path).Length]);
        Assert.Equal(before, credentials.Load());

        File.WriteAllBytes(_path, []);
        Assert.Equal(before, credentials.Load());
    }

    [Fact]
    public void AFileAnotherProgramHoldsIsNotAnsweredFromTheBackup()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var credentials = new DpapiDeviceCredentials(_path);
        var before = new DeviceCredential("refresh-secret-1", "Acme IT", Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        credentials.Save(before);
        credentials.Save(before with { RefreshToken = "refresh-secret-2" });

        using (File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(credentials.Load());
        }

        Assert.Equal("refresh-secret-2", credentials.Load()!.RefreshToken);
    }

    [Fact]
    public void AnActivationThatCannotRemoveTheEarlierBackupIsNotSaved()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var credentials = new DpapiDeviceCredentials(_path);
        var before = new DeviceCredential("refresh-secret-1", "Acme IT", Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        credentials.Save(before);
        credentials.Save(before);

        using (File.Open(_path + ".bak", FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => credentials.Save(new DeviceCredential("refresh-other", "Other IT", Guid.NewGuid(), DateTimeOffset.UnixEpoch)));
        }

        Assert.Equal(before, credentials.Load());
    }

    public void Dispose()
    {
        foreach (var file in (string[])[_path, _path + ".bak", _path + ".tmp"])
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }
}
