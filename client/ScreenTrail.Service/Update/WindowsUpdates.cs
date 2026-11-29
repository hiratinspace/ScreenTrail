using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using ScreenTrail.Core.Update;

namespace ScreenTrail.Service.Update;

/// <summary>
/// Starts a verified update, which is ScreenTrail's setup program (ST-113, ADR-0008, DEC-05).
///
/// The verified file itself, by its full path, with the technician's own rights, an argument list and no
/// shell, so nothing on the PATH or in a file association decides what runs. The setup program's engine
/// copies itself and the package into the administrators-only Package Cache before Windows Installer reads
/// them, so the source a later repair goes back to is that copy and never this update folder (review
/// finding C-01). It asks for an administrator's approval (UAC) for the per-machine package, and that
/// prompt names the setup program and its signer. <c>/passive</c> shows progress and nothing to click;
/// <c>/norestart</c> because ScreenTrail never restarts a technician's machine.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class SetupLauncher : IInstallerLauncher
{
    public static IReadOnlyList<string> Arguments { get; } = ["/passive", "/norestart"];

    public async Task<int> RunAsync(string package, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        if (!System.IO.Path.IsPathFullyQualified(package))
        {
            throw new ArgumentException("The setup program is started by its full path.", nameof(package));
        }

        var start = new ProcessStartInfo(package) { UseShellExecute = false, CreateNoWindow = false };
        foreach (var argument in Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The setup program did not start.");
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return process.ExitCode;
    }
}

/// <summary>
/// Where an open package really is (review finding C-03): the path Windows reports for the handle, the
/// package's own path in the same long form (the hosted runner's TEMP, for one, has an 8.3 short name in
/// it), whether the file is on a local fixed disk, and whether the file or any folder from the volume's
/// root down to it is a reparse point (a junction, a symbolic link or a mount point).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPackagePlace : IPackagePlace
{
    private const uint DriveFixed = 3;

    public PackagePlace? Read(string path, SafeFileHandle file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(file);
        if (FinalPath(file) is not { } final || LongPath(System.IO.Path.GetFullPath(path)) is not { } expected)
        {
            return null;
        }

        var root = System.IO.Path.GetPathRoot(final);
        var fixedDisk = !string.IsNullOrEmpty(root) && !root.StartsWith(@"\\", StringComparison.Ordinal) && GetDriveTypeW(root) == DriveFixed;
        return new PackagePlace(final, expected, fixedDisk, ThroughLink(expected));
    }

    /// <summary>The handle's path, normalised, with a drive letter (GetFinalPathNameByHandle), without the \\?\ prefix.</summary>
    internal static string? FinalPath(SafeFileHandle file)
    {
        var buffer = new char[1024];
        var length = GetFinalPathNameByHandleW(file, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        var text = new string(buffer, 0, (int)length);
        return text.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + text[8..]
            : text.StartsWith(@"\\?\", StringComparison.Ordinal) ? text[4..]
            : text;
    }

    private static string? LongPath(string path)
    {
        var buffer = new char[1024];
        var length = GetLongPathNameW(path, buffer, (uint)buffer.Length);
        return length == 0 || length >= buffer.Length ? null : new string(buffer, 0, (int)length);
    }

    /// <summary>Whether the file or any folder above it is a reparse point. One that cannot be read counts as one.</summary>
    private static bool ThroughLink(string path)
    {
        try
        {
            for (FileSystemInfo? at = new FileInfo(path); at is not null; at = at is FileInfo f ? f.Directory : ((DirectoryInfo)at).Parent)
            {
                if (at.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetDriveTypeW(string root);
}

/// <summary>
/// The folder a package waits in: under the technician's own data folder, created so that only they,
/// the system account and administrators can reach it, with inheritance cut, and refused when it is a
/// link (ST-113). What protects the package between this and the setup program is the installer's
/// write-locked handle and its checks; this keeps the folder from being anyone else's to start with.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsUpdateFolder(string path) : IUpdateFolder
{
    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    public void Prepare()
    {
        var folder = new DirectoryInfo(Path);
        if (!folder.Exists)
        {
            folder.Create(Security());
            folder.Refresh();
        }

        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("The update folder is a link.");
        }

        // A folder that was already there (an older build, or anything else that made it first) gets the
        // same permissions, every time, rather than keeping whatever it was made with (2026-10-29 review).
        folder.SetAccessControl(Security());
    }

    internal static DirectorySecurity Security()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var who in new IdentityReference[]
        {
            WindowsIdentity.GetCurrent().User!,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }
}
