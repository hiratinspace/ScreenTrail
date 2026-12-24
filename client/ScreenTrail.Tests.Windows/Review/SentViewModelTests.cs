using System.Windows;
using ScreenTrail.Core.Review;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.UI.Review;

namespace ScreenTrail.Tests.Windows.Review;

/// <summary>ST-166: the line is read again after a publish, and a failed read is never "nothing sent".</summary>
public sealed class SentViewModelTests
{
    [Fact]
    public async Task ItOpensToItsFiguresAndFollowsAPublish()
    {
        SentReported? next = Sent(2048);
        var sent = new SentViewModel(ReviewSessions.Session(draft: null) with { LocalOnly = true }, Sent(0), read: _ => Task.FromResult<SentReported?>(next));
        Assert.Equal(SentLine.Nothing, sent.Line);
        Assert.False(sent.ToggleCommand.CanExecute(null));

        await sent.RefreshAsync(TestContext.Current.CancellationToken);
        sent.ToggleCommand.Execute(null);

        Assert.Equal("Sent from this PC: 2 KB to api.example.com", sent.Line);
        Assert.Equal(Visibility.Visible, sent.DetailsVisibility);

        next = null;
        await sent.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SentLine.Unreadable, sent.Line);
        Assert.Equal(Visibility.Collapsed, sent.DetailsVisibility);
    }

    private static SentReported Sent(long bytes) => new()
    {
        Hosts = bytes == 0 ? new Dictionary<string, long>() : new Dictionary<string, long> { ["api.example.com"] = bytes },
        Unanswered = 0,
        ItemsMasked = 0,
        ScreenshotsPurged = 0,
    };
}
