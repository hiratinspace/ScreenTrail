using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Review;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;

namespace ScreenTrail.Tests.Review;

/// <summary>ST-166: the line says what the audit rows support, and nothing more.</summary>
public sealed class SentLineTests
{
    [Fact]
    public void EveryFigureIsTheRowsOwn()
    {
        AuditRecord[] rows =
        [
            Row(AuditTypes.BundleSent, 200_000, "api.example.com"),
            Row(AuditTypes.BundleSent, 17_088, "api.example.com"),
            Row(AuditTypes.BundleSent, 9_999, "api.example.com", session: "s2"),
            Row(AuditTypes.SendUnanswered, 5_000, "api.example.com"),
            Row(AuditTypes.FrameRedacted, 4, "password"),
            Row(AuditTypes.TranscriptRedacted, 1, "card"),
            Row(AuditTypes.FramesPurgedUnredacted, 2, null),
        ];

        var sent = SentLine.From(rows, "s1");
        var said = SentLine.Describe(sent, Session(left: 1), published: false);

        Assert.Equal("Sent from this PC: 212 KB to api.example.com", said.Line);
        Assert.Equal(
            [
                "212 KB to api.example.com",
                "1 request got no answer, so what it carried may have left this PC",
                "5 items masked before anything could be sent",
                "1 screenshot left out by you",
                "2 screenshots not kept because masking could not finish",
            ],
            said.Details);
    }

    [Theory]
    [InlineData(true, SentLine.Nothing)]
    [InlineData(false, SentLine.NothingOfTheSession)]
    public void NothingSentIsSaidOnlyWhenNoRowSaysOtherwise(bool localOnly, string line) =>
        Assert.Equal(line, SentLine.Describe(SentLine.From([], "s1"), Session(localOnly: localOnly), published: false).Line);

    [Fact]
    public void AMissingRecordIsNeverReadAsNothingSent()
    {
        var none = SentLine.From([], "s1");
        var unanswered = SentLine.From([Row(AuditTypes.SendUnanswered, 10, "api.example.com")], "s1");

        Assert.Equal(SentLine.Unreadable, SentLine.Describe(null, Session(localOnly: true), published: false).Line);
        Assert.Equal(SentLine.NoRecord, SentLine.Describe(none, Session(localOnly: true), published: true).Line);
        Assert.StartsWith("Something may have left", SentLine.Describe(unanswered, Session(localOnly: true), published: false).Line, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoHostsAreAddedUpAndListedEach()
    {
        var said = SentLine.Describe(SentLine.From([Row(AuditTypes.BundleSent, 2_097_152, "b.example"), Row(AuditTypes.BundleSent, 1, "a.example")], "s1"), Session(), published: false);

        Assert.Equal("Sent from this PC: 2.0 MB to 2 addresses", said.Line);
        Assert.Equal(["1 byte to a.example", "2.0 MB to b.example"], said.Details);
    }

    [Fact]
    public void NothingOfTheSessionsContentIsInIt()
    {
        const string Marker = "MARKER-7731";
        var session = Session(left: 1) with { SuggestedTicket = Marker };

        var said = SentLine.Describe(SentLine.From([Row(AuditTypes.BundleSent, 10, "api.example.com")], "s1"), session, published: true);

        Assert.DoesNotContain(Marker, said.Line + string.Concat(said.Details), StringComparison.Ordinal);
    }

    private static AuditRecord Row(string type, long count, string? detail, string session = "s1") =>
        new(1, DateTimeOffset.UnixEpoch, session, type, count, detail, null, null);

    private static Session Session(bool localOnly = false, int left = 0)
    {
        return ReviewFixture.Session(localOnly: localOnly) with
        {
            Frames = [.. Enumerable.Range(0, left + 1).Select(i => ReviewFixture.Frame($"f{i}", masked: 0) with { ExcludedByUser = i < left })],
        };
    }
}
