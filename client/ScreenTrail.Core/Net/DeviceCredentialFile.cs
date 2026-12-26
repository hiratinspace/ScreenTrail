using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The rules for the file the device's sign-in is kept in, apart from how it is protected (DPAPI on
/// Windows), so the Mac suite can hold them (ST-182).
///
/// <b>A save</b> flushes the new file to the disk before it takes the old one's place, and keeps the
/// credential it replaces beside it, protected the same way. At every moment one of the two is whole, so a
/// PC that loses power part way through a save still has a sign-in. The backend accepts the one before
/// until the new one has been used, and the new one is used only after its save has finished.
///
/// <b>The backup is read only when the main file is there and damaged.</b> A main file that opens always
/// wins. One that another program holds for a moment is not damaged: the backup may be a credential the
/// backend has already retired, so nothing is presented until the main file can be read. And one that is
/// not there was removed, because a save never leaves it missing: the PC is signed out, and the backup
/// goes too rather than bringing back what somebody deleted (INV-12).
///
/// <b>The backup is always the same activation's.</b> Saving another device's credential removes it before
/// anything is written, and a save that cannot remove it fails.
///
/// <b>Which company the PC belongs to has a file of its own</b> (ST-198): the company's id and name, not a
/// secret and not protected, so it can be read when the sign-in cannot. A save writes it first, so there is
/// never a sign-in whose company is not on record. With no sign-in to answer with, <see cref="Load"/>
/// answers with what the record says and <see cref="DeviceCredential.SignInLost"/>. Only
/// <see cref="Clear"/> removes it ("delete everything"), and the uninstall
/// (<see cref="Install.InstalledFootprint.Secrets"/>).
/// </summary>
public sealed class DeviceCredentialFile : IDeviceCredentials
{
    public const string BackupSuffix = ".bak";

    public const string TemporarySuffix = ".tmp";

    /// <summary>The company's record, in the same folder.</summary>
    public const string CompanyFileName = "device.company";

    private readonly string _path;
    private readonly string _backup;
    private readonly string _temporary;
    private readonly string _company;
    private readonly Func<byte[], byte[]> _protect;
    private readonly Func<byte[], byte[]> _unprotect;
    private readonly Action<SaveStep>? _reached;

    // The device card, the tray and a renewal read this from several threads. A read never meets a save half done.
    private readonly Lock _gate = new();

