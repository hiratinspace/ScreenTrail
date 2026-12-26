using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Ipc;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Store;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Core.Settings;

/// <summary>
/// The service's side of Settings → Privacy (ST-081): the technician's settings on disk, applied in place
/// when they change, reported with which fields the admin's policy locked and the values in force; and
/// the audit log exported with its verification. Same two entry points as the other command classes.
///
/// The export is written to a file by <see cref="AuditExporter"/> and only its place and verdict are
/// answered: the log outgrows one pipe message within weeks (2026-10-12 review, E-2). A refusal is kept
/// by request id between the two calls, as <c>PublishCommands</c> does, so the result says why.
///
/// A save that changes a redaction switch, either way, or that takes a custom pattern, an excluded app or
/// the technician's own local-only away, carries a token this class issued a moment ago to the same
/// connection (<see cref="ConfirmAction"/>, DEC-06, A-03 (d)), as a discard does. Settings asks for it on
/// every save; a single crafted message on the pipe no longer changes what is masked.
/// </summary>
/// <param name="audit">
/// Where a save that changed a setting is recorded, one <c>settings_changed</c> row per setting with its
/// fixed label and never its value (ST-045, INV-10). The store, in the service.
/// </param>
/// <param name="builtInRulesLocked">
/// An installed build (DEC-06): until the tenant's policy carries a floor that only a tenant admin can
/// lower, the four built-in rules stay on, and a save that switches one off is refused.
/// </param>
/// <param name="log">Told, by the fault's type alone, of a save whose audit row could not be written.</param>
/// <param name="unrecorded">
/// Told when a change was saved and is in force but its audit rows could not be written, so the next start
/// writes them (F-04). The service writes a fixed line to the Windows Application log, because an installed
/// build's standard error goes nowhere (ADR-0007).
/// </param>
#pragma warning disable CA1001 // The semaphore never hands out its wait handle, so there is nothing for a Dispose to release.
public sealed class SettingsCommands(
    ClientSettingsStore store,
    Func<TenantPolicy> policy,
    Action<ClientSettings> apply,
    Func<CancellationToken, Task<AuditExportResult>> exportAudit,
    IAuditLog? audit = null,
    bool builtInRulesLocked = false,
    ILogger? log = null,
    Action? unrecorded = null)
