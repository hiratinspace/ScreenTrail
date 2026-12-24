using System.Net;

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
    public static Task<bool> IsAsync(HttpResponseMessage response, CancellationToken ct = default) =>
        RefusalCodes.HasAsync(response, HttpStatusCode.UpgradeRequired, Code, ct);
}
