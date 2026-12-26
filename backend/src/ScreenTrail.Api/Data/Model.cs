using System.ComponentModel.DataAnnotations;

namespace ScreenTrail.Api.Data;

/// <summary>
/// An MSP. Everything else in the model hangs off one, and every query is filtered by one: a bug that
/// returned another tenant's data would be the worst failure this service could have.
/// </summary>
public sealed class Tenant
{
    public Guid Id { get; set; }

    [MaxLength(200)]
    public required string Name { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Seats bought. Activation refuses a device past this (ST-010).</summary>
    public int Seats { get; set; }

    /// <summary>Soft-deleted rather than removed, so an offboarded tenant's audit trail survives.</summary>
    public DateTimeOffset? DisabledAt { get; set; }

    public ICollection<User> Users { get; } = [];

    public ICollection<Policy> Policies { get; } = [];
}

/// <summary>
/// The person who runs a tenant from the web admin (ST-099, ADR-0009). Signs in with Google, never with a
/// device: an owner has no device row and no device token, and a technician has no owner row.
///
/// Matched by Google's subject, which is stable for the account, rather than by the address, which the
/// account holder can change. One owner per tenant for now, and one tenant per Google account: both are
/// unique indexes, so a second signup with the same account is refused by the database as well as by
/// the endpoint.
/// </summary>
public sealed class Owner
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Tenant? Tenant { get; set; }

    /// <summary>Google's <c>sub</c> claim: an opaque account id, not a name.</summary>
    [MaxLength(255)]
    public required string GoogleSubject { get; set; }

    /// <summary>The verified address Google gave at signup, lower-cased. Shown in the admin's header.</summary>
    [MaxLength(320)]
    public required string Email { get; set; }

    [MaxLength(200)]
    public required string DisplayName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }

    /// <summary>
    /// Every admin session carries the number this held when it was issued, and one that no longer
    /// matches is refused. Signing out moves it on, so a session copied before then stops working at
    /// once rather than at its expiry, in every browser the owner had signed in on.
    /// </summary>
    public int SessionVersion { get; set; }

    /// <summary>Set to stop this person signing in. Checked on every admin request.</summary>
    public DateTimeOffset? DisabledAt { get; set; }
}

/// <summary>
/// A sign-in nonce that has been used (ST-099 hardening, ADR-0009). Nonces are signed, not stored, when
/// they are handed out; one is written here only when a session starts or a tenant is made with it, and
/// its key is what makes a second use fail. Held as a hash and belonging to no tenant. A row is useless
/// once its nonce has expired, and each new use deletes those.
/// </summary>
public sealed class AdminSignInNonce
{
    /// <summary>SHA-256 of the nonce, hex.</summary>
    [MaxLength(64)]
    public required string Id { get; set; }

    /// <summary>When the nonce itself stops being accepted; after that the row can go.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset UsedAt { get; set; }
}

/// <summary>A technician.</summary>
public sealed class User
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Tenant? Tenant { get; set; }

    /// <summary>
    /// Their work address, and the only personal data this service holds. Lower-cased on write so the
    /// unique index means what it looks like it means.
    /// </summary>
    [MaxLength(320)]
    public required string Email { get; set; }

    [MaxLength(200)]
    public required string DisplayName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DisabledAt { get; set; }

    public ICollection<Device> Devices { get; } = [];
}

/// <summary>
/// One installation of the client on one machine.
///
/// Tokens are held as a hash, never as the token: this table is what an attacker with read access to the
/// database would go for, and a stolen device token drives capture on a technician's machine.
/// </summary>
public sealed class Device
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    /// <summary>What the technician sees in the seat list. A machine name, never anything captured.</summary>
    [MaxLength(200)]
    public required string Name { get; set; }

    /// <summary>
    /// SHA-256 of a refresh token, hex. Comparing hashes means a database leak is not a key ring. Since
    /// ST-181 the device's tokens are rows of <see cref="DeviceToken"/> and this holds the hash of the
    /// newest one issued, for a build from before that table.
    /// </summary>
    [MaxLength(64)]
    public required string TokenHash { get; set; }

    public DateTimeOffset ActivatedAt { get; set; }

    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Set when a technician leaves or a machine is lost. Checked on every request.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Why the device was revoked, as a short code (<c>DeviceRevocation</c>). Null for one revoked before ST-181.</summary>
    [MaxLength(32)]
    public string? RevokedReason { get; set; }

    /// <summary>When a token this device had already replaced was last presented (<see cref="DeviceToken.RetiredAt"/>).</summary>
    public DateTimeOffset? TokenReuseSeenAt { get; set; }

    /// <summary>The ScreenTrail version the device last signed in with: three numbers, nothing else.</summary>
    [MaxLength(32)]
    public string? ClientVersion { get; set; }
}

