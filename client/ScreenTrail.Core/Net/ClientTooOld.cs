using System.Net;
using System.Text.Json;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The backend's answer to a version it no longer serves (ST-162): 426 with the code
/// <c>client_too_old</c>. Not a revocation: the enrolment stays, drafts wait, and an updated PC carries on
/// with no new invite.
/// </summary>
public static class ClientTooOld
{
    public const string Code = "client_too_old";

    /// <summary>What the technician reads. Fixed here, never the backend's own text.</summary>
    public const string Sentence = "This version of ScreenTrail is too old to connect. Ask your ScreenTrail admin to install the current version.";

    /// <summary>
    /// True for that answer only. A 426 without the code is a proxy asking for another protocol, and
    /// telling the technician to update would send them after the wrong thing.
    /// </summary>
    public static async Task<bool> IsAsync(HttpResponseMessage response, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.StatusCode != HttpStatusCode.UpgradeRequired)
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
                && error.GetString() == Code;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
