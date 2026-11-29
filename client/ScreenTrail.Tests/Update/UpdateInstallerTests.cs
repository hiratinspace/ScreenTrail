using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Update;
using static ScreenTrail.Tests.Update.TestManifests;

namespace ScreenTrail.Tests.Update;

/// <summary>
/// Install (ST-113): never during a session, and the downloaded package checked again, through the handle
/// Windows Installer is started under, immediately before it is started.
/// </summary>
public sealed class UpdateInstallerTests : IAsyncDisposable
{
    private static readonly Uri StableManifest = new(Feed, "stable/win-x64.json");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));
    private readonly TestSigner _signer = new();
    private readonly FakeFeed _feed = new();
    private readonly FakePublisher _publisher = new();
    private readonly FakeLauncher _launcher = new();
    private readonly TurningFolder _folder;
    private readonly FakePlace _place = new();
    private readonly PublisherIdentity _ours = Identity("CN=ScreenTrail Test, O=ScreenTrail Test, C=US");
    private bool _busy;
    private UpdatePolicy _policy = new(UpdateChannel.Stable, false, TimeSpan.FromHours(24), false);

    public UpdateInstallerTests() => _folder = new TurningFolder(_dir);

    [Fact]
    public async Task AReadyUpdateIsHandedToWindowsInstallerWhileItsFileIsHeldOpen()
    {
        var (updates, installer) = await ReadyAsync();
        var path = updates.Ready!.Path;

        // Another leaf for the same publisher, as next week's Artifact Signing certificate would be.
        _publisher.Answer = Identity("CN=ScreenTrail Test, O=ScreenTrail Test, C=US");

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.True(answer.Ok, answer.Refusal);
        Assert.Equal(path, _launcher.Package);
        Assert.True(installer.Installing);
        Assert.Equal(UpdateState.Installing, updates.Status.State);

        // The handle the signature was checked through is still open while Windows Installer runs, and
        // no session may start meanwhile.
        Assert.NotNull(_publisher.Handle);
        Assert.False(_publisher.Handle!.IsClosed);
        Assert.Equal(1, _holds);

        _launcher.Exit(0);
        await installer.Finished;
        Assert.False(installer.Installing);
        Assert.True(_publisher.Handle.IsClosed);
        Assert.Equal(0, _holds);
    }

    [Fact]
    public async Task AFailedCheckReleasesTheHoldOnNewSessions()
    {
        var (_, installer) = await ReadyAsync();
        _publisher.Answer = Identity("CN=Somebody Else, O=Somebody Else, C=US");

        _ = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, _holds);
        Assert.False(installer.Installing);
    }

    [Fact]
    public async Task NothingIsInstalledWhileASessionIsRecording()
    {
        var (updates, installer) = await ReadyAsync();
        _busy = true;

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Equal(UpdateInstaller.DuringSession, answer.Refusal);
        Assert.Null(_launcher.Package);
        Assert.Equal(UpdateState.Ready, updates.Status.State);
    }

    [Fact]
    public async Task WithNothingReadyNothingIsStarted()
    {
        var updates = Service();
        var installer = Installer(updates);

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateInstaller.NothingReady, answer.Refusal);
        Assert.Null(_launcher.Package);
    }

    [Fact]
    public async Task APackageChangedOnDiskSinceItsDownloadIsRefusedAndRemoved()
    {
        // It sat in a folder of the technician's in between. Anything running as them could have swapped it.
        var (updates, installer) = await ReadyAsync();
        var path = updates.Ready!.Path;
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        bytes[100] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Null(_launcher.Package);
        Assert.Null(_publisher.Handle);
        Assert.False(File.Exists(path));
        Assert.Equal(UpdateState.Refused, updates.Status.State);
        Assert.Null(updates.Ready);
    }

    [Fact]
    public async Task APackageWithAnotherPublisherIsRefused()
    {
        var (updates, installer) = await ReadyAsync();
        _publisher.Answer = Identity("CN=Somebody Else, O=Somebody Else, C=US");

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Null(_launcher.Package);
        Assert.Equal(UpdateState.Refused, updates.Status.State);
    }

    [Fact]
    public async Task APackageWindowsDoesNotAcceptIsRefused()
    {
        var (_, installer) = await ReadyAsync();
        _publisher.Answer = null;

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Null(_launcher.Package);
    }

    [Fact]
    public async Task ADevelopmentBuildInstallsNothing()
    {
        var (_, installer) = await ReadyAsync(developmentBuild: true);
        _publisher.Answer = _ours;

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Null(_launcher.Package);
    }

    [Fact]
    public async Task CancellingTheAdministratorPromptLeavesTheUpdateReady()
    {
        // 1602: the technician (or the administrator they asked) said no at the UAC prompt.
        var (updates, installer) = await ReadyAsync();
        _publisher.Answer = _ours;

        _ = await installer.InstallAsync(TestContext.Current.CancellationToken);
        _launcher.Exit(1602);
        await installer.Finished;

        Assert.False(installer.Installing);
        Assert.Equal(UpdateState.Ready, updates.Status.State);
        Assert.Contains("cancel", updates.Status.Sentence, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(updates.Ready);
    }

    [Fact]
    public async Task ASecondInstallWhileTheFirstRunsIsRefused()
    {
        var (_, installer) = await ReadyAsync();
        _publisher.Answer = _ours;

        Assert.True((await installer.InstallAsync(TestContext.Current.CancellationToken)).Ok);
        var second = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(second.Ok);
        Assert.Equal(1, _launcher.Starts);
        _launcher.Exit(0);
        await installer.Finished;
    }

    [Fact]
    public async Task TheUpdateFolderIsCheckedAgainBeforeThePackageIsOpened()
    {
        // Review finding C-03: the folder was checked when the package was downloaded, maybe days ago.
        // Made a link since then, Install refuses and starts nothing.
        var (_, installer) = await ReadyAsync();
        _publisher.Answer = _ours;
        _folder.Link = true;

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Null(_launcher.Package);
        Assert.Null(_publisher.Handle);
        Assert.Equal(0, _holds);
        Assert.False(installer.Installing);
    }

    public static TheoryData<string, UpdatePolicy> PoliciesThatRuleTheReadyPackageOut() => new()
    {
        { "checks turned off", new UpdatePolicy(UpdateChannel.Stable, false, null, false) },
        { "the channel locked to another one", new UpdatePolicy(UpdateChannel.Pilot, true, TimeSpan.FromHours(24), false) },
        { "the technician's channel changed", new UpdatePolicy(UpdateChannel.Pilot, false, TimeSpan.FromHours(24), false) },
        { "a channel this version does not know", new UpdatePolicy(null, true, TimeSpan.FromHours(24), false, UpdatePolicies.UnknownChannel) },
    };

    [Theory]
    [MemberData(nameof(PoliciesThatRuleTheReadyPackageOut))]
    public async Task APackageThePolicyNowRulesOutIsNotInstalled(string what, UpdatePolicy policy)
    {
        // Review finding C-12: the package was ready under the policy of its check. An admin's change
        // since then is what Install obeys, not that check's.
        var (_, installer) = await ReadyAsync();
        _publisher.Answer = _ours;
        _policy = policy;

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok, what);
        Assert.Null(_launcher.Package);
        Assert.Null(_publisher.Handle);
        Assert.Equal(0, _holds);
        Assert.False(installer.Installing);
    }

    public static TheoryData<string, Func<string, PackagePlace?>> PlacesNotInstalledFrom() => new()
    {
        { "a place Windows cannot say", _ => null },
        { "a link on the way", p => new PackagePlace(p, p, LocalFixedVolume: true, ThroughLink: true) },
        { "a network folder", p => new PackagePlace(p, p, LocalFixedVolume: false, ThroughLink: false) },
        { "another file than the one saved", p => new PackagePlace(p + ".elsewhere", p, LocalFixedVolume: true, ThroughLink: false) },
    };

    [Theory]
    [MemberData(nameof(PlacesNotInstalledFrom))]
    public async Task APackageThatIsNotWhereItWasSavedIsNotStarted(string what, Func<string, PackagePlace?> place)
    {
        // Review finding C-03: the check and the start are bound to the open file, not to a path a link
        // or a network share could answer differently for.
        var (updates, installer) = await ReadyAsync();
        var path = updates.Ready!.Path;
        _publisher.Answer = _ours;
        _place.Answer = place;

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok, what);
        Assert.Equal(UpdateInstaller.PlaceRefused, answer.Refusal);
        Assert.Null(_launcher.Package);
        Assert.Null(_publisher.Handle);
        Assert.Equal(0, _holds);
        Assert.False(File.Exists(path));
        Assert.Equal(UpdateState.Refused, updates.Status.State);
    }

    [Fact]
    public async Task TheSetupProgramIsStartedOnThePathWindowsReportsForTheOpenFile()
    {
        // The same file, in the long form Windows reports for the handle (an 8.3 name in the saved path).
        var (updates, installer) = await ReadyAsync();
        _publisher.Answer = _ours;
        _place.Answer = p => new PackagePlace(p.ToUpperInvariant(), p, LocalFixedVolume: true, ThroughLink: false);

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.True(answer.Ok, answer.Refusal);
        Assert.Equal(updates.Ready!.Path.ToUpperInvariant(), _launcher.Package);
        Assert.Equal(updates.Ready!.Path.ToUpperInvariant(), _publisher.Path);
    }

    public async ValueTask DisposeAsync()
    {
        _signer.Dispose();

        // An install that started holds the package open until its setup program exits, as the product
        // does on purpose. Windows will not delete a file that is open, so the folder is removed only once
        // every installer this test made has finished and closed it (the time limit makes a hang a failure).
        _launcher.Exit(0);
        await Task.WhenAll(_installers.Select(i => i.Finished)).WaitAsync(TimeSpan.FromSeconds(30));
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private async Task<(UpdateService Updates, UpdateInstaller Installer)> ReadyAsync(bool developmentBuild = false)
    {
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), Package);
        var updates = Service();
        Assert.Equal(UpdateState.Ready, (await updates.CheckAsync(TestContext.Current.CancellationToken)).State);
        return (updates, Installer(updates, developmentBuild ? null : _ours));
    }

    private UpdateService Service()
    {
        var trust = Trust(_signer.Public);
        var http = new HttpClient(new EgressGuard(new EgressPolicy(ClientEgress.Settings(null, trust)), _feed));
        return new UpdateService(http, trust, Installed, _folder, () => _policy, () => _busy, signedBuild: true);
    }

    private UpdateInstaller Installer(UpdateService updates) => Installer(updates, _ours);

    private UpdateInstaller Installer(UpdateService updates, PublisherIdentity? running)
    {
        var installer = new UpdateInstaller(updates, _publisher, _launcher, _place, running, _ => Task.FromResult<IDisposable?>(_busy ? null : new Hold(this)));
        _installers.Add(installer);
        return installer;
    }

    /// <summary>Every installer a test made, so that cleanup can wait for any setup program still running.</summary>
    private readonly List<UpdateInstaller> _installers = [];

    /// <summary>How many holds on new sessions are in force: the session machine's answer, counted.</summary>
    private int _holds;

    private sealed class Hold : IDisposable
    {
        private UpdateInstallerTests? _owner;

        public Hold(UpdateInstallerTests owner)
        {
            _owner = owner;
            _owner._holds++;
        }

        public void Dispose()
        {
            if (_owner is { } owner)
            {
                owner._holds--;
                _owner = null;
            }
        }
    }

    private static PublisherIdentity Identity(string subject)
    {
        // A new key every time, as Artifact Signing's rotating leaves have, with the identity-validation
        // usage that makes two of them the same publisher.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(PublisherIdentity.ArtifactSigningOidPrefix + "1.12345.1")], critical: false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return PublisherIdentity.From(certificate, timestamped: true);
    }

    private sealed class FakePublisher : IPackagePublisher
    {
        public PublisherIdentity? Answer { get; set; }

        public SafeFileHandle? Handle { get; private set; }

        public string? Path { get; private set; }

        public PublisherIdentity? Read(string path, SafeFileHandle file)
        {
            Handle = file;
            Path = path;
            return Answer;
        }
    }

    /// <summary>Where Windows would say the open package is: by default exactly where it was saved, on a local disk.</summary>
    private sealed class FakePlace : IPackagePlace
    {
        public Func<string, PackagePlace?> Answer { get; set; } = path => new PackagePlace(path, path, LocalFixedVolume: true, ThroughLink: false);

        public PackagePlace? Read(string path, SafeFileHandle file) => Answer(path);
    }

    /// <summary>The plain folder, which a test can turn into a link after the download.</summary>
    private sealed class TurningFolder(string path) : IUpdateFolder
    {
        private readonly PlainUpdateFolder _plain = new(path);

        public bool Link { get; set; }

        public string Path => _plain.Path;

        public void Prepare()
        {
            _plain.Prepare();
            if (Link)
            {
                throw new IOException("The update folder is a link.");
            }
        }
    }

    private sealed class FakeLauncher : IInstallerLauncher
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Package { get; private set; }

        public int Starts { get; private set; }

        public void Exit(int code) => _exit.TrySetResult(code);

        public Task<int> RunAsync(string package, CancellationToken ct = default)
        {
            Starts++;
            Package = package;
            return _exit.Task;
        }
    }
}