    /// <param name="path">The main file. The backup and the temporary file are beside it.</param>
    /// <param name="protect">Makes the bytes that go on disk.</param>
    /// <param name="unprotect">Reads them back; throws <see cref="CryptographicException"/> for bytes it did not make.</param>
    public DeviceCredentialFile(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
        : this(path, protect, unprotect, reached: null)
    {
    }

    /// <param name="path">The main file.</param>
    /// <param name="protect">Makes the bytes that go on disk.</param>
    /// <param name="unprotect">Reads them back.</param>
    /// <param name="reached">Told after each step of a save, so a test can stop there as a power loss would.</param>
    internal DeviceCredentialFile(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect, Action<SaveStep>? reached)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(protect);
        ArgumentNullException.ThrowIfNull(unprotect);
        _path = path;
        _backup = path + BackupSuffix;
        _temporary = path + TemporarySuffix;
        _company = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, CompanyFileName);
        _protect = protect;
        _unprotect = unprotect;
        _reached = reached;
    }

    /// <summary>The points of a save between which a PC can lose power.</summary>
    internal enum SaveStep
    {
        CompanyRecorded,
        BackupSettled,
        NewFileFlushed,
        Replaced,
    }

    private enum FileState
    {
        /// <summary>Not there.</summary>
        Missing,

        /// <summary>There, and not to be opened now: held by another program, or access refused.</summary>
        Unavailable,

        /// <summary>There and read, and not a credential this account wrote.</summary>
        Damaged,

        Readable,
    }

    public DeviceCredential? Load()
    {
        lock (_gate)
        {
            var main = Read(_path);
            if (main.State == FileState.Missing)
            {
                RemoveOrphanedBackup();
                return CompanyAlone();
            }

            if (main.State != FileState.Damaged || Read(_backup) is not { Credential: { } before })
            {
                return main.Credential ?? CompanyAlone();
            }

            // Asked once more, now that the protection has just opened a file: a moment in which Windows
            // could not unprotect anything looks the same as damage, and a main file that opens wins.
            var again = Read(_path);
            if (again.State != FileState.Damaged)
            {
                return again.Credential ?? CompanyAlone();
            }

            // The one before may be from before the company's id was known. Same activation, same company.
            return before.TenantId is null && ReadCompany().Company is { } company ? before with { TenantId = company.TenantId } : before;
        }
    }

    public void Save(DeviceCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        lock (_gate)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var contents = _protect(JsonSerializer.SerializeToUtf8Bytes(credential));

            RecordCompany(credential);
            _reached?.Invoke(SaveStep.CompanyRecorded);

            SettleBackup(credential);
            _reached?.Invoke(SaveStep.BackupSettled);

            WriteFlushed(_temporary, contents);
            _reached?.Invoke(SaveStep.NewFileFlushed);

            File.Move(_temporary, _path, overwrite: true);
            _reached?.Invoke(SaveStep.Replaced);
        }
    }

    /// <summary>
    /// Removes the credential, the one before it and the copy an interrupted <see cref="Save"/> leaves
    /// ("delete everything", INV-12). The main file goes first: without it the backup is never read. All
    /// are tried even when one will not go, and then the first failure is thrown, so the caller still
    /// knows something was left. The company's record goes last, so a PC stopped part way still knows whose
    /// it is until nothing is left.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            Exception? failed = null;
            foreach (var file in (string[])[_path, _backup, _temporary, _company + TemporarySuffix, _company])
            {
                try
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed ??= ex;
                }
            }

            if (failed is not null)
            {
                ExceptionDispatchInfo.Throw(failed);
            }
        }
    }

    /// <summary>
    /// What is known of a PC with no sign-in to read: its company, or, when the record is there and cannot
    /// be read, only that it had one. Null for a PC with no record, which was never activated.
    /// </summary>
    private DeviceCredential? CompanyAlone()
    {
        var (there, company) = ReadCompany();
        return there ? new DeviceCredential(string.Empty, company?.TenantName ?? string.Empty, Guid.Empty, default, company?.TenantId) : null;
    }

    /// <summary>
    /// Writes the record when it does not say this already. One that will not be written does not stop the
    /// save: by then an activation's code is used, and the next sign-in tries again.
    /// </summary>
    private void RecordCompany(DeviceCredential credential)
    {
        if (credential.TenantId is not { } id)
        {
            return;
        }

        var record = new CompanyRecord(id, credential.TenantName);
        if (ReadCompany().Company == record)
        {
            return;
        }

        try
        {
            WriteFlushed(_company + TemporarySuffix, JsonSerializer.SerializeToUtf8Bytes(record));
            File.Move(_company + TemporarySuffix, _company, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Held by another program.
        }
    }

    /// <returns>Whether there is a record at all, and what it says when it can be read.</returns>
    private (bool There, CompanyRecord? Company) ReadCompany()
    {
        try
        {
            var company = JsonSerializer.Deserialize<CompanyRecord>(File.ReadAllBytes(_company));
            return (true, company is { TenantName: not null } && company.TenantId != Guid.Empty ? company : null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (true, null);
        }
    }

    /// <summary>
    /// Makes the backup what it should be once <paramref name="next"/> is the main file: the credential that
    /// is there now, when it is the same activation's. A damaged main file is never copied over a backup
    /// that still opens. Anything else beside it belongs to an earlier activation, or to one somebody
    /// removed, and goes before the new credential is written.
    /// </summary>
    private void SettleBackup(DeviceCredential next)
    {
        var main = Read(_path);
        if (main is { Credential: { } current, Contents: { } contents } && SameActivation(current, next))
        {
            try
            {
                // In place: until the main file is replaced it is whole, so a backup cut short here costs nothing.
                WriteFlushed(_backup, contents);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held by another program. The sign-in itself is still saved, as it was before there was a backup.
            }

            return;
        }

        var kept = main.State is FileState.Damaged or FileState.Unavailable
            && Read(_backup).Credential is { } before
            && SameActivation(before, next);
        if (!kept && File.Exists(_backup))
        {
            File.Delete(_backup);
        }
    }

    /// <summary>Each activation gets a device id of its own, whoever activates and for whichever company.</summary>
    private static bool SameActivation(DeviceCredential one, DeviceCredential other) =>
        one.DeviceId == other.DeviceId && string.Equals(one.TenantName, other.TenantName, StringComparison.Ordinal);

    private void RemoveOrphanedBackup()
    {
        try
        {
            if (File.Exists(_backup))
            {
                File.Delete(_backup);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never read while the main file is missing, and removed before another credential is saved.
        }
    }

    private FileContents Read(string file)
    {
        byte[] contents;
        try
        {
            contents = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new FileContents(FileState.Missing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileContents(FileState.Unavailable);
        }

        try
        {
            return JsonSerializer.Deserialize<DeviceCredential>(_unprotect(contents)) is { RefreshToken.Length: > 0 } credential
                ? new FileContents(FileState.Readable, contents, credential)
                : new FileContents(FileState.Damaged);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return new FileContents(FileState.Damaged);
        }
    }

    private static void WriteFlushed(string file, byte[] contents)
    {
        using var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(contents);
        stream.Flush(flushToDisk: true);
    }

    private sealed record CompanyRecord(Guid TenantId, string TenantName);

    private readonly record struct FileContents(FileState State, byte[]? Contents = null, DeviceCredential? Credential = null);
}