/// <summary>
/// One refresh token issued to a device (ST-180). A device has one current token (<see cref="FirstUsedAt"/>
/// set, <see cref="RetiredAt"/> null; a unique index allows no second), may have tokens issued and not yet
/// presented, and keeps the ones it has replaced for a while. The token itself is never here, only its hash.
///
/// The exchange reads and writes these rows (ST-181, <c>DeviceTokenExchange</c>). A device with no row here
/// was activated by a build that wrote only <see cref="Device.TokenHash"/>, which is then its one token;
/// its first exchange gives it a row.
/// </summary>
public sealed class DeviceToken
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid DeviceId { get; set; }

    /// <summary>SHA-256 of the refresh token, hex, as <see cref="Device.TokenHash"/> holds it.</summary>
    [MaxLength(64)]
    public required string TokenHash { get; set; }

    public DateTimeOffset IssuedAt { get; set; }

    /// <summary>When the device first presented it. Null until then.</summary>
    public DateTimeOffset? FirstUsedAt { get; set; }

    /// <summary>When a newer token took its place. Null while it is live.</summary>
    public DateTimeOffset? RetiredAt { get; set; }
}

/// <summary>
/// Credentials for a PSA or documentation platform.
///
/// The secret itself is not here. ST-009 builds the encrypted vault; this row holds only which provider
/// a tenant has connected and whether it is working, so that a database dump is not a set of keys to a
/// customer's ConnectWise.
/// </summary>
/// <summary>
/// A PSA company mapped to a documentation-platform company (ST-097). One row per tenant per PSA name;
/// written by an exact match at publish or by a person, and read before every knowledge-base article.
/// A name, an id and a word about how it was decided; nothing from any session.
/// </summary>
/// <summary>
/// An invite (ST-010): a code an admin hands a technician, good for 72 hours and one device. The code is
/// kept as a hash, like a device token; the row remembers who it was for and which device took it.
/// </summary>
public sealed class Invite
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    [MaxLength(320)]
    public required string Email { get; set; }

    [MaxLength(200)]
    public required string DisplayName { get; set; }

    [MaxLength(64)]
    public required string CodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? AcceptedAt { get; set; }

    public Guid? DeviceId { get; set; }
}

public sealed class CompanyMapping
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    [MaxLength(200)]
    public required string PsaCompany { get; set; }

    [MaxLength(64)]
    public required string DocCompanyId { get; set; }

    [MaxLength(200)]
    public required string DocCompanyName { get; set; }

    /// <summary><c>exact</c> or <c>manual</c>. A likely match is never written without a person.</summary>
    [MaxLength(16)]
    public required string Confidence { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// One change to a tenant's integrations or company mappings, for the owner's Integrations page
/// (2026-11-15 review): when, which provider, what happened and who did it. Never a credential, not even
/// its last four. The company names are the tenant's own, shown to its owner; they are never logged.
/// </summary>
public sealed class IntegrationChange
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public DateTimeOffset At { get; set; }

    [MaxLength(50)]
    public required string Provider { get; set; }

    /// <summary><c>connected</c>, <c>replaced</c>, <c>disconnected</c>, <c>mapped</c>, <c>unmapped</c> or <c>mappings_cleared</c>.</summary>
    [MaxLength(32)]
    public required string Action { get; set; }

    /// <summary>Set when the owner made the change, from the web admin.</summary>
    public Guid? OwnerId { get; set; }

    /// <summary>Set with <see cref="DeviceId"/> when a technician made the change, from ScreenTrail on their PC.</summary>
    public Guid? UserId { get; set; }

    public Guid? DeviceId { get; set; }

    [MaxLength(200)]
    public string? PsaCompany { get; set; }

    [MaxLength(64)]
    public string? DocCompanyId { get; set; }

    [MaxLength(200)]
    public string? DocCompanyName { get; set; }

    /// <summary>For the one <c>mappings_pruned</c> row: how many older mapping changes have been removed in all.</summary>
    public int? Removed { get; set; }
}