#pragma warning restore CA1001
{
    /// <summary>The <c>request_confirmation</c> action whose token a privacy save carries (contract v17).</summary>
    public const string ConfirmAction = "change_settings";

    /// <summary>What a save that needed a token and had none, or a spent one, is told.</summary>
    public const string UnconfirmedLine = "This change to what is masked was not confirmed, so nothing was saved. Save again from Settings.";

    /// <summary>What a save that needed a token is told when its audit row could not be written and the file was put back (F-04).</summary>
    public const string UnrecordedLine = "This change to what is masked could not be recorded in the audit log, so nothing was saved. Save again from Settings.";

    private readonly ClientSettingsStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly Func<TenantPolicy> _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    private readonly Action<ClientSettings> _apply = apply ?? throw new ArgumentNullException(nameof(apply));
    private readonly Func<CancellationToken, Task<AuditExportResult>> _exportAudit = exportAudit ?? throw new ArgumentNullException(nameof(exportAudit));
    private readonly IAuditLog? _audit = audit;
    private readonly ConcurrentDictionary<int, string> _refusals = new();
    private readonly Confirmations _confirmations = new();

    // A save writes the file, its audit rows and then applies, and the service keeps what was applied in
    // memory. Two connections saving at once must not finish with the file saying one thing and the guard
    // the other, nor one put a file back over the other's save. A semaphore, since the rows are awaited.
    private readonly SemaphoreSlim _saving = new(1, 1);

    public async Task<IpcEvent?> ReplyToAsync(IpcCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case GetSettingsCommand:
                {
                    // One read, so the locks and what is in force describe the same document. Settings
                    // stays the technician's own, which is what a save sends back; the screen shows the
                    // effective values for the locked fields (INV-8, INV-11).
                    var tenant = _policy();
                    var settings = _store.Load();
                    var applied = PolicyApplication.Resolve(tenant, settings);
                    return new SettingsReported
                    {
                        RequestId = command.RequestId,
                        Settings = settings,
                        LocalOnlyLocked = applied.Enforced,
                        RetentionLocked = applied.RetentionEnforced,
                        PolicyVersion = tenant.Version,
                        EffectiveLocalOnly = applied.LocalOnly,
                        EffectiveRetentionDays = applied.Retention.Days,
                        BuiltInRulesLocked = builtInRulesLocked,
                        SendHoldMinimumSeconds = PolicyApplication.SendHoldMinimumSeconds(tenant),
                        RequiredMasking = PolicyApplication.RequiredMasking(tenant),
                    };
                }

            case ExportAuditCommand:
                {
                    var export = await _exportAudit(ct).ConfigureAwait(false);
                    if (export is not { Path: { } path, Verification: { } verdict })
                    {
                        _refusals[command.RequestId] = export.Refusal ?? "The audit log could not be exported.";
                        return null;
                    }

                    return new AuditExported
                    {
                        RequestId = command.RequestId,
                        Path = path,
                        Rows = export.Rows,
                        Intact = verdict.Intact,
                        Note = verdict.Describe(),
                    };
                }

            default:
                return null;
        }
    }

    /// <summary>
    /// A token for the next save from this connection, or null when the request is for another action. Good
    /// once, for 30 seconds, only on <paramref name="caller"/>'s connection.
    /// </summary>
    public ConfirmationIssued? Confirm(RequestConfirmationCommand request, Guid caller)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request is { Action: ConfirmAction, SessionIds: null }
            ? new ConfirmationIssued { Token = _confirmations.Issue(DestructiveAction.ChangeSettings, caller), Phrase = "SAVE" }
            : null;
    }

    /// <summary>As <see cref="HandleAsync(IpcCommand, Guid, CancellationToken)"/> from a connection with no token of its own.</summary>
    public Task<CommandResult?> HandleAsync(IpcCommand command, CancellationToken ct = default) => HandleAsync(command, Guid.Empty, ct);

    public async Task<CommandResult?> HandleAsync(IpcCommand command, Guid caller, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case SetSettingsCommand set:
                {
                    // A peer's document is read the way the file is: a null list is empty, not an
                    // exception in the middle of a save. A missing document is refused.
                    if (set.Settings is null)
                    {
                        return new CommandResult { RequestId = command.RequestId, Ok = false, Error = "No settings were sent." };
                    }

                    var settings = set.Settings.WithDefaultsForNulls();
                    var problems = settings.Problems();
                    if (problems.Count > 0)
                    {
                        return new CommandResult { RequestId = command.RequestId, Ok = false, Error = problems[0] };
                    }

                    if (builtInRulesLocked && settings.TurnsABuiltInRuleOff())
                    {
                        return new CommandResult { RequestId = command.RequestId, Ok = false, Error = ClientSettingsRules.BuiltInRulesLockedLine };
                    }

                    await _saving.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var before = _store.Load();
                        if (ClientSettingsRules.RequiredRuleTurnedOff(before, settings, PolicyApplication.RequiredMasking(_policy())) is { } required)
                        {
                            return new CommandResult { RequestId = command.RequestId, Ok = false, Error = required };
                        }

                        // A presented token is spent whether or not it was needed: single use.
                        var confirmed = _confirmations.Spend(set.Confirmation, DestructiveAction.ChangeSettings, caller);
                        var lowers = ClientSettingsRules.NeedsConfirmation(before, settings);
                        if (lowers && !confirmed)
                        {
                            return new CommandResult { RequestId = command.RequestId, Ok = false, Error = UnconfirmedLine };
                        }

                        // The rows are worked out from the copy beside the file, which stays behind the file
                        // while a change's rows are owed (F-04): from the file, a second save would hide the
                        // first one's change.
                        var existed = File.Exists(_store.Path);
                        var recorded = _store.LoadApplied() ?? before;
                        if (!_store.SaveFile(settings))
                        {
                            return new CommandResult { RequestId = command.RequestId, Ok = false, Error = "The settings could not be written to disk." };
                        }

                        // Before the change is applied, so a change that lowers protection and cannot be
                        // recorded is put back without having been in force. Every row is still a change
                        // that is on disk and in force once the save is answered (ST-045).
                        var fault = await SettingsRows.RecordAsync(_audit, SettingChanges.Between(recorded, settings), stopAtFirstFault: lowers, ct).ConfigureAwait(false);
                        if (fault is null)
                        {
                            _apply(settings);
                            _ = _store.RecordApplied(settings);
                            return new CommandResult { RequestId = command.RequestId, Ok = true };
                        }

                        // The type, never the message: a store's words may quote what it held (INV-10).
                        if (lowers && _store.PutBack(existed ? before : null))
                        {
                            SettingsRows.Told(log, fault, SettingsRows.PutBack);
                            return new CommandResult { RequestId = command.RequestId, Ok = false, Error = UnrecordedLine };
                        }

                        // Kept: any other change, or one whose file could not be put back, which is then on
                        // disk and so is what is in force. The copy stays behind the file, so the next start
                        // writes the rows; with no copy yet, it is the document the rows were worked out from.
                        _apply(settings);
                        if (_store.LoadApplied() is null)
                        {
                            _ = _store.RecordApplied(recorded);
                        }

                        SettingsRows.Told(log, fault, SettingsRows.Kept);
                        unrecorded?.Invoke();
                        return new CommandResult { RequestId = command.RequestId, Ok = true };
                    }
                    finally
                    {
                        _ = _saving.Release();
                    }
                }

            case GetSettingsCommand:
                return new CommandResult { RequestId = command.RequestId, Ok = false, Error = "The settings could not be read." };

            case ExportAuditCommand:
                return new CommandResult
                {
                    RequestId = command.RequestId,
                    Ok = false,
                    Error = _refusals.TryRemove(command.RequestId, out var reason) ? reason : "The audit log could not be exported.",
                };

            default:
                return null;
        }
    }

}

