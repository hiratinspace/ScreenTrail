using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenTrail.Core.Net;

/// <param name="RefreshToken">Long-lived, shown once by the backend, kept here under DPAPI and never logged.</param>
/// <param name="LastContactAt">The last time the backend answered this device, for the grace count.</param>
/// <param name="TenantId">
/// The company's id (<see cref="AccessTokenCompany"/>), or null in a file from before it was kept (ST-198),
/// until the next sign-in. The only thing that says whether two activations are the same company's: the
/// name is for the screen.
/// </param>
public sealed record DeviceCredential(string RefreshToken, string TenantName, Guid DeviceId, DateTimeOffset LastContactAt, Guid? TenantId = null)
{
    /// <summary>
    /// The PC has a company and no sign-in that can be read (ST-198). Only the company is known, and not
    /// even that when <see cref="TenantId"/> is null.
    /// </summary>
    [JsonIgnore]
    public bool SignInLost => RefreshToken.Length == 0;
}

/// <summary>Where the refresh token lives between runs. DPAPI on Windows; memory in tests.</summary>
public interface IDeviceCredentials
{
    /// <summary>The sign-in, or what is known of a PC that lost it (<see cref="DeviceCredential.SignInLost"/>), or null for a PC with no company.</summary>
    DeviceCredential? Load();

    void Save(DeviceCredential credential);

    void Clear();
}

public sealed record ActivatedDeviceRow(string TenantName, Guid DeviceId);

/// <param name="Token">The bearer token to send, or null when there is none.</param>
/// <param name="Refusal">Why there is none, in words a technician can read. Null when there is a token.</param>
public sealed record DeviceSignIn(string? Token, string? Refusal);

/// <summary>ST-010 AC3: seven days from the last answer. A number the diagnostics show, not a switch capture trips on.</summary>
public static class OfflineGrace
{
    public static readonly TimeSpan Length = TimeSpan.FromDays(7);

    public static bool Beyond(DateTimeOffset lastContact, DateTimeOffset now) => now - lastContact > Length;
}

