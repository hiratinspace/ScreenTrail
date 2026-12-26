using System.Net;

namespace ScreenTrail.Core.Net;

/// <summary>
/// The backend's answer to a PC whose organization is paused (ST-171): 403 with the code
/// <c>tenant_suspended</c>. Not a revocation: the enrolment stays, drafts wait, and once the organization
/// is back on the PC carries on with no new invite.
/// </summary>
public static class TenantPaused
{
    public const string Code = "tenant_suspended";

    /// <summary>What the technician reads. Fixed here, never the backend's own text.</summary>
    public const string Sentence = "ScreenTrail is paused for your organization, so nothing is being sent. Ask your ScreenTrail admin about it.";

    public static Task<bool> IsAsync(HttpResponseMessage response, CancellationToken ct = default) =>
        RefusalCodes.HasAsync(response, HttpStatusCode.Forbidden, Code, ct);
}
