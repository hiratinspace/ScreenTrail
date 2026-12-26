using System.ComponentModel;
using System.Diagnostics;
using ScreenTrail.Core.Ipc;
using ScreenTrail.Core.Lifecycle;
using ScreenTrail.Tests.Security;

namespace ScreenTrail.Tests.Lifecycle;

/// <summary>
/// The capture service starts one clean copy of itself in place of refusing (ST-184), and nothing else does:
/// not another build, not a mode that runs once, and never the copy.
/// </summary>
public sealed class CleanCopyTests
{
    private const string Service = "/Program Files/ScreenTrail/ScreenTrail.Service.exe";

    [Fact]
    public void TheInstalledServiceStartsOneCopyWithTheSameArgumentsAndTheMark()
    {
        var started = new List<ProcessStartInfo>();

        Assert.True(CleanCopy.TryStart(installerBuild: true, ["--one", "two words", "a\"b"], Service, Starts(started)));

        var copy = Assert.Single(started);
        Assert.Equal(["--one", "two words", "a\"b", CleanCopy.Flag], copy.ArgumentList);
        Assert.Equal(Service, copy.FileName);
        Assert.Equal(Path.GetDirectoryName(Service), copy.WorkingDirectory);
        Assert.False(copy.UseShellExecute);
        Assert.Equal("0", copy.Environment[RunningHonestly.DiagnosticsSwitch]);
        Assert.Empty(RunningHonestly.ForeignCodeRequested(name => copy.Environment.TryGetValue(name, out var value) ? value : null));
    }

    [Fact]
    public void TheCopyNeverStartsAnother()
    {
        // A setting that came back (something puts it into every process, say) would otherwise be a chain of
        // processes without an end. The copy refuses instead.
        var started = new List<ProcessStartInfo>();
        Assert.True(CleanCopy.TryStart(installerBuild: true, [], Service, Starts(started)));

        Assert.False(CleanCopy.TryStart(installerBuild: true, [.. started[0].ArgumentList], Service, Starts(started)));
        Assert.False(CleanCopy.TryStart(installerBuild: true, ["--CLEAN-COPY"], Service, Starts(started)));
        _ = Assert.Single(started);
    }

    [Fact]
    public void TheMarkLiftsNoRefusal()
    {
        // The refusal reads the environment and the build, and is never told the arguments.
        var refusal = typeof(RunningHonestly).GetMethod(nameof(RunningHonestly.WhyNotToStart))!;

        Assert.Equal([typeof(bool), typeof(Func<string, string?>)], refusal.GetParameters().Select(p => p.ParameterType));
        Assert.NotNull(RunningHonestly.WhyNotToStart(development: false, name => name == "CORECLR_ENABLE_PROFILING" ? "1" : null));
    }

    [Theory]
    [InlineData("--capabilities")]
    [InlineData("--transcribe", "recording.wav", "--model", "base.en")]
    [InlineData("--uninstall-cleanup")]
    [InlineData("--upgrade-release")]
    public void AModeThatRunsOnceKeepsItsRefusal(params string[] args)
    {
        // Whoever ran it reads its output and its exit code, which a second process could not give them.
        var started = new List<ProcessStartInfo>();

        Assert.False(CleanCopy.TryStart(installerBuild: true, args, Service, Starts(started)));
        Assert.Empty(started);
    }