/// <summary>The <c>settings_changed</c> rows of a save over the pipe (ST-045, F-04), shared by both settings saves.</summary>
public static class SettingsRows
{
    /// <summary>What the log says of a save whose row failed and whose file was put back.</summary>
    public const string PutBack = "the file was put back and the save answered as not saved";

    /// <summary>What the log says of a save whose row failed and that was kept.</summary>
    public const string Kept = "the save was kept and the next start records it";

    /// <summary>
    /// One row per change, the setting's fixed label and never its value (INV-10). Each row is tried on its
    /// own, so one fault does not skip the rest, unless <paramref name="stopAtFirstFault"/>: a save that is
    /// put back when a row fails gains nothing from rows for a change no longer in force. A cancellation is
    /// a row not written, so the save still ends as one of its two outcomes.
    /// </summary>
    /// <returns>The type of the first fault, never its message; null when every row was written or there is no log.</returns>
    public static async Task<string?> RecordAsync(IAuditLog? audit, IReadOnlyList<(SettingChange Change, long? Count)> changes, bool stopAtFirstFault, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (audit is null)
        {
            return null;
        }

        string? fault = null;
        foreach (var (change, count) in changes)
        {
            try
            {
                await audit.RecordAsync(AuditTypes.SettingsChanged, null, count, AuditDetail.Of(change), ct).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                fault ??= error.GetType().Name;
                if (stopAtFirstFault)
                {
                    break;
                }
            }
        }

        return fault;
    }

    /// <summary>The Warning for a save whose row failed: the fault's type and the outcome, both fixed words (INV-10).</summary>
    public static void Told(ILogger? log, string fault, string outcome)
    {
        if (log is not null)
        {
            AuditFailed(log, fault, outcome, null);
        }
    }

    private static readonly Action<ILogger, string, string, Exception?> AuditFailed = LoggerMessage.Define<string, string>(
        LogLevel.Warning,
        new EventId(1, nameof(AuditFailed)),
        "A settings save's audit row failed with {Fault}; {Outcome}");
}
