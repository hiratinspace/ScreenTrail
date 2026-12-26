using System.ComponentModel;
using System.Diagnostics;
using ScreenTrail.Core.Ipc;
using ScreenTrail.Core.Shell;

namespace ScreenTrail.Core.Lifecycle;

/// <summary>
/// The capture service starting again without the environment settings it refuses to run with (ST-184).
///
/// A developer's tool, or an administrator's machine-wide setting, can leave one of the names in
/// <see cref="RunningHonestly"/> set for everybody. The installer's build then ended at every sign-in with
/// nobody told. Now the service, and only the service, starts one copy of itself with those names removed
/// and the runtime's diagnostics off, the way the window starts it (<see cref="CaptureServiceStart.StartInfo"/>),
/// and ends. Nothing of this process goes on as ScreenTrail: the copy is a new process that loads its own
/// runtime, takes the single-instance name itself and makes every check itself.
///
/// <b>One copy, never a chain.</b> The copy is started with <see cref="Flag"/>, and a process started with it
/// never starts another. The flag lifts no refusal: whoever passes it, a process that still finds such a
/// setting refuses, as every other build and mode does.
/// </summary>
public static class CleanCopy
{
    /// <summary>Marks the copy. All it does is keep that process from starting a copy of its own.</summary>
    public const string Flag = "--clean-copy";

    /// <summary>
    /// Whether a process that is refusing to run starts a clean copy: the installer's build, as the service
    /// itself, and not already the copy. The modes that run once keep their refusal and their exit code,
    /// because whoever ran one is waiting for its answer.
    /// </summary>
    public static bool ShouldStart(bool installerBuild, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return installerBuild && ApplicationRestart.ShouldRegister(args) && !args.Contains(Flag, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The copy: this program, from its own folder, with the same arguments and then <see cref="Flag"/>.</summary>
    public static ProcessStartInfo StartInfo(string path, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var start = CaptureServiceStart.StartInfo(path, installerBuild: true);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.ArgumentList.Add(Flag);
        return start;
    }

    /// <summary>Starts the copy when there is to be one. False means the caller refuses as it always has.</summary>
    /// <param name="installerBuild">This is the installer's build (<c>BuildKind.Installer</c>).</param>
    /// <param name="args">What this process was started with.</param>
    /// <param name="path">This program's own file, or null when Windows does not say.</param>
    /// <param name="start">Starts a process; false when none was started.</param>
    public static bool TryStart(bool installerBuild, IReadOnlyList<string> args, string? path, Func<ProcessStartInfo, bool> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!ShouldStart(installerBuild, args) || string.IsNullOrEmpty(path))
        {
            return false;
        }

        try
        {
            return start(StartInfo(path, args));
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
