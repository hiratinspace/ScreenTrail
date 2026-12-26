using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScreenTrail.Core.Detection;
using ScreenTrail.Core.Detection.Registry;
using ScreenTrail.Core.Intel;
using ScreenTrail.Core.Net;
using ScreenTrail.Shared.Settings;

namespace ScreenTrail.Tests.Net;

/// <summary>
/// ST-047: the tenant's policy, fetched at start and hourly, and kept so the last synced policy stands
/// when the backend does not answer (AC2). An enforced field is the admin's decision, not the
/// technician's (INV-11); the client enforces it rather than only displaying it. Applying it to the
/// guard, the retention job and the scope is <see cref="ScreenTrail.Core.Settings.PolicyApplier"/>'s,
/// and PolicyApplierTests drives that from a fetch to a refused request.
/// </summary>
public sealed class PolicySyncTests : IDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task TheTenantsPolicyIsFetchedAppliedAndCached()
    {
        var backend = new OneReply(Json(new { version = "p20260925", retentionDays = 3, localOnly = true, localOnlyLocked = true, captureAllWindows = false }));
        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        var sync = new PolicySync(Client(backend), () => "token", cache);
        var changed = new List<TenantPolicy>();
        sync.Changed += changed.Add;

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal("p20260925", sync.Current.Version);
        Assert.Equal(3, sync.Current.RetentionDays);
        Assert.True(sync.Current.LocalOnlyLocked);
        Assert.Equal(sync.Current, cache.Load());
        Assert.Equal(sync.Current, Assert.Single(changed));
        Assert.EndsWith("/v1/policy", backend.Request!.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("token", backend.Request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task TheSharedPolicyContractDeserialises()
    {
        // shared/contracts/tenant-policy.v1.json is what the backend answers. Every value in it differs
        // from the defaults, so a field this side stopped reading shows up as a wrong value, and the shape
        // this side would write back has to be the same names and types.
        var body = Contract("response");
        var sync = new PolicySync(Client(new OneReply(Text(body))), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(
            new TenantPolicy("p20260925140200000", 3, LocalOnly: true, LocalOnlyLocked: true, CaptureAllWindows: true, UpdateChannel: "pilot", UpdateChannelLocked: true, UpdateCheckHours: 6, UpdateChecksUnderLocalOnly: true, TimeIncrementMinutes: 6, TimeMinimumMinutes: 12, SendHoldSeconds: 45, RedactSsnRequired: false, RedactCardsRequired: false, RedactApiKeysRequired: false, RedactPasswordsRequired: false, RedactEmailsRequired: true, ReviewBeforeDrafting: true),
            sync.Current);
        using var contract = JsonDocument.Parse(body);
        using var read = JsonDocument.Parse(JsonSerializer.Serialize(sync.Current, WebJson));
        Assert.Equal(Shape(contract.RootElement), Shape(read.RootElement));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("retentionDays")]
    [InlineData("localOnly")]
    [InlineData("localOnlyLocked")]
    [InlineData("captureAllWindows")]
    public async Task APolicyWithAFieldMissingIsRefusedAndTheLastSyncedOneStands(string missing)
    {
        // A field the backend renamed or dropped would otherwise read as false or zero, and a locked
        // local-only would arrive unlocked (INV-11). Refused instead, like a backend that did not answer.
        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        var synced = new TenantPolicy("p1", 3, LocalOnly: true, LocalOnlyLocked: true, CaptureAllWindows: false);
        cache.Save(synced);
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        Assert.True(body.Remove(missing));
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", cache);
        var changed = 0;
        sync.Changed += _ => changed++;

        Assert.False(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(synced, sync.Current);
        Assert.Equal(synced, cache.Load());
        Assert.Null(sync.LastSyncedAt);
        Assert.Equal(0, changed);
    }

    [Theory]
    [InlineData("retentionDays", "\"3\"")]
    [InlineData("retentionDays", "3.5")]
    [InlineData("retentionDays", "null")]
    [InlineData("localOnlyLocked", "\"true\"")]
    [InlineData("localOnlyLocked", "1")]
    [InlineData("localOnlyLocked", "null")]
    [InlineData("version", "20260925")]
    [InlineData("redactEmailsRequired", "\"false\"")]
    [InlineData("redactPasswordsRequired", "0")]
    public async Task APolicyWithAFieldOfTheWrongTypeIsRefusedAndTheLastSyncedOneStands(string field, string value)
    {
        // The contract states the types too. A value of another type is drift as much as a missing field
        // is, so it is refused the same way rather than read leniently.
        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        var synced = new TenantPolicy("p1", 3, LocalOnly: true, LocalOnlyLocked: true, CaptureAllWindows: false);
        cache.Save(synced);
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        body[field] = JsonNode.Parse(value);
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", cache);
        var changed = 0;
        sync.Changed += _ => changed++;

        Assert.False(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(synced, sync.Current);
        Assert.Equal(synced, cache.Load());
        Assert.Null(sync.LastSyncedAt);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task AFieldANewerBackendAddsIsIgnored()
    {
        // Adding to the contract stays compatible with a client that predates the field; only a field
        // missing is refused.
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        body["exclusions"] = new JsonArray("keepass.exe");
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.Current.LocalOnlyLocked);
    }

    [Fact]
    public async Task ABackendFromBeforeTheTimeFieldsStillSyncsAndRoundsToFifteen()
    {
        // ST-187.
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        Assert.True(body.Remove("timeIncrementMinutes"));
        Assert.True(body.Remove("timeMinimumMinutes"));
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(3, sync.Current.RetentionDays);
        Assert.Equal(new TimeEntryOptions(), PolicyApplication.TimeEntries(sync.Current));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(500)]
    public async Task ASendWaitThatIsMissingOrOutOfRangeIsThirtySecondsAndTheRestOfThePolicyApplies(int? seconds)
    {
        // ST-190. From a backend before the field, or one that sends nonsense: a lock never waits on it (INV-11).
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        Assert.True(body.Remove("sendHoldSeconds"));
        if (seconds is { } sent)
        {
            body["sendHoldSeconds"] = sent;
        }

        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", cache);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.Current.LocalOnlyLocked);
        Assert.Equal(30, PolicyApplication.SendHoldMinimumSeconds(sync.Current));

        // The same after a restart with no network, from the file.
        Assert.Equal(30, PolicyApplication.SendHoldMinimumSeconds(cache.Load()!));
    }

    [Fact]
    public async Task WithNoNetworkTheLastSyncedSendWaitApplies()
    {
        var path = Path.Combine(_dir, "policy.json");
        var online = new PolicySync(Client(new OneReply(Text(Contract("response")))), () => "token", new FilePolicyCache(path));
        Assert.True(await online.FetchAsync(TestContext.Current.CancellationToken));

        var offline = new PolicySync(Client(new OneReply(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))), () => "token", new FilePolicyCache(path));
        Assert.False(await offline.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(45, PolicyApplication.SendHoldMinimumSeconds(offline.Current));
    }

    private static readonly RequiredMasking BuiltIn = new() { Ssn = true, Cards = true, ApiKeys = true, Passwords = true };

    private static readonly string[] MaskingFields = ["redactSsnRequired", "redactCardsRequired", "redactApiKeysRequired", "redactPasswordsRequired", "redactEmailsRequired"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackendThatNeverSaidWhichRulesAreRequiredRequiresTheFourBuiltInOnes(bool asNull)
    {
        // ST-192. From a backend before the fields; and the same after a restart with no network.
        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        var sync = new PolicySync(Client(new OneReply(Text(Without(asNull)))), () => "token", cache);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.Current.LocalOnlyLocked);
        Assert.Equal(BuiltIn, PolicyApplication.RequiredMasking(sync.Current));
        Assert.Equal(BuiltIn, PolicyApplication.RequiredMasking(cache.Load()!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnswerThatLeavesTheRequiredRulesOutKeepsTheLastOnesAndSoDoesARestart(bool asNull)
    {
        // ST-192. A backend put back to an older version must not stop requiring what the company requires.
        var path = Path.Combine(_dir, "policy.json");
        new FilePolicyCache(path).Save(new TenantPolicy("p1", 7, false, false, false, RedactSsnRequired: false, RedactEmailsRequired: true));
        var sync = new PolicySync(Client(new OneReply(Text(Without(asNull)))), () => "token", new FilePolicyCache(path));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        var kept = new RequiredMasking { Cards = true, ApiKeys = true, Passwords = true, Emails = true };
        Assert.Equal("p20260925140200000", sync.Current.Version);
        Assert.Equal(kept, PolicyApplication.RequiredMasking(sync.Current));
        Assert.Equal(kept, PolicyApplication.RequiredMasking(new PolicySync(Client(new OneReply(new HttpResponseMessage(HttpStatusCode.NotFound))), () => null, new FilePolicyCache(path)).Current));
    }

    [Fact]
    public async Task WithNoNetworkTheLastRequiredRulesApply()
    {
        var path = Path.Combine(_dir, "policy.json");
        new FilePolicyCache(path).Save(new TenantPolicy("p1", 7, false, false, false, RedactEmailsRequired: true));

        var offline = new PolicySync(Client(new OneReply(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))), () => "token", new FilePolicyCache(path));
        Assert.False(await offline.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(RequiredMasking.All, PolicyApplication.RequiredMasking(offline.Current));
    }

    [Fact]
    public async Task RequiredRulesFromACompanyThatSavedNoPolicyCountToo()
    {
        // ST-192. Unlike the shortest wait: whatever the backend requires is on, so no version can lower it.
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        body["version"] = "default";
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(new RequiredMasking { Emails = true }, PolicyApplication.RequiredMasking(sync.Current));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"version\": \"p1\", \"retentionDays\": 7")]
    [InlineData("""{ "version": "p1", "retentionDays": 7, "localOnly": false, "localOnlyLocked": false, "captureAllWindows": false, "redactEmailsRequired": "yes" }""")]
    public async Task APolicyFileThatCannotBeReadRequiresEveryRuleUntilTheNextAnswer(string damaged)
    {
        // ST-192. What it required is not known, so everything is, and the backend's next answer says.
        var path = Path.Combine(_dir, "policy.json");
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(path, damaged, TestContext.Current.CancellationToken);
        var sync = new PolicySync(Client(new OneReply(Text(Contract("response")))), () => "token", new FilePolicyCache(path));

        Assert.Equal(RequiredMasking.All, PolicyApplication.RequiredMasking(sync.Current));
        Assert.Equal((7, false), (sync.Current.RetentionDays, sync.Current.LocalOnlyLocked));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new RequiredMasking { Emails = true }, PolicyApplication.RequiredMasking(sync.Current));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnActivatedPcWithNoPolicyFileRequiresEveryRuleAndOneNeverActivatedNone(bool activated)
    {
        // ST-192. An activated PC has had an answer, so a file that is gone was lost. One never activated has
        // no company to require anything, and masks as it always did.
        var sync = new PolicySync(Client(new OneReply(new HttpResponseMessage(HttpStatusCode.NotFound))), () => null, new FilePolicyCache(Path.Combine(_dir, "policy.json")), activated: () => activated);

        Assert.Equal(activated ? RequiredMasking.All : RequiredMasking.None, PolicyApplication.RequiredMasking(sync.Current));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ReviewBeforeDraftingIsWhatTheCompanySaysAndOffWhenItNeverSaid(bool? said, bool required)
    {
        // ST-193. Null is a backend from before the setting.
        var path = Path.Combine(_dir, "policy.json");
        var sync = new PolicySync(Client(new OneReply(Text(Review(said)))), () => "token", new FilePolicyCache(path), activated: () => true);
        Assert.True(sync.ReviewRequired);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(required, sync.ReviewRequired);
        Assert.Equal(required, new PolicySync(Client(new OneReply(new HttpResponseMessage(HttpStatusCode.NotFound))), () => null, new FilePolicyCache(path), activated: () => true).ReviewRequired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnswerThatLeavesReviewOutKeepsTheLastOne(bool asNull)
    {
        // ST-193. A backend put back to an older version must not let go what the company holds.
        var path = Path.Combine(_dir, "policy.json");
        new FilePolicyCache(path).Save(new TenantPolicy("p1", 7, false, false, false, ReviewBeforeDrafting: true));
        var sync = new PolicySync(Client(new OneReply(Text(Review(null, asNull)))), () => "token", new FilePolicyCache(path));

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.ReviewRequired);
        Assert.True(new FilePolicyCache(path).Load()!.ReviewBeforeDrafting);
    }

    [Fact]
    public async Task ReviewOfAnotherTypeRefusesTheAnswer()
    {
        var path = Path.Combine(_dir, "policy.json");
        new FilePolicyCache(path).Save(new TenantPolicy("p1", 7, false, false, false, ReviewBeforeDrafting: true));
        var sync = new PolicySync(Client(new OneReply(Text(Review(true).Replace("\"reviewBeforeDrafting\":true", "\"reviewBeforeDrafting\":\"no\"", StringComparison.Ordinal)))), () => "token", new FilePolicyCache(path));

        Assert.False(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.ReviewRequired);
    }

    [Fact]
    public async Task ALostPolicyHoldsEverySessionUntilTheNextAnswer()
    {
        // ST-193. Damaged, or gone from an activated PC: what the company asked for is not known.
        var path = Path.Combine(_dir, "policy.json");
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(path, "{ \"version\"", TestContext.Current.CancellationToken);
        var sync = new PolicySync(Client(new OneReply(Text(Review(false)))), () => "token", new FilePolicyCache(path));

        Assert.True(sync.ReviewRequired);
        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));
        Assert.False(sync.ReviewRequired);
    }

    [Fact]
    public async Task APcActivatedWhileTheServiceRunsHoldsSessionsUntilItsCompanyAnswers()
    {
        // ST-193. Before it there was no company, so nothing asked for a review.
        Guid? device = null;
        var sync = new PolicySync(Client(new OneReply(Text(Review(false)))), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")), activated: () => device is not null, device: () => device);
        Assert.False(sync.ReviewRequired);

        device = Guid.NewGuid();
        Assert.True(sync.ReviewRequired);
        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));
        Assert.False(sync.ReviewRequired);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APcActivatedAgainHoldsSessionsUntilTheNewCompanyAnswers(bool? second)
    {
        // ST-193. The first company's policy says nothing about the second's, and what the first asked for is not kept for it.
        var device = Guid.NewGuid();
        var body = Review(second is null);
        var sync = new PolicySync(Client(new Replies(() => body)), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")), activated: () => true, device: () => device);
        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));
        Assert.Equal(second is null, sync.ReviewRequired);

        device = Guid.NewGuid();
        Assert.True(sync.ReviewRequired);

        body = Review(second);
        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));
        Assert.Equal(second ?? false, sync.ReviewRequired);
    }

    [Fact]
    public async Task AnAnswerAskedForBeforeAnActivationIsNotTheNewCompanys()
    {
        // ST-193. Activated again while the request was out: the answer is the first company's.
        var device = Guid.NewGuid();
        var sync = new PolicySync(
            Client(new Replies(() =>
            {
                device = Guid.NewGuid();
                return Review(false);
            })),
            () => "token",
            new FilePolicyCache(Path.Combine(_dir, "policy.json")),
            activated: () => true,
            device: () => device);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.ReviewRequired);
    }

    private sealed class Replies(Func<string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Text(body()));
    }

    /// <summary>The contract's answer with review before drafting as given; null leaves it out, or sends it as null.</summary>
    private static string Review(bool? said, bool asNull = false)
    {
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        Assert.True(body.Remove("reviewBeforeDrafting"));
        if (said is not null || asNull)
        {
            body["reviewBeforeDrafting"] = said;
        }

        return body.ToJsonString();
    }

    /// <summary>The contract's answer without the masking fields, or with each of them null.</summary>
    private static string Without(bool asNull)
    {
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        foreach (var field in MaskingFields)
        {
            Assert.True(body.Remove(field));
            if (asNull)
            {
                body[field] = null;
            }
        }

        return body.ToJsonString();
    }

    [Theory]
    [InlineData(0, 12)]
    [InlineData(6, -1)]
    [InlineData(500, 500)]
    public async Task ARoundingOutOfRangeFallsBackAndTheRestOfThePolicyApplies(int increment, int minimum)
    {
        // ST-187. A lock must not wait on a number about billing (INV-11), and Review opens either way.
        var body = JsonNode.Parse(Contract("response"))!.AsObject();
        body["timeIncrementMinutes"] = increment;
        body["timeMinimumMinutes"] = minimum;
        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        var sync = new PolicySync(Client(new OneReply(Text(body.ToJsonString()))), () => "token", cache);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.True(sync.Current.LocalOnlyLocked);
        Assert.Equal(new TimeEntryOptions(), PolicyApplication.TimeEntries(sync.Current));
        Assert.Equal(new TimeEntryOptions(), PolicyApplication.TimeEntries(cache.Load()!));
    }

    [Fact]
    public async Task WhenTheBackendDoesNotAnswerTheLastSyncedPolicyStands()
    {
        var backend = new OneReply(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var cache = new FilePolicyCache(Path.Combine(_dir, "policy.json"));
        cache.Save(new TenantPolicy("p1", 3, true, true, false));
        var sync = new PolicySync(Client(backend), () => "token", cache);
        var changed = 0;
        sync.Changed += _ => changed++;

        Assert.False(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal("p1", sync.Current.Version);
        Assert.Equal(3, sync.Current.RetentionDays);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void WithNothingSyncedTheDefaultApplies()
    {
        var sync = new PolicySync(Client(new OneReply(new HttpResponseMessage(HttpStatusCode.NotFound))), () => null, new FilePolicyCache(Path.Combine(_dir, "policy.json")));

        Assert.Equal(TenantPolicy.Default, sync.Current);
        Assert.Equal("default", sync.Current.Version);
        Assert.Equal(7, sync.Current.RetentionDays);
        Assert.False(sync.Current.LocalOnlyLocked);
    }

    [Fact]
    public async Task AnActivationWhileTheServiceRunsRequiresEveryRuleUntilTheCompanyAnswers()
    {
        var activated = false;
        var answer = new TenantPolicy("p1", 7, false, false, false, RedactEmailsRequired: false);
        var sync = new PolicySync(Client(new OneReply(Json(answer))), () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")), activated: () => activated);
        Assert.False(PolicyApplication.RequiredMasking(sync.Current).Emails);

        activated = true;

        Assert.Equal(ScreenTrail.Shared.Settings.RequiredMasking.All, PolicyApplication.RequiredMasking(sync.Current));

        TenantPolicy? applied = null;
        sync.Changed += policy => applied = policy;
        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));
        Assert.Equal("p1", applied?.Version);
        Assert.False(PolicyApplication.RequiredMasking(sync.Current).Emails);
    }

    [Fact]
    public void PolicyTrafficIsAllowedInLocalOnlyModeAndDraftingStillIsNot()
    {
        // The policy that enforces local-only has to be able to arrive, and to be lifted, while it is on.
        // It carries no content (INV-10) and goes only to the configured backend host.
        var policy = new EgressPolicy(new EgressSettings { LocalOnly = true, BackendHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "api.screentrail.example" } });

        Assert.True(policy.Decide(EgressPurpose.Policy, new Uri("https://api.screentrail.example/v1/policy")).Allowed);
        Assert.False(policy.Decide(EgressPurpose.Policy, new Uri("https://elsewhere.example/v1/policy")).Allowed);
        Assert.False(policy.Decide(EgressPurpose.Summarisation, new Uri("https://api.screentrail.example/v1/sessions/summarize")).Allowed);
    }

    [Theory]
    [InlineData(3, true, true, false, true, true, 3)]
    [InlineData(3, false, true, true, false, true, 3)]
    [InlineData(14, false, false, true, true, false, 14)]
    [InlineData(14, true, false, false, false, false, 14)]
    public void TheAdminsPolicyIsAppliedAndALockedFieldOverridesTheTechnician(int retentionDays, bool localOnly, bool locked, bool userLocalOnly, bool expectedLocalOnly, bool expectedEnforced, int expectedDays)
    {
        // AC1: admin retention 3 d → client retention 3 d, field locked. Local-only follows the admin only
        // when locked; otherwise it is the technician's own switch.
        var applied = PolicyApplication.Resolve(new TenantPolicy("p1", retentionDays, localOnly, locked, false), new ScreenTrail.Shared.Settings.ClientSettings { LocalOnly = userLocalOnly });

        Assert.Equal(TimeSpan.FromDays(expectedDays), applied.Retention);
        Assert.Equal(expectedLocalOnly, applied.LocalOnly);
        Assert.Equal(expectedEnforced, applied.Enforced);
        Assert.Equal("p1", applied.Version);
    }

    private static HttpClient Client(HttpMessageHandler handler) => new(handler) { BaseAddress = new Uri("https://api.screentrail.example/") };

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };

    private static HttpResponseMessage Text(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Contract(string property)
    {
        using var stream = typeof(PolicySyncTests).Assembly.GetManifestResourceStream("ScreenTrail.Tests.tenant-policy.v1.json")
            ?? throw new InvalidOperationException("shared/contracts/tenant-policy.v1.json is not embedded in the test assembly");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty(property).GetRawText();
    }

    private static string Shape(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name + ":" + Shape(p.Value))) + "}",
        JsonValueKind.Array => "[" + (element.GetArrayLength() > 0 ? Shape(element[0]) : string.Empty) + "]",
        JsonValueKind.Null => "null",
        JsonValueKind.True or JsonValueKind.False => "bool",
        _ => element.ValueKind.ToString().ToLowerInvariant(),
    };

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class OneReply(HttpResponseMessage reply) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(reply);
        }
    }
}
