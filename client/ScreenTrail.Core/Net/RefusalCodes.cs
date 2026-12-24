using System.Net;
using System.Text.Json;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The backend's answers that are not about this request but about whether anything may be sent at all: an
/// old version (<see cref="ClientTooOld"/>) and a paused organization (<see cref="TenantPaused"/>). Every
/// call says the same fixed sentence for them, never the backend's own text.
/// </summary>
public static class RefusalCodes
{
    /// <summary>The sentence for such an answer, or null for every other one.</summary>
    public static async Task<string?> SentenceAsync(HttpResponseMessage response, CancellationToken ct = default) =>
        await ClientTooOld.IsAsync(response, ct).ConfigureAwait(false) ? ClientTooOld.Sentence
        : await TenantPaused.IsAsync(response, ct).ConfigureAwait(false) ? TenantPaused.Sentence
        : null;

    /// <summary>True when the answer has that status and its body's <c>error</c> is that code. A proxy's own answer has the status only.</summary>
    internal static async Task<bool> HasAsync(HttpResponseMessage response, HttpStatusCode status, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.StatusCode != status)
        {
            return false;
        }

        try
        {
            // The buffered bytes, so a caller can still read the content afterwards.
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            return body.RootElement.ValueKind == JsonValueKind.Object
                && body.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                && error.GetString() == code;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
