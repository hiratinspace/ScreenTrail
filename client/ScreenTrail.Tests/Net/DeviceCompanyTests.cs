using System.Net;
using System.Security.Cryptography;
using System.Text;
using ScreenTrail.Core.Install;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Tests.Sessions;

namespace ScreenTrail.Tests.Net;

/// <summary>
/// Which company a PC belongs to, kept beside its sign-in (ST-198): a PC whose sign-in is lost still knows,
/// so only that company's code activates it, and Delete everything is what makes it nobody's again.
/// </summary>
public sealed class DeviceCompanyTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Acme = Guid.Parse("0d9f3c6e-2222-4c1e-9a1e-000000000001");
    private static readonly Guid Other = Guid.Parse("0d9f3c6e-2222-4c1e-9a1e-000000000002");
    private static readonly DeviceCredential First = new("refresh-1", "Acme IT", Guid.Parse("0d9f3c6e-1111-4c1e-9a1e-000000000001"), T0, Acme);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "screentrail-tests", "company-" + Guid.NewGuid().ToString("N"));
    private readonly Answers _backend = new();

    private string Main => Path.Combine(_directory, "device.cred");

    private string Company => Path.Combine(_directory, DeviceCredentialFile.CompanyFileName);

    public static TheoryData<string> Loss => ["missing", "damaged"];

    [Theory]
    [MemberData(nameof(Loss))]
    public async Task APcWhoseSignInIsLostTakesOnlyItsOwnCompanysCode(string loss)
    {
        Store().Save(First);
        Lose(loss);
        var session = Session();

        Assert.True(session.Activated); // It has a company; the policy that applies meanwhile is a company's (ST-192).
        Assert.Null(session.CurrentToken);
        Assert.Equal(DraftsWaitReasons.NotActivated, session.DraftsWait);
        Assert.Equal("This PC was activated with Acme IT, but its sign-in cannot be read. Ask your ScreenTrail admin for a new invite and enter its code.", session.Standing);
        Assert.Equal(0, session.DaysOffline);
        Assert.False(session.BeyondGrace);
        Assert.False(await session.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, _backend.Asked);
        Assert.False(session.Revoked);

        var before = Contents();
        _backend.Reply = DeviceSessionTests.Activated("Other IT", "refresh-2", DeviceSessionTests.AccessTokenOf(Other));
        var refused = await session.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);
        Assert.StartsWith("This code is for Other IT, but this PC was activated with Acme IT, so nothing was changed.", refused.Refusal, StringComparison.Ordinal);
        Assert.Equal(before, Contents());

        _backend.Reply = DeviceSessionTests.Activated("Acme IT", "refresh-3", DeviceSessionTests.AccessTokenOf(Acme));
        var answer = await session.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken);
        Assert.True(answer.Ok, answer.Refusal);
        Assert.NotNull(session.CurrentToken);
        Assert.Null(session.DraftsWait);
        Assert.Equal("refresh-3", Store().Load()!.RefreshToken);
    }

    [Theory]
    [MemberData(nameof(Loss))]
    public async Task TheCardAsksForACodeAndClaimsNoActivation(string loss)
    {
        Store().Save(First);
        Lose(loss);

        var reported = Assert.IsType<DeviceReported>(await new DeviceCommands(Session()).ReplyToAsync(new GetDeviceCommand { RequestId = 1 }, TestContext.Current.CancellationToken));

        Assert.False(reported.Activated);
        Assert.False(reported.Revoked);
        Assert.Null(reported.DeviceId);
        Assert.Equal("Acme IT", reported.TenantName);
        Assert.Contains("its sign-in cannot be read", reported.Standing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APcWithNoRecordAndNoSignInTakesAnyCode()
    {
        var session = Session();
        Assert.False(session.Activated);
        Assert.Equal("Not activated. Enter the code from your invite.", session.Standing);
        _backend.Reply = DeviceSessionTests.Activated("Other IT", "refresh-2", DeviceSessionTests.AccessTokenOf(Other));

        Assert.True((await session.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken)).Ok);

        Assert.Contains(Other.ToString(), File.ReadAllText(Company), StringComparison.Ordinal);
        Assert.DoesNotContain("refresh-2", File.ReadAllText(Company), StringComparison.Ordinal);
        Assert.Equal("Other IT", session.TenantName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"TenantId\":\"0d9f3c6e")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"TenantId\":\"00000000-0000-0000-0000-000000000000\",\"TenantName\":\"Acme IT\"}")]
    public async Task ADamagedRecordAndNoSignInSpendsNoCodeAndDeleteEverythingIsTheWayOn(string contents)
    {
        Store().Save(First);
        File.Delete(Main);
        File.WriteAllText(Company, contents);
        var session = Session();

        Assert.Equal("This PC was activated before, but its sign-in cannot be read, nor which company it is with. To activate it again, first choose Delete everything in Settings, Privacy.", session.Standing);
        Assert.Null(session.TenantName);
        var answer = await session.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken);
        Assert.False(answer.Ok);
        Assert.StartsWith("This PC cannot tell whether the code is from the company it was activated with", answer.Refusal, StringComparison.Ordinal);
        Assert.Equal(0, _backend.Asked);

        LocalDataEraser.MarkPending(_directory);
        session.Erase();
        Assert.True(LocalDataEraser.EraseIfPending(_directory)!.Complete);
        await APcWithNoRecordAndNoSignInTakesAnyCode();
    }

    [Fact]
    public void ADamagedRecordBesideAGoodSignInIsWrittenAgainAtTheNextSave()
    {
        Store().Save(First);
        var good = File.ReadAllBytes(Company);
        File.WriteAllText(Company, "zeros");

        Assert.Equal(First, Store().Load());
        Store().Save(First with { RefreshToken = "refresh-2" });

        Assert.Equal(good, File.ReadAllBytes(Company));
    }

    [Fact]
    public void ASaveThatChangesNothingAboutTheCompanyLeavesItsRecordAlone()
    {
        Store().Save(First);
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Company, written);

        Store().Save(First with { RefreshToken = "refresh-2" });
        Assert.Equal(written, File.GetLastWriteTimeUtc(Company));

        Store().Save(First with { RefreshToken = "refresh-3", TenantName = "Acme Group" });
        Assert.Contains("Acme Group", File.ReadAllText(Company), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASignInThatLearnsTheIdWritesTheRecord()
    {
        Store().Save(First with { TenantId = null });
        Assert.False(File.Exists(Company));
        _backend.Reply = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"accessToken\":\"{DeviceSessionTests.AccessTokenOf(Acme)}\",\"expiresAt\":\"{T0.AddHours(1):O}\"}}", Encoding.UTF8, "application/json"),
        };

        Assert.True(await Session().RefreshAsync(TestContext.Current.CancellationToken));

        File.Delete(Main);
        Assert.Equal(Acme, Store().Load()!.TenantId);
    }

    [Fact]
    public void TheSignInBeforeTheIdWasLearnedGetsItFromTheRecord()
    {
        Store().Save(First with { TenantId = null });
        Store().Save(First with { RefreshToken = "refresh-2" });
        File.WriteAllText(Main, "damage");

        Assert.Equal(First, Store().Load());
    }

    [Theory]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.CompanyRecorded))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.BackupSettled))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.NewFileFlushed))]
    public async Task AFirstActivationCutShortLeavesThePcWithTheCompanyThatActivatedIt(string last)
    {
        // The company is recorded first. The backend has activated the PC for it and the code is used, so
        // the way on is another code of that company, which is what the card says.
        _backend.Reply = DeviceSessionTests.Activated("Acme IT", "refresh-1", DeviceSessionTests.AccessTokenOf(Acme));
        var interrupted = new DeviceSession(Client(), Store(step => Stop(step, last)), time: new ManualTime(T0));
        await Assert.ThrowsAsync<PowerLoss>(() => interrupted.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken));

        Assert.True(Store().Load()!.SignInLost);
        await RefusesOtherAndTakesAcmeAsync();
    }

    [Theory]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.CompanyRecorded))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.BackupSettled))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.NewFileFlushed))]
    [InlineData(nameof(DeviceCredentialFile.SaveStep.Replaced))]
    public void NoStepOfASaveLeavesASignInWithoutItsCompanysRecord(string last)
    {
        Assert.Throws<PowerLoss>(() => Store(step => Stop(step, last)).Save(First));

        Assert.True(File.Exists(Company));
        Assert.Equal(Acme, Store().Load()!.TenantId);
    }

    [Fact]
    public async Task ARecordThatCannotBeWrittenDoesNotCostTheActivation()
    {
        // Something is in the record's place. The code is used by now, so the sign-in is saved all the
        // same, and the record is tried again at each later save.
        Directory.CreateDirectory(Company);
        Store().Save(First);
        Assert.Equal(First, Store().Load());

        Directory.Delete(Company);
        Store().Save(First with { RefreshToken = "refresh-2" });
        Assert.True(File.Exists(Company));
        File.Delete(Main);
        await RefusesOtherAndTakesAcmeAsync();
    }

    [Fact]
    public async Task ARecordAnotherProgramHoldsIsNotTakenForNoRecord()
    {
        Store().Save(First);
        File.Delete(Main);

        using (File.Open(Company, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var answer = await Session().ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken);
            Assert.False(answer.Ok);
            Assert.Equal(0, _backend.Asked);
        }

        await RefusesOtherAndTakesAcmeAsync();
    }

    [Fact]
    public async Task DeleteEverythingStoppedAnywhereIsFinishedBeforeACodeIsTaken()
    {
        // Erase removes the sign-in first and the record last. The erasure is owed from before the first
        // file went, and the service finishes it before it reads any of this.
        string[] order = ["device.cred", "device.cred.bak", "device.cred.tmp", DeviceCredentialFile.CompanyFileName + ".tmp", DeviceCredentialFile.CompanyFileName];
        for (var gone = 0; gone <= order.Length; gone++)
        {
            Store().Save(First);
            Store().Save(First with { RefreshToken = "refresh-2" });
            LocalDataEraser.MarkPending(_directory);
            foreach (var name in order.Take(gone))
            {
                File.Delete(Path.Combine(_directory, name));
            }

            // Before the next start finishes it, what is left still knows the company, or is nothing.
            Assert.Equal(gone < order.Length ? Acme : null, Store().Load()?.TenantId);
            Assert.True(LocalDataEraser.EraseIfPending(_directory)!.Complete);
            Assert.Empty(Directory.GetFileSystemEntries(_directory));
            Assert.Null(Store().Load());
        }

        await APcWithNoRecordAndNoSignInTakesAnyCode();
    }

    [Fact]
    public void ClearingRemovesTheRecordAndWhatAnInterruptedSaveLeft()
    {
        Store().Save(First);
        File.WriteAllText(Company + ".tmp", "half");

        Store().Clear();

        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public void ARecordAnUnfinishedErasureStillOwesIsWrittenAgainAtTheNextSignIn()
    {
        // The record would not go, so the marker owes it by name and the service starts. Activated again
        // meanwhile, the next start removes the record and the next sign-in writes it.
        Store().Save(First);
        File.WriteAllText(Path.Combine(_directory, LocalDataEraser.PendingMarker), DeviceCredentialFile.CompanyFileName + "\nend\n");
        Assert.False(LocalDataEraser.BlocksStart(_directory));

        Assert.True(LocalDataEraser.EraseIfPending(_directory)!.Complete);
        Assert.Equal(First, Store().Load());
        Assert.False(File.Exists(Company));
        Store().Save(First with { RefreshToken = "refresh-2" });
        Assert.True(File.Exists(Company));
    }

    [Theory]
    [MemberData(nameof(Loss))]
    public void ADevelopmentBuildUsesTheEnvironmentsTokenWhenItsSignInIsGone(string loss)
    {
        // The demo's way back to the development token: delete device.cred and start again.
        Store().Save(First);
        Lose(loss);
        var session = new DeviceSession(Client(), Store(), () => "env-token", new ManualTime(T0));

        Assert.Equal("env-token", session.CurrentToken);
        Assert.Null(session.DraftsWait);
        Assert.Equal("Enrolled from the environment (development).", session.Standing);
    }

    [Fact]
    public void TheUninstallRemovesTheRecordForATechnicianWhoIsNotSignedInToo()
    {
        Assert.Contains(DeviceCredentialFile.CompanyFileName, InstalledFootprint.Secrets);
        Assert.Contains(DeviceCredentialFile.CompanyFileName + DeviceCredentialFile.TemporarySuffix, InstalledFootprint.Secrets);
    }

    public void Dispose()
    {
        _backend.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private async Task RefusesOtherAndTakesAcmeAsync()
    {
        var session = Session();
        _backend.Reply = DeviceSessionTests.Activated("Other IT", "refresh-8", DeviceSessionTests.AccessTokenOf(Other));
        Assert.False((await session.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken)).Ok);
        _backend.Reply = DeviceSessionTests.Activated("Acme IT", "refresh-9", DeviceSessionTests.AccessTokenOf(Acme));
        var answer = await session.ActivateAsync("code", "TECH-LAPTOP", TestContext.Current.CancellationToken);
        Assert.True(answer.Ok, answer.Refusal);
        Assert.Equal("refresh-9", Store().Load()!.RefreshToken);
    }

    private void Lose(string how)
    {
        if (how == "missing")
        {
            File.Delete(Main);
        }
        else
        {
            File.WriteAllText(Main, "damage");
        }
    }

    private SortedDictionary<string, string> Contents() => new(
        new DirectoryInfo(_directory).GetFiles().ToDictionary(f => f.Name, f => Convert.ToHexString(File.ReadAllBytes(f.FullName))),
        StringComparer.Ordinal);

    private static void Stop(DeviceCredentialFile.SaveStep step, string last)
    {
        if (step.ToString() == last)
        {
            throw new PowerLoss();
        }
    }

    private DeviceCredentialFile Store(Action<DeviceCredentialFile.SaveStep>? reached = null) => new(Main, Seal, Unseal, reached);

    private DeviceSession Session() => new(Client(), Store(), time: new ManualTime(T0));

    private HttpClient Client() => new(_backend, disposeHandler: false) { BaseAddress = new Uri("https://api.screentrail.example/") };

    /// <summary>Bytes this did not make are refused, the way DPAPI refuses them.</summary>
    private static byte[] Seal(byte[] plain) => [0x53, .. plain];

    private static byte[] Unseal(byte[] contents) =>
        contents is [0x53, .. var plain] ? plain : throw new CryptographicException("The data is invalid.");

    private sealed class Answers : HttpMessageHandler
    {
        public HttpResponseMessage? Reply { get; set; }

        public int Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(Reply ?? new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class PowerLoss : Exception;
}
