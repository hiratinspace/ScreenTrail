using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace ScreenTrail.Core.Update;

/// <summary>Reads a package's Authenticode signer. On Windows, WinVerifyTrust through the open handle.</summary>
public interface IPackagePublisher
{
    /// <summary>The signer, when Windows accepts the signature and its chain; null otherwise.</summary>
    PublisherIdentity? Read(string path, SafeFileHandle file);
}

/// <summary>Starts a verified update (the setup program, DEC-05) and reports its exit code when it finishes.</summary>
public interface IInstallerLauncher
{
    Task<int> RunAsync(string package, CancellationToken ct = default);
}

/// <summary>
/// Where an open package really is, read from its handle (review finding C-03), so the setup program is
/// started on the file that was checked and not on a path that a link could aim elsewhere afterwards.
/// </summary>
/// <param name="FinalPath">The path Windows reports for the open handle, which the setup program is started with.</param>
/// <param name="ExpectedPath">The package's own path, in the same long form, links not followed.</param>
/// <param name="LocalFixedVolume">Whether the file is on a local fixed disk, not a network share or a removable drive.</param>
/// <param name="ThroughLink">Whether the file, or any folder from the volume's root down to it, is a link (a reparse point).</param>
public sealed record PackagePlace(string FinalPath, string ExpectedPath, bool LocalFixedVolume, bool ThroughLink);

/// <summary>Reads where an open package is. Null when Windows cannot say.</summary>
public interface IPackagePlace
{
    PackagePlace? Read(string path, SafeFileHandle file);
}

/// <param name="Refusal">Why nothing was started, for the technician.</param>
public sealed record InstallAnswer(bool Ok, string? Refusal);

