using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ScreenTrail.Core.Hud;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Tests.Net;
using ScreenTrail.Tests.Sessions;

namespace ScreenTrail.Tests.Shell;

/// <summary>
/// ST-175: a PC that is not activated says so wherever it used to say "drafting the note", and offers to
/// put it right.
/// </summary>
public sealed class DraftsWaitTests
{
    [Fact]
    public void TheWindowSaysItAndOffersToActivateUntilItIsDone()
    {
        var state = new ShellState();
        state.Connected(Capture(CaptureStates.Idle, DraftsWaitReasons.NotActivated));

        Assert.Equal("This PC is not activated, so notes are not drafted. Sessions you record wait here until you activate it.", state.Snapshot.Banner);
        Assert.True(state.Snapshot.BannerActivates);

        // The service going away is the nearer problem, and its button starts it.
        state.Lost();
        Assert.StartsWith("Capture service not running", state.Snapshot.Banner, StringComparison.Ordinal);
        Assert.False(state.Snapshot.BannerActivates);

        state.Observe(Capture(CaptureStates.Idle, null));
        Assert.Null(state.Snapshot.Banner);
    }

    [Fact]
    public void ARevokedPcIsToldWhoToAsk()
    {
        var state = new ShellState();
        state.Connected(Capture(CaptureStates.Idle, DraftsWaitReasons.Revoked));

        Assert.Contains("Ask your ScreenTrail admin", state.Snapshot.Banner, StringComparison.Ordinal);
        Assert.True(state.Snapshot.BannerActivates);
    }

    [Theory]
    [InlineData(DraftsWaitReasons.Paused, "paused for your organization")]
    [InlineData(DraftsWaitReasons.TooOld, "too old to connect")]
    public void WhereOnlyTheAdminCanActTheBannerSaysSoAndHasNoButton(string reason, string words)
    {
        var state = new ShellState();
        state.Connected(Capture(CaptureStates.Idle, reason));

        Assert.Contains(words, state.Snapshot.Banner, StringComparison.Ordinal);
        Assert.Contains("Ask your ScreenTrail admin", state.Snapshot.Banner, StringComparison.Ordinal);
        Assert.Equal((false, false), (state.Snapshot.BannerActivates, state.Snapshot.BannerActs));

        state.Lost();
        Assert.True(state.Snapshot.BannerActs);
    }

    [Fact]
    public void NothingSaysTheNoteIsBeingDraftedWhileItIsNot()
    {
        var waiting = Snapshot(Capture(CaptureStates.DraftPending, DraftsWaitReasons.NotActivated));

        Assert.Equal("Not recording: the draft is waiting", HudState.For(waiting.Capture).State.Text);
        Assert.StartsWith("Not recording: the draft is waiting", ShellStatus.Describe(waiting), StringComparison.Ordinal);
        Assert.Equal("Not recording: the draft is waiting", TrayPresence.From(waiting).StateLine);
        Assert.Equal("Not recording: drafting the note", HudState.For(Capture(CaptureStates.DraftPending, null)).State.Text);
    }

    [Theory]
    [InlineData(DraftsWaitReasons.NotActivated, 1)]
    [InlineData(DraftsWaitReasons.Revoked, 1)]
    [InlineData(DraftsWaitReasons.Paused, 0)]
    [InlineData(DraftsWaitReasons.TooOld, 0)]
    public void TheTraySaysItBetweenSessionsWithinItsLimitAndOffersToActivateWhereThatHelps(string reason, int offers)
    {
        var resting = Snapshot(Capture(CaptureStates.Idle, reason));
        var presence = TrayPresence.From(resting);

        Assert.Equal($"ScreenTrail · Not recording · {DraftsWaitWords.Count(reason)}", presence.Tooltip);
        var rows = TrayMenu.For(resting, pillHidden: false);
        Assert.Equal(offers, rows.Count(r => r.Command == TrayCommand.Activate && r.Enabled));
        var keys = rows.Where(r => r.Kind == TrayRowKind.Item).Select(r => r.AccessKey).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());

