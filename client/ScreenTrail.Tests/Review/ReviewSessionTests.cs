using System.Reflection;
using System.Security.Cryptography;
using ScreenTrail.Core.Review;
using ScreenTrail.Core.Sessions;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Schema;
using static ScreenTrail.Tests.Review.ReviewFixture;

namespace ScreenTrail.Tests.Review;

/// <summary>ST-074, against the real store: "edits survive restart", and what Discard actually destroys.</summary>
public sealed class ReviewSessionTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "screentrail-tests", $"{Guid.NewGuid():N}.db");
    private readonly FixedKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly List<SqliteSessionStore> _stores = [];

    [Fact]
    public async Task AnEditSurvivesTheProcessThatMadeIt()
    {
        // The AC's second half, and the half a unit test of the editor cannot reach: the write has to land
        // in the encrypted store and come back as the same note through a different connection.
        var store = await OpenAsync();
        await SeedAsync(store);
        var review = new ReviewSession(store, "s1");

        var note = new NoteDraft((await review.LoadAsync())!.Draft!);
        note.SetProblem("Nothing printed from reception.");
        note.ConfirmStep(note.Steps[0].Id);
        await review.SaveAsync(note.ToSchema());
        await store.DisposeAsync();

        var reopened = new ReviewSession(await OpenAsync(), "s1");
        var reloaded = new NoteDraft((await reopened.LoadAsync())!.Draft!);

        Assert.Equal("Nothing printed from reception.", reloaded.Problem);
        Assert.False(reloaded.Steps[0].NeedsVerification);
    }

    [Fact]
    public async Task DiscardTakesEverythingAndLeavesTheRecordThatItDid()
    {
        var store = await OpenAsync();
        await SeedAsync(store);
        const string sessionId = "s1";
        var review = new ReviewSession(store, sessionId);

        await review.DiscardAsync();

        var after = (await review.LoadAsync())!;
        Assert.Null(after.Draft);
        Assert.Empty(after.Frames);
        Assert.Contains(await store.GetAuditAsync("s1"), entry => entry.Type == AuditTypes.SessionDiscarded);

        // The row is kept so Spec §5 S4 can filter history by Discarded, which is only true if the state
        // is actually written. Nothing else in the codebase reads that column yet, so without this the
        // claim in ISessionStore's own documentation is pinned by nothing.
        Assert.Equal([sessionId], await store.ListSessionsInStatesAsync([SessionStateNames.Discarded]));
    }

    [Fact]
    public void AReviewWithNoSessionIsRefusedAtConstruction()
    {
        // Every method here is addressed by id, and the discard is irreversible. An empty id would match no
        // row and quietly do nothing, which reads exactly like a discard that worked.
        Assert.Throws<ArgumentException>(() => new ReviewSession(DispatchProxy.Create<ISessionStore, UnusedStore>(), "  "));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var store in _stores)
        {
            await store.DisposeAsync();
        }

        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            File.Delete(_path + suffix);
        }
    }

    private static async Task SeedAsync(SqliteSessionStore store)
    {
        await store.CreateSessionAsync(new NewSession(
            "s1",
            DateTimeOffset.UnixEpoch,
            new RemoteTool { Kind = RemoteToolKind.Screenconnect },
            LocalOnly: false,
            PolicyVersion: "v14"));
        await store.SaveRedactedFrameAsync("s1", new StagedFrame("f1", 1000, FrameTrigger.Click, 1600, 900, null, new byte[] { 0xAA }), new RedactionOutcome(new byte[] { 0xBB }, null, [], SensitiveContext: false, DateTimeOffset.UnixEpoch));
        await store.SaveDraftAsync("s1", Draft(Step("Found the spooler stopped.", StepConfidence.Low, "f1")));
    }

    private async Task<SqliteSessionStore> OpenAsync()
    {
        var store = await SqliteSessionStore.OpenAsync(_path, _key);
        _stores.Add(store);
        return store;
    }

    private sealed class FixedKey(byte[] key) : IStoreKeyProvider
    {
        public byte[] GetKey() => (byte[])key.Clone();
    }

    /// <summary>
    /// Never touched: the constructor must refuse before it can reach a store at all. Every call throws.
    /// Not sealed, because DispatchProxy derives from it.
    /// </summary>
    public class UnusedStore : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException();
    }
}
