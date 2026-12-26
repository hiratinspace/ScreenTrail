using System.Diagnostics;
using System.Runtime.Versioning;
using ScreenTrail.Core.Lifecycle;

namespace ScreenTrail.Tests.Windows.Shell;

/// <summary>
/// The clean copy of the capture service (ST-184) as Windows starts it, with cmd in the service's place: the
/// arguments arrive, the mark after them, and none of the runtime's settings do. No desktop is needed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CleanCopyWindowsTests
{
    private static readonly string Shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public void TheCopyGetsTheArgumentsTheMarkAndACleanEnvironment()
    {
        // cmd prints its environment, then echoes the rest of its command line, the mark included, and ends.
        var seen = new List<string>();

        Assert.True(CleanCopy.TryStart(installerBuild: true, ["/d", "/c", "set&echo", "command="], Shell, start =>
        {
            start.RedirectStandardOutput = true;
            start.CreateNoWindow = true;
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (!child.WaitForExit(30_000))
            {
                child.Kill(entireProcessTree: true);
                return false;
            }

            seen.AddRange(output.GetAwaiter().GetResult().Split('\n').Select(line => line.Trim()));
            return true;
        }));

        Assert.Contains("DOTNET_EnableDiagnostics=0", seen);
        Assert.Single(seen, line => line.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(seen, line => line.StartsWith("command=", StringComparison.Ordinal) && line.EndsWith(CleanCopy.Flag, StringComparison.Ordinal));
    }

    [Fact]
    public void AProgramThatIsNotThereMeansNoCopy()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.exe");

        Assert.False(CleanCopy.TryStart(installerBuild: true, [], missing, start =>
        {
            using var child = Process.Start(start);
            return child is not null;
        }));
    }
}