/// <summary>
/// The vault's own state, one row (2026-11-15 review): when the startup sweep first found no legacy
/// integration row left. A legacy row seen after that was written after the change, not before it.
/// </summary>
public sealed class VaultState
{
    public const int Only = 1;

    public int Id { get; set; }

    public DateTimeOffset? LegacyRowsClearedAt { get; set; }
}

public sealed class Integration
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    [MaxLength(50)]
    public required string Provider { get; set; }

    /// <summary>Opaque reference into the vault (ST-009). Never the secret.</summary>
    /// <summary>Where the provider lives for this tenant. Not a secret.</summary>
    [MaxLength(500)]
    public string? SiteUrl { get; set; }

    /// <summary>
    /// Always null. Not written or read: a store or a replace empties it, no route returns it, and the
    /// ST-180 migration emptied every row. The column stays so that an earlier build still finds it.
    /// </summary>
    [MaxLength(4)]
    public string? SecretHint { get; set; }

    // The envelope (ST-009, Vault.Envelope): the secret under a per-row data key, the data key under
    // the master key named by KeyId. Every column is safe to read; none opens without the master key.
    public byte[]? SecretCiphertext { get; set; }

    public byte[]? SecretNonce { get; set; }

    public byte[]? DataKeyWrapped { get; set; }

    public byte[]? DataKeyNonce { get; set; }

    [MaxLength(16)]
    public string? KeyId { get; set; }

    /// <summary>
    /// How the secret is bound to this row (2026-11-15 review): 0 for a row sealed before the binding
    /// existed, <see cref="Vault.Envelope.BindingVersion"/> for one sealed with the tenant, provider and
    /// site host as associated data. A bound row is only ever opened bound. A legacy row is opened,
    /// and sealed again in the bound form, only while <c>Vault:AllowLegacyRows</c> is on.
    /// </summary>
    public int BindingVersion { get; set; }

    public DateTimeOffset? RotatedAt { get; set; }

    public DateTimeOffset? ConnectedAt { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    [MaxLength(500)]
    public string? LastError { get; set; }
}

