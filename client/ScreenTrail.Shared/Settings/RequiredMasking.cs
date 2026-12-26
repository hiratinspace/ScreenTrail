using System.Text.Json.Serialization;

namespace ScreenTrail.Shared.Settings;

/// <summary>
/// The masking rules the company requires (ST-192), one for each switch in Settings → Privacy. True means the
/// rule is on whatever the technician chose. False means the company asks for nothing: it never turns a rule off.
/// </summary>
public sealed record RequiredMasking
{
    public static RequiredMasking None { get; } = new();

    public static RequiredMasking All { get; } = new() { Ssn = true, Cards = true, ApiKeys = true, Passwords = true, Emails = true };

    [JsonPropertyName("ssn")]
    public bool Ssn { get; init; }

    [JsonPropertyName("cards")]
    public bool Cards { get; init; }

    [JsonPropertyName("api_keys")]
    public bool ApiKeys { get; init; }

    [JsonPropertyName("passwords")]
    public bool Passwords { get; init; }

    [JsonPropertyName("emails")]
    public bool Emails { get; init; }

    /// <summary>Every rule that either of the two requires.</summary>
    public RequiredMasking Union(RequiredMasking other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new()
        {
            Ssn = Ssn || other.Ssn,
            Cards = Cards || other.Cards,
            ApiKeys = ApiKeys || other.ApiKeys,
            Passwords = Passwords || other.Passwords,
            Emails = Emails || other.Emails,
        };
    }
}
