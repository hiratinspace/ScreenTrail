using System.Diagnostics;

namespace ScreenTrail.Tests.Windows;

/// <summary>ST-168 probe, temporary: the skip gate's own cases, run on the test machine's Windows PowerShell.</summary>
public sealed class SkipGateProbeTests
{
    [Fact]
    public void TheSkipGatesCasesPass()
    {
        var root = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Not in a workflow run.");
        var script = Path.Combine(root!, "scripts", "windows", "check-skips.Tests.ps1");
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment.Remove("GITHUB_STEP_SUMMARY");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Measurements.Record("Probe, skip gate cases: exit " + process.ExitCode + ": " + output.ReplaceLineEndings(" / "));
        Assert.Equal(0, process.ExitCode);
    }
}
