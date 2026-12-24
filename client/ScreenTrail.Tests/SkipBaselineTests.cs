using System.Text.Json;

namespace ScreenTrail.Tests;

/// <summary>
/// ST-168: what the Windows skip gate lets through outside its budget is this one test, on the virtual
/// test machine, and nothing else. Another entry has to change this test too, so it is seen in review.
/// </summary>
public sealed class SkipBaselineTests
{
    [Fact]
    public void OnlyTheSignOutStopMaySkipOutsideTheBudgetAndOnlyForWantOfAMicrophone()
    {
        using var baseline = JsonDocument.Parse(File.ReadAllText(BaselinePath()));
        var named = baseline.RootElement.GetProperty("environments").EnumerateObject()
            .Where(environment => environment.Value.TryGetProperty("machineLacks", out _))
            .SelectMany(environment => environment.Value.GetProperty("machineLacks").EnumerateArray()
                .Select(entry => $"{environment.Name} | {entry.GetProperty("test").GetString()} | {entry.GetProperty("mustSay").GetString()}"));

        Assert.Equal(
            ["laptop-capabilities | StopTimeTests.ARecordingServiceStopsInsideTheBudgetWhenWindowsAsksAndIsRecoveredAsPartial(ask: SignOut) | NO-MICROPHONE (virtual machine)"],
            named);
    }

    private static string BaselinePath()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "ScreenTrail.Tests.Windows", "skip-baseline.json")))
        {
            folder = folder.Parent;
        }

        return folder is null
            ? throw new DirectoryNotFoundException("skip-baseline.json was not found above the test binary.")
            : Path.Combine(folder.FullName, "ScreenTrail.Tests.Windows", "skip-baseline.json");
    }
}
