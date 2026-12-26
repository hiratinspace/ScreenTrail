using ScreenTrail.Core.Net;
using ScreenTrail.Core.Settings;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Tests.Settings;

/// <summary>
/// Settings → Privacy &amp; Redaction (ST-081, Spec §5 S6): the technician's own settings, validated
/// before they are saved, with the fields the admin's policy locked shown read-only and enforced
/// (INV-11); a custom pattern checked as it is typed with a test box; the exact list of fields
/// telemetry sends; export and delete. The service is a fake here; <c>PipeSettingsGatewaysTests</c> runs the gateway over a real pipe.
/// </summary>
public sealed class PrivacyPanelTests
{
    [Fact]
    public void TheRetentionLineSaysTheNoteIsKept()
    {
        // Review finding X1 (G17): the line said notes were deleted with the rest, but the purge keeps the
        // note text and the session row (RetentionJob). An approver can check that on disk.
        var line = PrivacyPanel.RetentionLine(3);

        Assert.StartsWith("Sessions older than 3 days lose their screenshots", line, StringComparison.Ordinal);
        Assert.Contains("The note, the session's entry in All sessions and the audit log are kept.", line, StringComparison.Ordinal);
        Assert.DoesNotContain("notes", line, StringComparison.Ordinal);
        Assert.Contains("older than 1 day lose", PrivacyPanel.RetentionLine(1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadShowsTheSettingsAndWhichFieldsTheAdminLocked()
    {
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(
                new ClientSettings { LocalOnly = false, RetentionDays = 7, Telemetry = false },
                LocalOnlyLocked: true,
                RetentionLocked: true,
                PolicyVersion: "p20260925",
                EffectiveLocalOnly: true,
                EffectiveRetentionDays: 3),
        };
        var panel = new PrivacyPanel(gateway);

        await panel.LoadAsync();

        Assert.True(panel.LocalOnly);
        Assert.True(panel.LocalOnlyLocked);
        Assert.Equal(3, panel.RetentionDays);
        Assert.True(panel.RetentionLocked);
        // Spec v0.7.1: one wording for every locked setting, and the policy's id only in the tool tip.
        Assert.Equal("Set by your ScreenTrail admin", panel.LockedBecause);
        Assert.DoesNotContain("p20260925", panel.LockedBecause, StringComparison.Ordinal);
        Assert.Equal("Set in the web admin. Policy p20260925, if support asks.", panel.LockedDetail);
        Assert.False(panel.Telemetry);
    }

    [Fact]
    public async Task ALockedFieldIsNotSentEvenIfTheScreenTriesTo()
    {
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(new ClientSettings { LocalOnly = true, RetentionDays = 3 }, LocalOnlyLocked: true, RetentionLocked: true, PolicyVersion: "p1", EffectiveLocalOnly: false, EffectiveRetentionDays: 14),
        };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        panel.LocalOnly = !panel.LocalOnly;
        panel.RetentionDays = 30;
        Assert.True(await panel.SaveAsync());

        // Neither the screen's attempt nor the admin's value is written over the technician's own.
        Assert.True(gateway.Saved!.LocalOnly);
        Assert.Equal(3, gateway.Saved.RetentionDays);
    }

    [Fact]
    public async Task AnUnlockedFieldShowsTheTechniciansOwnValue()
    {
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(new ClientSettings { LocalOnly = true, RetentionDays = 12 }, LocalOnlyLocked: false, RetentionLocked: false, PolicyVersion: "default", EffectiveLocalOnly: true, EffectiveRetentionDays: 12),
        };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        Assert.True(panel.LocalOnly);
        Assert.Equal(12, panel.RetentionDays);
        Assert.Equal(ClientSettings.MaxRetentionDays, panel.RetentionMaximum);
        panel.LocalOnly = false;
        panel.RetentionDays = 30;
        Assert.True(await panel.SaveAsync());
        Assert.False(gateway.Saved!.LocalOnly);
        Assert.Equal(30, gateway.Saved.RetentionDays);
    }

    [Fact]
    public async Task ALockedFieldKeepsShowingTheAdminsValueWhenTheScreenWritesToIt()
    {
        // A slider whose top shrinks under its value pushes the clamped value back through its binding;
        // a locked field must still show what is in force, not what the screen wrote.
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(new ClientSettings { LocalOnly = true, RetentionDays = 7 }, LocalOnlyLocked: true, RetentionLocked: true, PolicyVersion: "p1", EffectiveLocalOnly: false, EffectiveRetentionDays: 3),
        };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        panel.LocalOnly = true;
        panel.RetentionDays = 30;

