using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Publish;

namespace ScreenTrail.Api.Endpoints;

/// <summary>
/// The owner's list of what was published (ST-188), on the /v1/admin group behind <see cref="OwnerPolicy"/>.
/// The tenant is the session's, and nothing in the request can name another. No device route reads it.
/// </summary>
public static class AdminPublishesEndpoint
{
    public static RouteGroupBuilder MapAdminPublishes(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/publishes", async (string? before, AdminCaller owner, ScreenTrailContext db, TimeProvider time, CancellationToken ct) =>
            await PublishRecords.PageAsync(db, owner.TenantId, before, time.GetUtcNow(), ct).ConfigureAwait(false) is { } page
                ? Results.Ok(page)
                : Results.BadRequest(new { error = "bad_page", message = "That page of the list does not exist. Reload the page." }))
        .WithName("AdminPublishes")
        .WithSummary("The tenant's publishes, newest first, a page at a time: who, when, which ticket and what became of it. No text from a note.");

        return group;
    }
}
