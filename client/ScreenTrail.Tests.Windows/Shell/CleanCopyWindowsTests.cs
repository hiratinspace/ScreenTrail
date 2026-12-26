using System.Diagnostics;
using System.Runtime.Versioning;
using ScreenTrail.Core.Lifecycle;

namespace ScreenTrail.Tests.Windows.Shell;

/// <summary>The clean copy of the capture service (ST-184) where Windows has nothing to start.</summary>
[SupportedOSPlatform("windows")]
public sealed class CleanCopyWindowsTests
{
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
