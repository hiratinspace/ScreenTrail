using System.Text.RegularExpressions;

namespace ScreenTrail.Tests.Security;

/// <summary>
/// What the two processes do before any of their own code runs, and how the service logs (ST-011,
/// ST-012; 2026-10-12 review, S-33 and T-115).
///
/// Both are read from the files rather than from a build, because neither project can be loaded here:
/// the service and the UI are Windows-only, and a top-level <c>Program.cs</c> has no seam a test could
/// call. What is pinned is the text that the behaviour turns on, which is also what a hurried change
/// would edit.
/// </summary>
public sealed class ProcessStartupTests
{
    [Fact]
    public void TheServiceLogsOnlyThroughTheScrubber()
    {
        // INV-10. The host builder adds its default sinks (console, debug, and on Windows the Event
        // Log) unless they are cleared, and every one of them would carry unscrubbed lines. Dropping
        // the ClearProviders call would send the raw text to the Event Log without any test noticing.
        var program = File.ReadAllText(Source("ScreenTrail.Service", "Program.cs"));

        Assert.Contains("Logging.ClearProviders()", program, StringComparison.Ordinal);
        // Two: standard error, and the log a support file reads, which also leaves out exceptions' messages (ST-163).
        Assert.Equal(2, Regex.Count(program, @"\.AddProvider\("));
        Assert.Equal(2, Regex.Count(program, @"\.AddProvider\(new ScrubbingLoggerProvider\("));
        Assert.Matches(@"new ScrubbingLoggerProvider\(localLog, .*exceptionMessages: false\)", program);
        foreach (var sink in (string[])["AddConsole", "AddSimpleConsole", "AddJsonConsole", "AddDebug", "AddEventLog", "AddEventSourceLogger"])
        {
            Assert.DoesNotContain(sink, program, StringComparison.Ordinal);
        }

        Assert.True(
            program.IndexOf("Logging.ClearProviders()", StringComparison.Ordinal) < program.IndexOf(".AddProvider(", StringComparison.Ordinal),
            "the providers are cleared before the scrubber is added, not after");
    }