/// <summary>
/// Installs a downloaded update when the technician asks (ST-113, ADR-0008).
///
/// <b>Never while a session is recording</b>, and nothing starts a session while the setup program runs:
/// both come from one step, <paramref name="holdSessions"/>, which the session machine answers under its
/// own transition lock (<c>SessionMachine.HoldStartsAsync</c>). It refuses while a session is under way
/// and, once granted, every start path (automatic, the hotkey, the pipe) is refused until it is released,
/// so a session cannot begin in the gap between the check and the installer ending the service.
///
/// <b>Checked again immediately before it is launched</b>, because the package has been sitting in a
/// folder of the technician's since it was downloaded. The file is opened so that nobody can write,
/// rename or delete it while the handle is open; its size and SHA-256 are read through that handle and
/// compared with the verified manifest; Windows checks its signature through the same handle, and its
/// publisher must be the running service's publisher, by identity rather than by leaf certificate, with
/// a timestamp. Only then is the setup program started, and the handle is held until it exits, so what
/// it runs is what was checked. Its engine copies the package into the administrators-only Package
/// Cache before Windows Installer reads it, so a later repair never reads this folder (C-01).
///
/// The service has no administrator rights and does not get any: the setup program asks for them (UAC)
/// for the per-machine package, and a technician who cannot give them gets their MSP to push the update
/// instead.
/// </summary>
/// <param name="holdSessions">Holds new sessions back until disposed; null while a session is under way.</param>
public sealed class UpdateInstaller(
    UpdateService updates,
    IPackagePublisher publisher,
    IInstallerLauncher launcher,
    IPackagePlace place,
    PublisherIdentity? running,
    Func<CancellationToken, Task<IDisposable?>> holdSessions,
    Action? sessionsReleased = null)
{
    public const string DuringSession = "A session is recording. Finish it, then install the update.";

    public const string NothingReady = "No update is ready to install.";

    public const string CheckRunning = "A check for updates is running. Try again in a moment.";

    public const string PolicyRefused = "The update policy changed since this update was downloaded, so it was not installed. ScreenTrail checks again.";

    public const string FolderRefused = "ScreenTrail's update folder could not be checked, so the update was not installed.";

    public const string PlaceRefused = "The downloaded update is not where ScreenTrail saved it, or is reached through a link or a network folder, so it was not installed.";

    /// <summary>How long Install waits for a check in progress before it says so instead.</summary>
    private static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(2);

    private readonly UpdateService _updates = updates ?? throw new ArgumentNullException(nameof(updates));
    private readonly IPackagePublisher _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
    private readonly IInstallerLauncher _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    private readonly IPackagePlace _place = place ?? throw new ArgumentNullException(nameof(place));
    private readonly Func<CancellationToken, Task<IDisposable?>> _holdSessions = holdSessions ?? throw new ArgumentNullException(nameof(holdSessions));
    private readonly PublisherIdentity? _running = running;
    private readonly Action _released = sessionsReleased ?? (() => { });

    /// <summary>The setup program this started is running. No session may start meanwhile.</summary>
    public bool Installing { get; private set; }

    /// <summary>Finishes when the setup program has exited, after an install that started. For tests and the host's shutdown.</summary>
    public Task Finished { get; private set; } = Task.CompletedTask;

    private readonly Lock _gate = new();

    public async Task<InstallAnswer> InstallAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (Installing)
            {
                return new InstallAnswer(false, "The update is already being installed.");
            }

            // Claimed now, so a second press while this one is checking is refused rather than run twice.
            Installing = true;
        }

        IDisposable? exclusive = null;
        IDisposable? hold = null;
        FileStream? package = null;
        var started = false;
        try
        {
            // The check's own lock, so a check that finds a new release cannot replace the package this
            // is verifying, nor a refusal here delete the one that check kept (2026-10-29 review).
            // Briefly: Install is answered on the pipe's worker, and a check may be downloading a package
            // for minutes. Waiting that long would hold every other question behind it (second review).
            exclusive = await _updates.TryExclusiveAsync(CheckWait, ct).ConfigureAwait(false);
            if (exclusive is null)
            {
                return Refused(CheckRunning);
            }

            if (_updates.Status.State != UpdateState.Ready || _updates.Ready is not { } ready)
            {
                return Refused(NothingReady);
            }

            // The policy now, not the one of the check that downloaded it (C-12): an admin who has since
            // turned checks off, or locked another channel, has ruled this package out. The check runs
            // again so Settings catches up.
            var policy = _updates.CurrentPolicy();
            if (policy.Every is null || policy.Channel != ready.Manifest.Channel)
            {
                _updates.CheckSoon();
                return Refused(PolicyRefused);
            }

            if (_running is null)
            {
                return Refused(PublisherIdentity.Mismatch(null, null)!);
            }

            // The folder is checked again (C-03): it was checked when the package downloaded, perhaps days
            // ago, and a folder that has since become a link is refused before anything in it is opened.
            if (!_updates.PrepareFolder())
            {
                return Refused(FolderRefused);
            }

            hold = await _holdSessions(ct).ConfigureAwait(false);
            if (hold is null)
            {
                return Refused(DuringSession);
            }

            // Opened so that nothing can write, rename or delete it while the handle is open: what is
            // checked here is what the setup program runs.
            try
            {
                package = new FileStream(ready.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Discarded(ready, "The downloaded update could not be opened to be checked, so it was not installed.");
            }

            // Bound to the file, not the path (C-03): the path Windows reports for this handle must be the
            // package's own, on a local fixed disk, with no link anywhere on the way, and it is that path
            // the signature is read for and the setup program is started on.
            if (_place.Read(ready.Path, package.SafeFileHandle) is not { LocalFixedVolume: true, ThroughLink: false } where
                || !string.Equals(where.FinalPath, where.ExpectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return await DiscardAsync(package, ready, PlaceRefused).ConfigureAwait(false);
            }

            if (package.Length != ready.Manifest.Package.Size)
            {
                return await DiscardAsync(package, ready, "The downloaded update changed size since it was downloaded, so it was not installed.").ConfigureAwait(false);
            }

            var hash = await SHA256.HashDataAsync(package, ct).ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexStringLower(hash), ready.Manifest.Package.Sha256, StringComparison.Ordinal))
            {
                return await DiscardAsync(package, ready, "The downloaded update changed since it was downloaded, so it was not installed.").ConfigureAwait(false);
            }

            if (PublisherIdentity.Mismatch(_running, _publisher.Read(where.FinalPath, package.SafeFileHandle)) is { } stranger)
            {
                return await DiscardAsync(package, ready, stranger).ConfigureAwait(false);
            }

            _updates.Installing();
            Finished = AfterAsync(_launcher.RunAsync(where.FinalPath, CancellationToken.None), package, hold);
            started = true;
            return new InstallAnswer(true, null);
        }
        finally
        {
            exclusive?.Dispose();
            if (!started)
            {
                if (package is not null)
                {
                    await package.DisposeAsync().ConfigureAwait(false);
                }

                if (hold is not null)
                {
                    hold.Dispose();
                    _released();
                }

                lock (_gate)
                {
                    Installing = false;
                }
            }
        }
    }

    /// <summary>Holds the file and the sessions until the setup program has gone, then says how it went.</summary>
    private async Task AfterAsync(Task<int> exited, FileStream package, IDisposable hold)
    {
        int code;
        try
        {
            code = await exited.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            code = -1;
        }
        finally
        {
            await package.DisposeAsync().ConfigureAwait(false);
            hold.Dispose();
        }

        lock (_gate)
        {
            Installing = false;
        }

        // A tool that took focus while the hold was in force was refused its session, so the host decides
        // the window in front again. Nothing lets a session start while the setup program runs.
        _released();

        // Most often this process does not see it: the installer ends it to replace it.
        if (code is 0 or 3010)
        {
            _updates.InstalledNow("The update was installed. ScreenTrail starts again at your next sign-in.");
            return;
        }

        _updates.StillReady(code switch
        {
            1602 or 1223 => "The update was cancelled at the administrator prompt. It is still ready to install.",
            _ => $"The setup program stopped without installing the update (code {code}). It is still ready to install.",
        });
    }

    private static InstallAnswer Refused(string reason) => new(false, reason);

    /// <summary>Closes the package first: Windows will not delete a file this process holds open.</summary>
    private async Task<InstallAnswer> DiscardAsync(FileStream package, ReadyUpdate checkedPackage, string reason)
    {
        await package.DisposeAsync().ConfigureAwait(false);
        return Discarded(checkedPackage, reason);
    }

    private InstallAnswer Discarded(ReadyUpdate checkedPackage, string reason)
    {
        _updates.Discard(checkedPackage, reason);
        return new InstallAnswer(false, reason);
    }
}
