using System.Globalization;
using ScreenTrail.Api.Endpoints;

namespace ScreenTrail.Api.Auth;

/// <summary>Which versions of the Windows client this deployment serves (ST-162).</summary>
public sealed class ClientOptions
{
    public const string Section = "Clients";

    /// <summary>The lowest version served, for example <c>0.1.1700</c>. Empty, the default, serves every version.</summary>
    public string MinimumVersion { get; set; } = string.Empty;

    /// <summary>The floor as numbers, or null when none is set.</summary>
    public Version? Floor => string.IsNullOrWhiteSpace(MinimumVersion) ? null : ClientVersionFloor.Read(MinimumVersion);

    /// <summary>Refuses, at startup, a floor that is not a version: read as "no floor" it would be a silent no.</summary>
    public void Validate()
    {
        if (!string.IsNullOrWhiteSpace(MinimumVersion) && Floor is null)
        {
            throw new InvalidOperationException("Clients:MinimumVersion must be three numbers, for example 0.1.1700, or left out.");
        }
    }
}

/// <summary>
/// Refuses a device call from a client older than <see cref="ClientOptions.MinimumVersion"/> with 426 and
/// the fixed code <c>client_too_old</c>. The client says its version in <see cref="Header"/>; a call that
/// says none, or something that is not a version, counts as older than any floor.
///
/// The version is the caller's own word. This retires old installations and is not an access check: the
/// caller is authorized first, exactly as without it, and a refused device keeps its enrolment.
/// </summary>
public static partial class ClientVersionFloor
{
    public const string Header = "X-ScreenTrail-Client-Version";

    public const string Code = "client_too_old";

    public const string Message = "This version of ScreenTrail is too old to connect. Ask your ScreenTrail admin to install the current version.";

    /// <summary>Endpoint metadata: this route is called by the Windows client, so the floor applies.</summary>
    public sealed class Applies;

    /// <summary>
    /// Endpoint metadata: this route applies the floor itself, because it has something to write first. The
    /// token exchange, which records that the device was seen.
    /// </summary>
    public sealed class AppliedByTheRoute;

    /// <summary>Three numbers and nothing else, compared as numbers; null for anything else.</summary>
    public static Version? Read(string? text)
    {
        var parts = (text ?? string.Empty).Split('.');
        var numbers = new int[3];
        if (parts.Length != numbers.Length)
        {
            return null;
        }

        for (var i = 0; i < numbers.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>
    /// After authorization, so a revoked device is told nothing new, and before the endpoint, so the body
    /// is not kept.
    /// </summary>
    public static IApplicationBuilder UseClientVersionFloor(this IApplicationBuilder app, ClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Floor is not { } floor)
        {
            return app;
        }

        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ClientVersionFloor).FullName!);
        return app.Use(async (context, next) =>
        {
            var sent = Read(context.Request.Headers[Header]);
            var route = context.GetEndpoint()?.Metadata;
            if (route?.GetMetadata<Applies>() is null || route.GetMetadata<AppliedByTheRoute>() is not null || (sent is not null && sent >= floor))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // The parsed version, never the header's own text, which is whatever the caller wrote.
            Refused(logger, CallerPolicy.Checked(context)?.DeviceId, sent);
            if (!await UnreadBody.DiscardAsync(context).ConfigureAwait(false))
            {
                return;
            }

            await Answer(floor).ExecuteAsync(context).ConfigureAwait(false);
        });
    }

    /// <summary>
    /// The 426. Both shapes the client reads: drafting's status and reason, and every other route's error
    /// and message, so an installation from before this check shows the sentence too.
    /// </summary>
    public static IResult Answer(Version floor)
    {
        ArgumentNullException.ThrowIfNull(floor);
        return Results.Json(
            new { error = Code, message = Message, minimum = floor.ToString(), status = Code, reason = Message },
            statusCode: StatusCodes.Status426UpgradeRequired);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused device {DeviceId}: client version {ClientVersion} is below the minimum.")]
    internal static partial void Refused(ILogger logger, Guid? deviceId, Version? clientVersion);
}
