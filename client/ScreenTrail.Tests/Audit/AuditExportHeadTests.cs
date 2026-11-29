using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Store;

namespace ScreenTrail.Tests.Audit;

/// <summary>
/// The audit export says where the store's head says the log ends (security review F-02, interim).
///
/// The verdict in the export is the client's own. Beside it the file now carries what the head recorded
/// (how many rows have been appended, the last row's hash and when it was written) and how many rows are
/// missing from the end, so a reader holding an earlier export, or a record kept elsewhere, can compare
/// the two for themselves rather than take the word "intact" alone. Each case goes through the service's
/// own path: the store's one-pass read and verify, written by the exporter to a file.
/// </summary>
public sealed class AuditExportHeadTests : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly ManualTime _time = new(DateTimeOffset.UtcNow);
    private SqliteSessionStore? _store;

    private string StorePath => Path.Combine(_dir, "store.db");

    private string Exports => Path.Combine(_dir, AuditExporter.DirectoryName);

    [Fact]
    public async Task AnIntactLogsExportCarriesTheHeadItWasCheckedAgainst()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await OpenAsync(ct);
        var last = await AppendAsync(store, 4, ct);

        using var export = await ExportAsync(store, ct);
        var integrity = export.RootElement.GetProperty("integrity");

        Assert.True(integrity.GetProperty("intact").GetBoolean());
        var head = Head(integrity);
        Assert.Equal(4, head.GetProperty("rows").GetInt64());
        Assert.Equal(last.Hash, head.GetProperty("hash").GetString());
        Assert.Equal(last.At, ParseAt(head.GetProperty("at")));
        Assert.Equal(0, MissingFromTheEnd(integrity));
    }

    [Fact]
    public async Task ALogCutFromTheEndSaysHowManyRowsAreMissingAndWhereTheHeadEnds()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await OpenAsync(ct);
        var last = await AppendAsync(store, 6, ct);
        store = await TamperAsync("DELETE FROM audit_log WHERE id IN (SELECT id FROM audit_log ORDER BY id DESC LIMIT 2)", ct);

        using var export = await ExportAsync(store, ct);
        var integrity = export.RootElement.GetProperty("integrity");

        Assert.False(integrity.GetProperty("intact").GetBoolean());
        Assert.Equal(4, export.RootElement.GetProperty("entries").GetArrayLength());
        var head = Head(integrity);
        Assert.Equal(6, head.GetProperty("rows").GetInt64());
        Assert.Equal(last.Hash, head.GetProperty("hash").GetString());
        Assert.Equal(last.At, ParseAt(head.GetProperty("at")));
        Assert.Equal(2, MissingFromTheEnd(integrity));
    }

    [Fact]
    public async Task AStoreWithItsHashesTakenOffStillShowsTheHashTheHeadNames()
    {
        // Every row unhashed, so the rows themselves say nothing about where the chain ended. The head
        // still does, and the file says what it names, beside rows_checked 0.
        var ct = TestContext.Current.CancellationToken;
        var store = await OpenAsync(ct);
        var last = await AppendAsync(store, 5, ct);
        store = await TamperAsync("UPDATE audit_log SET hash = NULL, prev_hash = NULL", ct);

        using var export = await ExportAsync(store, ct);
        var integrity = export.RootElement.GetProperty("integrity");

        Assert.False(integrity.GetProperty("intact").GetBoolean());
        Assert.Equal(0, integrity.GetProperty("rows_checked").GetInt32());
        var head = Head(integrity);
        Assert.Equal(5, head.GetProperty("rows").GetInt64());
        Assert.Equal(last.Hash, head.GetProperty("hash").GetString());
        Assert.Equal(0, MissingFromTheEnd(integrity));
        Assert.All(
            export.RootElement.GetProperty("entries").EnumerateArray(),
            row => Assert.Equal(JsonValueKind.Null, row.GetProperty("hash").ValueKind));
    }

    [Fact]
    public async Task AnEmptyLogHasNoHeadAndNothingMissing()
    {
        // Nothing appended yet, so there is no head row: the file says so rather than inventing one.
        var ct = TestContext.Current.CancellationToken;
        var store = await OpenAsync(ct);

        using var export = await ExportAsync(store, ct);
        var integrity = export.RootElement.GetProperty("integrity");

        Assert.True(integrity.GetProperty("intact").GetBoolean());
        Assert.True(integrity.TryGetProperty("head", out var head), "The export's integrity block has no head member.");
        Assert.Equal(JsonValueKind.Null, head.ValueKind);
        Assert.Equal(0, MissingFromTheEnd(integrity));
    }

    private static JsonElement Head(JsonElement integrity)
    {
        Assert.True(integrity.TryGetProperty("head", out var head), "The export's integrity block has no head member.");
        Assert.Equal(JsonValueKind.Object, head.ValueKind);
        return head;
    }

    private static long MissingFromTheEnd(JsonElement integrity)
    {
        Assert.True(
            integrity.TryGetProperty("rows_missing_from_the_end", out var missing),
            "The export's integrity block has no rows_missing_from_the_end member.");
        return missing.GetInt64();
    }

    private static DateTimeOffset ParseAt(JsonElement at) =>
        DateTimeOffset.Parse(at.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    /// <summary>Appends rows a second apart on the test's clock and hands back the last one as the store holds it.</summary>
    private async Task<AuditRecord> AppendAsync(SqliteSessionStore store, int rows, CancellationToken ct)
    {
        for (var i = 0; i < rows; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await store.RecordAsync(AuditTypes.FrameCaptured, "s1", 1, "Click", ct).WaitAsync(Limit, ct);
        }

        var records = await store.GetAuditRecordsAsync(ct: ct).WaitAsync(Limit, ct);
        Assert.Equal(rows, records.Count);
        Assert.NotNull(records[^1].Hash);
        return records[^1];
    }

    private async Task<JsonDocument> ExportAsync(SqliteSessionStore store, CancellationToken ct)
    {
        var result = await new AuditExporter(store.ReadAuditAsync, Exports, _time).ExportAsync(ct).WaitAsync(Limit, ct);
        Assert.Null(result.Refusal);
        return JsonDocument.Parse(await File.ReadAllBytesAsync(result.Path!, ct).WaitAsync(Limit, ct));
    }

    private async Task<SqliteSessionStore> OpenAsync(CancellationToken ct)
    {
        _ = Directory.CreateDirectory(_dir);
        return _store ??= await SqliteSessionStore.OpenAsync(StorePath, new FixedKey(_key), _time, ct).WaitAsync(Limit, ct);
    }

    /// <summary>Edits the table behind the store's back, as someone with the key and a SQL client would, and reopens it.</summary>
    private async Task<SqliteSessionStore> TamperAsync(string sql, CancellationToken ct)
    {
        await _store!.DisposeAsync().AsTask().WaitAsync(Limit, ct);
        _store = null;

        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = StorePath,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(builder.ConnectionString))
        {
            await connection.OpenAsync(ct).WaitAsync(Limit, ct);

            // The same raw-key pragma the store uses.
            await using (var key = connection.CreateCommand())
            {
                key.CommandText = $"PRAGMA key = \"x'{Convert.ToHexString(_key)}'\";";
                _ = await key.ExecuteNonQueryAsync(ct).WaitAsync(Limit, ct);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            _ = await command.ExecuteNonQueryAsync(ct).WaitAsync(Limit, ct);
        }

        return await OpenAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_store is not null)
        {
            await _store.DisposeAsync();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class FixedKey(byte[] key) : IStoreKeyProvider
    {
        public byte[] GetKey() => (byte[])key.Clone();
    }
}
