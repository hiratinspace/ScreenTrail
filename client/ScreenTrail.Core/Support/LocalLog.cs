using System.Globalization;
using System.Text;
using ScreenTrail.Core.Store;

namespace ScreenTrail.Core.Support;

/// <summary>
/// The capture service's log on this PC (ST-163): the lines the scrubbing logger wrote, one file for each
/// UTC day, today's and yesterday's, at most <see cref="DayLimit"/> bytes each. Read by
/// <see cref="SupportFile"/> when the technician saves one; sent nowhere.
///
/// The file is opened for each write and closed again, so nothing holds it when "Delete everything" sweeps
/// the folder (INV-12). Once a run of the service has seen that asked for it writes nothing more, so the
/// sweep leaves no new file behind it. A write that fails is dropped: a full
/// disk must not cost a session its capture.
/// </summary>
public sealed class LocalLog(string dataDirectory, TimeProvider? time = null) : TextWriter
{
    /// <summary>The folder's name, under the data directory that "Delete everything" empties.</summary>
    public const string FolderName = "logs";

    /// <summary>The most kept of one day. Later lines that day are dropped, so a loop cannot fill the disk.</summary>
    public const int DayLimit = 1024 * 1024;

    private const string Prefix = "service-";
    private const string Extension = ".log";

    private readonly string _dataDirectory = dataDirectory ?? throw new ArgumentNullException(nameof(dataDirectory));
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly StringBuilder _pending = new();
    private DateOnly _swept;
    private bool _erased;

    /// <summary>The same folder the service keeps its store in, for the window, which only reads the log.</summary>
    public static string DefaultDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenTrail");

    public override Encoding Encoding => Encoding.UTF8;

    public static string FileFor(string dataDirectory, DateOnly day) =>
        Path.Combine(dataDirectory, FolderName, Prefix + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Extension);

    public override void Write(char value) => _pending.Append(value);

    public override void Write(string? value) => _pending.Append(value);

    public override void WriteLine(string? value) => _pending.Append(value).Append('\n');

    /// <summary>One event's lines, appended. The logger calls this after each event, under its own lock.</summary>
    public override void Flush()
    {
        var text = _pending.ToString();
        _ = _pending.Clear();
        if (text.Length == 0 || _erased)
        {
            return;
        }

        try
        {
            if (LocalDataEraser.IsPending(_dataDirectory))
            {
                _erased = true;
                return;
            }

            var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
            var file = new FileInfo(FileFor(_dataDirectory, today));
            _ = Directory.CreateDirectory(file.DirectoryName!);
            if (_swept != today)
            {
                Sweep(file.DirectoryName!, today);
                _swept = today;
            }

            if (!file.Exists || file.Length + Encoding.UTF8.GetByteCount(text) <= DayLimit)
            {
                File.AppendAllText(file.FullName, text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dropped: see the class summary.
        }
    }

    private static void Sweep(string folder, DateOnly today)
    {
        foreach (var old in Directory.EnumerateFiles(folder, Prefix + "*" + Extension))
        {
            var name = Path.GetFileNameWithoutExtension(old)[Prefix.Length..];
            if (!DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day < today.AddDays(-1))
            {
                File.Delete(old);
            }
        }
    }
}
