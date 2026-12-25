using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Logging;

namespace ScreenTrail.Core.Support;

/// <summary>
/// The file a technician saves from Diagnostics and sends to support themselves (ST-163).
///
/// It is built from two things that have nowhere to put content (INV-10): the diagnostics panel, and the
/// lines <see cref="ScrubbingLoggerProvider"/> wrote to <see cref="LocalLog"/>. The store, the settings and
/// the credentials are never opened. A log line that is not in that logger's own form is left out and
/// counted. ScreenTrail sends the file nowhere (INV-8).
/// </summary>
public static partial class SupportFile
{
    public const string About = "what-is-in-this-file.txt";
    public const string DiagnosticsEntry = "diagnostics.txt";
    public const string VersionsEntry = "versions.txt";
    public const string LogEntry = "service-log.txt";

    /// <summary>Every name the file may hold, and all of them are always there.</summary>
    public static readonly IReadOnlyList<string> Entries = [About, DiagnosticsEntry, VersionsEntry, LogEntry];

    /// <summary>What the window lists before anything is saved.</summary>
    public static readonly IReadOnlyList<string> Holds =
    [
        "The states and counts on this panel",
        "The versions of ScreenTrail, Windows and .NET",
        "The capture service's own log of the last 24 hours: what it did, never what was on screen",
    ];

    public const string LeavesOut = "No screenshots, window titles, transcript, notes, companies, tickets or passwords. ScreenTrail does not send it: you choose who gets it.";

    private static readonly TimeSpan LogSpan = TimeSpan.FromHours(24);

    /// <param name="userName">This PC's Windows user name, taken out wherever it appears.</param>
    /// <param name="machineName">This PC's name, taken out wherever it appears.</param>
    public static void Write(Stream destination, DiagnosticsPanel panel, string windowVersion, string dataDirectory, DateTimeOffset now, string userName, string machineName)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(panel);
        var (log, withheld) = Log(dataDirectory, now);
        string Clean(string text) => Without(Without(LogScrubber.Scrub(text), userName, "[user]"), machineName, "[pc]");

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        Add(zip, About, string.Join('\n', ["ScreenTrail support file", string.Empty, "It holds:", .. Holds.Select(h => "- " + h), string.Empty, LeavesOut, string.Empty]));
        Add(zip, DiagnosticsEntry, Clean(panel.ToClipboardText(now)));
        Add(zip, VersionsEntry, string.Create(CultureInfo.InvariantCulture, $"window  {windowVersion}\nwindows {Environment.OSVersion.Version}\n.net    {Environment.Version}\n"));
        Add(zip, LogEntry, Clean(log) + string.Create(CultureInfo.InvariantCulture, $"\n{withheld} lines left out because ScreenTrail's logger did not write them.\n"));
    }

    private static (string Text, int Withheld) Log(string dataDirectory, DateTimeOffset now)
    {
        var kept = new StringBuilder();
        var withheld = 0;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var day in (DateOnly[])[today.AddDays(-1), today])
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(LocalLog.FileFor(dataDirectory, day));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = kept.Append(CultureInfo.InvariantCulture, $"== {day:yyyy-MM-dd}: no log\n");
                continue;
            }

            _ = kept.Append(CultureInfo.InvariantCulture, $"== {day:yyyy-MM-dd} (UTC)\n");
            var inEvent = false;
            foreach (var line in lines)
            {
                if (EventLine().Match(line) is { Success: true } start)
                {
                    var at = day.ToDateTime(TimeOnly.ParseExact(start.Groups[1].Value, "HH:mm:ss.fff", CultureInfo.InvariantCulture), DateTimeKind.Utc);
                    inEvent = now.UtcDateTime - at <= LogSpan;
                    if (inEvent)
                    {
                        _ = kept.Append(line).Append('\n');
                    }
                }
                else if (inEvent && DetailLine().IsMatch(line))
                {
                    _ = kept.Append(line).Append('\n');
                }
                else if (line.Length > 0 && (inEvent || !DetailLine().IsMatch(line)))
                {
                    withheld++;
                }
            }
        }

        return (kept.ToString(), withheld);
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var entry = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        entry.Write(text);
    }

    private static string Without(string text, string name, string mark) => string.IsNullOrWhiteSpace(name) || name.Length < 3
        ? text
        : Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", mark, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>An event as <see cref="ScrubbingLoggerProvider"/> writes it: the time, the level, the category.</summary>
    [GeneratedRegex(@"^((?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d\.\d{3}) (?:TRACE|DEBUG|INFO |WARN |ERROR|FATAL) [\w.+`]+: ")]
    private static partial Regex EventLine();

    /// <summary>An exception's type, or one of its frames, indented under the event.</summary>
    [GeneratedRegex(@"^    (?:at |---|[\w.+`]+$)")]
    private static partial Regex DetailLine();
}
