using System.Runtime.Versioning;
using ScreenTrail.UI.Review;
using static ScreenTrail.Tests.Windows.Review.ReviewSessions;

namespace ScreenTrail.Tests.Windows.Review;

/// <summary>
/// ST-013 review: Review showed "We couldn't draft this session" and Retry while the session's draft was
/// still queued for the backend. A draft on its way is its own pane, and it offers nothing to retry.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NoteEditorDraftPendingTests
{
    [Fact]
    public async Task ADraftOnItsWayIsNotShownAsFailed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await using var pending = new NoteEditorViewModel(Session(draft: null), draftPending: true);
        await using var failed = new NoteEditorViewModel(Session(draft: null));

        Assert.True(pending.DraftPending);
        Assert.False(pending.DraftFailed);
        Assert.Equal("Drafting the note. It appears here when it arrives.", pending.DraftPendingMessage);
        Assert.Contains("being drafted", pending.PublishBlockedBecause, StringComparison.Ordinal);

        Assert.False(failed.DraftPending);
        Assert.True(failed.DraftFailed);
    }

    [Fact]
    public async Task ADraftThatCannotBeSentSaysSoAndShowsNoRing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await using var drafting = new NoteEditorViewModel(Session(draft: null), draftPending: true);
        await using var waiting = new NoteEditorViewModel(Session(draft: null), draftPending: true, draftsWait: Shared.Ipc.DraftsWaitReasons.NotActivated);

        Assert.True(drafting.IsDrafting);
        Assert.True(waiting.DraftPending);
        Assert.False(waiting.IsDrafting);
        Assert.Contains("this PC is not activated", waiting.DraftPendingMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedDraftOffersBothWaysOnAndSaysWhyOneWasRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var here = 0;
        await using var model = new NoteEditorViewModel(
            Session(draft: null),
            retryDraft: _ => throw new IOException("A session is under way."),
            draftFailure: Core.Notifications.DraftFailure.For("The provider did not answer."),
            draftHere: _ => { here++; return Task.CompletedTask; });

        Assert.True(model.CanTryDraftingAgain);
        Assert.True(model.CanDraftOnThisPc);
        await model.RetryDraftCommand.ExecuteAsync(null);
        Assert.Equal("A session is under way.", model.DraftAgainError);

        await model.DraftHereCommand.ExecuteAsync(null);
        Assert.Equal((1, false), (here, model.HasDraftAgainError));
    }

    [Fact]
    public async Task OnceTheNoteIsThereBeingQueuedEarlierChangesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await using var model = new NoteEditorViewModel(Session(Frames(1)), draftPending: true);

        Assert.True(model.HasDraft);
        Assert.False(model.DraftPending);
        Assert.False(model.DraftFailed);
    }
}
