using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Settings;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Tests.Settings;

/// <summary>The service's side of Settings → Privacy (ST-081): read with the locks, save and apply, refuse what cannot be saved, export the audit log.</summary>
public sealed class SettingsCommandsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ReadingReportsTheSettingsAndWhatTheAdminLocked()
    {
        var commands = Commands(new TenantPolicy("p1", 3, true, true, false));

        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }));

        Assert.True(reported.LocalOnlyLocked);
        Assert.True(reported.RetentionLocked);
        Assert.Equal("p1", reported.PolicyVersion);
        Assert.True(reported.EffectiveLocalOnly);
        Assert.Equal(3, reported.EffectiveRetentionDays);
        Assert.Equal(7, reported.Settings.RetentionDays); // the technician's own, kept for when the policy lets go
    }

    [Theory]
    [InlineData("p1", 60, 60)]
    [InlineData("p1", 0, 0)]
    [InlineData("p1", 999, 30)]
    [InlineData("default", 60, 0)]
    public async Task ReadingReportsTheCompanysShortestWaitBesideTheTechniciansOwn(string version, int sent, int minimum)
    {
        // ST-190. The technician's own shorter wait is reported as it is on disk; the screen raises it.
        Save(new ClientSettings { SendHoldSeconds = 10 });
        var commands = Commands(TenantPolicy.Default with { Version = version, SendHoldSeconds = sent });

        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }));

        Assert.Equal((minimum, 10), (reported.SendHoldMinimumSeconds, reported.Settings.SendHoldSeconds));
    }

    [Fact]
    public async Task ReadingReportsWhichRulesTheCompanyRequiresBesideTheTechniciansOwn()
    {
        // ST-192. Settings stays the technician's own document; the screen shows the required ones on.
        Save(new ClientSettings { Ssn = false, Emails = false });
        var commands = Commands(new TenantPolicy("p1", 7, false, false, false, RedactCardsRequired: false, RedactEmailsRequired: true));

        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }));

        Assert.Equal(new RequiredMasking { Ssn = true, ApiKeys = true, Passwords = true, Emails = true }, reported.RequiredMasking);
        Assert.False(reported.Settings.Ssn);
        Assert.False(reported.Settings.Emails);
    }

    [Theory]
    [InlineData("ssn", "social security numbers")]
    [InlineData("cards", "card numbers")]
    [InlineData("api keys", "API keys")]
    [InlineData("passwords", "passwords")]
    [InlineData("emails", "email addresses")]
    public async Task ASaveThatTurnsARequiredRuleOffIsRefusedEvenWithAToken(string rule, string named)
    {
        // ST-192, INV-11. The screen never sends this; another program on the pipe, or a screen that was
        // open before the policy came, can.
        var on = new ClientSettings { Emails = true };
        Save(on);
        var applied = 0;
        var commands = Commands(TenantPolicy.Default with { Version = "p1", RedactSsnRequired = rule == "ssn", RedactCardsRequired = rule == "cards", RedactApiKeysRequired = rule == "api keys", RedactPasswordsRequired = rule == "passwords", RedactEmailsRequired = rule == "emails" }, _ => applied++);
        var off = on with { Ssn = rule != "ssn", Cards = rule != "cards", ApiKeys = rule != "api keys", Passwords = rule != "passwords", Emails = rule != "emails" };

        var refused = await SaveWithTokenAsync(commands, off);

        Assert.False(refused.Ok);
        Assert.Contains(named, refused.Error, StringComparison.Ordinal);
        Assert.Contains("Nothing was saved", refused.Error, StringComparison.Ordinal);
        Assert.Equal(0, applied);
        Assert.Empty(SettingChanges.Between(on, new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load()));

        // One that is not required is still the technician's.
        var other = rule == "ssn" ? on with { Cards = false } : on with { Ssn = false };
        Assert.True((await SaveWithTokenAsync(commands, other)).Ok);
        Assert.Equal(1, applied);
    }

    [Fact]
    public async Task ATechniciansOwnOffFromBeforeTheRequirementIsKeptOnDiskAndMayBeTurnedOn()
    {
        // ST-192. Saving something else does not refuse or rewrite the choice; the engine masks regardless.
        var own = new ClientSettings { Passwords = false, Emails = false };
        Save(own);
        var commands = Commands(new TenantPolicy("p1", 7, false, false, false, RedactEmailsRequired: true));

        var kept = await SaveWithTokenAsync(commands, own with { Telemetry = true });
        var stored = new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load();
        var on = await SaveWithTokenAsync(commands, own with { Telemetry = true, Emails = true });

        Assert.True(kept.Ok, kept.Error);
        Assert.Equal((false, false, true), (stored.Passwords, stored.Emails, stored.Telemetry));
        Assert.True(on.Ok, on.Error);
    }

    private static async Task<CommandResult> SaveWithTokenAsync(SettingsCommands commands, ClientSettings settings)
    {
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = SettingsCommands.ConfirmAction }, window)!.Token;
        return (await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = settings, Confirmation = token }, window, TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task ALockedFieldIsReportedAsTheAdminSetIt()
    {
        // The admin locked local-only off over a technician who had it on: sessions upload, so the
        // screen must not say local-only is on (INV-8, INV-11).
        Save(new ClientSettings { LocalOnly = true, RetentionDays = 7 });
        var commands = Commands(new TenantPolicy("p1", 3, false, true, false));

        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }));

        Assert.True(reported.LocalOnlyLocked);
        Assert.False(reported.EffectiveLocalOnly);
        Assert.Equal(3, reported.EffectiveRetentionDays);
        Assert.True(reported.Settings.LocalOnly);
        Assert.Equal(7, reported.Settings.RetentionDays);
    }

    [Fact]
    public async Task AnUnlockedLocalOnlyUnderAnAdminPolicyIsTheTechniciansOwn()
    {
        Save(new ClientSettings { LocalOnly = true, RetentionDays = 7 });
        var commands = Commands(new TenantPolicy("p2", 90, false, false, false));

        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }));

        Assert.False(reported.LocalOnlyLocked);
        Assert.True(reported.EffectiveLocalOnly);
        Assert.True(reported.RetentionLocked);
        Assert.Equal(90, reported.EffectiveRetentionDays); // beyond the technician's 30, in its own field
    }

    [Fact]
    public async Task WithNoAdminPolicyWhatIsInForceIsTheTechniciansOwn()
    {
        Save(new ClientSettings { LocalOnly = true, RetentionDays = 12 });
        var commands = Commands(TenantPolicy.Default);

        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }));

        Assert.False(reported.LocalOnlyLocked);
        Assert.False(reported.RetentionLocked);
        Assert.True(reported.EffectiveLocalOnly);
        Assert.Equal(12, reported.EffectiveRetentionDays);
    }

    [Fact]
    public async Task ThePrivacyScreenShowsTheAdminsValuesAndStillSavesTheTechniciansOwn()
    {
        // Service to screen and back, through the wire format: a 90-day policy that locked local-only
        // off is shown as it is in force, and a save keeps the technician's own values underneath.
        Save(new ClientSettings { LocalOnly = true, RetentionDays = 7 });
        var commands = Commands(new TenantPolicy("p3", 90, false, true, false));
        var panel = new PrivacyPanel(new CommandsGateway(commands));

        await panel.LoadAsync();

        Assert.False(panel.LocalOnly);
        Assert.Equal(90, panel.RetentionDays);
        Assert.Null(panel.Problem);
        panel.Telemetry = true;
        Assert.True(await panel.SaveAsync());
        var stored = new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load();
        Assert.True(stored.LocalOnly);
        Assert.Equal(7, stored.RetentionDays);
        Assert.True(stored.Telemetry);
    }

    [Fact]
    public async Task SavingWritesAppliesAndRefusesABadDocument()
    {
        var applied = new List<ClientSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);

        var ok = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Telemetry = true, ExcludedProcesses = ["keepass"] } });
        var bad = await commands.HandleAsync(new SetSettingsCommand { RequestId = 3, Settings = new ClientSettings { RetentionDays = 99 } });

        Assert.True(ok!.Ok);
        Assert.False(bad!.Ok);
        Assert.Contains("30 days", bad.Error, StringComparison.Ordinal);
        Assert.True(Assert.Single(applied).Telemetry);
        Assert.True(new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load().Telemetry);
    }

    [Fact]
    public async Task TwoSavesAtOnceLeaveTheFileAndWhatIsInForceTheSame()
    {
        // Two connections can save at the same moment. Each writes the file and then applies, and the
        // service keeps what was applied in memory, so the second save has to wait until the first has
        // done both. Otherwise the file says one thing and the guard enforces the other until the next save.
        ClientSettings? inForce = null;
        Task<CommandResult?>? second = null;
        var calls = 0;
        SettingsCommands? commands = null;
        commands = Commands(TenantPolicy.Default, settings =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                second = Task.Run(() => commands!.HandleAsync(new SetSettingsCommand { RequestId = 7, Settings = new ClientSettings { LocalOnly = true } }), TestContext.Current.CancellationToken);
                _ = second.Wait(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
            }

            inForce = settings;
        });

        var first = await commands.HandleAsync(new SetSettingsCommand { RequestId = 6, Settings = new ClientSettings { LocalOnly = false } }, TestContext.Current.CancellationToken);
        Assert.NotNull(second);
        var then = await second;

        Assert.True(first!.Ok);
        Assert.True(then!.Ok);
        Assert.True(new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load().LocalOnly);
        Assert.True(inForce!.LocalOnly);
    }

    [Fact]
    public async Task TheAuditLogIsExportedWithItsVerification()
    {
        // Where the file is and what verifying it found. The log itself stays off the pipe (E-2).
        var commands = Commands(TenantPolicy.Default, export: new AuditExportResult("/data/exports/audit.json", 12, new AuditVerification(false, 3, 0, 4), null));

        var exported = Assert.IsType<AuditExported>(await commands.ReplyToAsync(new ExportAuditCommand { RequestId = 4 }));

        Assert.Equal("/data/exports/audit.json", exported.Path);
        Assert.Equal(12, exported.Rows);
        Assert.False(exported.Intact);
        Assert.Contains("row 4 does not follow", exported.Note, StringComparison.Ordinal);
        Assert.Null(await commands.ReplyToAsync(new StartCommand { RequestId = 5 }));
    }

    [Theory]
    [InlineData("ssn off")]
    [InlineData("passwords off")]
    [InlineData("emails on")]
    [InlineData("pattern removed")]
    [InlineData("app removed")]
    [InlineData("local-only off")]
    public async Task ASaveThatChangesMaskingOrWeakensItWithoutAConfirmationIsRefused(string change)
    {
        // DEC-06: every change to a redaction switch needs a token on the pipe, and so does any save that
        // takes a pattern, an excluded app or the technician's own local-only away (A-03 (d)).
        var before = new ClientSettings { LocalOnly = true, CustomPatterns = ["ACME-[0-9]{6}"], ExcludedProcesses = ["acmevault"] };
        Save(before);
        var after = change switch
        {
            "ssn off" => before with { Ssn = false },
            "passwords off" => before with { Passwords = false },
            "emails on" => before with { Emails = true },
            "pattern removed" => before with { CustomPatterns = [] },
            "app removed" => before with { ExcludedProcesses = [] },
            _ => before with { LocalOnly = false },
        };
        var applied = new List<ClientSettings>();
        var commands = Commands(TenantPolicy.Default, applied.Add);

        var refused = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = after }, TestContext.Current.CancellationToken);

        Assert.False(refused!.Ok);
        Assert.Empty(applied);
        var stored = new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load();
        Assert.Equal(before.Ssn, stored.Ssn);
        Assert.Equal(before.Passwords, stored.Passwords);
        Assert.Equal(before.Emails, stored.Emails);
        Assert.Equal(before.CustomPatterns, stored.CustomPatterns);
        Assert.Equal(before.ExcludedProcesses, stored.ExcludedProcesses);
        Assert.True(stored.LocalOnly);
    }

    [Fact]
    public async Task ASaveThatOnlyAddsProtectionNeedsNoConfirmation()
    {
        // Adding a pattern, an excluded app or local-only, or changing telemetry or retention, is saved as before.
        var commands = Commands(TenantPolicy.Default);

        var saved = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { LocalOnly = true, RetentionDays = 3, Telemetry = true, CustomPatterns = ["ACME-[0-9]{6}"], ExcludedProcesses = ["acmevault"] } }, TestContext.Current.CancellationToken);

        Assert.True(saved!.Ok, saved.Error);
    }

    [Fact]
    public async Task AConfirmedSaveGoesThroughOnceAndOnlyFromTheConnectionThatAsked()
    {
        var commands = Commands(TenantPolicy.Default);
        var window = Guid.NewGuid();
        var issued = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = SettingsCommands.ConfirmAction }, window);
        Assert.NotNull(issued);
        Assert.Matches("^[0-9a-f]{32}$", issued.Token);

        var fromAnother = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Passwords = false }, Confirmation = issued.Token }, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var fromTheWindow = await commands.HandleAsync(new SetSettingsCommand { RequestId = 3, Settings = new ClientSettings { Passwords = false }, Confirmation = issued.Token }, window, TestContext.Current.CancellationToken);
        var again = await commands.HandleAsync(new SetSettingsCommand { RequestId = 4, Settings = new ClientSettings { Passwords = true }, Confirmation = issued.Token }, window, TestContext.Current.CancellationToken);

        Assert.False(fromAnother!.Ok);
        Assert.True(fromTheWindow!.Ok, fromTheWindow.Error);
        Assert.False(again!.Ok);
        Assert.False(new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Load().Passwords);
        Assert.Null(commands.Confirm(new RequestConfirmationCommand { RequestId = 5, Action = "erase_everything" }, window));
    }

    [Fact]
    public async Task InAnInstalledCopyTheBuiltInRulesCannotBeSavedOff()
    {
        // DEC-06: until the tenant's policy can set a floor, an installed build keeps the four built-in
        // rules on. Emails, patterns and the rest stay the technician's own.
        var commands = new SettingsCommands(
            new ClientSettingsStore(Path.Combine(_dir, "settings.json")),
            () => TenantPolicy.Default,
            _ => { },
            _ => Task.FromResult(new AuditExportResult("/data/exports/audit.json", 0, new AuditVerification(true, 0, 0, null), null)),
            builtInRulesLocked: true);
        var window = Guid.NewGuid();

        var off = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Passwords = false }, Confirmation = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = SettingsCommands.ConfirmAction }, window)!.Token }, window, TestContext.Current.CancellationToken);
        var emails = await commands.HandleAsync(new SetSettingsCommand { RequestId = 4, Settings = new ClientSettings { Emails = true }, Confirmation = commands.Confirm(new RequestConfirmationCommand { RequestId = 3, Action = SettingsCommands.ConfirmAction }, window)!.Token }, window, TestContext.Current.CancellationToken);
        var reported = Assert.IsType<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 5 }, TestContext.Current.CancellationToken));

        Assert.False(off!.Ok);
        Assert.True(emails!.Ok, emails.Error);
        Assert.True(reported.BuiltInRulesLocked);
        Assert.True(reported.Settings.Passwords);
        Assert.True(reported.Settings.Emails);
    }

    [Theory]
    [InlineData("local-only on")]
    [InlineData("local-only off")]
    [InlineData("telemetry on")]
    [InlineData("retention")]
    [InlineData("send wait shorter")]
    [InlineData("send wait longer")]
    [InlineData("ssn off")]
    [InlineData("cards off")]
    [InlineData("api keys off")]
    [InlineData("passwords off")]
    [InlineData("emails on")]
    [InlineData("pattern added")]
    [InlineData("pattern removed")]
    [InlineData("app added")]
    [InlineData("app removed")]
    public async Task ASavedChangeLeavesARowOrARecordForTheNextStart(string change)
    {
        // F-04 follow-up (questionnaire 5.1): a change saved in Settings is in the audit log. When its row
        // cannot be written the save is either not kept at all, or the copy beside the file still says what
        // the rows were last written against, so the next start writes the row.
        var before = new ClientSettings { LocalOnly = change == "local-only off", CustomPatterns = ["ACME-[0-9]{6}"], ExcludedProcesses = ["acmevault"] };
        Save(before);
        var after = change switch
        {
            "local-only on" => before with { LocalOnly = true },
            "local-only off" => before with { LocalOnly = false },
            "telemetry on" => before with { Telemetry = true },
            "retention" => before with { RetentionDays = 3 },
            "send wait shorter" => before with { SendHoldSeconds = 0 },
            "send wait longer" => before with { SendHoldSeconds = 90 },
            "ssn off" => before with { Ssn = false },
            "cards off" => before with { Cards = false },
            "api keys off" => before with { ApiKeys = false },
            "passwords off" => before with { Passwords = false },
            "emails on" => before with { Emails = true },
            "pattern added" => before with { CustomPatterns = ["ACME-[0-9]{6}", "INV-[0-9]{4}"] },
            "pattern removed" => before with { CustomPatterns = [] },
            "app added" => before with { ExcludedProcesses = ["acmevault", "keepass"] },
            _ => before with { ExcludedProcesses = [] },
        };
        var label = Assert.Single(SettingChanges.Between(before, after)).Change.ToString();
        var audit = new FailingAudit();
        var commands = Commands(TenantPolicy.Default, audit: audit);
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = SettingsCommands.ConfirmAction }, window)!.Token;

        var result = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = after, Confirmation = token }, window, TestContext.Current.CancellationToken);

        var store = new ClientSettingsStore(Path.Combine(_dir, "settings.json"));
        if (!result!.Ok)
        {
            Assert.Empty(SettingChanges.Between(before, store.Load()));
            return;
        }

        audit.Refuses = _ => false;
        _ = await AtStartAsync(audit);
        Assert.Contains(label, audit.Rows);
    }

    [Fact]
    public async Task ASaveThatLowersProtectionIsPutBackAndNotSavedWhenItsAuditRowCannotBeWritten()
    {
        // F-04 follow-up, owner 2026-11-28: a change that needs the confirmation (ClientSettingsRules.
        // NeedsConfirmation) and cannot be recorded is not kept: the file and the copy beside it are as
        // they were, nothing new was ever in force, and the technician is told nothing was saved.
        var before = new ClientSettings { CustomPatterns = ["ACME-[0-9]{6}"] };
        Save(before);
        var applied = new List<ClientSettings>();
        var told = 0;
        var commands = Commands(TenantPolicy.Default, applied.Add, audit: new FailingAudit(), unrecorded: () => told++);
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = SettingsCommands.ConfirmAction }, window)!.Token;

        var result = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = before with { Passwords = false }, Confirmation = token }, window, TestContext.Current.CancellationToken);

        Assert.False(result!.Ok);
        Assert.Equal("This change to what is masked could not be recorded in the audit log, so nothing was saved. Save again from Settings.", result.Error);
        Assert.Equal(SettingsCommands.UnrecordedLine, result.Error);
        Assert.Empty(applied);
        Assert.Equal(0, told); // the technician is told; nothing is owed to the next start
        var store = new ClientSettingsStore(Path.Combine(_dir, "settings.json"));
        Assert.True(store.Load().Passwords);
        Assert.True(store.LoadApplied()!.Passwords);
        Assert.Equal(before.CustomPatterns, store.Load().CustomPatterns);
    }

    [Fact]
    public async Task ASaveThatKeepsProtectionIsSavedAndItsRowIsWrittenAtTheNextStart()
    {
        // F-04 follow-up, owner 2026-11-28: any other change is saved and answered as saved, and the copy
        // beside the file is held back until its rows are written, so the next start records it.
        Save(new ClientSettings());
        var applied = new List<ClientSettings>();
        var audit = new FailingAudit();
        var told = 0;
        var commands = Commands(TenantPolicy.Default, applied.Add, audit: audit, unrecorded: () => told++);

        var result = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Telemetry = true } }, TestContext.Current.CancellationToken);

        Assert.True(result!.Ok, result.Error);
        Assert.True(Assert.Single(applied).Telemetry);
        Assert.Equal(1, told); // the Application log, in the service
        var store = new ClientSettingsStore(Path.Combine(_dir, "settings.json"));
        Assert.True(store.Load().Telemetry);
        Assert.False(store.LoadApplied()!.Telemetry);

        audit.Refuses = _ => false;
        Assert.True(await AtStartAsync(audit));
        Assert.Equal(["TelemetryOn"], audit.Rows);
        Assert.True(store.LoadApplied()!.Telemetry);
    }

    [Fact]
    public async Task ALaterSaveAlsoRecordsWhatAnEarlierSaveCouldNot()
    {
        // The copy is behind the file after a save whose rows failed. The next save's rows are worked out
        // from the copy, or the second save would hide the first one's change.
        Save(new ClientSettings());
        var audit = new FailingAudit();
        var commands = Commands(TenantPolicy.Default, audit: audit);

        Assert.True((await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Telemetry = true } }, TestContext.Current.CancellationToken))!.Ok);
        audit.Refuses = _ => false;
        Assert.True((await commands.HandleAsync(new SetSettingsCommand { RequestId = 3, Settings = new ClientSettings { Telemetry = true, RetentionDays = 3 } }, TestContext.Current.CancellationToken))!.Ok);

        Assert.Equal(["Retention", "TelemetryOn"], audit.Rows.Order(StringComparer.Ordinal));

        // Written once: the start after finds the copy up to date.
        Assert.True(await AtStartAsync(audit));
        Assert.Equal(2, audit.Rows.Count);
    }

    [Fact]
    public async Task OneRowThatCannotBeWrittenDoesNotSkipTheRest()
    {
        Save(new ClientSettings());
        var audit = new FailingAudit { Refuses = call => call == 1 };
        var commands = Commands(TenantPolicy.Default, audit: audit);

        var result = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Telemetry = true, RetentionDays = 3 } }, TestContext.Current.CancellationToken);

        Assert.True(result!.Ok, result.Error);
        Assert.Equal(["Retention"], audit.Rows);
    }

    [Fact]
    public async Task ALoweringSaveThatCannotBePutBackIsKeptAndRecordedAtTheNextStart()
    {
        // The file cannot be put back as it was (here its temporary file is a folder from the moment the row
        // fails). The settings on disk are the new ones, so they are what is in force, and the copy beside
        // the file is still the old one: the next start records the change.
        Save(new ClientSettings());
        var settingsPath = Path.Combine(_dir, "settings.json");
        var applied = new List<ClientSettings>();
        var audit = new FailingAudit { Failing = () => Directory.CreateDirectory(settingsPath + ".tmp") };
        var told = 0;
        var commands = Commands(TenantPolicy.Default, applied.Add, audit: audit, unrecorded: () => told++);
        var window = Guid.NewGuid();
        var token = commands.Confirm(new RequestConfirmationCommand { RequestId = 1, Action = SettingsCommands.ConfirmAction }, window)!.Token;

        var result = await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = new ClientSettings { Passwords = false }, Confirmation = token }, window, TestContext.Current.CancellationToken);

        Assert.True(result!.Ok, result.Error);
        Assert.Equal(1, told);
        var store = new ClientSettingsStore(settingsPath);
        Assert.False(store.Load().Passwords);
        Assert.False(applied[^1].Passwords);
        Directory.Delete(settingsPath + ".tmp");
        audit.Refuses = _ => false;
        _ = await AtStartAsync(audit);
        Assert.Contains("PasswordsOff", audit.Rows);
    }

    [Fact]
    public void TheServiceWritesASaveItCouldNotRecordToTheApplicationLog()
    {
        // An installed build's standard error goes nowhere (ServiceStart.cs), so the log line alone reaches
        // nobody. The save hands the service's Application log writer in, as the pipe's held name does.
        var host = File.ReadAllText(Repo.File("client", "ScreenTrail.Service", "Host", "CaptureHost.cs"));
        var settings = host.IndexOf("new SettingsCommands(", StringComparison.Ordinal);
        var wired = host.IndexOf("unrecorded: () => _ = Platform.Lifecycle.RefusalEventLog.WriteSettingsUnrecorded()", settings, StringComparison.Ordinal);
        Assert.True(settings >= 0 && wired > settings && wired < host.IndexOf("new CaptureSettingsCommands(", settings, StringComparison.Ordinal), "the privacy save does not write to the Application log");
        var log = File.ReadAllText(Repo.File("client", "ScreenTrail.Platform", "Lifecycle", "RefusalEventLog.cs"));
        Assert.Contains("public static bool WriteSettingsUnrecorded() => Write(SettingsUnrecorded, SettingsUnrecordedEventId);", log, StringComparison.Ordinal);
    }

    private void Save(ClientSettings settings) => Assert.True(new ClientSettingsStore(Path.Combine(_dir, "settings.json")).Save(settings));

    /// <summary>The service's start over the files in this test's folder, as CaptureHost runs it.</summary>
    private Task<bool> AtStartAsync(IAuditLog audit)
    {
        var settings = new ClientSettingsStore(Path.Combine(_dir, "settings.json"));
        var capture = new CaptureSettingsStore(Path.Combine(_dir, "capture.json"));
        return SettingsAtStart.RecordAsync(audit, settings, settings.Load(), capture, capture.Load(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnExportThatCouldNotBeWrittenIsRefusedWithItsReason()
    {
        var commands = Commands(TenantPolicy.Default, export: AuditExportResult.Refused("The audit log could not be written to disk."));

        Assert.Null(await commands.ReplyToAsync(new ExportAuditCommand { RequestId = 6 }));
        var refused = await commands.HandleAsync(new ExportAuditCommand { RequestId = 6 });

        Assert.False(refused!.Ok);
        Assert.Equal("The audit log could not be written to disk.", refused.Error);

        // Said once. The reason is not kept for a later command that happens to reuse the id.
        Assert.Equal("The audit log could not be exported.", (await commands.HandleAsync(new ExportAuditCommand { RequestId = 6 }))!.Error);
    }

    private SettingsCommands Commands(TenantPolicy policy, Action<ClientSettings>? apply = null, AuditExportResult? export = null, IAuditLog? audit = null, Action? unrecorded = null) => new(
        new ClientSettingsStore(Path.Combine(_dir, "settings.json")),
        () => policy,
        apply ?? (_ => { }),
        _ => Task.FromResult(export ?? new AuditExportResult("/data/exports/audit.json", 0, new AuditVerification(true, 0, 0, null), null)),
        audit,
        unrecorded: unrecorded);

    /// <summary>
    /// An audit log whose store refuses the rows <see cref="Refuses"/> names by their number, counted from 1,
    /// and keeps the rest: a store that failed for a moment. <see cref="Rows"/> is each kept row's detail.
    /// </summary>
    internal sealed class FailingAudit : IAuditLog
    {
        private int _calls;

        public Func<int, bool> Refuses { get; set; } = _ => true;

        /// <summary>Run as a row is refused, before the fault: what else failed with the store.</summary>
        public Action? Failing { get; init; }

        public List<string?> Rows { get; } = [];

        public Task RecordAsync(string type, string? sessionId = null, long? count = null, string? detail = null, CancellationToken ct = default)
        {
            if (Refuses(Interlocked.Increment(ref _calls)))
            {
                Failing?.Invoke();
                throw new InvalidOperationException("the audit table is locked");
            }

            lock (Rows)
            {
                Rows.Add(detail);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A file in the repository, found from the test binary the way ClientSources finds projects.</summary>
    internal static class Repo
    {
        public static string File(params string[] parts)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                var candidate = Path.Combine([directory.FullName, .. parts]);
                if (System.IO.File.Exists(candidate) && Directory.Exists(Path.Combine(directory.FullName, "client")))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }

            throw new FileNotFoundException($"{string.Join('/', parts)} was not found above {AppContext.BaseDirectory}; these tests run from a checkout.");
        }
    }

    /// <summary>The pipe's gateway without the pipe: each reply goes through the wire framing, as it would between the two processes.</summary>
    private sealed class CommandsGateway(SettingsCommands commands) : IPrivacyGateway
    {
        public async Task<SettingsSnapshot?> LoadAsync(CancellationToken ct = default) =>
            SettingsSnapshot.From(await OverTheWireAsync<SettingsReported>(await commands.ReplyToAsync(new GetSettingsCommand { RequestId = 1 }, ct)));

        public async Task<string?> SaveAsync(ClientSettings settings, CancellationToken ct = default)
        {
            var result = (await commands.HandleAsync(new SetSettingsCommand { RequestId = 2, Settings = settings }, ct))!;
            return result.Ok ? null : result.Error;
        }

        public Task<AuditSaved> ExportAuditAsync(string destination, CancellationToken ct = default) =>
            throw new NotSupportedException("The export is not under test here.");

        private static async Task<T> OverTheWireAsync<T>(IpcEvent? reply)
            where T : IpcEvent
        {
            using var stream = new MemoryStream();
            await IpcFraming.WriteAsync(stream, reply!);
            stream.Position = 0;
            return Assert.IsType<T>(await IpcFraming.ReadAsync<IpcEvent>(stream));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
