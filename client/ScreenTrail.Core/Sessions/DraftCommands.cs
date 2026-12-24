using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Core.Sessions;

/// <summary>
/// The pill's and the tray's Send now and Discard while a finished session's draft is held (ST-173), and
/// Review's two ways on from a draft that failed (ST-174).
/// </summary>
/// <param name="sendNow">Wakes the outbox, so a released draft goes at once.</param>
public sealed class DraftCommands(SessionMachine machine, Action? sendNow = null)
{
    /// <summary>The hold ended first. Discarding from here on is Review's, with its typed word.</summary>
    public const string TooLateToDiscard = "The draft request has already started. You can still discard the session in Review.";

    public const string TooLateToSend = "This draft is already on its way.";

    public async Task<CommandResult?> HandleAsync(IpcCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case SendHeldDraftCommand send:
                var sent = !string.IsNullOrWhiteSpace(send.SessionId) && await machine.SendHeldAsync(send.SessionId, ct).ConfigureAwait(false);
                if (sent)
                {
                    sendNow?.Invoke();
                }

                return Answer(command, sent, TooLateToSend);

            case DiscardHeldDraftCommand discard:
                var gone = !string.IsNullOrWhiteSpace(discard.SessionId) && await machine.DiscardHeldAsync(discard.SessionId, ct).ConfigureAwait(false);
                if (gone)
                {
                    // What it held is unreachable already; one that cannot be emptied yet is the hourly tick's.
                    _ = await machine.TryFinishDiscardsAsync(ct).ConfigureAwait(false);
                }

                return Answer(command, gone, TooLateToDiscard);

            case RetryDraftCommand retry:
                var refusal = await AgainAsync(retry.SessionId, here: false, ct).ConfigureAwait(false);
                if (refusal is null)
                {
                    sendNow?.Invoke();
                }

                return Answer(command, refusal is null, refusal ?? string.Empty);

            case DraftHereCommand local:
                var refused = await AgainAsync(local.SessionId, here: true, ct).ConfigureAwait(false);
                return Answer(command, refused is null, refused ?? string.Empty);

            default:
                return null;
        }
    }

    private async Task<string?> AgainAsync(string? sessionId, bool here, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(sessionId) ? SessionMachine.OnlyAFailedDraft : await machine.DraftFailedAgainAsync(sessionId, here, ct).ConfigureAwait(false);

    private static CommandResult Answer(IpcCommand command, bool ok, string refused) =>
        new() { RequestId = command.RequestId, Ok = ok, Error = ok ? null : refused };
}
