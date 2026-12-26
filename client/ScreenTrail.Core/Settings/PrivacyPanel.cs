using System.Reflection;
using System.Text.Json.Serialization;
using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Privacy;
using ScreenTrail.Core.Shell;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Core.Settings;

/// <param name="LocalOnlyLocked">The admin's policy set local-only; the field is read-only here (INV-11).</param>
/// <param name="RetentionLocked">The admin's policy set retention.</param>
/// <param name="EffectiveLocalOnly">Local-only as it is in force; shown in place of the technician's own when locked.</param>
/// <param name="EffectiveRetentionDays">Retention as it is in force; shown in place of the technician's own when locked.</param>
/// <param name="BuiltInRulesLocked">An installed build: the four built-in rules stay on (DEC-06), shown on and read-only.</param>
/// <param name="SendHoldMinimumSeconds">The company's shortest wait before a session is sent (ST-190), 0 for none.</param>
/// <param name="RequiredMasking">The masking rules the company requires (ST-192), shown on and read-only; none when left out.</param>
public sealed record SettingsSnapshot(ClientSettings Settings, bool LocalOnlyLocked, bool RetentionLocked, string PolicyVersion, bool EffectiveLocalOnly, int EffectiveRetentionDays, bool BuiltInRulesLocked = false, int SendHoldMinimumSeconds = 0, RequiredMasking? RequiredMasking = null)
{
    public static SettingsSnapshot From(SettingsReported reported)
    {
        ArgumentNullException.ThrowIfNull(reported);
        return new(reported.Settings, reported.LocalOnlyLocked, reported.RetentionLocked, reported.PolicyVersion, reported.EffectiveLocalOnly, reported.EffectiveRetentionDays, reported.BuiltInRulesLocked, reported.SendHoldMinimumSeconds, reported.RequiredMasking);
    }
}

/// <summary>One line of the wait picker (ST-190).</summary>
public sealed record SendHoldChoice(int Seconds, string Label);

/// <param name="Saved">The file is where the technician asked for it.</param>
/// <param name="Intact">The log verified when it was written.</param>
/// <param name="Message">The verification in a sentence when saved; otherwise why it was not.</param>
public sealed record AuditSaved(bool Saved, bool Intact, string Message);

/// <summary>What Settings → Privacy asks the service (ST-081). Over the pipe in the running application; a fake in tests.</summary>
public interface IPrivacyGateway
{
    Task<SettingsSnapshot?> LoadAsync(CancellationToken ct = default);

    /// <summary>Null when saved and applied; otherwise the reason.</summary>
    Task<string?> SaveAsync(ClientSettings settings, CancellationToken ct = default);

    /// <summary>
    /// Has the service write the audit log with its verification, and copies the file to
    /// <paramref name="destination"/>. The log never crosses the pipe (2026-10-12 review, E-2).
    /// </summary>
    Task<AuditSaved> ExportAuditAsync(string destination, CancellationToken ct = default);
}

/// <summary>
/// Settings → Privacy &amp; Redaction's rules (ST-081, Spec §5 S6). Every field is the technician's own
/// unless the admin's policy locked it, in which case it is shown as the policy has it, and a save sends
/// back the technician's own value unchanged. A custom pattern is checked as it is typed and tried
/// against a sample; an invalid one anywhere in the list blocks saving and says why (AC1). The telemetry list is read off the metric's
/// wire type, so the screen cannot promise less than is sent.
/// </summary>
public sealed class PrivacyPanel(IPrivacyGateway gateway)
{
    /// <summary>
    /// What the retention slider says (Spec §5 S6), matching what <c>RetentionJob</c> does: an aged session
    /// loses its screenshots, timeline, transcript and screen text; its note, its row in All sessions and
    /// the audit log stay. The line used to say the notes were deleted too, which an approver could check
    /// on disk and find false (review finding X1, G17).
    /// </summary>
    public static string RetentionLine(int days) =>
        $"Sessions older than {days} day{(days == 1 ? string.Empty : "s")} lose their screenshots, timeline, transcript and screen text. The note, the session's entry in All sessions and the audit log are kept.";

    private readonly IPrivacyGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    private readonly List<string> _patterns = [];
    private readonly List<string> _processes = [];
    private ClientSettings _loaded = new();

    /// <summary>What <see cref="Current"/> was when last loaded or saved; a fresh panel's own before either.</summary>
    private ClientSettings _baseline = new();