        // While a session is being captured the tray is about that session and nothing else (INV-4).
        var recording = Snapshot(Capture(CaptureStates.Recording, reason));
        Assert.Null(TrayPresence.From(recording).Counts);
        Assert.DoesNotContain(TrayMenu.For(recording, pillHidden: false), r => r.Command == TrayCommand.Activate);
    }

    [Fact]
    public void ReviewIsReadAgainOnceThePcIsActivatedInSettings()
    {
        var state = new ShellState();
        var panes = new ShellPanes();
        var steps = new List<PaneAction>();
        state.Changed += snapshot => steps.Add(panes.Next(snapshot).Action);

        state.Connected(Capture(CaptureStates.DraftPending, DraftsWaitReasons.NotActivated));
        state.OpenSession("s1");
        state.NavigateToSettings(DraftsWaitWords.Section);
        state.Observe(Capture(CaptureStates.DraftPending, null));
        state.Navigate(ShellView.Review);
        state.Observe(Capture(CaptureStates.DraftPending, null));

        Assert.Equal([PaneAction.LoadReview, PaneAction.Settings, PaneAction.Settings, PaneAction.LoadReview, PaneAction.None], steps[^5..]);
    }

    [Fact]
    public async Task TheMachineSaysItOnceAndWhenItMoves()
    {
        await using var harness = await MachineHarness.StartAsync();
        var told = new List<string?>();
        harness.Machine.CountsChanged += snapshot => told.Add(snapshot.DraftsWait);

        harness.Machine.ReportDraftsWait(DraftsWaitReasons.NotActivated);
        await harness.Machine.CountsTelling;
        harness.Machine.ReportDraftsWait(DraftsWaitReasons.NotActivated);
        await harness.Machine.CountsTelling;
        harness.Machine.ReportDraftsWait(null);
        await harness.Machine.CountsTelling;

        Assert.Equal([DraftsWaitReasons.NotActivated, null], told);
    }

    [Fact]
    public async Task ActivatingEndsItAndTellsTheStateAtOnce()
    {
        using var http = new HttpClient(new Activates()) { BaseAddress = new Uri("https://api.screentrail.example/") };
        var device = new DeviceSession(http, new DeviceSessionTests.InMemoryCredentials(), time: new ManualTime(DateTimeOffset.UtcNow));
        var told = new List<string?>();
        var commands = new DeviceCommands(device, () => told.Add(device.DraftsWait));

        Assert.Equal(DraftsWaitReasons.NotActivated, device.DraftsWait);
        _ = Assert.IsType<DeviceActivated>(await commands.ReplyToAsync(new ActivateDeviceCommand { RequestId = 1, Code = "KX7PM-4R2WQ", DeviceName = "TECH" }, TestContext.Current.CancellationToken));

        Assert.Equal([null], told);
    }

    [Fact]
    public void ADevelopmentPcEnrolledFromTheEnvironmentDoesNotWait()
    {
        using var http = new HttpClient { BaseAddress = new Uri("https://api.screentrail.example/") };

        Assert.Null(new DeviceSession(http, new DeviceSessionTests.InMemoryCredentials(), () => "token").DraftsWait);
    }

    private static CaptureStateSnapshot Capture(string state, string? wait) =>
        new() { State = state, SessionId = state == CaptureStates.Idle ? null : "s1", DraftsWait = wait };

    private static ShellSnapshot Snapshot(CaptureStateSnapshot capture) => new(ServiceConnection.Connected, capture, ShellView.Review, Banner: null);

    private sealed class Activates : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(
                    new { tenantName = "Acme IT", deviceId = Guid.NewGuid(), refreshToken = "r", accessToken = "a", expiresAt = DateTimeOffset.UtcNow.AddHours(1) },
                    options: new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            });
    }
}