    [Fact]
    public void TheServiceLogsAtTheLevelTheEnvironmentAsksFor()
    {
        // ST-011 AC3, found by ST-013's end-to-end run: it started the service with
        // SCREENTRAIL_LOG_LEVEL=Debug and the log held no Debug line. The scrubber was given the level,
        // and the host's own filter, Information unless configured, dropped everything below it before
        // the scrubber saw it. The filter has to be set to the same level.
        var program = File.ReadAllText(Source("ScreenTrail.Service", "Program.cs"));

        var parsed = Regex.Match(program, @"var (\w+) = LogLevels\.Parse\(Environment\.GetEnvironmentVariable\(LogLevels\.Variable\)\);");
        Assert.True(parsed.Success, "the level is read once, from SCREENTRAIL_LOG_LEVEL");
        var level = parsed.Groups[1].Value;
        Assert.Contains($"Logging.SetMinimumLevel({level})", program, StringComparison.Ordinal);
        Assert.Contains($"new ScrubbingLoggerProvider(Console.Error, {level})", program, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ScreenTrail.Service")]
    [InlineData("ScreenTrail.UI")]
    public void BothProcessesRefuseStartupHooksBeforeAnyCodeRuns(string project)
    {
        // S-33. RunningHonestly checks DOTNET_STARTUP_HOOKS at the top of Main, and a startup hook runs
        // before Main: by the time the check ran, the other code had already run. The runtime has a
        // switch that stops it loading hooks at all, and it is set at build time, so there is nothing
        // for an environment variable to ask for.
        var csproj = File.ReadAllText(Source(project, project + ".csproj"));

        Assert.Matches(new Regex(@"<StartupHookSupport>\s*false\s*</StartupHookSupport>"), csproj);
    }

    [Fact]
    public void ASignatureIsNotAskedToExpireWithItsCertificate()
    {
        // S-21. Lifetime signing makes WinVerifyTrust treat a signature as invalid once its certificate
        // expires, timestamp or not. On that date both peer checks would refuse every process, and a
        // shipped build would start calling itself a development build. Only Windows can run the call,
        // so the flag is pinned here where every platform's suite reads it, and the development rule is
        // pinned to "nothing signed this" (DevelopmentBuildTests runs that half on Windows).
        var authenticode = File.ReadAllText(Source("ScreenTrail.Platform", Path.Combine("Ipc", "Authenticode.cs")));
        var signing = File.ReadAllText(Source("ScreenTrail.Platform", Path.Combine("Ipc", "Signing.cs")));

        Assert.DoesNotContain("WTD_LIFETIME_SIGNING_FLAG", authenticode, StringComparison.Ordinal);

        // By value as well as by name: the flag is 0x800, and a literal would ask for it just the same.
        // Every provider flag set is the one this file means to set, and nothing else.
        var flags = authenticode.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("ProvFlags =", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(flags);
        Assert.All(flags, line => Assert.Equal("ProvFlags = WTD_SAFER_FLAG,", line));

        Assert.Contains("Authenticode.IsUnsigned(", signing, StringComparison.Ordinal);
        Assert.DoesNotContain("VerifiedSignerThumbprint", signing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ScreenTrail.Service", "Program.cs", "RunningHonestly.WhyNotToStart(RunningHonestly.IsDevelopment(BuildKind.Installer, Signing.IsDevelopmentBuild))")]
    [InlineData("ScreenTrail.UI", "App.xaml.cs", "Core.Ipc.RunningHonestly.WhyNotToStart(Core.Ipc.RunningHonestly.IsDevelopment(BuildKind.Installer, Platform.Ipc.Signing.IsDevelopmentBuild))")]
    public void BothProcessesRefuseForeignCodeInTheInstallersBuildWhateverItsSignature(string project, string file, string check)
    {
        // B-02: every build is unsigned until the certificate exists, so a refusal keyed on the signature
        // alone was a warning nobody read in the installed product. The installer's build is compiled in.
        var source = File.ReadAllText(Source(project, file));

        Assert.Contains(check, source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"WhyNotToStart\("));
    }

    [Fact]
    public void TheWindowStartsTheServiceThroughTheCleanStart()
    {
        // B-02 (c): the window's Start (banner, tray, the start after setup) gives the service in the
        // installer's build an environment with the runtime's settings removed and diagnostics off.
        var shell = File.ReadAllText(Source("ScreenTrail.UI", Path.Combine("Shell", "LiveShell.cs")));

        Assert.Contains("Process.Start(CaptureServiceStart.StartInfo(path, BuildKind.Installer))", shell, StringComparison.Ordinal);
        Assert.DoesNotContain("new ProcessStartInfo(path)", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSpeechModelLoadsOnlyTheCpuRuntimeItShipsWith()
    {
        // C-04 (hardening): Whisper.net otherwise tries its other runtimes first, by name. Only the CPU
        // runtime ships beside the service, so the order is set to it alone before every model load: the
        // service, --transcribe and the tests all load through this method.
        var recogniser = File.ReadAllText(Source("ScreenTrail.Service", Path.Combine("Speech", "WhisperRecogniser.cs")));

        var order = recogniser.IndexOf("RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];", StringComparison.Ordinal);
        var load = recogniser.IndexOf("WhisperFactory.FromPath(", StringComparison.Ordinal);
        Assert.True(order > 0 && order < load, "the runtime order is set to the CPU runtime alone before the model loads");
        Assert.Single(Regex.Matches(recogniser, @"WhisperFactory\.From"));
    }

    /// <summary>A file in the client's source tree, found from the test binary the way ClientSources finds projects.</summary>
    [Fact]
    public void TheUiIsPerMonitorDpiAwareFromItsManifest()
    {
        // Review finding D-01: with no manifest a WPF process is System DPI aware, and the shell and the
        // pill were stretched as bitmaps, blurry, on a second monitor at another scale.
        var project = File.ReadAllText(Source("ScreenTrail.UI", "ScreenTrail.UI.csproj"));
        Assert.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", project, StringComparison.Ordinal);

        var manifest = System.Xml.Linq.XDocument.Load(Source("ScreenTrail.UI", "app.manifest"));
        var awareness = manifest.Descendants().Single(e => e.Name.LocalName == "dpiAwareness");
        Assert.StartsWith("PerMonitorV2", awareness.Value, StringComparison.Ordinal);
        Assert.Equal("true/pm", manifest.Descendants().Single(e => e.Name.LocalName == "dpiAware").Value);
        Assert.Contains(manifest.Descendants(), e => e.Name.LocalName == "supportedOS" && (string?)e.Attribute("Id") == "{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}");
    }

    private static string Source(string project, string file)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "client", project, file);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"client/{project}/{file} was not found above {AppContext.BaseDirectory}; these tests run from a checkout.");
    }
}
