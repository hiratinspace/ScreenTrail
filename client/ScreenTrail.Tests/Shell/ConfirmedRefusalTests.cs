using ScreenTrail.Core.Review;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Tests.Shell;

/// <summary>
/// What a confirmed action says when the service answers no: its own words when it gave some, and that
/// nothing was changed when it gave none or only blanks. Review's Discard and Mark as published, without
/// a pipe, so the answer can be anything.
/// </summary>
public sealed class ConfirmedRefusalTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AReviewDiscardRefusedWithoutWordsSaysNothingWasChangedAndLeavesReviewOpen(string? error)
    {
        var state = Between();
        state.OpenSession("s1");

        var result = await Discard(state, new CommandResult { RequestId = 1, Ok = false, Error = error }).FromReviewAsync("s1", Ct);

        Assert.Equal((ConfirmedOutcome.Refused, ConfirmedAction.RefusedWithoutReason), (result.Outcome, result.Error));
        Assert.Equal("s1", state.Snapshot.Reviewing);
        Assert.Equal(ShellView.Review, state.Snapshot.View);
    }

    [Fact]
    public async Task AReviewDiscardRefusedInWordsSaysThoseWords()
    {
        var state = Between();

        var result = await Discard(state, new CommandResult { RequestId = 1, Ok = false, Error = "Not today." }).FromReviewAsync("s1", Ct);

        Assert.Equal((ConfirmedOutcome.Refused, "Not today."), (result.Outcome, result.Error));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AMarkRefusedWithBlankWordsSaysNothingWasChanged(string error)
    {
        var mark = new MarkAsPublished(
            Between(),
            (_, _) => Task.FromResult(new CommandResult { RequestId = 1, Ok = false, Error = error }));

        var result = await mark.RunAsync("s1", () => Task.FromResult(true), Ct);

        Assert.Equal((ConfirmedOutcome.Refused, ConfirmedAction.RefusedWithoutReason), (result.Outcome, result.Error));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ShellState Between()
    {
        var state = new ShellState();
        state.Connected(new CaptureStateSnapshot { State = CaptureStates.Idle });
        return state;
    }

    private static SessionDiscard Discard(ShellState state, CommandResult answer) => new(
        state,
        (_, _) => Task.FromResult<ConfirmationIssued?>(new ConfirmationIssued { Token = "t", Phrase = TypedConfirmation.DiscardWord }),
        (_, _) => Task.FromResult(answer));
}