    /// <summary>The last snapshot read, its settings kept at what was last saved, for <see cref="Undo"/>.</summary>
    private SettingsSnapshot? _snapshot;
    private string? _refusal;
    private bool _localOnly;
    private int _retentionDays = 7;
    private int _sendHoldSeconds = ClientSettings.DefaultSendHoldSeconds;

    /// <summary>The exact field names usage telemetry sends: <c>shared/contracts/session-metric.v1.json</c>, read off the type.</summary>
    public static IReadOnlyList<string> TelemetryFields { get; } =
    [
        .. typeof(SessionMetricWire).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name),
    ];

    /// <summary>
    /// Each field in plain words, for the technician beside the approver's exact names (review finding
    /// E-18). A field the wire gains without a gloss fails PrivacyPanelTests, so the list never goes stale.
    /// </summary>
    public static IReadOnlyDictionary<string, string> TelemetryGlosses { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["session_id"] = "a random id for the session, not anything in it",
        ["started_at"] = "when the session started",
        ["duration_ms"] = "how long the session was",
        ["frames"] = "how many screenshots it took",
        ["transcript_segments"] = "how many stretches of speech it heard",
        ["frames_purged_unredacted"] = "how many screenshots were left out because masking did not finish",
        ["edit_ratio"] = "how much of the drafted note was changed",
        ["published"] = "whether it was published",
    };

    /// <summary>"duration_ms: how long the session was", one line per field.</summary>
    public static string TelemetryFieldLines => string.Join(
        Environment.NewLine,
        TelemetryFields.Select(f => TelemetryGlosses.TryGetValue(f, out var gloss) ? $"{f}: {gloss}" : f));

    public bool Loaded { get; private set; }

    /// <summary>Local-only as shown. A write while the admin locked it is ignored, so the screen keeps showing what is in force.</summary>
    public bool LocalOnly
    {
        get => _localOnly;
        set => _localOnly = LocalOnlyLocked ? _localOnly : value;
    }

    public bool LocalOnlyLocked { get; private set; }

    /// <summary>
    /// Retention as shown. A write while the admin locked it is ignored: a slider whose top shrinks under
    /// its value pushes the clamped value back, and that must not replace the admin's.
    /// </summary>
    public int RetentionDays
    {
        get => _retentionDays;
        set => _retentionDays = RetentionLocked ? _retentionDays : value;
    }

    public bool RetentionLocked { get; private set; }

    /// <summary>The company's shortest wait before a session is sent, in seconds, 0 for none (ST-190).</summary>
    public int SendHoldMinimumSeconds { get; private set; }

    /// <summary>
    /// The wait before a session is sent, as it applies (ST-190): the technician's own, or the company's
    /// shortest when that is longer. A shorter one written here is raised to it.
    /// </summary>
    public int SendHoldSeconds
    {
        get => _sendHoldSeconds;
        set => _sendHoldSeconds = Math.Max(value, SendHoldMinimumSeconds);
    }

    /// <summary>The waits offered: none below the company's shortest, with that one and the one in force always among them.</summary>
    public IReadOnlyList<SendHoldChoice> SendHoldChoices =>
    [
        .. new[] { 0, 15, 30, 45, 60, 90, ClientSettings.MaxSendHoldSeconds, SendHoldMinimumSeconds, Math.Max(_loaded.SendHoldSeconds, SendHoldMinimumSeconds), SendHoldSeconds }
            .Where(s => s >= SendHoldMinimumSeconds).Distinct().Order().Select(s => new SendHoldChoice(s, s == 0 ? "No wait" : $"{s} seconds")),
    ];

    /// <summary>The line the picker shows. Choosing it writes <see cref="SendHoldSeconds"/>.</summary>
    public SendHoldChoice SelectedSendHold
    {
        get => SendHoldChoices.First(c => c.Seconds == SendHoldSeconds);
        set => SendHoldSeconds = value?.Seconds ?? SendHoldSeconds;
    }

    /// <summary>What the wait is for, under the picker.</summary>
    public static string SendHoldLine =>
        "When a session ends, it waits this long before it is sent for drafting. Until then you can discard it with nothing sent, or press Send now. If your company asks for a review first, it waits until you send it from Review instead. A change applies from the next session. In local-only mode nothing is sent, so there is no wait.";

    /// <summary>The company's shortest wait in words, and why it applies when the technician's own is shorter. Empty when there is none.</summary>
    public string SendHoldMinimumLine
    {
        get
        {
            if (SendHoldMinimumSeconds == 0)
            {
                return string.Empty;
            }

            var line = SendHoldMinimumSeconds >= ClientSettings.MaxSendHoldSeconds
                ? $"Your company's shortest wait is {SendHoldMinimumSeconds} seconds, the longest there is."
                : $"Your company's shortest wait is {SendHoldMinimumSeconds} seconds. You can choose a longer one.";
            return Current().SendHoldSeconds < SendHoldMinimumSeconds
                ? $"{line} Your own choice, {(_loaded.SendHoldSeconds == 0 ? "no wait" : $"{_loaded.SendHoldSeconds} seconds")}, is shorter, so it is not used."
                : line;
        }
    }

    /// <summary>
    /// An installed build (DEC-06): social security numbers, cards, API keys and passwords are masked
    /// whatever the switches say, and the service refuses a save that turns one off. They show on, a write
    /// that would turn one off is ignored, and a save sends them on.
    /// </summary>
    public bool BuiltInRulesLocked { get; private set; }

    /// <summary>
    /// The rules the company requires (ST-192). Each shows on and a write that would turn it off is ignored;
    /// a save sends the technician's own choice back unchanged, for when the company lets go of the rule.
    /// </summary>
    public RequiredMasking Required { get; private set; } = RequiredMasking.None;

    public bool SsnEditable => !(BuiltInRulesLocked || Required.Ssn);

    public bool CardsEditable => !(BuiltInRulesLocked || Required.Cards);

    public bool ApiKeysEditable => !(BuiltInRulesLocked || Required.ApiKeys);

    public bool PasswordsEditable => !(BuiltInRulesLocked || Required.Passwords);

    public bool EmailsEditable => !Required.Emails;

    /// <summary>
    /// Whether one of the four is read-only because the company requires it. Not in an installed build,
    /// where <see cref="BuiltInRulesLockedLine"/> already says why all four are.
    /// </summary>
    public bool ABuiltInRuleSetByAdmin => !BuiltInRulesLocked && (Required.Ssn || Required.Cards || Required.ApiKeys || Required.Passwords);

    /// <summary>Under the four switches when <see cref="BuiltInRulesLocked"/>.</summary>
    public static string BuiltInRulesLockedLine => ClientSettingsRules.BuiltInRulesLockedLine;

    /// <summary>The slider's top: the technician's 30 days, or more when the admin's locked retention is longer.</summary>
    public int RetentionMaximum => Math.Max(ClientSettings.MaxRetentionDays, RetentionDays);

    public string PolicyVersion { get; private set; } = "default";

    /// <summary>Under a locked field (Spec v0.7.1): who set it, without the policy's id.</summary>
    public string LockedBecause { get; } = PolicyLock.Line;

    /// <summary>The locked line's tool tip, with the policy's id for support.</summary>
    public string LockedDetail => PolicyLock.Detail(PolicyVersion);

    public bool Telemetry { get; set; }

    public bool Ssn
    {
        get;
        set => field = value || BuiltInRulesLocked || Required.Ssn;
    } = true;

    public bool Cards
    {
        get;
        set => field = value || BuiltInRulesLocked || Required.Cards;
    } = true;

    public bool ApiKeys
    {
        get;
        set => field = value || BuiltInRulesLocked || Required.ApiKeys;
    } = true;

    public bool Passwords
    {
        get;
        set => field = value || BuiltInRulesLocked || Required.Passwords;
    } = true;

    public bool Emails
    {
        get;
        set => field = value || Required.Emails;
    }

    public IReadOnlyList<string> CustomPatterns => _patterns;

    public IReadOnlyList<string> ExcludedProcesses => _processes;

    public string NewPattern
    {
        get;
        set => field = value ?? string.Empty;
    } = string.Empty;

    public string? NewPatternProblem => RedactionPolicy.ValidateCustomPattern(NewPattern);

    public bool CanAddPattern => NewPatternProblem is null && !_patterns.Contains(NewPattern.Trim(), StringComparer.Ordinal);

    /// <summary>Text to try the new pattern against, and what it would become.</summary>
    public string Sample
    {
        get;
        set => field = value ?? string.Empty;
    } = string.Empty;

    public string SampleMasked => NewPatternProblem is null && Sample.Length > 0
        ? new RedactionEngine(new RedactionPolicy { Ssn = false, Cards = false, ApiKeys = false, Passwords = false, CustomPatterns = [NewPattern.Trim()] }).ScrubText(Sample).Text
        : Sample;

    public string NewProcess
    {
        get;
        set => field = value ?? string.Empty;
    } = string.Empty;

    public string? NewProcessProblem => ClientSettings.ProcessNameProblem(NewProcess);

    public bool CanAddProcess => NewProcessProblem is null && !_processes.Contains(NewProcess.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Why the settings cannot be saved as they are (the first problem, or the service's refusal), or null.</summary>
    public string? Problem => _refusal ?? Unsavable;

    /// <summary>Why the fields cannot be saved as they are, leaving out the service's last refusal, which a new save may not repeat.</summary>
    internal string? Unsavable
    {
        get
        {
            var problems = Current().Problems();
            return problems.Count > 0 ? problems[0] : null;
        }
    }

    public bool CanSave => Loaded && Problem is null;

    /// <summary>
    /// Whether the screen holds a change the technician has not saved: what would be saved differs from
    /// what was last loaded or saved, or a pattern or app name is typed into its box and not yet added.
    /// The shell reads the panel again when the service comes back only when this is false, so a
    /// reconnect never overwrites a local-only switch or an exclusion (2026-10-12 review, S-144).
    /// </summary>
    public bool HasUnsavedEdits =>
        !string.IsNullOrWhiteSpace(NewPattern)
        || !string.IsNullOrWhiteSpace(NewProcess)
        || !Same(Current(), _baseline);

    /// <summary>What was last loaded or saved, for Settings' Save bar to compare against.</summary>
    internal ClientSettings Baseline => _baseline;

    /// <summary>What the technician is about to save: the fields, with the locked ones left as the technician's own on disk.</summary>
    public ClientSettings Current() => new()
    {
        LocalOnly = LocalOnlyLocked ? _loaded.LocalOnly : LocalOnly,
        RetentionDays = RetentionLocked ? _loaded.RetentionDays : RetentionDays,
        Telemetry = Telemetry,
        Ssn = !BuiltInRulesLocked && Required.Ssn ? _loaded.Ssn : Ssn,
        Cards = !BuiltInRulesLocked && Required.Cards ? _loaded.Cards : Cards,
        ApiKeys = !BuiltInRulesLocked && Required.ApiKeys ? _loaded.ApiKeys : ApiKeys,
        Passwords = !BuiltInRulesLocked && Required.Passwords ? _loaded.Passwords : Passwords,
        Emails = Required.Emails ? _loaded.Emails : Emails,
        CustomPatterns = [.. _patterns],
        ExcludedProcesses = [.. _processes],

        // Shown raised to the company's shortest and not touched since: the technician's own shorter
        // choice is kept, for when the company's lets go of it.
        SendHoldSeconds = SendHoldSeconds == Math.Max(_loaded.SendHoldSeconds, SendHoldMinimumSeconds) ? _loaded.SendHoldSeconds : SendHoldSeconds,
    };

    public async Task LoadAsync(CancellationToken ct = default)
    {
        _refusal = null;
        var snapshot = await _gateway.LoadAsync(ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            Loaded = false;
            _refusal = "The capture service did not answer, so these settings cannot be shown.";
            return;
        }

        Apply(snapshot);
    }

    /// <summary>
    /// Puts every field back to what was last loaded or saved, asking the service nothing (Settings' Undo
    /// changes). A pattern or app name typed and not yet added stays in its box. Locked fields stay as the
    /// policy has them.
    /// </summary>
    public void Undo()
    {
        if (_snapshot is not null)
        {
            _refusal = null;
            Apply(_snapshot);
        }
    }

    private void Apply(SettingsSnapshot snapshot)
    {
        _snapshot = snapshot;
        _loaded = snapshot.Settings;
        LocalOnlyLocked = snapshot.LocalOnlyLocked;
        _localOnly = LocalOnlyLocked ? snapshot.EffectiveLocalOnly : _loaded.LocalOnly;
        RetentionLocked = snapshot.RetentionLocked;
        _retentionDays = RetentionLocked ? snapshot.EffectiveRetentionDays : _loaded.RetentionDays;
        SendHoldMinimumSeconds = snapshot.SendHoldMinimumSeconds;
        SendHoldSeconds = _loaded.SendHoldSeconds;
        BuiltInRulesLocked = snapshot.BuiltInRulesLocked;
        Required = snapshot.RequiredMasking ?? RequiredMasking.None;
        PolicyVersion = snapshot.PolicyVersion;
        Telemetry = _loaded.Telemetry;
        Ssn = _loaded.Ssn;
        Cards = _loaded.Cards;
        ApiKeys = _loaded.ApiKeys;
        Passwords = _loaded.Passwords;
        Emails = _loaded.Emails;
        _patterns.Clear();
        _patterns.AddRange(_loaded.CustomPatterns);
        _processes.Clear();
        _processes.AddRange(_loaded.ExcludedProcesses);
        Loaded = true;
        _baseline = Current();
    }

    public bool AddPattern()
    {
        if (!CanAddPattern)
        {
            return false;
        }

        _patterns.Add(NewPattern.Trim());
        NewPattern = string.Empty;
        return true;
    }

    public void RemovePattern(string pattern) => _patterns.Remove(pattern);

    public bool AddProcess()
    {
        if (!CanAddProcess)
        {
            return false;
        }

        _processes.Add(NewProcess.Trim());
        NewProcess = string.Empty;
        return true;
    }

    public void RemoveProcess(string process) => _processes.RemoveAll(p => string.Equals(p, process, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves and applies. False leaves <see cref="Problem"/> saying why.</summary>
    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        _refusal = null;
        if (!CanSave)
        {
            return false;
        }

        var settings = Current();
        _refusal = await _gateway.SaveAsync(settings, ct).ConfigureAwait(false);
        if (_refusal is not null)
        {
            return false;
        }

        _loaded = settings;
        _baseline = settings;
        _snapshot = _snapshot is null ? null : _snapshot with { Settings = settings };
        return true;
    }

    public Task<AuditSaved> ExportAuditAsync(string destination, CancellationToken ct = default) => _gateway.ExportAuditAsync(destination, ct);

    private static bool Same(ClientSettings a, ClientSettings b) =>
        a.LocalOnly == b.LocalOnly
        && a.RetentionDays == b.RetentionDays
        && a.Telemetry == b.Telemetry
        && a.SendHoldSeconds == b.SendHoldSeconds
        && a.Ssn == b.Ssn
        && a.Cards == b.Cards
        && a.ApiKeys == b.ApiKeys
        && a.Passwords == b.Passwords
        && a.Emails == b.Emails
        && a.CustomPatterns.SequenceEqual(b.CustomPatterns, StringComparer.Ordinal)
        && a.ExcludedProcesses.SequenceEqual(b.ExcludedProcesses, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Settings → Privacy's gateway, over the pipe (ST-081).</summary>
/// <param name="exports">Where the service writes exports. Left out, the same user's data directory.</param>
public sealed class PipePrivacy(CaptureConnection connection, string? exports = null) : IPrivacyGateway
{
    private readonly CaptureConnection _connection = connection ?? throw new ArgumentNullException(nameof(connection));
    private readonly string _exports = exports ?? AuditExporter.DefaultDirectory;

    public async Task<SettingsSnapshot?> LoadAsync(CancellationToken ct = default)
    {
        var reported = await _connection.RequestAsync<SettingsReported>(id => new GetSettingsCommand { RequestId = id }, ct).ConfigureAwait(false);
        return reported is null ? null : SettingsSnapshot.From(reported);
    }

    /// <summary>
    /// Asks for a token first and carries it on the save (contract v17, DEC-06): the service refuses a save
    /// that changes what is masked without one from this connection. Asked on every save, so the screen does
    /// not have to know which changes need it; the Save button is the technician's act.
    /// </summary>
    public async Task<string?> SaveAsync(ClientSettings settings, CancellationToken ct = default)
    {
        var issued = await _connection.RequestAsync<ConfirmationIssued>(id => new RequestConfirmationCommand { RequestId = id, Action = SettingsCommands.ConfirmAction }, ct).ConfigureAwait(false);
        var result = await _connection.SendAsync(id => new SetSettingsCommand { RequestId = id, Settings = settings, Confirmation = issued?.Token }, ct).ConfigureAwait(false);
        return result.Ok ? null : result.Error ?? "The capture service refused the settings.";
    }

    public async Task<AuditSaved> ExportAuditAsync(string destination, CancellationToken ct = default)
    {
        var exported = await _connection.RequestAsync<AuditExported>(id => new ExportAuditCommand { RequestId = id }, ct).ConfigureAwait(false);
        if (exported is null)
        {
            return new AuditSaved(false, false, "The capture service could not export the audit log.");
        }

        var problem = await AuditExporter.CollectAsync(exported.Path, destination, _exports, ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return new AuditSaved(false, exported.Intact, problem);
        }

        // Saved but broken is still saved. The verification sentence alone reads as though it was not.
        return new AuditSaved(true, exported.Intact, exported.Intact ? exported.Note : $"Saved to {Path.GetFileName(destination)}. {exported.Note}");
    }
}