        Assert.False(panel.LocalOnly);
        Assert.Equal(3, panel.RetentionDays);
        Assert.Equal(ClientSettings.MaxRetentionDays, panel.RetentionMaximum);
    }

    [Fact]
    public async Task InAnInstalledCopyTheBuiltInRulesShowOnAndASaveKeepsThemOn()
    {
        // DEC-06: the service refuses a save that switches one of the four off in an installed build, so the
        // screen shows them on, ignores a write that would switch one off, and saves them on. A file an
        // older build left with one off is shown as what is in force, not as an edit to save.
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(new ClientSettings { Passwords = false, Cards = false }, LocalOnlyLocked: false, RetentionLocked: false, PolicyVersion: "default", EffectiveLocalOnly: false, EffectiveRetentionDays: 7, BuiltInRulesLocked: true),
        };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        Assert.True(panel.BuiltInRulesLocked);
        Assert.True(panel.Passwords && panel.Cards && panel.Ssn && panel.ApiKeys);
        Assert.False(panel.HasUnsavedEdits);
        panel.Ssn = false;
        panel.Emails = true;
        Assert.True(panel.Ssn);
        Assert.True(await panel.SaveAsync());
        Assert.True(gateway.Saved!.Ssn && gateway.Saved.Cards && gateway.Saved.ApiKeys && gateway.Saved.Passwords);
        Assert.True(gateway.Saved.Emails);
    }

    [Fact]
    public async Task ARuleTheCompanyRequiresShowsOnAndReadOnlyAndTheTechniciansChoiceIsKept()
    {
        // ST-192, INV-11.
        var own = new ClientSettings { Cards = false, Passwords = true, Emails = false };
        var gateway = new FakePrivacy { Snapshot = new SettingsSnapshot(own, false, true, "p1", false, 7, RequiredMasking: new RequiredMasking { Cards = true, Emails = true }) };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        Assert.True(panel.Cards && panel.Emails);
        Assert.Equal((true, false, true, true, false), (panel.SsnEditable, panel.CardsEditable, panel.ApiKeysEditable, panel.PasswordsEditable, panel.EmailsEditable));
        Assert.True(panel.ABuiltInRuleSetByAdmin);
        Assert.False(panel.HasUnsavedEdits);
        panel.Cards = false;
        panel.Emails = false;
        Assert.True(panel.Cards && panel.Emails);

        panel.Passwords = false;
        Assert.True(await panel.SaveAsync());
        Assert.Equal((false, false, false), (gateway.Saved!.Cards, gateway.Saved.Emails, gateway.Saved.Passwords));

        // The company lets go of both: the technician's own choices are back.
        gateway.Snapshot = new SettingsSnapshot(gateway.Saved, false, true, "p2", false, 7);
        await panel.LoadAsync();
        Assert.False(panel.Cards || panel.Emails || panel.ABuiltInRuleSetByAdmin);
        Assert.True(panel.CardsEditable && panel.EmailsEditable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InAnInstalledCopyOnlyTheEmailRuleIsTheCompanysToAdd(bool required)
    {
        // ST-192. The four are on because the copy keeps them on, which is what their line says; the email
        // rule is the technician's until the company requires it.
        var gateway = new FakePrivacy { Snapshot = new SettingsSnapshot(new ClientSettings { Passwords = false }, false, true, "p1", false, 7, BuiltInRulesLocked: true, RequiredMasking: required ? RequiredMasking.All : RequiredMasking.None) };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        Assert.False(panel.SsnEditable || panel.CardsEditable || panel.ApiKeysEditable || panel.PasswordsEditable);
        Assert.False(panel.ABuiltInRuleSetByAdmin);
        Assert.Equal((required, !required), (panel.Emails, panel.EmailsEditable));

        // The service refuses a save with one of the four off in an installed copy, so they are sent on.
        panel.Telemetry = true;
        Assert.True(await panel.SaveAsync());
        Assert.True(gateway.Saved!.Passwords);
        Assert.False(gateway.Saved.Emails);
    }

    [Fact]
    public async Task ReloadingFollowsThePolicyAndLiftingTheLockBringsBackTheTechniciansOwnValues()
    {
        // The Settings pane is kept and reloaded on every visit, so one panel sees the policy change.
        var own = new ClientSettings { LocalOnly = true, RetentionDays = 7 };
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(own, LocalOnlyLocked: true, RetentionLocked: true, PolicyVersion: "p1", EffectiveLocalOnly: false, EffectiveRetentionDays: 90),
        };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();
        Assert.Equal(90, panel.RetentionDays);
        Assert.Equal(90, panel.RetentionMaximum);
        Assert.False(panel.LocalOnly);

        gateway.Snapshot = new SettingsSnapshot(own, LocalOnlyLocked: true, RetentionLocked: true, PolicyVersion: "p2", EffectiveLocalOnly: false, EffectiveRetentionDays: 3);
        await panel.LoadAsync();
        panel.RetentionDays = ClientSettings.MaxRetentionDays; // what a shrinking slider would push back
        Assert.Equal(3, panel.RetentionDays);
        Assert.Equal(ClientSettings.MaxRetentionDays, panel.RetentionMaximum);
        Assert.Equal(PolicyLock.Line, panel.LockedBecause);
        Assert.Contains("p2", panel.LockedDetail, StringComparison.Ordinal);

        gateway.Snapshot = new SettingsSnapshot(own, LocalOnlyLocked: false, RetentionLocked: false, PolicyVersion: "default", EffectiveLocalOnly: true, EffectiveRetentionDays: 7);
        await panel.LoadAsync();
        Assert.False(panel.LocalOnlyLocked);
        Assert.False(panel.RetentionLocked);
        Assert.True(panel.LocalOnly);
        Assert.Equal(7, panel.RetentionDays);
        Assert.Equal(ClientSettings.MaxRetentionDays, panel.RetentionMaximum);
        Assert.Null(panel.Problem);

        panel.Telemetry = true;
        Assert.True(await panel.SaveAsync());
        Assert.True(gateway.Saved!.LocalOnly);
        Assert.Equal(7, gateway.Saved.RetentionDays);
    }

    [Fact]
    public async Task ALockedRetentionLongerThanTheTechnicianMayChooseIsShownWholeAndDoesNotBlockSaving()
    {
        var gateway = new FakePrivacy
        {
            Snapshot = new SettingsSnapshot(new ClientSettings { RetentionDays = 7 }, LocalOnlyLocked: false, RetentionLocked: true, PolicyVersion: "p1", EffectiveLocalOnly: false, EffectiveRetentionDays: 365),
        };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        Assert.Equal(365, panel.RetentionDays);
        Assert.Equal(365, panel.RetentionMaximum);
        Assert.Null(panel.Problem);
        Assert.True(await panel.SaveAsync());
        Assert.Equal(7, gateway.Saved!.RetentionDays);
    }

    [Theory]
    [InlineData("(", false)]
    [InlineData("", false)]
    [InlineData(".*", false)]
    [InlineData(@"ACME-\d{6}", true)]
    public async Task ACustomPatternIsCheckedAsItIsTypedAndABadOneBlocksAddingIt(string pattern, bool ok)
    {
        var panel = new PrivacyPanel(new FakePrivacy());
        await panel.LoadAsync();

        panel.NewPattern = pattern;

        Assert.Equal(ok, panel.NewPatternProblem is null);
        Assert.Equal(ok, panel.CanAddPattern);
        Assert.Equal(ok, panel.AddPattern());
        Assert.Equal(ok ? 1 : 0, panel.CustomPatterns.Count);
    }

    [Fact]
    public async Task TheTestBoxShowsWhatAPatternWouldMask()
    {
        var panel = new PrivacyPanel(new FakePrivacy());
        await panel.LoadAsync();
        panel.NewPattern = @"ACME-\d{6}";

        panel.Sample = "Ticket ACME-482130 for the front desk";

        Assert.Equal("Ticket [REDACTED] for the front desk", panel.SampleMasked);
    }

    [Fact]
    public async Task AnInvalidPatternAlreadyInTheListBlocksSaveAndSaysWhy()
    {
        // A pattern that was valid under an older engine, or edited by hand in the file: the screen
        // says so and will not save over it (AC1).
        var gateway = new FakePrivacy { Snapshot = new SettingsSnapshot(new ClientSettings { CustomPatterns = ["("] }, false, false, "default", false, 7) };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();

        Assert.Contains("regular expression", panel.Problem, StringComparison.Ordinal);
        Assert.False(panel.CanSave);
        Assert.False(await panel.SaveAsync());
        Assert.Null(gateway.Saved);
    }

    [Fact]
    public async Task TheTelemetryListIsExactlyWhatTheMetricSends()
    {
        var panel = new PrivacyPanel(new FakePrivacy());
        await panel.LoadAsync();

        Assert.Equal(
            ["session_id", "started_at", "duration_ms", "frames", "transcript_segments", "frames_purged_unredacted", "edit_ratio", "published"],
            PrivacyPanel.TelemetryFields);
    }

    [Fact]
    public void EveryTelemetryFieldIsGlossedInPlainWords()
    {
        // Review finding E-18: the approver reads the exact names, the technician the words beside them.
        Assert.All(PrivacyPanel.TelemetryFields, field => Assert.True(PrivacyPanel.TelemetryGlosses.ContainsKey(field), $"{field} has no gloss"));
        Assert.Contains("duration_ms: how long the session was", PrivacyPanel.TelemetryFieldLines, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExcludedProcessesAreNamesNotPaths()
    {
        var panel = new PrivacyPanel(new FakePrivacy());
        await panel.LoadAsync();

        panel.NewProcess = @"C:\Program Files\KeePass\KeePass.exe";
        Assert.NotNull(panel.NewProcessProblem);
        panel.NewProcess = "keepass";
        Assert.True(panel.AddProcess());

        Assert.Equal(["keepass"], panel.ExcludedProcesses);
        Assert.True(await panel.SaveAsync());
    }

    [Fact]
    public async Task TheServicesRefusalIsShownAndNothingIsPretended()
    {
        var gateway = new FakePrivacy { Refusal = "Not connected to the capture service." };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();
        panel.Telemetry = true;

        Assert.False(await panel.SaveAsync());

        Assert.Equal("Not connected to the capture service.", panel.Problem);
    }

    [Fact]
    public async Task UnsavedEditsAreThoseThatDifferFromWhatWasLoadedOrSaved()
    {
        // The shell reads Settings again when the service comes back, and must not overwrite a local-only
        // switch or an excluded app the technician has not saved yet. This is how it knows.
        var gateway = new FakePrivacy { Snapshot = new SettingsSnapshot(new ClientSettings { ExcludedProcesses = ["keepass"] }, false, false, "default", false, 7) };
        var panel = new PrivacyPanel(gateway);
        Assert.False(panel.HasUnsavedEdits);
        await panel.LoadAsync();
        Assert.False(panel.HasUnsavedEdits);

        panel.LocalOnly = true;
        Assert.True(panel.HasUnsavedEdits);
        panel.LocalOnly = false;
        Assert.False(panel.HasUnsavedEdits);

        panel.RemoveProcess("keepass");
        Assert.True(panel.HasUnsavedEdits);
        panel.NewProcess = "keepass";
        Assert.True(panel.AddProcess());
        Assert.False(panel.HasUnsavedEdits);

        // Half-typed is typed: a pattern or an app name in its box, not yet added, is the technician's.
        panel.NewPattern = "ACME-";
        Assert.True(panel.HasUnsavedEdits);
        panel.NewPattern = string.Empty;
        panel.NewProcess = "bitwarden";
        Assert.True(panel.HasUnsavedEdits);
        panel.NewProcess = "  ";
        Assert.False(panel.HasUnsavedEdits);

        panel.Telemetry = true;
        Assert.True(await panel.SaveAsync());
        Assert.False(panel.HasUnsavedEdits);
    }

    [Fact]
    public async Task TheWaitBeforeSendingOffersNothingUnderTheCompanysShortest()
    {
        // ST-190, INV-11.
        var (panel, gateway) = await WaitAsync(own: 60, minimum: 45);

        Assert.Equal([45, 60, 90, 120], panel.SendHoldChoices.Select(c => c.Seconds));
        Assert.Equal((60, "60 seconds"), (panel.SelectedSendHold.Seconds, panel.SelectedSendHold.Label));
        Assert.Equal("Your company's shortest wait is 45 seconds. You can choose a longer one.", panel.SendHoldMinimumLine);

        panel.SendHoldSeconds = 10;
        Assert.Equal(45, panel.SendHoldSeconds);
        panel.SelectedSendHold = panel.SendHoldChoices[^1];
        Assert.True(await panel.SaveAsync());
        Assert.Equal(120, gateway.Saved!.SendHoldSeconds);
    }

    [Theory]
    [InlineData(0, "no wait")]
    [InlineData(10, "10 seconds")]
    public async Task ATechniciansShorterWaitIsShownRaisedWithTheReasonAndKeptForLater(int own, string said)
    {
        var (panel, gateway) = await WaitAsync(own, minimum: 30);

        Assert.Equal(30, panel.SelectedSendHold.Seconds);
        Assert.Equal($"Your company's shortest wait is 30 seconds. You can choose a longer one. Your own choice, {said}, is shorter, so it is not used.", panel.SendHoldMinimumLine);
        Assert.False(panel.HasUnsavedEdits);

        // Saving something else does not write the company's wait over the technician's own.
        panel.Telemetry = true;
        Assert.True(await panel.SaveAsync());
        Assert.Equal(own, gateway.Saved!.SendHoldSeconds);

        // Choosing one does, and the line stops speaking of the old choice.
        panel.SendHoldSeconds = 90;
        Assert.DoesNotContain("not used", panel.SendHoldMinimumLine, StringComparison.Ordinal);
        Assert.True(await panel.SaveAsync());
        Assert.Equal(90, gateway.Saved!.SendHoldSeconds);
        panel.SendHoldSeconds = 30;
        Assert.True(await panel.SaveAsync());
        Assert.Equal(30, gateway.Saved!.SendHoldSeconds);
    }

    [Fact]
    public async Task WithNoCompanyWaitEveryWaitIsOfferedAndAnUnusualOneStays()
    {
        var (panel, _) = await WaitAsync(own: 50, minimum: 0);

        Assert.Equal([0, 15, 30, 45, 50, 60, 90, 120], panel.SendHoldChoices.Select(c => c.Seconds));
        Assert.Equal("No wait", panel.SendHoldChoices[0].Label);
        Assert.Equal(string.Empty, panel.SendHoldMinimumLine);
        panel.SendHoldSeconds = 0;
        Assert.Equal(0, panel.SelectedSendHold.Seconds);
        Assert.Contains(panel.SendHoldChoices, c => c.Seconds == 50);
        panel.Undo();
        Assert.Equal(50, panel.SendHoldSeconds);
    }

    [Fact]
    public async Task TheLongestCompanyWaitLeavesOneChoiceAndDoesNotOfferALongerOne()
    {
        var (panel, _) = await WaitAsync(own: 30, minimum: 120);

        Assert.Equal(120, Assert.Single(panel.SendHoldChoices).Seconds);
        Assert.StartsWith("Your company's shortest wait is 120 seconds, the longest there is.", panel.SendHoldMinimumLine, StringComparison.Ordinal);
    }

    private static async Task<(PrivacyPanel Panel, FakePrivacy Gateway)> WaitAsync(int own, int minimum)
    {
        var gateway = new FakePrivacy { Snapshot = new SettingsSnapshot(new ClientSettings { SendHoldSeconds = own }, false, true, "p1", false, 7, SendHoldMinimumSeconds: minimum) };
        var panel = new PrivacyPanel(gateway);
        await panel.LoadAsync();
        return (panel, gateway);
    }

    [Fact]
    public void AChangeMadeBeforeAnyLoadIsAnUnsavedEdit()
    {
        var panel = new PrivacyPanel(new FakePrivacy());

        panel.LocalOnly = true;

        Assert.True(panel.HasUnsavedEdits);
    }

    private sealed class FakePrivacy : IPrivacyGateway
    {
        public SettingsSnapshot? Snapshot { get; set; } = new(new ClientSettings(), false, false, "default", false, 7);

        public string? Refusal { get; set; }

        public ClientSettings? Saved { get; private set; }

        public Task<SettingsSnapshot?> LoadAsync(CancellationToken ct = default) => Task.FromResult(Snapshot);

        public Task<string?> SaveAsync(ClientSettings settings, CancellationToken ct = default)
        {
            if (Refusal is null)
            {
                Saved = settings;
            }

            return Task.FromResult(Refusal);
        }

        public Task<AuditSaved> ExportAuditAsync(string destination, CancellationToken ct = default) =>
            Task.FromResult(new AuditSaved(true, true, "All 0 audit rows verify."));
    }
}
