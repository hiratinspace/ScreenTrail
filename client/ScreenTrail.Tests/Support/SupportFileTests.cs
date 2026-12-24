using System.IO.Compression;
using Microsoft.Extensions.Logging;
using ScreenTrail.Core.Shell;
using ScreenTrail.Core.Store;
using ScreenTrail.Core.Support;
using ScreenTrail.Shared.Logging;
using ScreenTrail.Tests.Sessions;

#pragma warning disable CA1848, CA1873, CA2254 // The point is what an ordinary log call writes; speed is not.

namespace ScreenTrail.Tests.Support;

/// <summary>
/// ST-163: the support file and the log it reads. The rule both are held to is INV-10: nothing that was on
/// the screen, said, typed or written in a note can be in either.
/// </summary>
public sealed class SupportFileTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private readonly string _data = Directory.CreateTempSubdirectory("screentrail-support-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public void TheFileHoldsTheFourNamedEntriesAndNoOthers()
    {
        // Everything else the data folder has: none of it is a source.
        foreach (var file in (string[])["sessions.db", "store.key", "device.cred", "settings.json", Path.Combine("logs", "other.log")])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_data, file))!);
            File.WriteAllText(Path.Combine(_data, file), "MARKER");
        }

        var entries = Save(DiagnosticsPanel.Unanswered);

        Assert.Equal(SupportFile.Entries.Order(), entries.Keys.Order());
        Assert.DoesNotContain(entries.Values, text => text.Contains("MARKER", StringComparison.Ordinal));
    }

    [Fact]
    public void NothingFromASessionReachesTheFile()
    {
        var logger = Logger(Now.AddHours(-1));
        logger.LogInformation("Window {WindowTitle} said {TranscriptText} with {OcrText}", "MARKER title", "MARKER speech", "MARKER screen");
        logger.LogInformation("Note {Note} for {Company} on {Ticket}", "MARKER note", "MARKER company", "MARKER ticket");
        logger.LogInformation("Signed in with {Token} and {InviteToken}", "MARKER-token", "MARKER-invite");
        logger.LogWarning("Could not read {Where}, asked {Who}", @"C:\Users\marker\Documents\MARKER client.docx", "marker@example.com");
        logger.LogWarning("The profile of jsmith on DESK-42 is slow");
        logger.LogError(new InvalidOperationException("MARKER in a library's message", new IOException("MARKER inside")), "The store did not open");

        var entries = Save(DiagnosticsPanel.Unanswered);

        Assert.DoesNotContain(entries.Values, text => text.Contains("marker", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries.Values, text => text.Contains("jsmith", StringComparison.OrdinalIgnoreCase) || text.Contains("DESK-42", StringComparison.OrdinalIgnoreCase));
        var log = entries[SupportFile.LogEntry];
        Assert.Contains("The store did not open", log, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException\n", log, StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException\n", log, StringComparison.Ordinal);
        Assert.Contains("\n0 lines left out", log, StringComparison.Ordinal);
    }

    [Fact]
    public void ALineTheLoggerDidNotWriteIsLeftOutAndCounted()
    {
        Logger(Now.AddHours(-1)).LogInformation("Started");
        File.AppendAllText(
            LocalLog.FileFor(_data, DateOnly.FromDateTime(Now.UtcDateTime)),
            "Unhandled exception. System.Exception: MARKER\n    MARKER indented words\n08:30:00.000 INFO  no colon MARKER\n");

        var log = Save(DiagnosticsPanel.Unanswered)[SupportFile.LogEntry];

        Assert.Contains("Started", log, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER", log, StringComparison.Ordinal);
        Assert.Contains("\n3 lines left out", log, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheLastTwentyFourHoursAreInIt()
    {
        Logger(Now.AddHours(-25)).LogError(new IOException(), "Older");
        Logger(Now.AddHours(-23)).LogInformation("Yesterday");
        Logger(Now).LogInformation("Today");

        var log = Save(DiagnosticsPanel.Unanswered)[SupportFile.LogEntry];

        Assert.DoesNotContain("Older", log, StringComparison.Ordinal);
        Assert.DoesNotContain("System.IO.IOException", log, StringComparison.Ordinal);
        Assert.Contains("Yesterday", log, StringComparison.Ordinal);
        Assert.Contains("Today", log, StringComparison.Ordinal);
    }

    [Fact]
    public void WithTheServiceNotAnsweringTheFileSaysSoAndIsStillWritten()
    {
        var entries = Save(DiagnosticsPanel.Unanswered);

        Assert.Contains(DiagnosticsPanel.NotConnected, entries[SupportFile.DiagnosticsEntry], StringComparison.Ordinal);
        Assert.Contains("2026-12-24: no log", entries[SupportFile.LogEntry], StringComparison.Ordinal);
        Assert.Contains("window  0.1.7", entries[SupportFile.VersionsEntry], StringComparison.Ordinal);
    }

    [Fact]
    public void TheLogKeepsTodayAndYesterdayAndNoMoreThanItsLimit()
    {
        Logger(Now.AddDays(-2)).LogInformation("Two days ago");
        Logger(Now.AddDays(-1)).LogInformation("Yesterday");
        var today = Logger(Now);
        for (var i = 0; i < 300; i++)
        {
            today.LogInformation("{Filler}", new string('x', 10_000));
        }

        var files = Directory.GetFiles(Path.Combine(_data, LocalLog.FolderName));
        Assert.Equal(["service-2026-12-23.log", "service-2026-12-24.log"], files.Select(Path.GetFileName).Order());
        Assert.All(files, f => Assert.InRange(new FileInfo(f).Length, 1, LocalLog.DayLimit));
    }

    [Fact]
    public void DeletingEverythingTakesTheLogAndTheSameRunWritesNoMore()
    {
        var logger = Logger(Now);
        logger.LogInformation("Before");
        LocalDataEraser.MarkPending(_data);
        logger.LogInformation("Stopping");

        var erased = LocalDataEraser.Erase(_data);
        logger.LogInformation("Erased");

        Assert.True(erased.Complete);
        Assert.False(Directory.Exists(Path.Combine(_data, LocalLog.FolderName)));
    }

    [Fact]
    public void ALogThatCannotBeWrittenCostsNothingElse()
    {
        File.WriteAllText(Path.Combine(_data, LocalLog.FolderName), "a file where the folder goes");

        Logger(Now).LogInformation("Dropped");

        Assert.Equal("a file where the folder goes", File.ReadAllText(Path.Combine(_data, LocalLog.FolderName)));
    }

    private ILogger Logger(DateTimeOffset at)
    {
        var time = new ManualTime(at);
        return new ScrubbingLoggerProvider(new LocalLog(_data, time), LogLevel.Information, time, exceptionMessages: false).CreateLogger("ScreenTrail.Service.Test");
    }

    private Dictionary<string, string> Save(DiagnosticsPanel panel)
    {
        using var file = new MemoryStream();
        SupportFile.Write(file, panel, "0.1.7", _data, Now, "jsmith", "DESK-42");
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }
}