    [Fact]
    public void OnlyTheInstallersBuildStartsACopy()
    {
        var started = new List<ProcessStartInfo>();

        Assert.False(CleanCopy.TryStart(installerBuild: false, [], Service, Starts(started)));
        Assert.Empty(started);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithoutItsOwnPathItRefuses(string? path)
    {
        var started = new List<ProcessStartInfo>();

        Assert.False(CleanCopy.TryStart(installerBuild: true, [], path, Starts(started)));
        Assert.Empty(started);
    }

    [Fact]
    public void ACopyThatCannotBeStartedIsARefusal()
    {
        // Application control blocking it, the file gone, access denied, or Windows starting nothing.
        Assert.False(CleanCopy.TryStart(installerBuild: true, [], Service, _ => throw new Win32Exception(5)));
        Assert.False(CleanCopy.TryStart(installerBuild: true, [], Service, _ => throw new InvalidOperationException()));
        Assert.False(CleanCopy.TryStart(installerBuild: true, [], Service, _ => throw new FileNotFoundException()));
        Assert.False(CleanCopy.TryStart(installerBuild: true, [], Service, _ => throw new UnauthorizedAccessException()));
        Assert.False(CleanCopy.TryStart(installerBuild: true, [], Service, _ => false));
    }

    [Fact]
    public void TheServiceStartsTheCopyOnlyInPlaceOfRefusingAndEndsAtOnce()
    {
        // Program.cs has no seam, so its text is held: the copy is started inside the refusal and nowhere
        // else, so an ordinary start is one process; after the installer's steps, which never refuse; and
        // before the single-instance name, which only the copy takes.
        var program = File.ReadAllText(ClientSources.Of("ScreenTrail.Service").Single(file => Path.GetFileName(file) == "Program.cs"));

        var refusal = program.IndexOf("RunningHonestly.WhyNotToStart(", StringComparison.Ordinal);
        var copy = program.IndexOf("CleanCopy.TryStart(BuildKind.Installer, args, Environment.ProcessPath,", StringComparison.Ordinal);
        var refused = program.IndexOf("return 4;", refusal, StringComparison.Ordinal);
        Assert.True(refusal > 0 && refusal < copy && copy < refused, "the copy is not started in place of the refusal");
        Assert.Equal(copy, program.LastIndexOf("CleanCopy.TryStart(", StringComparison.Ordinal));
        Assert.Matches(@"CleanCopy\.TryStart\([^{]*\)\s*\{\s*return 0;\s*\}\s*Console\.Error\.WriteLine\(refusal\);\s*return 4;", program[refusal..]);

        foreach (var earlier in new[] { "UninstallCleanup.Run(", "UpgradeRelease.Run(" })
        {
            Assert.True(program.IndexOf(earlier, StringComparison.Ordinal) < copy, $"'{earlier}' comes after the copy");
        }

        foreach (var later in new[] { "Transcribe.RunAsync(", "ServiceStart.RefuseIfUnfit(", "SingleInstance.TryAcquire", "WindowsApplicationRestart.Register(", "Host.CreateApplicationBuilder" })
        {
            Assert.True(program.IndexOf(later, StringComparison.Ordinal) > refused, $"'{later}' comes before the refusal");
        }
    }

    [Fact]
    public void ARealCopyGetsTheArgumentsAndNoneOfTheSettings()
    {
        // The system's own shell in the service's place, so the arguments and the environment are read back
        // from a real child. cmd echoes the rest of its command line, quotes and all.
        var windows = OperatingSystem.IsWindows();
        string[] args = windows
            ? ["/d", "/c", "set&echo", "arg=", "two words"]
            : ["-c", "for a in \"$@\"; do echo \"arg=$a\"; done; env", "sh", "two words"];
        var shell = windows ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh";
        var output = string.Empty;

        Assert.True(CleanCopy.TryStart(installerBuild: true, args, shell, start =>
        {
            start.RedirectStandardOutput = true;
            start.CreateNoWindow = true;
            using var child = Process.Start(start)!;
            output = child.StandardOutput.ReadToEnd();
            return child.WaitForExit(30_000);
        }));

        var lines = output.Split('\n').Select(line => line.Trim()).ToArray();
        string[] arrived = windows ? [$"arg= \"two words\" {CleanCopy.Flag}"] : ["arg=two words", "arg=" + CleanCopy.Flag];
        Assert.Equal(arrived, lines.Where(line => line.StartsWith("arg=", StringComparison.Ordinal)));
        Assert.Contains("DOTNET_EnableDiagnostics=0", lines);
        Assert.Single(lines, line => line.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) || line.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) || line.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase));
    }

    private static Func<ProcessStartInfo, bool> Starts(List<ProcessStartInfo> started) => start =>
    {
        started.Add(start);
        return true;
    };
}
