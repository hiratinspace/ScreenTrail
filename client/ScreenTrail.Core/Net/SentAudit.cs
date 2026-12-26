using Microsoft.Extensions.Logging;
using ScreenTrail.Core.Audit;
using ScreenTrail.Core.Store;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The <c>bundle_sent</c> audit row for a request the backend answered: the draft, the publish call and
/// the metric (ST-045; 2026-10-12 review, S-15). The audit export's "bytes sent, and to which host" section
/// is made of these rows. One writer for all three, so they are written the same way.
///
/// The host and the count, never the body or the path (INV-10). Written once the answer has been read,
/// and a row that cannot be written is reported by its exception's type and changes nothing: the answer
/// stands. A draft or a metric that got no answer is a <c>send_unanswered</c> row instead (ST-166): whether
/// its bytes left is unknown, and the audit log does not guess. One whose connection never opened is no row.
/// </summary>
internal static partial class SentAudit
{
    /// <param name="bytes">The request body's length, read before it was sent. Null records nothing.</param>
    /// <param name="destination">
    /// Where it went: the request's own address, absolute once HttpClient has sent it. A relative one is
    /// resolved against <paramref name="baseAddress"/>, for a handler that did not keep the absolute form.
    /// </param>
    public static Task RecordAsync(IAuditLog? audit, string sessionId, long? bytes, Uri? destination, Uri? baseAddress, ILogger? logger) =>
        WriteAsync(AuditTypes.BundleSent, audit, sessionId, bytes, destination, baseAddress, logger);

    /// <summary>The <c>send_unanswered</c> row, for a request that threw, unless it never reached the network.</summary>
    public static Task RecordUnansweredAsync(IAuditLog? audit, Exception error, string sessionId, long? bytes, Uri? destination, Uri? baseAddress, ILogger? logger) =>
        error is HttpRequestException refused && NeverSent(refused)
            ? Task.CompletedTask
            : WriteAsync(AuditTypes.SendUnanswered, audit, sessionId, bytes, destination, baseAddress, logger);

    /// <summary>The <c>session_sent_for_drafting</c> row (ST-193): which session the request that left, or may have, was drafting.</summary>
    public static async Task RecordDraftingAsync(IAuditLog? audit, string sessionId, int screenshots, bool answered, ILogger? logger)
    {
        if (audit is null)
        {
            return;
        }

        try
        {
            await audit.RecordAsync(AuditTypes.SessionSentForDrafting, sessionId, screenshots, answered ? Answered : Unanswered, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // As below: nothing about an audit write may undo the answer.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (logger is not null)
            {
                LogAuditFailed(logger, ex.GetType().Name);
            }
        }
    }

    public const string Answered = "answered";

    public const string Unanswered = "unanswered";

    /// <summary>The connection never opened, so not a byte of the request left.</summary>
    public static bool NeverSent(HttpRequestException error) =>
        error.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError;

    private static async Task WriteAsync(string type, IAuditLog? audit, string sessionId, long? bytes, Uri? destination, Uri? baseAddress, ILogger? logger)
    {
        if (audit is null || bytes is not { } count)
        {
            return;
        }

        var absolute = destination is { IsAbsoluteUri: true } ? destination
            : baseAddress is { } @base && destination is { } relative ? new Uri(@base, relative)
            : null;
        if (absolute is null)
        {
            return;
        }

        try
        {
            // Not cancellable: the bytes have already left, and a shutdown in between should not leave
            // them unrecorded.
            await audit.RecordAsync(type, sessionId, count, HostLabel(absolute), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The answer is in hand already; nothing about the audit write may undo that.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (logger is not null)
            {
                LogAuditFailed(logger, ex.GetType().Name);
            }
        }
    }

    /// <summary>
    /// The host as an audit label: an address without its brackets, an international name in its ASCII
    /// form. Anything still outside what a label may hold (a zone id, say) is recorded as
    /// <see cref="DraftSender.UnnamedHost"/>, so the bytes are still counted.
    /// </summary>
    internal static string HostLabel(Uri destination)
    {
        var host = destination.IdnHost.Trim('[', ']');
        return AuditDetail.IsValid(host) && host.Length > 0 ? host : DraftSender.UnnamedHost;
    }

    [LoggerMessage(EventId = 6402, Level = LogLevel.Warning, Message = "An audit row for a request could not be written ({ExceptionType}); its outcome is kept.")]
    private static partial void LogAuditFailed(ILogger logger, string exceptionType);
}
