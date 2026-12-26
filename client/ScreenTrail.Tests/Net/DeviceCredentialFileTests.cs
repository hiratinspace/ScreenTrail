using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenTrail.Core.Install;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Store;
using ScreenTrail.Tests.Sessions;

namespace ScreenTrail.Tests.Net;

/// <summary>
/// The sign-in on disk through a power loss (ST-182): a save can stop between any two steps and the PC
/// still has a credential the backend accepts, and the backup never brings back one that was removed.
/// The protection here is a marker and a flipped byte, so damage is refused the way DPAPI refuses it.
/// </summary>
public sealed class DeviceCredentialFileTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly DeviceCredential First = new("refresh-1", "Acme IT", Guid.Parse("0d9f3c6e-1111-4c1e-9a1e-000000000001"), T0);
    private static readonly DeviceCredential Second = First with { RefreshToken = "refresh-2", LastContactAt = T0.AddHours(1) };
    private static readonly DeviceCredential Third = First with { RefreshToken = "refresh-3", LastContactAt = T0.AddHours(2) };
    private static readonly DeviceCredential Another = new("refresh-other", "Acme IT", Guid.Parse("0d9f3c6e-1111-4c1e-9a1e-000000000002"), T0.AddDays(1));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "screentrail-tests", "cred-" + Guid.NewGuid().ToString("N"));

    private string Main => Path.Combine(_directory, "device.cred");

    private string Backup => Main + ".bak";

    private string Temporary => Main + ".tmp";

    /// <summary>What a power loss can leave: nothing, part of it, the right length of zeros, or something else.</summary>
    public static TheoryData<string> Damage => ["empty", "short", "zeros", "other"];

    [Fact]
    public void ASaveKeepsTheCredentialBeforeItProtectedTheSameWay()
    {
        var file = Store();
        file.Save(First);
        Assert.False(File.Exists(Backup));

        var firstOnDisk = File.ReadAllBytes(Main);
        file.Save(Second);

        Assert.Equal(Second, file.Load());
        Assert.Equal(firstOnDisk, File.ReadAllBytes(Backup));
        Assert.DoesNotContain("refresh-1", File.ReadAllText(Backup), StringComparison.Ordinal);
        Assert.False(File.Exists(Temporary));
    }

    [Theory]
    [MemberData(nameof(Damage))]
    public void ADamagedFileFallsBackToTheOneBeforeIt(string damage)
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);

        Spoil(Main, damage);

        Assert.Equal(First, file.Load());
        Assert.Equal(First, Store().Load());
    }

    [Theory]
    [MemberData(nameof(Damage))]
    public void AReadableFileWinsWhateverTheBackupIs(string damage)
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);

        Assert.Equal(Second, file.Load());
        Spoil(Backup, damage);
        Assert.Equal(Second, file.Load());
        File.Delete(Backup);
        Assert.Equal(Second, file.Load());
    }

    [Fact]
    public void TwoDamagedFilesAreNoCredential()
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);
        Spoil(Main, "zeros");
        Spoil(Backup, "short");

        Assert.Null(file.Load());
    }

    [Theory]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.BackupSettled), "refresh-2")]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.NewFileFlushed), "refresh-2")]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.Replaced), "refresh-3")]
    public void APowerLossBetweenAnyTwoStepsLeavesACredential(string last, string expected)
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);

        Assert.Throws<PowerLoss>(() => Store(reached: step => Stop(step, last)).Save(Third));

        Assert.Equal(expected, Store().Load()!.RefreshToken);
        Assert.Equal("refresh-2", Unsealed(Backup).RefreshToken); // The one the backend still accepts, on either side.

        Store().Save(Third);
        Assert.Equal(Third, Store().Load());
    }

    [Theory]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.BackupSettled))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.NewFileFlushed))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.Replaced))]
    public void APowerLossWhileRecoveringNeverCostsTheGoodBackup(string last)
    {
        // The main file is already damaged, so the backup is the only credential there is until the save
        // that mends it has finished.
        var file = Store();
        file.Save(First);
        file.Save(Second);
        Spoil(Main, "zeros");

        Assert.Throws<PowerLoss>(() => Store(reached: step => Stop(step, last)).Save(Third));

        Assert.Equal(First, Unsealed(Backup));
        Assert.Equal(last == nameof(DeviceCredentialFile.SaveStep.Replaced) ? Third : First, Store().Load());
    }

    [Fact]
    public void ABackupCutShortLeavesTheMainFileInUse()
    {
        var file = Store();
        file.Save(First);
        Assert.Throws<PowerLoss>(() => Store(reached: step => Stop(step, nameof(DeviceCredentialFile.SaveStep.BackupSettled))).Save(Second));
        Spoil(Backup, "short");

        Assert.Equal(First, Store().Load());
    }

    [Theory]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.BackupSettled))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.NewFileFlushed))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.Replaced))]
    public void AnotherActivationsBackupIsGoneBeforeAnythingIsWritten(string last)
    {
        // Moving to another company, device or person: whatever happens to the new file, the PC never
        // goes back to the earlier activation's backup.
        var file = Store();
        file.Save(First);
        file.Save(Second);

        Assert.Throws<PowerLoss>(() => Store(reached: step => Stop(step, last)).Save(Another));

        Assert.False(File.Exists(Backup));
        Spoil(Main, "zeros");
        Assert.Null(Store().Load());
    }

    [Fact]
    public void AnActivationOverADamagedFileDoesNotKeepTheEarlierBackup()
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);
        Spoil(Main, "other");

        file.Save(Another);

        Assert.Equal(Another, file.Load());
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void TheSameDeviceUnderAnotherCompanysNameIsAnotherActivation()
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);

        file.Save(Second with { TenantName = "Other IT" });

        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void AFileSomebodyRemovedIsNotBroughtBackAndTakesItsBackupWithIt()
    {
        // Deleting device.cred is how the development notes sign a PC out, and a save never leaves the
        // file missing. So missing means removed, and the backup goes too (INV-12).
        var file = Store();
        file.Save(First);
        file.Save(Second);
        File.Delete(Main);

        Assert.Null(file.Load());
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void AnActivationAfterTheFileWasRemovedStartsWithoutTheEarlierBackup()
    {
        // Even the same device's: nobody has asked for the credential between the removal and the save.
        var file = Store();
        file.Save(First);
        file.Save(Second);
        File.Delete(Main);

        file.Save(Third);

        Assert.False(File.Exists(Backup));
        Assert.Equal(Third, file.Load());
    }

    [Fact]
    public void ClearingRemovesAllThree()
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);
        File.Copy(Main, Temporary);

        file.Clear();

        Assert.Empty(Directory.GetFileSystemEntries(_directory));
        Assert.Null(file.Load());
        file.Clear(); // Nothing there is nothing to do.
    }

    [Fact]
    public void ABackupThatWillNotGoIsReportedAndStillNeverUsed()
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);
        File.Delete(Main);
        using (Refusing(Backup, _directory, UnixFileMode.UserRead | UnixFileMode.UserExecute))
        {
            Assert.ThrowsAny<Exception>(file.Clear);
            Assert.True(File.Exists(Backup));
            Assert.Null(file.Load());
        }
    }

    [Fact]
    public void AFileThatCannotBeOpenedNowIsNotAnsweredFromTheBackup()
    {
        // Another program holding the file is not damage. The backup's token may be one the backend has
        // retired, and presenting it could cost the PC its access.
        var file = Store();
        file.Save(First);
        file.Save(Second);

        using (File.Open(Main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(file.Load());
            Assert.True(File.Exists(Backup));
        }

        Assert.Equal(Second, file.Load());
    }

    [Fact]
    public void ABackupThatCannotBeWrittenDoesNotStopTheSave()
    {
        var file = Store();
        file.Save(First);
        file.Save(Second);
        var kept = File.ReadAllBytes(Backup);

        using (Refusing(Backup, Backup, UnixFileMode.UserRead))
        {
            file.Save(Third);
        }

        Assert.Equal(Third, file.Load());
        Assert.Equal(kept, File.ReadAllBytes(Backup));
    }

    /// <summary>
    /// Has the system refuse to change or delete <paramref name="file"/> until disposed: on Windows another
    /// program holds it, elsewhere the permissions of <paramref name="guarded"/> say so.
    /// </summary>
    private static IDisposable Refusing(string file, string guarded, UnixFileMode mode) =>
        OperatingSystem.IsWindows() ? File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read) : new ModeFor(guarded, mode);

    private sealed class ModeFor : IDisposable
    {
        private readonly string _path;
        private readonly UnixFileMode _before;

        public ModeFor(string path, UnixFileMode mode)
        {
            _path = path;
            _before = OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(path);
            Mode(path, mode);
        }

        public void Dispose() => Mode(_path, _before);
    }

    [Fact]
    public void ProtectionThatFailsForAMomentIsNotTakenForDamage()
    {
        // Windows refuses the first read and then recovers: the main file opens after all, so it wins.
        Store().Save(First);
        Store().Save(Second);
        var refusals = 1;
        var file = new DeviceCredentialFile(Main, Seal, bytes => refusals-- > 0 ? throw new CryptographicException("not now") : Unseal(bytes));

        Assert.Equal(Second, file.Load());
    }

    [Fact]
    public void DeleteEverythingLeavesNoCredentialEvenWhenItStopsAfterAnyFile()
    {
        // The sweep removes one file at a time, in the eraser's order. Wherever it stops, what is left is
        // either the whole credential, still owed and blocking the start, or nothing that can be read.
        var names = InstalledFootprint.Secrets.Where(name => name.StartsWith("device.cred", StringComparison.Ordinal)).ToList();
        Assert.Equal(["device.cred", "device.cred.bak", "device.cred.tmp"], names);
        for (var gone = 1; gone <= names.Count; gone++)
        {
            var file = Store();
            file.Save(First);
            file.Save(Second);
            File.Copy(Main, Temporary, overwrite: true);
            foreach (var name in names.Take(gone))
            {
                File.Delete(Path.Combine(_directory, name));
            }

            Assert.Null(Store().Load());
        }
    }

    [Fact]
    public async Task DeleteEverythingThroughTheSessionRemovesTheBackupAndTheSweepFindsNothing()
    {
        var backend = new RotatingBackend("refresh-1");
        var session = Session(backend, First);
        Assert.True(await session.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Backup));

        LocalDataEraser.MarkPending(_directory);
        session.Erase();

        Assert.False(File.Exists(Main));
        Assert.False(File.Exists(Backup));
        var result = LocalDataEraser.EraseIfPending(_directory);
        Assert.True(result!.Complete);
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
        Assert.False(Session(backend, stored: null).Activated);
    }

    [Theory]
    [MemberData(nameof(Damage))]
    public async Task APcWhoseFileWasDamagedSignsInWithTheOneBeforeItAndMendsTheFile(string damage)
    {
        // The save of refresh-3 was damaged before refresh-3 was ever used, so the backend still takes
        // refresh-2, which is what the backup holds.
        var backend = new RotatingBackend("refresh-1");
        var time = new ManualTime(T0);
        var session = Session(backend, First, time);
        Assert.True(await session.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.True(await session.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal("refresh-3", Store().Load()!.RefreshToken);
        Spoil(Main, damage);

        var restarted = Session(backend, stored: null, time);
        Assert.True(restarted.Activated);
        Assert.True(await restarted.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.False(restarted.Revoked);
        Assert.Equal(["refresh-1", "refresh-2", "refresh-2"], backend.Presented);
        Assert.Equal("refresh-4", Unsealed(Main).RefreshToken);
        Assert.True(await restarted.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.False(backend.SawARetiredToken);
    }

    [Theory]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.BackupSettled))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.NewFileFlushed))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.Replaced))]
    public async Task ASaveCutShortDuringARenewalNeverPresentsATokenTheBackendHasRetired(string last)
    {
        var backend = new RotatingBackend("refresh-1");
        Store().Save(First);
        for (var round = 0; round < 4; round++)
        {
            var interrupted = new DeviceSession(Client(backend), Store(reached: step => Stop(step, last)), time: new ManualTime(T0));
            await Assert.ThrowsAsync<PowerLoss>(() => interrupted.RefreshAsync(TestContext.Current.CancellationToken));
            var restarted = Session(backend, stored: null);
            Assert.True(await restarted.RefreshAsync(TestContext.Current.CancellationToken));
        }

        Assert.False(backend.SawARetiredToken);
    }

    [Fact]
    public async Task ABackendThatKeepsOneTokenIsUnchanged()
    {
        // No new token in the answer: both files hold the same one, with the date of the last contact.
        var backend = new RotatingBackend("refresh-1") { Replaces = false };
        var session = Session(backend, First);
        Assert.True(await session.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.True(await session.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal("refresh-1", Unsealed(Main).RefreshToken);
        Assert.Equal("refresh-1", Unsealed(Backup).RefreshToken);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static void Mode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    private static void Stop(DeviceCredentialFile.SaveStep step, string last)
    {
        if (step.ToString() == last)
        {
            throw new PowerLoss();
        }
    }

    private DeviceCredentialFile Store(Action<DeviceCredentialFile.SaveStep>? reached = null) => new(Main, Seal, Unseal, reached);

    private DeviceSession Session(RotatingBackend backend, DeviceCredential? stored, TimeProvider? time = null)
    {
        var store = Store();
        if (stored is not null)
        {
            store.Save(stored);
        }

        return new DeviceSession(Client(backend), store, time: time ?? new ManualTime(T0));
    }

    private static HttpClient Client(HttpMessageHandler backend) => new(backend) { BaseAddress = new Uri("https://api.screentrail.example/") };

    private static DeviceCredential Unsealed(string path) => JsonSerializer.Deserialize<DeviceCredential>(Unseal(File.ReadAllBytes(path)))!;

    private static void Spoil(string path, string damage)
    {
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, damage switch
        {
            "empty" => [],
            "short" => bytes[..(bytes.Length / 2)],
            "zeros" => new byte[bytes.Length],
            _ => "{\"RefreshToken\":\"planted\"}"u8.ToArray(),
        });
    }

    private static byte[] Seal(byte[] plain) => [.. SHA256.HashData(plain), .. plain.Select(b => (byte)(b ^ 0x5A))];

    private static byte[] Unseal(byte[] contents)
    {
        if (contents.Length >= 32)
        {
            var plain = contents[32..].Select(b => (byte)(b ^ 0x5A)).ToArray();
            if (SHA256.HashData(plain).AsSpan().SequenceEqual(contents.AsSpan(0, 32)))
            {
                return plain;
            }
        }

        throw new CryptographicException("The data is invalid.");
    }

    private sealed class PowerLoss : Exception;

    /// <summary>
    /// Replaces the token at each exchange, as the backend does: the one presented stays good until the
    /// new one has been presented, and everything older is retired.
    /// </summary>
    private sealed class RotatingBackend(string first) : HttpMessageHandler
    {
        private readonly HashSet<string> _pending = [];
        private readonly HashSet<string> _retired = [];
        private string _current = first;
        private int _issued = 1;

        public bool Replaces { get; init; } = true;

        public List<string> Presented { get; } = [];

        public bool SawARetiredToken { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            var token = body.GetProperty("refreshToken").GetString()!;
            Presented.Add(token);
            if (_retired.Contains(token))
            {
                SawARetiredToken = true;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (_pending.Remove(token))
            {
                _ = _retired.Add(_current);
                _retired.UnionWith(_pending);
                _pending.Clear();
                _current = token;
            }
            else if (token != _current)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            string? next = null;
            if (Replaces)
            {
                next = $"refresh-{++_issued}";
                _ = _pending.Add(next);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { accessToken = "access", expiresAt = T0.AddHours(1), refreshToken = next }, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            };
        }
    }
}