/// <summary>
/// The tenant's settings, enforced on the client (INV-11).
///
/// Versioned rather than mutated so a session can say which policy was in force when it was captured,
/// and so a change is visible rather than silent.
/// </summary>
public sealed class Policy
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Tenant? Tenant { get; set; }

    [MaxLength(50)]
    public required string Version { get; set; }

    /// <summary>INV-12's window. Days, and the client purges to it.</summary>
    public int RetentionDays { get; set; } = 7;

    /// <summary>INV-8. When the admin sets it, the technician cannot turn it off.</summary>
    public bool LocalOnly { get; set; }

    public bool LocalOnlyLocked { get; set; }

    /// <summary>Capture scope default: remote-tool windows only unless the admin opens it (INV-5).</summary>
    public bool CaptureAllWindows { get; set; }

    /// <summary>ST-113: "stable" or "pilot". The admin's only when <see cref="UpdateChannelLocked"/>.</summary>
    [MaxLength(16)]
    public string UpdateChannel { get; set; } = "stable";

    public bool UpdateChannelLocked { get; set; }

    /// <summary>How often devices check for an update, in hours; 0 turns checks off.</summary>
    public int UpdateCheckHours { get; set; } = 24;

    /// <summary>Whether update checks may leave a device that is in local-only mode. Off unless the admin says so.</summary>
    public bool UpdateChecksUnderLocalOnly { get; set; }

    /// <summary>ST-187: time entries are rounded up to a whole number of these, in minutes.</summary>
    public int TimeIncrementMinutes { get; set; } = 15;

    /// <summary>The shortest time entry, in minutes: 0 for none, or a whole number of increments.</summary>
    public int TimeMinimumMinutes { get; set; } = 15;

    /// <summary>
    /// ST-190: the shortest wait, in seconds, before a finished session is sent for drafting. A technician
    /// may choose a longer one. 0 for none.
    /// </summary>
    public int SendHoldSeconds { get; set; } = 30;

    /// <summary>
    /// ST-192: the masking rules that are on for every technician, one for each switch the client has. False
    /// leaves a rule to the technician and to the installed client, which keeps the first four on by itself;
    /// it turns nothing off.
    /// </summary>
    public bool RedactSsnRequired { get; set; } = true;

    public bool RedactCardsRequired { get; set; } = true;

    public bool RedactApiKeysRequired { get; set; } = true;

    public bool RedactPasswordsRequired { get; set; } = true;

    public bool RedactEmailsRequired { get; set; }

    // ST-180. Stored, and not yet part of the policy: no answer carries it and nothing sets it; a new row
    // keeps what the latest one holds (Policies.SetAsync). It joins the policy with the client that enforces it (INV-11).

    /// <summary>Whether a technician looks through a session's screenshots before it is sent for drafting.</summary>
    public bool ReviewBeforeDrafting { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// One row per session, for the pilot's metrics (ST-098) and nothing else.
///
/// <b>Counts and durations only.</b> No note text, no OCR, no window titles, no frames. INV-7 says the
/// backend never persists a capture, and this is the table where that would quietly stop being true. The
/// columns are chosen so that there is nowhere to put such a thing even by accident.
/// </summary>
public sealed class SessionMetric
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid DeviceId { get; set; }

    /// <summary>The client's session id. An opaque identifier, not a name.</summary>
    [MaxLength(64)]
    public required string SessionId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public long DurationMs { get; set; }

    public int Frames { get; set; }

    public int TranscriptSegments { get; set; }

    public long FramesPurgedUnredacted { get; set; }

    /// <summary>Share of the draft the technician changed, for the < 25% goal. A ratio, never the text.</summary>
    public double? EditRatio { get; set; }

    public bool Published { get; set; }
}

/// <summary>
/// What one drafting call cost (ST-063).
///
/// A tenant, a device, a session id, a provider name and a number. No prompt, no draft, no frame: INV-7 holds
/// here as everywhere, and the daily cap is computed by summing this rather than by trusting a counter
/// that a restart would reset.
/// </summary>
public sealed class DraftCost
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    /// <summary>The client's session id. An opaque identifier, not a name.</summary>
    [MaxLength(64)]
    public required string SessionId { get; set; }

    /// <summary>Which model answered. A name, never a key.</summary>
    [MaxLength(50)]
    public required string Provider { get; set; }

    /// <summary>The device that asked for the draft (ST-180, ST-189). Null on a row that does not name one.</summary>
    public Guid? DeviceId { get; set; }

    /// <summary>US dollars. Stored exact rather than as a float, because it is money.</summary>
    public decimal CostUsd { get; set; }

    public DateTimeOffset At { get; set; }
}

/// <summary>
/// One publish (ST-180): who, when, to which ticket, and what became of it. Ids, times and counts only:
/// there is no column for a note, a ticket's summary or a company's name (INV-7, INV-10). Written as the
/// publish ends and kept 400 days (<see cref="Publish.PublishRecords"/>, ST-188).
/// </summary>
public sealed class PublishEvent
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid UserId { get; set; }

    public Guid DeviceId { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>The client's session id. An opaque identifier, not a name.</summary>
    [MaxLength(64)]
    public required string SessionId { get; set; }

    /// <summary>The PSA's id for the ticket, never its summary.</summary>
    [MaxLength(64)]
    public required string TicketId { get; set; }

    /// <summary><c>internal</c> or <c>discussion</c>.</summary>
    [MaxLength(16)]
    public required string NoteType { get; set; }

    /// <summary>What was asked for, comma separated: <c>ticket_note</c>, <c>time_entry</c>, <c>kb_article</c>.</summary>
    [MaxLength(64)]
    public required string Destinations { get; set; }

    /// <summary>The time entry's minutes, 0 when there was none.</summary>
    public int Minutes { get; set; }

    /// <summary>How many destinations took it.</summary>
    public int Landed { get; set; }

    /// <summary>How many did not. One that never answered is in neither count: it may be on the ticket.</summary>
    public int Failed { get; set; }
}
