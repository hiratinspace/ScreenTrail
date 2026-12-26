using System.Buffers.Text;
using System.Text.Json;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The company an access token names, by its id (ST-198). The activation's answer has the company's name
/// and the token has its id, which stays the same when the company is renamed and is never another's.
///
/// Read, not verified: the client has no key to check a token with, and needs none here. The token came
/// from the backend over TLS a moment ago, and the id is only compared with one that came the same way.
/// </summary>
public static class AccessTokenCompany
{
    /// <summary>The claim the backend writes the company's id under (its <c>ScreenTrailClaims.TenantId</c>).</summary>
    public const string Claim = "tid";

    /// <summary>The id, or null for a token that does not say, whatever its shape.</summary>
    public static Guid? Of(string? accessToken)
    {
        if (accessToken?.Split('.') is not [_, { Length: > 0 } claims, _])
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(claims));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(Claim, out var id)
                && id.ValueKind == JsonValueKind.String
                && id.TryGetGuid(out var company)
                && company != Guid.Empty
                ? company
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
