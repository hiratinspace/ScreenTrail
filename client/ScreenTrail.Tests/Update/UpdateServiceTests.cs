using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Update;
using static ScreenTrail.Tests.Update.TestManifests;

namespace ScreenTrail.Tests.Update;

/// <summary>
/// The check and the background download (ST-113 AC1, AC2), through the real egress guard: what is sent,
/// when nothing is, what is believed and what is logged.
/// </summary>
public sealed class UpdateServiceTests : IDisposable
{
    private static readonly Uri Backend = new("https://api.screentrail.example/");
    private static readonly Uri StableManifest = new(Feed, "stable/win-x64.json");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));
    private readonly TestSigner _signer = new();
    private readonly FakeFeed _feed = new();
    private readonly ListLogger _log = new();
    private bool _busy;
    private UpdatePolicy _policy = new(UpdateChannel.Stable, false, TimeSpan.FromHours(24), false);

    [Fact]
    public async Task AnUnconfiguredBuildMakesNoRequestAtAll()
    {
        var updates = Service(trust: UpdateTrust.None);

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.NotConfigured, status.State);
        Assert.Empty(_feed.Requests);
    }

    [Fact]
    public async Task ABuildNobodySignedMakesNoRequestAtAll()
    {
        var updates = Service(signed: false);

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.DevelopmentBuild, status.State);
        Assert.Empty(_feed.Requests);
    }

    [Fact]
    public async Task AnAdminWhoTurnedChecksOffGetsNoRequest()
    {
        _policy = _policy with { Every = null };

        var status = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Off, status.State);
        Assert.Empty(_feed.Requests);
    }

    [Fact]
    public async Task ACheckIsOneBareGetForTheChannelsManifestUnderItsOwnPurpose()
    {
        // No credential, no cookie, no device, tenant or version, no body: the channel and the architecture
        // in the path are all the feed learns.
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload("0.1.10")));

        var status = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.UpToDate, status.State);
        var request = Assert.Single(_feed.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(StableManifest.AbsoluteUri, request.Url);
        Assert.Equal(EgressPurpose.UpdateCheck, request.Purpose);
        Assert.Empty(request.Headers);
        Assert.False(request.HasBody);
    }

    [Fact]
    public async Task ThePilotChannelAsksForThePilotManifest()
    {
        _policy = _policy with { Channel = UpdateChannel.Pilot };

        _ = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new Uri(Feed, "pilot/win-x64.json").AbsoluteUri, Assert.Single(_feed.Requests).Url);
    }

    [Fact]
    public async Task UnderLocalOnlyTheGuardStopsTheCheckAndNothingLeaves()
    {
        var updates = Service(localOnly: true);

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Blocked, status.State);
        Assert.Contains("Local-only", status.Sentence, StringComparison.Ordinal);
        Assert.Empty(_feed.Requests);
    }

    [Fact]
    public async Task ANewerReleaseIsDownloadedInTheBackgroundAndHeldReady()
    {
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), Package);
        var updates = Service();

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Ready, status.State);
        Assert.Equal("0.1.20", status.AvailableVersion);
        Assert.Equal([StableManifest.AbsoluteUri, PackageUrl().AbsoluteUri], _feed.Urls);
        var download = _feed.Requests[1];
        Assert.Equal(EgressPurpose.UpdateCheck, download.Purpose);
        Assert.Empty(download.Headers);
        var ready = updates.Ready!;
        Assert.StartsWith(_dir, ready.Path, StringComparison.Ordinal);
        Assert.Equal(Package, await File.ReadAllBytesAsync(ready.Path, TestContext.Current.CancellationToken));
        Assert.Equal([Path.GetFileName(ready.Path)], Directory.GetFiles(_dir, "ScreenTrail-*").Select(Path.GetFileName));
    }

    [Fact]
    public async Task AReleaseIsKeptAsTheSetupProgramItIsInstalledWith()
    {
        // Review finding C-01, DEC-05: an update is ScreenTrail-Setup.exe. Its engine copies the package
        // into the administrators-only Package Cache before Windows Installer reads it, so a later repair
        // goes back to that copy and never to the technician's own folder.
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), Package);
        var updates = Service();

        Assert.Equal(UpdateState.Ready, (await updates.CheckAsync(TestContext.Current.CancellationToken)).State);
        Assert.Equal("ScreenTrail-Setup-0.1.20.exe", Path.GetFileName(updates.Ready!.Path));
    }

    [Fact]
    public async Task WhileASessionIsRecordingNothingIsDownloaded()
    {
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), Package);
        _busy = true;
        var updates = Service();

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Available, status.State);
        Assert.Equal([StableManifest.AbsoluteUri], _feed.Urls);
        Assert.Null(updates.Ready);

        _busy = false;
        var after = await updates.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UpdateState.Ready, after.State);
    }

    [Fact]
    public async Task AManifestWhoseSignatureDoesNotVerifyIsRefusedAndLogged()
    {
        // AC2: "signature mismatch rejected and logged".
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload(), sign: _ => new byte[64])).Answer(PackageUrl(), Package);
        var updates = Service();

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Refused, status.State);
        Assert.Null(updates.Ready);
        Assert.Equal([StableManifest.AbsoluteUri], _feed.Urls);
        var line = Assert.Single(_log.Lines, l => l.Level == LogLevel.Warning);
        Assert.Contains("signature", line.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APackageThatIsNotTheOneTheManifestDescribesIsRefusedDeletedAndLogged()
    {
        var other = (byte[])Package.Clone();
        other[^1] ^= 0xFF;
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), other);
        var updates = Service();

        var status = await updates.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Refused, status.State);
        Assert.Null(updates.Ready);
        Assert.Empty(Directory.GetFiles(_dir, "ScreenTrail-*"));
        Assert.Contains(_log.Lines, l => l.Level == LogLevel.Warning && l.Text.Contains("SHA-256", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APackageLongerThanItsManifestSaysIsRefused()
    {
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), [.. Package, .. new byte[1024]]);

        var status = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Refused, status.State);
        Assert.Empty(Directory.GetFiles(_dir, "ScreenTrail-*"));
    }

    [Fact]
    public async Task AnOldManifestReplayedAfterANewerOneIsRefused()
    {
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload("0.1.30"))).Answer(PackageUrl("0.1.30"), Package);
        var updates = Service();
        _ = await updates.CheckAsync(TestContext.Current.CancellationToken);

        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload("0.1.20")));
        var replayed = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Refused, replayed.State);
    }

    [Fact]
    public async Task AFeedThatDoesNotAnswerIsAFailureToTryAgainNotARefusal()
    {
        var status = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Failed, status.State);
    }

    [Fact]
    public async Task APolicyHeldByLocalOnlyAsksNothingEvenWhereTheGuardWouldLetItOut()
    {
        // DEC-03: before the fetch, local-only in the cache or the technician's own setting holds every
        // check, the admin's exception included.
        _policy = _policy with { HeldByLocalOnly = true };

        var status = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Blocked, status.State);
        Assert.Contains("Local-only", status.Sentence, StringComparison.Ordinal);
        Assert.Empty(_feed.Requests);
    }

    [Fact]
    public async Task ADownloadThatStopsSendingIsGivenUpAndTheCheckEnds()
    {
        // Review finding C-08 (c): a package host that sends headers and then nothing would otherwise
        // keep the download, and the check's lock Install waits on, for as long as it liked.
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream(Package[..1000])),
        });
        var time = new TickingTime(DateTimeOffset.UtcNow);
        var updates = Service(time: time);

        var check = updates.CheckAsync(TestContext.Current.CancellationToken);
        await Seen(updates, s => s.State == UpdateState.Downloading);
        for (var i = 0; i < 1500 && !check.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var status = await check.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(UpdateState.Failed, status.State);
        Assert.Null(updates.Ready);
    }

    [Fact]
    public async Task AnOversizedRecordOfReleasesSeenIsIgnored()
    {
        // Review finding C-08 (b): the record is a few dozen bytes. One far larger is not ours, and is
        // not read whole at every check; ignoring it costs only what deleting it would.
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "seen.json"), "{\"stable\":\"0.1.25\"}" + new string(' ', 1024 * 1024), TestContext.Current.CancellationToken);
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload())).Answer(PackageUrl(), Package);

        var status = await Service().CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Ready, status.State);
        Assert.True(new FileInfo(Path.Combine(_dir, "seen.json")).Length < 4096, "the record is written again, small");
    }

    [Fact]
    public void WithNoBackendTheUpdateLoopDoesNotTakeTheCachedPolicyAsTheTenants()
    {
        // Review finding C-08 (a): with no backend there is no fetch, so the cached policy (a file the
        // technician can edit) is never taken as fetched; the update loop runs under the defaults with
        // every stricter cached field kept (UpdatePolicies.BeforeFetch).
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "client", "ScreenTrail.sln")))
        {
            directory = directory.Parent;
        }

        var host = File.ReadAllText(Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Not inside the repository."), "client", "ScreenTrail.Service", "Host", "CaptureHost.cs"));
        var call = host[host.IndexOf("UpdatePolicy UpdatePolicyNow() => UpdatePolicies.Now(", StringComparison.Ordinal)..];
        call = call[..call.IndexOf(';', StringComparison.Ordinal)];
        Assert.Contains("backend is not null && policyFetched.Task.IsCompletedSuccessfully", call, StringComparison.Ordinal);
        Assert.DoesNotContain("backend is null ||", call, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhileThePolicyIsAwaitedSettingsSaysSo()
    {
        // Review finding C-13: the technician sees why nothing has been checked yet.
        var updates = Service(time: new TickingTime(DateTimeOffset.UtcNow));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = updates.RunAsync(new TaskCompletionSource().Task, stop.Token);
        await Seen(updates, s => s.State == UpdateState.Waiting && s.Sentence.Contains("waiting for your ScreenTrail admin's policy", StringComparison.Ordinal));

        Assert.Empty(_feed.Requests);
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AfterABoundedWaitForThePolicyTheCheckRuns()
    {
        // Review finding C-13, DEC-03: a machine that cannot fetch its tenant's policy (not enrolled, or
        // started during an outage) still gets updates, under the rules the host's fallback policy sets.
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload("0.1.10")));
        var time = new TickingTime(DateTimeOffset.UtcNow);
        var updates = Service(time: time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var running = updates.RunAsync(new TaskCompletionSource().Task, stop.Token);
        await Seen(updates, s => s.State == UpdateState.Waiting && s.Sentence.Contains("admin's policy", StringComparison.Ordinal));
        Assert.Empty(_feed.Requests);
        time.Advance(TimeSpan.FromHours(2));
        await Seen(updates, s => s.State == UpdateState.UpToDate);

        Assert.Single(_feed.Requests);
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NothingIsAskedBeforeThisRunHasFetchedTheTenantsPolicy()
    {
        // Until then the policy in force is the cached copy on disk, which the technician can edit, so an
        // update check could otherwise leave under a local-only the tenant had locked (INV-8, INV-11).
        _ = _feed.Answer(StableManifest, Envelope(_signer, Payload("0.1.10")));
        var updates = Service();
        var fetched = new TaskCompletionSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var checkedOnce = new TaskCompletionSource();
        updates.Changed += status =>
        {
            if (status.State == UpdateState.UpToDate)
            {
                checkedOnce.TrySetResult();
            }
        };

        var running = updates.RunAsync(fetched.Task, stop.Token);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Empty(_feed.Requests);

        fetched.SetResult();
        await checkedOnce.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Single(_feed.Requests);

        await stop.CancelAsync();
        await running;
    }

    public void Dispose()
    {
        _signer.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private UpdateService Service(UpdateTrust? trust = null, bool signed = true, bool localOnly = false, TimeProvider? time = null)
    {
        trust ??= Trust(_signer.Public);
        var egress = new EgressPolicy(ClientEgress.Settings(Backend, trust));
        egress.Apply(localOnly, enforced: false);
        var http = new HttpClient(new EgressGuard(egress, _feed));
        return new UpdateService(http, trust, Installed, new PlainUpdateFolder(_dir), () => _policy, () => _busy, signed, _log, time);
    }

    private static Task Seen(UpdateService updates, Func<UpdateStatus, bool> what)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.Changed += status =>
        {
            if (what(status))
            {
                seen.TrySetResult();
            }
        };
        if (what(updates.Status))
        {
            seen.TrySetResult();
        }

        return seen.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}

/// <summary>Every line logged, with its level, as the scrubbing provider would receive it.</summary>
internal sealed class ListLogger : ILogger
{
    public List<(LogLevel Level, string Text)> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        lock (Lines)
        {
            Lines.Add((logLevel, formatter(state, exception)));
        }
    }
}
