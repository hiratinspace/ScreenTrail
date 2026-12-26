namespace ScreenTrail.Api.Auth;

/// <summary>What the exchange does with a device's refresh tokens (ST-181).</summary>
public enum TokenRotation
{
    /// <summary>No new refresh token is issued. Any token the device was ever issued, and still on record, signs it in.</summary>
    Off,

    /// <summary>A new refresh token at each exchange. A replaced one still signs the device in, and the device's row says when it was presented.</summary>
    Report,

    /// <summary>A new refresh token at each exchange. A replaced one revokes the device.</summary>
    Revoke,
}

/// <summary>How devices sign in to this deployment (ST-181).</summary>
public sealed class DeviceOptions
{
    public const string Section = "Devices";

    public const int ShortestIdleSignOutDays = 7;

    public const int LongestIdleSignOutDays = 365;

    /// <summary><c>off</c>, <c>report</c> or <c>revoke</c>. Read when the service starts; changing it needs a restart and nothing else.</summary>
    public string TokenRotation { get; set; } = "report";

    /// <summary>
    /// A device that has not exchanged its token for this many days is signed out at its next exchange.
    /// 0 never signs a device out for that; otherwise <see cref="ShortestIdleSignOutDays"/> to
    /// <see cref="LongestIdleSignOutDays"/>.
    /// </summary>
    public int IdleSignOutDays { get; set; } = 60;

    /// <summary>The mode as a value. <see cref="Validate"/> has refused anything this cannot read.</summary>
    public TokenRotation Rotation => Read(TokenRotation)
        ?? throw new InvalidOperationException("Devices:TokenRotation must be off, report or revoke.");

    /// <summary>How long without an exchange signs a device out, or null when nothing does.</summary>
    public TimeSpan? IdleLimit => IdleSignOutDays == 0 ? null : TimeSpan.FromDays(IdleSignOutDays);

    /// <summary>
    /// Refuses, at startup, a mode that is not one of the three and a number of days outside the range: a
    /// mistyped mode read as another one would change who is signed out with nothing said.
    /// </summary>
    public void Validate()
    {
        _ = Rotation;
        if (IdleSignOutDays != 0 && IdleSignOutDays is < ShortestIdleSignOutDays or > LongestIdleSignOutDays)
        {
            throw new InvalidOperationException("Devices:IdleSignOutDays must be 0 (never) or between 7 and 365.");
        }
    }

    private static TokenRotation? Read(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "OFF" => Auth.TokenRotation.Off,
        "REPORT" => Auth.TokenRotation.Report,
        "REVOKE" => Auth.TokenRotation.Revoke,
        _ => null,
    };
}
