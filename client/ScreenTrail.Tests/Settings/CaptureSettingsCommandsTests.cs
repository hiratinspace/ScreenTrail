using ScreenTrail.Core.Capture;
using ScreenTrail.Core.Input;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Settings;
using ScreenTrail.Core.Speech;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Tests.Settings;

/// <summary>The service's side of Settings → Capture (ST-080): read with the tools and what the policy forces, save and apply, refuse what cannot be saved.</summary>
public sealed class CaptureSettingsCommandsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ReadingReportsTheDocumentWithTheToolsDevicesAndTheForcedScope()
    {
        var commands = Commands(new TenantPolicy("p1", 7, false, false, true));

        var reported = Assert.IsType<CaptureSettingsReported>(await commands.ReplyToAsync(new GetCaptureSettingsCommand { RequestId = 1 }));

        Assert.Equal("rdp", Assert.Single(reported.Tools).Id);
        Assert.Equal(new MicrophoneRow("{0.0.1.00000000}.{built-in}", "Built-in microphone", IsDefault: true), Assert.Single(reported.Microphones));
        Assert.True(reported.PolicyForcesAllWindows);
        Assert.Equal(120, reported.DefaultGraceSeconds);
        Assert.True(reported.Settings.AutoStart);
    }

    [Fact]
    public async Task SavingWritesAppliesAndRefusesABadDocument()
    {
        var applied = new List<CaptureSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);

        var ok = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { AutoStart = false, GraceSeconds = 60 } });
        var bad = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 3, Settings = new CaptureSettings { Sensitivity = "extreme" } });

        Assert.True(ok!.Ok);
        Assert.False(bad!.Ok);
        Assert.Contains("Low, Medium or High", bad.Error, StringComparison.Ordinal);
        Assert.False(Assert.Single(applied).AutoStart);
        Assert.Equal(60, new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Load().GraceSeconds);
        Assert.Null(await commands.HandleAsync(new StartCommand { RequestId = 4 }));
    }

    [Fact]
    public async Task AllWindowsOverThePipeWithoutAConfirmationIsRefused()
    {
        // INV-5 and A-03 (d): every window is an opt-in somebody confirmed, so the service asks for the
        // token as well as the screen asking for the tick. Turning it off again needs none.
        var applied = new List<CaptureSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);

        var refused = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { CaptureAllWindows = true } }, TestContext.Current.CancellationToken);

        Assert.False(refused!.Ok);
        Assert.Empty(applied);
        Assert.False(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Load().CaptureAllWindows);
    }

    [Fact]
    public async Task AllWindowsWithTheConnectionsTokenIsSavedAndTurningItOffNeedsNone()
    {
        var commands = Commands(TenantPolicy.Default);
        var window = Guid.NewGuid();
        var issued = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = CaptureSettingsCommands.ConfirmAction }, window);
        Assert.NotNull(issued);

        var on = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { CaptureAllWindows = true }, Confirmation = issued.Token }, window, TestContext.Current.CancellationToken);
        var off = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 3, Settings = new CaptureSettings { CaptureAllWindows = false } }, window, TestContext.Current.CancellationToken);

        Assert.True(on!.Ok, on.Error);
        Assert.True(off!.Ok, off.Error);
        Assert.Null(commands.Confirm(new RequestConfirmationCommand { RequestId = 4, Action = SettingsCommands.ConfirmAction }, window));
    }

    [Fact]
    public async Task TwoSavesAtOnceLeaveTheFileAndWhatIsInForceTheSame()
    {
        // As for Settings → Privacy: the second save waits until the first has written and applied, so the
        // file and the scope in force end on the same document.
        CaptureSettings? inForce = null;
        Task<CommandResult?>? second = null;
        var calls = 0;
        CaptureSettingsCommands? commands = null;
        commands = Commands(TenantPolicy.Default, settings =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                second = Task.Run(() => commands!.HandleAsync(new SetCaptureSettingsCommand { RequestId = 7, Settings = new CaptureSettings { CaptureAllWindows = false } }), TestContext.Current.CancellationToken);
                _ = second.Wait(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
            }

            inForce = settings;
        });

        // All windows on carries the connection's token since contract v17 (INV-5); off needs none.
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 5, Action = CaptureSettingsCommands.ConfirmAction }, window)!.Token;
        var first = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 6, Settings = new CaptureSettings { CaptureAllWindows = true }, Confirmation = token }, window, TestContext.Current.CancellationToken);
        Assert.NotNull(second);
        var then = await second;

        Assert.True(first!.Ok);
        Assert.True(then!.Ok);
        Assert.False(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Load().CaptureAllWindows);
        Assert.False(inForce!.CaptureAllWindows);
    }

    [Fact]
    public async Task AFileWithNullMembersIsTheDefaults()
    {
        // A null is an absent value, and an absent value is the shipped default. The file is read at
        // every start, so one that throws there throws on every restart.
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "capture.json");
        await File.WriteAllTextAsync(
            path,
            """{"disabled_tools":null,"hotkeys":null,"sensitivity":null,"speech_model":null,"grace_seconds":null,"auto_start":false}""",
            TestContext.Current.CancellationToken);

        var loaded = new CaptureSettingsStore(path).Load();

        Assert.Empty(loaded.DisabledTools);
        Assert.Empty(loaded.Hotkeys);
        Assert.Equal("medium", loaded.Sensitivity);
        Assert.Empty(loaded.Problems());
        Assert.Equal(HotkeyBindings.Defaults[HotkeyAction.StartCapture], loaded.ToBindings().For(HotkeyAction.StartCapture));
        Assert.Equal(new SceneSamplerOptions(), loaded.ToSceneOptions());

        // The members that were there are kept: a null beside them is not grounds to drop the file.
        Assert.False(loaded.AutoStart);

        var reported = Assert.IsType<CaptureSettingsReported>(await Commands(TenantPolicy.Default).ReplyToAsync(new GetCaptureSettingsCommand { RequestId = 1 }, TestContext.Current.CancellationToken));
        Assert.Empty(reported.Settings.Hotkeys);
    }

    [Fact]
    public async Task NullEntriesInAFileAreDroppedRatherThanKept()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "capture.json");
        await File.WriteAllTextAsync(
            path,
            """{"disabled_tools":[null,"rdp",""],"hotkeys":{"StartCapture":null,"MarkMoment":"Ctrl+Alt+K"}}""",
            TestContext.Current.CancellationToken);

        var loaded = new CaptureSettingsStore(path).Load();

        Assert.Equal(["rdp"], loaded.DisabledTools);
        Assert.Equal("Ctrl+Alt+K", Assert.Single(loaded.Hotkeys).Value);
        Assert.Empty(loaded.Problems());
    }

    [Fact]
    public async Task ASaveWithNullMembersIsSavedAsTheDefaults()
    {
        // The same document can arrive over the pipe from an older or broken peer. It is the defaults
        // there too, rather than an exception inside the save.
        var applied = new List<CaptureSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);
        var sent = new CaptureSettings { AutoStart = false } with { DisabledTools = null!, Hotkeys = null!, Sensitivity = null! };

        var result = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = sent }, TestContext.Current.CancellationToken);

        Assert.True(result!.Ok);
        var inForce = Assert.Single(applied);
        Assert.Empty(inForce.DisabledTools);
        Assert.Empty(inForce.Hotkeys);
        Assert.Equal("medium", inForce.Sensitivity);
        Assert.False(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Load().AutoStart);
    }

    [Fact]
    public async Task TheChosenMicrophoneIsKeptInTheDocumentAndAppliedOnSave()
    {
        // AC3: the choice goes into capture.json and into force, so the recorder opens it next time.
        const string headset = "{0.0.1.00000000}.{headset}";
        var applied = new List<CaptureSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);

        var saved = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { MicrophoneId = headset } }, TestContext.Current.CancellationToken);

        Assert.True(saved!.Ok);
        Assert.Equal(headset, Assert.Single(applied).MicrophoneId);
        Assert.Equal(headset, new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Load().MicrophoneId);
        var reported = Assert.IsType<CaptureSettingsReported>(await commands.ReplyToAsync(new GetCaptureSettingsCommand { RequestId = 3 }, TestContext.Current.CancellationToken));
        Assert.Equal(headset, reported.Settings.MicrophoneId);
        Assert.Contains("\"microphone_id\"", await File.ReadAllTextAsync(Path.Combine(_dir, "capture.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileFromBeforeTheChoiceAndABlankChoiceAreWindowsDefault()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "capture.json");
        await File.WriteAllTextAsync(path, """{"auto_start":false}""", TestContext.Current.CancellationToken);
        Assert.Null(new CaptureSettingsStore(path).Load().MicrophoneId);

        await File.WriteAllTextAsync(path, """{"microphone_id":"   "}""", TestContext.Current.CancellationToken);
        Assert.Null(new CaptureSettingsStore(path).Load().MicrophoneId);
    }

    [Fact]
    public async Task AnIdNoDeviceCouldHaveIsRefused()
    {
        var applied = new List<CaptureSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);

        var control = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { MicrophoneId = "{0.0.1}\n{x}" } }, TestContext.Current.CancellationToken);
        var huge = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 3, Settings = new CaptureSettings { MicrophoneId = new string('x', 513) } }, TestContext.Current.CancellationToken);

        Assert.False(control!.Ok);
        Assert.False(huge!.Ok);
        Assert.Contains("microphone", control.Error, StringComparison.Ordinal);
        Assert.Empty(applied);
    }

    [Fact]
    public async Task TheLevelMeterIsAnsweredAndClosedOverTheCommands()
    {
        var microphone = new Speech.ScriptedMicrophone();
        await using var meter = new MicrophoneMeter(microphone, () => false);
        var commands = Commands(TenantPolicy.Default, meter: meter);

        var level = Assert.IsType<MicrophoneLevelReported>(await commands.ReplyToAsync(new GetMicrophoneLevelCommand { RequestId = 4, DeviceId = Speech.ScriptedMicrophone.HeadsetId }, TestContext.Current.CancellationToken));
        Assert.Equal(4, level.RequestId);
        Assert.Equal(MicrophoneLevelStates.Opening, level.State);
        Assert.Equal(Speech.ScriptedMicrophone.HeadsetId, level.DeviceId);
        Assert.True(meter.IsOpen);

        var stopped = await commands.HandleAsync(new StopMicrophoneLevelCommand { RequestId = 5 }, TestContext.Current.CancellationToken);

        Assert.True(stopped!.Ok);
        Assert.False(meter.IsOpen);
        Assert.Equal(0, microphone.Open);
    }

    [Fact]
    public async Task WithoutAMeterTheLevelIsRefusedAndNothingOpens()
    {
        var commands = Commands(TenantPolicy.Default);

        Assert.Null(await commands.ReplyToAsync(new GetMicrophoneLevelCommand { RequestId = 4 }, TestContext.Current.CancellationToken));
        var refused = await commands.HandleAsync(new GetMicrophoneLevelCommand { RequestId = 4 }, TestContext.Current.CancellationToken);
        var stopped = await commands.HandleAsync(new StopMicrophoneLevelCommand { RequestId = 5 }, TestContext.Current.CancellationToken);

        Assert.False(refused!.Ok);
        Assert.True(stopped!.Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASavedCaptureChangeLeavesARowOrARecordForTheNextStart(bool allWindows)
    {
        // C-62, as F-04 for Privacy: a change to the capture scope saved in Settings is in the audit log, or
        // is not kept, or the copy beside the file still says what the rows were last written against.
        Assert.True(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Save(new CaptureSettings { CaptureAllWindows = !allWindows }));
        var audit = new SettingsCommandsTests.FailingAudit();
        var commands = Commands(TenantPolicy.Default, audit: audit);
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = CaptureSettingsCommands.ConfirmAction }, window)!.Token;

        var result = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { CaptureAllWindows = allWindows }, Confirmation = token }, window, TestContext.Current.CancellationToken);

        if (!result!.Ok)
        {
            Assert.Equal(!allWindows, new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Load().CaptureAllWindows);
            return;
        }

        audit.Refuses = _ => false;
        _ = await AtStartAsync(audit);
        Assert.Contains(allWindows ? "AllWindowsOn" : "AllWindowsOff", audit.Rows);
    }

    [Fact]
    public async Task AllWindowsOnIsPutBackAndNotSavedWhenItsAuditRowCannotBeWritten()
    {
        // Turning all windows on is the capture save that needs the confirmation (INV-5). When its row
        // cannot be written the file and the copy beside it are as they were and nothing new was in force.
        Assert.True(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Save(new CaptureSettings()));
        var applied = new List<CaptureSettings>();
        var told = 0;
        var commands = Commands(TenantPolicy.Default, applied.Add, audit: new SettingsCommandsTests.FailingAudit(), unrecorded: () => told++);
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = CaptureSettingsCommands.ConfirmAction }, window)!.Token;

        var result = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { CaptureAllWindows = true }, Confirmation = token }, window, TestContext.Current.CancellationToken);

        Assert.False(result!.Ok);
        Assert.Equal("Capturing every window could not be recorded in the audit log, so nothing was saved. Save again from Settings.", result.Error);
        Assert.Equal(CaptureSettingsCommands.UnrecordedLine, result.Error);
        Assert.Empty(applied);
        Assert.Equal(0, told);
        var store = new CaptureSettingsStore(Path.Combine(_dir, "capture.json"));
        Assert.False(store.Load().CaptureAllWindows);
        Assert.False(store.LoadApplied()!.CaptureAllWindows);
    }

    [Fact]
    public async Task AllWindowsOffIsSavedAndItsRowIsWrittenAtTheNextStart()
    {
        Assert.True(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Save(new CaptureSettings { CaptureAllWindows = true }));
        var applied = new List<CaptureSettings>();
        var audit = new SettingsCommandsTests.FailingAudit();
        var told = 0;
        var commands = Commands(TenantPolicy.Default, applied.Add, audit: audit, unrecorded: () => told++);

        var result = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings() }, TestContext.Current.CancellationToken);

        Assert.True(result!.Ok, result.Error);
        Assert.False(Assert.Single(applied).CaptureAllWindows);
        Assert.Equal(1, told); // the Application log, in the service
        var store = new CaptureSettingsStore(Path.Combine(_dir, "capture.json"));
        Assert.False(store.Load().CaptureAllWindows);
        Assert.True(store.LoadApplied()!.CaptureAllWindows);

        audit.Refuses = _ => false;
        Assert.True(await AtStartAsync(audit));
        Assert.Equal(["AllWindowsOff"], audit.Rows);
    }

    [Fact]
    public async Task ALaterCaptureSaveAlsoRecordsWhatAnEarlierOneCouldNot()
    {
        Assert.True(new CaptureSettingsStore(Path.Combine(_dir, "capture.json")).Save(new CaptureSettings { CaptureAllWindows = true }));
        var audit = new SettingsCommandsTests.FailingAudit();
        var commands = Commands(TenantPolicy.Default, audit: audit);

        Assert.True((await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings() }, TestContext.Current.CancellationToken))!.Ok);
        audit.Refuses = _ => false;
        Assert.True((await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 3, Settings = new CaptureSettings { AutoStart = false } }, TestContext.Current.CancellationToken))!.Ok);

        Assert.Equal(["AllWindowsOff"], audit.Rows);
        Assert.True(await AtStartAsync(audit));
        Assert.Single(audit.Rows);
    }

    [Fact]
    public async Task AllWindowsOnThatCannotBePutBackIsKeptAndRecordedAtTheNextStart()
    {
        var capturePath = Path.Combine(_dir, "capture.json");
        Assert.True(new CaptureSettingsStore(capturePath).Save(new CaptureSettings()));
        var applied = new List<CaptureSettings>();
        var audit = new SettingsCommandsTests.FailingAudit { Failing = () => Directory.CreateDirectory(capturePath + ".tmp") };
        var commands = Commands(TenantPolicy.Default, applied.Add, audit: audit);
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = CaptureSettingsCommands.ConfirmAction }, window)!.Token;

        var result = await commands.HandleAsync(new SetCaptureSettingsCommand { RequestId = 2, Settings = new CaptureSettings { CaptureAllWindows = true }, Confirmation = token }, window, TestContext.Current.CancellationToken);

        Assert.True(result!.Ok, result.Error);
        Assert.True(new CaptureSettingsStore(capturePath).Load().CaptureAllWindows);
        Assert.True(applied[^1].CaptureAllWindows);
        Directory.Delete(capturePath + ".tmp");
        audit.Refuses = _ => false;
        _ = await AtStartAsync(audit);
        Assert.Contains("AllWindowsOn", audit.Rows);
    }

    [Fact]
    public void TheServiceWritesACaptureSaveItCouldNotRecordToTheApplicationLog()
    {
        var host = File.ReadAllText(Path.Combine(Repository(), "client", "ScreenTrail.Service", "Host", "CaptureHost.cs"));
        var capture = host.IndexOf("new CaptureSettingsCommands(", StringComparison.Ordinal);
        var wired = host.IndexOf("unrecorded: () => _ = Platform.Lifecycle.RefusalEventLog.WriteSettingsUnrecorded()", capture, StringComparison.Ordinal);
        Assert.True(capture >= 0 && wired > capture && wired < host.IndexOf("() => diagnostics()", capture, StringComparison.Ordinal), "the capture save does not write to the Application log");
    }

    /// <summary>The service's start over the files in this test's folder, as CaptureHost runs it.</summary>
    private Task<bool> AtStartAsync(Core.Audit.IAuditLog audit)
    {
        var settings = new ClientSettingsStore(Path.Combine(_dir, "settings.json"));
        var capture = new CaptureSettingsStore(Path.Combine(_dir, "capture.json"));
        return SettingsAtStart.RecordAsync(audit, settings, settings.Load(), capture, capture.Load(), TestContext.Current.CancellationToken);
    }

    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "client", "ScreenTrail.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Not inside the repository.");
    }

    private CaptureSettingsCommands Commands(TenantPolicy policy, Action<CaptureSettings>? apply = null, MicrophoneMeter? meter = null, Core.Audit.IAuditLog? audit = null, Action? unrecorded = null) => new(
        new CaptureSettingsStore(Path.Combine(_dir, "capture.json")),
        () => [new ToolRow("rdp", "Remote Desktop")],
        () => [new MicrophoneDevice("{0.0.1.00000000}.{built-in}", "Built-in microphone", IsDefault: true)],
        () => policy,
        () => 120,
        apply ?? (_ => { }),
        meter,
        audit,
        unrecorded: unrecorded);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
