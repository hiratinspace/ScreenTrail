using ScreenTrail.Api.Endpoints;

namespace ScreenTrail.Api.Auth;

/// <summary>
/// What a device in good standing is told while its tenant is switched off with <c>--suspend-tenant</c>
/// (ST-171): 403 with a fixed code, so the PC keeps its enrolment, keeps its drafts waiting and says why.
/// </summary>
internal static class TenantPaused
{
    public const string Code = "tenant_suspended";

    public const string Message = "ScreenTrail is paused for your organization, so nothing is being sent. Ask your ScreenTrail admin about it.";

    /// <summary>Set on a request the policy refused for this reason and no other.</summary>
    internal static readonly object ItemKey = new();

    /// <summary>Both shapes the client reads: drafting's status and reason, and every other route's error and message.</summary>
    public static IResult Answer() => Results.Json(
        new { error = Code, message = Message, status = Code, reason = Message },
        statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Written in place of the endpoint, so the body is left unread first.</summary>
    public static async Task WriteAsync(HttpContext context)
    {
        if (await UnreadBody.DiscardAsync(context).ConfigureAwait(false))
        {
            await Answer().ExecuteAsync(context).ConfigureAwait(false);
        }
    }
}
