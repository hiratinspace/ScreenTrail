using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using ScreenTrail.Core.Capabilities;
using ScreenTrail.Service.Capabilities;
using ScreenTrail.Service.Speech;

namespace ScreenTrail.Tests.Windows;

/// <summary>
/// The one place a Windows test decides it cannot run, and says so where a workflow can see it (ST-018).
///
/// Every test in this project is here because it needs something only a real machine has: a desktop
/// session, a screen to capture, an OCR language pack. When the machine does not have it, skipping is the
/// honest outcome: a foreground test on a machine with no foreground proves nothing, and passing it
/// vacuously would be worse than not running it.
///
/// What was not honest was the silence. The <c>NO-DESKTOP</c> marker exists so a run that verified
/// nothing fails instead of going green, but it was written by <see cref="DesktopWindow.RequireForeground"/>
/// (which a test only reaches after it has already constructed a window). The ten tests most at risk
/// asked the capability probe first and returned before building anything, so they skipped in silence and
/// the canary reported success (weaknesses P1-4). Asking through here writes the marker first.
///
/// Test counts are the other half. <c>dotnet test</c> exits 0 when every test skips, so the skip count is
/// checked against a committed baseline in <c>skip-baseline.json</c>; see
/// <c>scripts/windows/check-skips.ps1</c>.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Hardware
{
    /// <summary>Whether a timing measured on this machine is worth enforcing a budget against.</summary>
    public static bool PerformanceCounts => !string.Equals(
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"), "github-hosted", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this is a virtual machine, by what its firmware calls itself (<see cref="TestMachine"/>,
    /// ST-168). The hardware checks run on one since the spare laptop went. A machine whose firmware names
    /// no hypervisor is a real one, and everything is enforced on it.
    /// </summary>
    public static bool IsVirtualMachine => Firmware.Value.Virtual;

    /// <summary>"VMware, Inc. VMware20,1": the firmware's maker and product, for a report. Not a name anyone chose.</summary>
    public static string MachineModel => Firmware.Value.Model;

    private static readonly Lazy<(bool Virtual, string Model)> Firmware = new(() =>
    {
        using var bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        var maker = bios?.GetValue("SystemManufacturer") as string;
        var product = bios?.GetValue("SystemProductName") as string;
        return (TestMachine.IsVirtual(maker, product), $"{maker ?? "unnamed"} {product ?? "unnamed"}".Trim());
    });

    /// <summary>The words a skip says when the one thing missing is a microphone, on a virtual machine.</summary>
    public const string NoMicrophoneMarker = "NO-MICROPHONE (virtual machine)";

    /// <summary>
    /// Whether this is a virtual machine with no capture endpoint at all, which is how the virtual test
    /// machine is set up on purpose: nothing it runs may listen to the room it is in. A laptop with its
    /// microphone unplugged or switched off is not this, and a test that needs one still fails there.
    /// </summary>
    public static bool IsVirtualMachineWithoutAMicrophone => IsVirtualMachine && new WindowsMicrophone().Devices().Count == 0;

    /// <summary>
    /// Ends a test as skipped, after everything else it checks has passed, because the part that needs a
    /// microphone cannot run on a virtual machine that has none. Recorded first, and named for the skip
    /// gate, which lets exactly this test skip with exactly these words (<c>skip-baseline.json</c>).
    /// </summary>
    public static void SkipForNoMicrophone(string held, string notChecked, [CallerMemberName] string test = "")
    {
        if (!IsVirtualMachineWithoutAMicrophone)
        {
            throw new InvalidOperationException("Only a virtual machine with no microphone may skip for want of one.");
        }

        var why = $"{NoMicrophoneMarker}: {test}: {held} Not checked on this machine ({MachineModel}): {notChecked}";
        Measurements.Record(why);
        Assert.Skip(why);
    }

    /// <summary>Skips unless this machine has an interactive desktop, recording why when it does not.</summary>
    public static void RequireDesktop([CallerMemberName] string test = "") =>
        Require(Capability.DesktopSession, "no interactive desktop", test);

    /// <summary>Skips unless this machine can take a screenshot of a real window.</summary>
    public static void RequireScreenCapture([CallerMemberName] string test = "")
    {
        Require(Capability.DesktopSession, "no interactive desktop", test);
        Require(Capability.ScreenCapture, "screen capture is blocked", test);
    }

    private static void Require(Capability capability, string why, string test)
    {
        var check = new WindowsCapabilityProbe().Probe()[capability];
        if (check.State == CapabilityState.Ok)
        {
            return;
        }

        // Written before the skip, because a skip is where this stops being visible. The workflow greps
        // the measurements file for the marker and fails the job on it.
        Measurements.Record($"{DesktopWindow.NoDesktopMarker}: {test} skipped: {why} ({check.Message})");
        Assert.Skip($"{test}: {why}. {check.Message}");
    }
}
