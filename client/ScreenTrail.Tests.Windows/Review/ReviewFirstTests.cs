using System.Runtime.Versioning;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.UI.Review;
using static ScreenTrail.Tests.Windows.Review.ReviewSessions;

namespace ScreenTrail.Tests.Windows.Review;

/// <summary>ST-193: a session that waits for its technician's review, in the note's place, and what is sent from it.</summary>
[SupportedOSPlatform("windows")]
public sealed class ReviewFirstTests
{
    [Fact]
    public async Task TheNotesPlaceAsksForALookAndIsNeitherDraftingNorFailed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await using var model = new NoteEditorViewModel(Session(draft: null), draftPending: true, sendForDrafting: _ => Task.CompletedTask);

        Assert.True(model.ReviewFirst);
        Assert.Equal((false, false, false), (model.DraftPending, model.IsDrafting, model.DraftFailed));
        Assert.Equal(ReviewFirstWords.NothingSent, model.ReviewFirstState);
        Assert.Equal(ReviewFirstWords.NothingToPublish, model.PublishBlockedBecause);
    }

    [Fact]
    public async Task ASessionThatWentOnceIsNotSaidToBeUnsent()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var session = Session(draft: null, Frames(1));
        await using var review = new ReviewViewModel(session, new RecordingFrames(), draftPending: true, sent: new SentViewModel(session, Sent(DraftingSent.Unanswered)), sendForDrafting: (_, _) => Task.CompletedTask);

        Assert.Equal(ReviewFirstWords.SentBefore, review.Note.ReviewFirstState);
    }

    [Fact]
    public async Task ARequestFromAnEarlierVersionIsNotSaidToBeUnsentAndNeitherIsARecordThatCannotBeRead()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var session = Session(draft: null, Frames(1));
        foreach (var record in new[] { Sent(null) with { Hosts = new Dictionary<string, long> { ["host.example"] = 2048 } }, Sent(null) with { Unanswered = 1 }, null })
        {
            await using var review = new ReviewViewModel(session, new RecordingFrames(), draftPending: true, sent: new SentViewModel(session, record), sendForDrafting: (_, _) => Task.CompletedTask);
            Assert.Equal(ReviewFirstWords.SentBefore, review.Note.ReviewFirstState);
        }

        await using var none = new ReviewViewModel(session, new RecordingFrames(), draftPending: true, sent: new SentViewModel(session, Sent(null)), sendForDrafting: (_, _) => Task.CompletedTask);
        Assert.Equal(ReviewFirstWords.NothingSent, none.Note.ReviewFirstState);
    }

    [Fact]
    public async Task WhatIsSentIsWhatTheTechnicianLeftInAndAPendingDeleteIsMadeFirst()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var frames = new RecordingFrames();
        IReadOnlyList<string>? shown = null;
        var deletedFirst = false;
        var session = Session(draft: null, Frames(3));
        await using var review = new ReviewViewModel(
            session,
            frames,
            draftPending: true,
            sent: new SentViewModel(session, Sent(null)),
            sendForDrafting: (ids, _) =>
            {
                (shown, deletedFirst) = (ids, frames.Deleted.Contains("f3"));
                return Task.CompletedTask;
            });
        var items = review.Strip.Items.OfType<FrameItem>().ToList();
        await review.Strip.ToggleIncludeCommand.ExecuteAsync(items[1]);
        await review.Strip.DeleteCommand.ExecuteAsync(items[2]);

        await review.Note.SendForDraftingCommand.ExecuteAsync(null);

        Assert.Equal(["f1"], shown);
        Assert.True(deletedFirst);
        Assert.False(review.Strip.HasUndoToast);
        Assert.False(review.Note.HasSendError);

        // Nothing had gone, so leaving one out needed no word about it.
        Assert.False(review.Strip.HasSentNotice);
    }

    [Fact]
    public async Task ARefusalIsSaidInTheServicesWordsAndItCanBeSentAgain()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var tries = 0;
        await using var model = new NoteEditorViewModel(
            Session(draft: null),
            sendForDrafting: _ => ++tries == 1 ? throw new IOException("Look at the new screenshots first.") : Task.CompletedTask);

        await model.SendForDraftingCommand.ExecuteAsync(null);
        Assert.Equal("Look at the new screenshots first.", model.SendError);

        await model.SendForDraftingCommand.ExecuteAsync(null);
        Assert.Equal((2, false), (tries, model.HasSendError));
    }

    [Fact]
    public async Task LeavingAScreenshotOutAfterItWentSaysItCountsAsSent()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var session = Session(Frames(3));
        await using var review = new ReviewViewModel(session, new RecordingFrames(), sent: new SentViewModel(session, Sent(DraftingSent.Sent)));
        var items = review.Strip.Items.OfType<FrameItem>().ToList();

        await review.Strip.ToggleIncludeCommand.ExecuteAsync(items[0]);
        Assert.Contains("already sent for drafting", review.Strip.SentNotice, StringComparison.Ordinal);

        // Back in: there is nothing to say.
        await review.Strip.ToggleIncludeCommand.ExecuteAsync(items[0]);
        Assert.False(review.Strip.HasSentNotice);

        await review.Strip.DeleteCommand.ExecuteAsync(items[1]);
        Assert.True(review.Strip.HasSentNotice);
        await review.Strip.UndoCommand.ExecuteAsync(null);
        Assert.False(review.Strip.HasSentNotice);
    }

    private static SentReported Sent(string? drafting) => new() { Hosts = new Dictionary<string, long>(), Unanswered = 0, ItemsMasked = 0, ScreenshotsPurged = 0, Drafting = drafting };
}
