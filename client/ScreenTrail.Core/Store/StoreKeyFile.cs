namespace ScreenTrail.Core.Store;

/// <summary>
/// The rules for the file the store key is kept in, apart from how the key is protected (DPAPI on Windows),
/// so the Mac suite can hold them (F-10).
///
/// A key file is written once and never replaced while there is anything it could open. The one exception
/// is a zero-length file (a first write from before the key was placed whole by a move) beside a store that
/// holds nothing either: there is nothing a key could open, so it is "no key yet". A file with any bytes in
/// it, zeros included, is kept and refused when it will not unprotect (DEC-30 option 1).
/// </summary>
public static class StoreKeyFile
{
    /// <summary>
    /// Whether <paramref name="keyFile"/> is there and empty, while the store beside it, and its log, are
    /// absent or empty. Only then may a new key take its place.
    /// </summary>
    public static bool NoKeyYet(string keyFile, string storeFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(storeFile);
        var key = new FileInfo(keyFile);
        return key.Exists && key.Length == 0 && !HoldsAnything(storeFile) && !HoldsAnything(storeFile + "-wal");
    }

    /// <summary>
    /// Writes <paramref name="contents"/> to a file of its own beside <paramref name="path"/>, flushed to the
    /// disk, then moves it into place without overwriting. False when a file is already there (another
    /// process won the race): its key is the one to use, and nothing of this one is left behind.
    /// </summary>
    public static bool TryPlace(string path, ReadOnlySpan<byte> contents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporary, path, overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(path))
            {
                return false;
            }
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// Takes away a key file that <see cref="NoKeyYet"/> found empty, so a new one can be placed.
    /// Checked again just before, so a key another process placed meanwhile is never removed.
    /// </summary>
    public static void RemoveUnwritten(string keyFile, string storeFile)
    {
        if (NoKeyYet(keyFile, storeFile))
        {
            File.Delete(keyFile);
        }
    }

    private static bool HoldsAnything(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length > 0;
    }
}
