using ScreenTrail.Core.Notifications;
using ScreenTrail.Core.Review.Publish;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;
using static ScreenTrail.Tests.Review.ReviewFixture;

namespace ScreenTrail.Tests.Notifications;

/// <summary>ST-176: a publish that did not wholly work, ending after the technician has left Review.</summary>
public sealed class PublishNoticesTests
{
    private static readonly DestinationResult NoteIn = new(Destination.TicketNote, true);
    private static readonly DestinationResult TimeRefused = new(Destination.TimeEntry, false, null, "Acme Dental: no agreement for pat@acme.example.");

    [Fact]
    public async Task APartlyWorkedPublishNamesWhatFailedAndNoCustomer()
    {
        var notice = (await EndedAsync(NoteIn, TimeRefused))!;

        Assert.Equal("Partly published to ticket #48213", notice.Title);
        Assert.Equal("Ticket note published. Time entry failed. Select to open it.", notice.Text);
        Assert.Equal((NotificationAction.Open, NotificationLevel.Warning, "s1"), (notice.Action, notice.Level, notice.SessionId));
        Assert.DoesNotContain("Acme", notice.Title + notice.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachWayOfNotWorkingHasItsOwnWords()
    {
        Assert.Null(await EndedAsync(NoteIn, new DestinationResult(Destination.TimeEntry, true)));
        Assert.Contains("Time entry not confirmed.", (await EndedAsync(NoteIn, TimeRefused with { Kind = DestinationResult.Unknown }))!.Text, StringComparison.Ordinal);
        Assert.Contains("KB article needs a company chosen.", (await EndedAsync(NoteIn, new DestinationResult(Destination.KbArticle, false, null, "x", DestinationResult.NeedsMapping)))!.Text, StringComparison.Ordinal);
        Assert.Equal("Not published to ticket #48213", (await EndedAsync(NoteIn with { Ok = false }, TimeRefused))!.Title);
        Assert.StartsWith("Something was left out.", (await EndedAsync(NoteIn with { Kind = DestinationResult.Partial, Error = "One screenshot." }))!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASendThatThrewIsSaidAndARetryThatWorksIsNot()
    {
        var answers = new Queue<Func<IReadOnlyList<DestinationResult>>>([() => throw new IOException("pipe"), () => [NoteIn, TimeRefused], () => [TimeRefused with { Ok = true }]]);
        var said = new List<string?>();
        var panel = Panel(_ => answers.Dequeue()());
        panel.SendEnded = answered => said.Add(PublishNotices.For(panel, "s1", answered)?.Title);

        _ = await Assert.ThrowsAsync<IOException>(() => panel.PublishAsync(Draft(), [], TestContext.Current.CancellationToken));
        _ = await panel.PublishAsync(Draft(), [], TestContext.Current.CancellationToken);
        _ = await panel.RetryAsync(Draft(), [], TestContext.Current.CancellationToken);

        Assert.Equal(["Not published to ticket #48213", "Partly published to ticket #48213", null], said);
    }

    [Fact]
    public async Task NothingIsSaidOverARecordingAndItIsSaidOnceAfter()
    {
        var unseen = new UnseenPublishes();
        unseen.Ended("s1", await EndedAsync(NoteIn, TimeRefused));

        Assert.Empty(unseen.Take(Snapshot(CaptureStates.Recording, "s2"), windowInFront: false));
        Assert.Empty(unseen.Take(Snapshot(CaptureStates.Finalizing, "s2"), windowInFront: false));
        Assert.Single(unseen.Take(Snapshot(CaptureStates.DraftPending, "s2"), windowInFront: false));
        Assert.Empty(unseen.Take(Snapshot(CaptureStates.Idle, "s2"), windowInFront: false));
    }

    [Theory]
    [InlineData(true, "s1", ShellView.Review, 0)]
    [InlineData(false, "s1", ShellView.Review, 1)]
    [InlineData(true, "s2", ShellView.Review, 1)]
    [InlineData(true, "s1", ShellView.History, 1)]
    public async Task ItIsSaidOnlyWhenItsReceiptIsNotInFront(bool windowInFront, string reviewing, ShellView view, int expected)
    {
        var unseen = new UnseenPublishes();
        unseen.Ended("s1", await EndedAsync(NoteIn, TimeRefused));

        Assert.Equal(expected, unseen.Take(Snapshot(CaptureStates.Idle, reviewing, view), windowInFront).Count);
    }

    [Fact]
    public async Task ALaterSendThatWorkedTakesBackWhatWasHeld()
    {
        var unseen = new UnseenPublishes();
        unseen.Ended("s1", await EndedAsync(NoteIn, TimeRefused));
        unseen.Ended("s1", null);

        Assert.Empty(unseen.Take(Snapshot(CaptureStates.Idle, null), windowInFront: false));
    }

    private static async Task<Notification?> EndedAsync(params DestinationResult[] results)
    {
        var panel = Panel(_ => results);
        _ = await panel.PublishAsync(Draft(), [], TestContext.Current.CancellationToken);
        return PublishNotices.For(panel, "s1", answered: true);
    }

    private static PublishPanel Panel(Func<PublishRequest, IReadOnlyList<DestinationResult>> publish)
    {
        var panel = new PublishPanel(
            Session(draft: Draft()),
            ["connectwise"],
            (_, _) => Task.FromResult<IReadOnlyList<TicketMatch>>([]),
            async (r, _) =>
            {
                await Task.Yield();
                return publish(r);
            });
        panel.Choose(new TicketMatch("48213", "Printer offline", "Acme Dental"));
        return panel;
    }

    private static ShellSnapshot Snapshot(string state, string? reviewing, ShellView view = ShellView.Review) =>
        new(ServiceConnection.Connected, new CaptureStateSnapshot { State = state, SessionId = "s9" }, view, Banner: null, reviewing);
}