/// <summary>
/// The device's standing with the backend (ST-010): activated once with an invite's code, then an
/// access token an hour at a time from the refresh token. <see cref="CurrentToken"/> is what every
/// backend call sends; it is null five minutes before the access token runs out, so a request at the
/// boundary is not sent with a token about to be refused, and <see cref="RunAsync"/> renews it before
/// then. Without a stored credential the environment's token is used, which is how the M1 runbook
/// enrols until the client's onboarding exists (ST-083).
///
/// A refusal on refresh means the device was revoked or the tenant switched off; the token goes and
/// <see cref="Standing"/> says so. A backend that does not answer changes nothing except the count of
/// days since it last did.
/// </summary>
public sealed class DeviceSession(HttpClient http, IDeviceCredentials credentials, Func<string?>? fallbackToken = null, TimeProvider? time = null)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(50);

    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ErasedRefusal = "Everything on this PC is being deleted, so it was not activated.";
    private const string ErasedSignIn = "Everything on this PC is being deleted, so it did not sign in.";
    private const string StoppingSignIn = "ScreenTrail is stopping, so this PC did not sign in.";

    /// <summary>How long a sign-in waits for the backend before saying it did not answer.</summary>
    public static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(20);

    /// <summary>What a sign-in the backend did not answer says, in place of "not enrolled".</summary>
    public const string NotAnswered = "The backend did not answer, so this PC could not sign in. Try again in a moment.";

    /// <summary>What the device card says, and a sign-in the backend refused, once access was revoked.</summary>
    public const string RevokedStanding = "This PC's access was revoked. Ask your ScreenTrail admin for a new invite.";

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly IDeviceCredentials _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private string? _access;
    private DateTimeOffset _accessExpires;
    private volatile bool _erased;
    private Task<string?>? _signingIn;
    private EgressPurpose? _signingInFor;

    // What the backend refused, so the PC's company is known although its file cannot be read just now.
    private DeviceCredential? _refused;

    /// <summary>
    /// What the device card says, and an activation is refused with, when no backend address is configured
    /// for a reason the technician cannot fix: an installed build whose administrator has not set the
    /// address (<see cref="DeploymentAddresses"/>). Null keeps the plain wording.
    /// </summary>
    public string? NoBackendNote { get; init; }

    /// <summary>
    /// Cancelled when the service stops (the host passes its stopping token). A sign-in in flight then
    /// ends at once, answered as not signed in, rather than holding the stop for up to
    /// <see cref="SignInTimeout"/>; nothing is thrown, so a stop is not logged as a failed renewal.
    /// </summary>
    public CancellationToken Stopping { get; init; }

    /// <summary>This PC belongs to a company, whether or not its sign-in can be read (<see cref="SignInLost"/>).</summary>
    public bool Activated => _credentials.Load() is not null;

    /// <summary>It belongs to one and has no sign-in to use, so it needs a code (ST-198).</summary>
    public bool SignInLost => _credentials.Load() is { SignInLost: true };

    /// <summary>The stored sign-in, when there is one to use.</summary>
    private DeviceCredential? SignInHeld => _credentials.Load() is { SignInLost: false } held ? held : null;

    /// <summary>The host name of the backend in force, or null when none is configured.</summary>
    public string? BackendHost => _http.BaseAddress?.Host;

    public string? TenantName => _credentials.Load() is { } held && !(held.SignInLost && held.TenantName.Length == 0) ? held.TenantName : null;

    public Guid? DeviceId => SignInHeld?.DeviceId;

    public bool Revoked { get; private set; }

    /// <summary>The backend no longer serves this version (<see cref="ClientTooOld"/>). Cleared by the next sign-in it accepts.</summary>
    public bool TooOld { get; private set; }

    /// <summary>The organization is paused (<see cref="TenantPaused"/>). The enrolment is kept; cleared by the next sign-in the backend accepts.</summary>
    public bool Paused { get; private set; }

    /// <summary>Where an activation is recorded (<c>device_activated</c>, security review B-05); null records nothing.</summary>
    public Audit.IAuditLog? Audit { get; init; }

    /// <summary>The bearer token for the next backend call, or null when there is none to send.</summary>
    public string? CurrentToken
    {
        get
        {
            lock (_gate)
            {
                if (_erased)
                {
                    return null;
                }

                if (_access is not null && _time.GetUtcNow() < _accessExpires - Margin)
                {
                    return _access;
                }
            }

            return SignInHeld is null ? fallbackToken?.Invoke() : null;
        }
    }

    public int DaysOffline => SignInHeld is { } credential
        ? Math.Max(0, (int)(_time.GetUtcNow() - credential.LastContactAt).TotalDays)
        : 0;

    public bool BeyondGrace => SignInHeld is { } credential && OfflineGrace.Beyond(credential.LastContactAt, _time.GetUtcNow());

    /// <summary>
    /// Why nothing can be drafted until somebody acts, for the state the UI shows (ST-175), or null. A
    /// backend that does not answer is not this: that mends itself.
    /// </summary>
    public string? DraftsWait =>
        Revoked ? Shared.Ipc.DraftsWaitReasons.Revoked
        : SignInHeld is null && fallbackToken?.Invoke() is not { Length: > 0 } ? Shared.Ipc.DraftsWaitReasons.NotActivated
        : TooOld ? Shared.Ipc.DraftsWaitReasons.TooOld
        : Paused ? Shared.Ipc.DraftsWaitReasons.Paused
        : null;

    /// <summary>One sentence for the diagnostics panel and Settings.</summary>
    public string Standing
    {
        get
        {
            if (Revoked)
            {
                return RevokedStanding;
            }

            if (_http.BaseAddress is null && NoBackendNote is { } note)
            {
                return note;
            }

            var stored = _credentials.Load();
            if (stored is not { SignInLost: false } credential)
            {
                return fallbackToken?.Invoke() is { Length: > 0 } ? "Enrolled from the environment (development)."
                    : LostStanding(stored) ?? "Not activated. Enter the code from your invite.";
            }

            // Before the count of days: the backend did answer, and this is what it said.
            if (TooOld)
            {
                return ClientTooOld.Sentence;
            }

            if (Paused)
            {
                return TenantPaused.Sentence;
            }

            if (BeyondGrace)
            {
                return $"The backend has not answered for {DaysOffline} days, past the 7 days of grace. Capture continues; drafts wait.";
            }

            return DaysOffline > 0
                ? $"Activated with {credential.TenantName}. The backend last answered {DaysOffline} day(s) ago."
                : $"Activated with {credential.TenantName}.";
        }
    }

    public async Task<GatewayAnswer<ActivatedDeviceRow>> ActivateAsync(string code, string deviceName, CancellationToken ct = default)
    {
        if (_http.BaseAddress is null)
        {
            return GatewayAnswer.Refused<ActivatedDeviceRow>(NoBackendNote ?? "No backend is configured, so this PC cannot be activated.");
        }

        if (_erased)
        {
            return GatewayAnswer.Refused<ActivatedDeviceRow>(ErasedRefusal);
        }

        // An activated PC is not moved to another tenant by a code (security review B-05): that would put
        // the next sessions, drafts and publishes in the new tenant with nothing said. Moving goes through
        // Delete everything, which takes the old tenant's sessions with it. A revoked one may be activated
        // again, for the same company (KeepActivation): the backend has already said its token is no good.
        if (!Revoked && SignInHeld is { } held)
        {
            return GatewayAnswer.Refused<ActivatedDeviceRow>($"This PC is already activated with {held.TenantName}. Delete everything in Settings, Privacy to move it.");
        }

        // No code can be told to be this PC's company's, so none is spent finding out.
        if (CompanyHeld is { TenantId: null })
        {
            return GatewayAnswer.Refused<ActivatedDeviceRow>(CannotTell("The code was not used, so enter it again afterwards."));
        }

        // The technician typed the code and pressed Activate: a sign-in they asked for, which local-only
        // lets out the way it lets out the publish it is for (INV-8).
        using var request = EgressRequest.For(HttpMethod.Post, new Uri("v1/devices/activate", UriKind.Relative), EgressPurpose.DeviceAuth)
            .OnBehalfOf(EgressPurpose.Publish);
        request.Content = JsonContent.Create(new ActivateBody(code ?? string.Empty, deviceName ?? string.Empty), options: Json);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return GatewayAnswer.Refused<ActivatedDeviceRow>("The backend did not answer.");
        }
        catch (EgressBlockedException blocked)
        {
            return GatewayAnswer.Refused<ActivatedDeviceRow>(blocked.Message);
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return GatewayAnswer.Refused<ActivatedDeviceRow>(await RefusalAsync(response, ct).ConfigureAwait(false));
            }

            ActivatedAnswer? answer;
            try
            {
                answer = await response.Content.ReadFromJsonAsync<ActivatedAnswer>(Json, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                answer = null;
            }

            if (answer is null || string.IsNullOrEmpty(answer.RefreshToken) || string.IsNullOrEmpty(answer.AccessToken))
            {
                return GatewayAnswer.Refused<ActivatedDeviceRow>("The backend answered something this version does not understand.");
            }

            var activated = new DeviceCredential(answer.RefreshToken, answer.TenantName ?? string.Empty, answer.DeviceId, _time.GetUtcNow(), AccessTokenCompany.Of(answer.AccessToken));
            if (KeepActivation(activated, answer.AccessToken, answer.ExpiresAt) is { } notKept)
            {
                return GatewayAnswer.Refused<ActivatedDeviceRow>(notKept);
            }

            Revoked = false;
            TooOld = false;
            Paused = false;
            if (Audit is not null)
            {
                await Audit.RecordAsync(Store.AuditTypes.DeviceActivated, ct: ct).ConfigureAwait(false);
            }

            return GatewayAnswer.Of(new ActivatedDeviceRow(answer.TenantName ?? string.Empty, answer.DeviceId));
        }
    }

    /// <summary>
    /// Buys a new access token on the background schedule. False when there was nothing to buy it with, or
    /// the backend said no or nothing, or local-only mode refused a renewal nobody asked for (INV-8).
    /// </summary>
    public async Task<bool> RefreshAsync(CancellationToken ct = default) =>
        await SharedSignInAsync(onBehalfOf: null, ct).ConfigureAwait(false) is null;

    /// <summary>
    /// Buys a new access token for <paramref name="onBehalfOf"/>: <see cref="EgressPurpose.Publish"/> when the
    /// technician pressed something, <see cref="EgressPurpose.Policy"/> before a policy fetch. Under local-only
    /// those are the only renewals that go (2026-11-15 review).
    /// </summary>
    public async Task<bool> RefreshAsync(EgressPurpose onBehalfOf, CancellationToken ct = default) =>
        await SharedSignInAsync(onBehalfOf, ct).ConfigureAwait(false) is null;

    /// <summary>
    /// The token to send for <paramref name="onBehalfOf"/>, renewed first when the one in hand has run out
    /// or is about to. This is what lets a publish after a long idle under local-only work: the background
    /// renewal does not run there, so the token the publish needs is bought when the publish asks for it.
    /// Null when there is none to send (not activated, revoked, or the backend did not answer).
    /// </summary>
    public async Task<string?> EnsureTokenAsync(EgressPurpose onBehalfOf, CancellationToken ct = default) =>
        (await SignInAsync(onBehalfOf, ct).ConfigureAwait(false)).Token;

    /// <summary>
    /// <see cref="EnsureTokenAsync"/>, with the reason when there is no token: the backend did not answer,
    /// the device was revoked, local-only refused it. A caller that would otherwise say "not enrolled" says
    /// this instead (2026-11-15 review).
    /// </summary>
    public async Task<DeviceSignIn> SignInAsync(EgressPurpose onBehalfOf, CancellationToken ct = default)
    {
        if (CurrentToken is { } current)
        {
            return new DeviceSignIn(current, null);
        }

        string? refusal;
        try
        {
            refusal = await SharedSignInAsync(onBehalfOf, ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A credential save that throws comes after the new token is held; the caller still gets it.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            refusal = null;
        }

        return CurrentToken is { } token
            ? new DeviceSignIn(token, null)
            : new DeviceSignIn(null, refusal ?? NotAnswered);
    }

    /// <summary>
    /// One sign-in at a time, which a caller arriving meanwhile waits for rather than sending its own: a
    /// publish, the policy fetch and the timer in the same second buy one token, not three. A sign-in on
    /// behalf of something does not wait on a background renewal, which local-only may refuse where it
    /// would not refuse that one.
    ///
    /// The request runs detached from every caller, the one that started it included: each only waits on
    /// it with its own token, so a publish the technician cancels, or the service stopping, stops waiting
    /// at once while the sign-in goes on for whoever else joined it. The request itself is bounded by
    /// <see cref="SignInTimeout"/> and by <see cref="Stopping"/>. One that faulted is finished, so the next
    /// sign-in sends a fresh request rather than sharing the fault.
    /// </summary>
    /// <returns>Null when a new token was bought; otherwise why not, in words a technician can read.</returns>
    private Task<string?> SharedSignInAsync(EgressPurpose? onBehalfOf, CancellationToken ct)
    {
        Task<string?> running;
        lock (_gate)
        {
            if (_signingIn is { IsCompleted: false } inFlight && (onBehalfOf is null || _signingInFor is not null))
            {
                running = inFlight;
            }
            else
            {
                running = Task.Run(() => RefreshCoreAsync(onBehalfOf), CancellationToken.None);

                // Observed here, so a fault nobody is left waiting for (every caller gave up) is not an
                // unobserved task exception. Each caller still waiting gets it from WaitAsync.
                _ = running.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                _signingIn = running;
                _signingInFor = onBehalfOf;
            }
        }

        return running.WaitAsync(ct);
    }

    private async Task<string?> RefreshCoreAsync(EgressPurpose? onBehalfOf)
    {
        if (_erased)
        {
            return ErasedSignIn;
        }

        var stored = _credentials.Load();
        if (stored is not { SignInLost: false } credential)
        {
            return LostStanding(stored) ?? "This PC is not activated yet. Enter the code from your invite.";
        }

        if (_http.BaseAddress is null)
        {
            return NoBackendNote ?? "No backend is configured, so this PC cannot sign in.";
        }

        // Its own purpose, never Publish: the background renewal used to go out under Publish, so local-only
        // did not stop it (2026-11-15 review). What it is for travels with it, and the guard decides on that.
        using var request = EgressRequest.For(HttpMethod.Post, new Uri("v1/devices/token", UriKind.Relative), EgressPurpose.DeviceAuth);
        if (onBehalfOf is { } behalf)
        {
            _ = request.OnBehalfOf(behalf);
        }

        request.Content = JsonContent.Create(new RefreshBody(credential.RefreshToken), options: Json);

        // A sign-in in front of a publish is waited on by the technician: twenty seconds, not the client's
        // hundred, before saying the backend did not answer.
        // Stopping ends it too, answered rather than thrown: a stop is not a failed renewal.
        using var deadline = new CancellationTokenSource(SignInTimeout, _time);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, Stopping);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (EgressBlockedException blocked)
        {
            return blocked.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return Stopping.IsCancellationRequested ? StoppingSignIn : NotAnswered;
        }

        using (response)
        {
            // Whatever it says, it is about a credential this PC no longer uses.
            if (Replaced(credential))
            {
                return null;
            }

            // Before the revocation below: a pause is lifted, and a revocation asks for a new invite.
            if (await TenantPaused.IsAsync(response, timeout.Token).ConfigureAwait(false))
            {
                Paused = true;
                Revoked = false;
                return TenantPaused.Sentence;
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Revoked = true;
                Forget(credential);
                return RevokedStanding;
            }

            if (await ClientTooOld.IsAsync(response, timeout.Token).ConfigureAwait(false))
            {
                TooOld = true;
                return ClientTooOld.Sentence;
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return $"The backend answered {(int)response.StatusCode} when this PC signed in.";
            }

            TokenAnswer? answer;
            try
            {
                answer = await response.Content.ReadFromJsonAsync<TokenAnswer>(Json, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                answer = null;
            }
            catch (OperationCanceledException)
            {
                return Stopping.IsCancellationRequested ? StoppingSignIn : NotAnswered;
            }

            if (answer is null || string.IsNullOrEmpty(answer.AccessToken))
            {
                return "The backend answered something this version does not understand.";
            }

            // A backend that replaces the refresh token at each exchange sends the new one here. It is
            // saved before the access token is used: one that cannot be written is not acted on, and the
            // device presents the token it still has next time (security review D-03).
            var renewed = string.IsNullOrEmpty(answer.RefreshToken) ? credential : credential with { RefreshToken = answer.RefreshToken };
            var kept = renewed with { LastContactAt = _time.GetUtcNow(), TenantId = credential.TenantId ?? AccessTokenCompany.Of(answer.AccessToken) };
            if (!Keep(kept, answer.AccessToken, answer.ExpiresAt, saveFirst: renewed != credential, presented: credential))
            {
                return ErasedSignIn;
            }

            Revoked = false;
            TooOld = false;
            Paused = false;
            return null;
        }
    }

    /// <summary>The renewal loop the host runs: every fifty minutes, sooner after a failure.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var renewed = await RefreshAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Delay(renewed ? RefreshEvery : RetryAfterFailure, _time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// "Delete everything" (INV-12): the refresh token goes from the store that keeps it, the access
    /// token from memory, and nothing this session does afterwards sends either or saves one back.
    ///
    /// The renewal loop and an activation run on their own. One that was waiting on the backend when
    /// the technician confirmed would otherwise write the refresh token again after it had been removed,
    /// and the device would start its next run still enrolled. The flag and the saves share the gate,
    /// so a save is either finished before this clears it or refused after.
    /// </summary>
    public void Erase()
    {
        lock (_gate)
        {
            _erased = true;
            _access = null;
            _accessExpires = default;
            try
            {
                _credentials.Clear();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held open. The file is in the data directory the eraser sweeps, and the erasure stays
                // owed on disk until it is gone; this session has already stopped using it.
            }
        }
    }

    /// <summary>
    /// Keeps an activation, or says why not and leaves the stored credential, the one beside it and the
    /// PC's standing as they were.
    ///
    /// A PC that has a company takes only that company's activation (ST-198), known by the id both must
    /// have, never by a name. What is on the PC does not say
    /// whose it is: the sessions waiting to be drafted, the notes not published yet, what drafting learned
    /// from edits and the kept policy would all become the next company's. So this holds with nothing
    /// waiting too, and Delete everything, which clears all of them, is the way to another company. Asked
    /// here, under the gate, because which company a code is for is known only from the answer, and what
    /// is stored may have changed while the answer was on its way.
    /// </summary>
    private string? KeepActivation(DeviceCredential activated, string access, DateTimeOffset expires)
    {
        lock (_gate)
        {
            if (_erased)
            {
                return ErasedRefusal;
            }

            if (CompanyHeld is { } held && (held.TenantId is null || held.TenantId != activated.TenantId))
            {
                return held.TenantId is null || activated.TenantId is null
                    ? CannotTell("The code you entered is now used, so ask for another.")
                    : AnotherCompany(held.TenantName, activated.TenantName);
            }

            _ = Keep(activated, access, expires);
            _refused = null;
            return null;
        }
    }

    /// <summary>
    /// The company this PC belongs to, or null. What is stored, and, while that does not say which company,
    /// the sign-in the backend refused earlier in this run.
    /// </summary>
    private DeviceCredential? CompanyHeld =>
        _credentials.Load() is { } stored && (stored.TenantId is not null || _refused?.TenantId is null) ? stored : _refused;

    /// <summary>What a PC that lost its sign-in says of itself, or null for one that has not.</summary>
    private static string? LostStanding(DeviceCredential? held) => held switch
    {
        { SignInLost: true, TenantId: null } => "This PC was activated before, but its sign-in cannot be read, nor which company it is with. To activate it again, first choose Delete everything in Settings, Privacy.",
        { SignInLost: true } => $"This PC was activated with {(held.TenantName.Length > 0 ? held.TenantName : "a company with no name")}, but its sign-in cannot be read. Ask your ScreenTrail admin for a new invite and enter its code.",
        _ => null,
    };

    private const string WhatDeleteEverythingDeletes =
        "it deletes every session, draft, screenshot and transcript on this PC for good, the sessions still waiting included, and your settings.";

    /// <param name="code">What became of the code.</param>
    private static string CannotTell(string code) =>
        "This PC cannot tell whether the code is from the company it was activated with, so nothing was changed. "
        + $"To activate this PC, first choose Delete everything in Settings, Privacy: {WhatDeleteEverythingDeletes} {code}";

    private static string AnotherCompany(string held, string activated)
    {
        var ours = held.Length > 0 ? held : "a company with no name";
        var theirs = activated.Length == 0 ? "another company"
            : string.Equals(held, activated, StringComparison.Ordinal) ? $"another company called {activated}"
            : activated;
        return $"This code is for {theirs}, but this PC was activated with {ours}, so nothing was changed. "
            + $"To keep the sessions on this PC, ask your ScreenTrail admin at {ours} for a new invite. "
            + $"To move this PC to {theirs}, first choose Delete everything in Settings, Privacy: {WhatDeleteEverythingDeletes} "
            + $"The code you entered is now used, so ask {theirs} for another.";
    }

    /// <summary>
    /// Holds the access token and saves the credential, unless everything was erased meanwhile. With
    /// <paramref name="saveFirst"/> (a new refresh token) the save comes first, and the access token is
    /// held only once the new refresh token is on disk. A renewal names the credential it
    /// <paramref name="presented"/>: when another sign-in or an activation has replaced that one meanwhile,
    /// the answer came too late and what is stored and held stays (ST-179).
    /// </summary>
    private bool Keep(DeviceCredential credential, string access, DateTimeOffset expires, bool saveFirst = false, DeviceCredential? presented = null)
    {
        lock (_gate)
        {
            if (_erased)
            {
                return false;
            }

            if (presented is not null && Replaced(presented))
            {
                return true;
            }

            if (saveFirst)
            {
                _credentials.Save(credential);
            }

            // Otherwise the token first, as a renewal always did: a save that throws (antivirus holding the
            // file) still fails the call, but does not cost the token the backend has just issued.
            _access = access;
            _accessExpires = expires;
            if (!saveFirst)
            {
                _credentials.Save(credential);
            }

            return true;
        }
    }

    /// <summary>Whether the PC has stored another refresh token since this credential was read.</summary>
    private bool Replaced(DeviceCredential presented) =>
        SignInHeld is { } stored && !string.Equals(stored.RefreshToken, presented.RefreshToken, StringComparison.Ordinal);

    private void Forget(DeviceCredential refused)
    {
        lock (_gate)
        {
            _refused = refused;
            _access = null;
            _accessExpires = default;
        }
    }

    /// <summary>What the Settings card says when the backend refused activation for too many tries from this network.</summary>
    public const string TooManyAttempts = "Too many activation attempts from this network. Wait a minute and try again.";

    private static async Task<string> RefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        // The backend's rate limit answers with no body (ADR-0009): a sentence a technician can act on,
        // rather than a status code.
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return TooManyAttempts;
        }

        if (await RefusalCodes.SentenceAsync(response, ct).ConfigureAwait(false) is { } sentence)
        {
            return sentence;
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync<Problem>(Json, ct).ConfigureAwait(false);
            if (problem?.Message is { Length: > 0 } message)
            {
                return message;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // A proxy's page, or a shape this version does not know.
        }

        return $"The backend answered {(int)response.StatusCode}.";
    }

    private sealed record ActivateBody(string Code, string DeviceName);

    private sealed record RefreshBody(string RefreshToken);

    private sealed record ActivatedAnswer(string? TenantName, Guid DeviceId, string? RefreshToken, string? AccessToken, DateTimeOffset ExpiresAt);

    /// <param name="RefreshToken">Present only when the backend replaced the refresh token at this exchange.</param>
    private sealed record TokenAnswer(string? AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken = null);

    private sealed record Problem(string? Error, string? Message);
}
