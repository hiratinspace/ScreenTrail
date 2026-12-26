using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Tenancy;

namespace ScreenTrail.Api.Tests.Tenancy;

/// <summary>
/// ST-047's server side: <c>GET /v1/policy</c> answers a device with its tenant's latest policy, or the
/// defaults when the admin has set none; <c>Policies.SetAsync</c> is what the operator's flag calls.
/// </summary>
public sealed class PolicyEndpointTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task WithNoPolicySetTheDefaultsComeBack()
    {
        var (tenantId, userId, deviceId) = await api.SeedTechnicianAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);

        var policy = await client.GetFromJsonAsync<TenantPolicyResponse>(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal("default", policy!.Version);
        Assert.Equal(7, policy.RetentionDays);
        Assert.False(policy.LocalOnly);
        Assert.False(policy.LocalOnlyLocked);
        Assert.False(policy.CaptureAllWindows);
        Assert.Equal(15, policy.TimeIncrementMinutes);
        Assert.Equal(15, policy.TimeMinimumMinutes);
        Assert.Equal(30, policy.SendHoldSeconds);
        Assert.Equal((true, true, true, true, false), Masking(policy));
        Assert.False(policy.ReviewBeforeDrafting);
    }

    [Fact]
    public async Task TheLatestPolicyIsTheOneADeviceGetsAndAnotherTenantsIsNot()
    {
        var (tenantId, userId, deviceId) = await api.SeedTechnicianAsync();
        var (otherTenant, otherUser, otherDevice) = await api.SeedTechnicianAsync();
        // A version is the time to the millisecond, so the two are set a minute apart rather than on the
        // wall clock, where a warm run can land both in the same millisecond.
        var now = DateTimeOffset.UtcNow;
        _ = await api.UseAsync(db => Policies.SetAsync(db, tenantId, retentionDays: 14, localOnly: false, localOnlyLocked: false, captureAllWindows: false, new At(now.AddMinutes(-1))));
        var latest = await api.UseAsync(db => Policies.SetAsync(db, tenantId, retentionDays: 3, localOnly: true, localOnlyLocked: true, captureAllWindows: false, new At(now)));
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        using var theirs = Client(api.Issuer.ForDevice(otherTenant, otherUser, otherDevice).Token);

        var policy = await client.GetFromJsonAsync<TenantPolicyResponse>(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken);
        var other = await theirs.GetFromJsonAsync<TenantPolicyResponse>(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(latest.Version, policy!.Version);
        Assert.Equal(3, policy.RetentionDays);
        Assert.True(policy.LocalOnlyLocked);
        Assert.Equal("default", other!.Version);
    }

    [Fact]
    public async Task ThePolicyResponseIsTheSharedContract()
    {
        // shared/contracts/tenant-policy.v1.json is what the client reads. A field renamed here would read
        // as false there, and a locked local-only would arrive unlocked (INV-11), so the names and the
        // types are compared for the defaults and for a policy the admin set.
        var (tenantId, userId, deviceId) = await api.SeedTechnicianAsync();
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        using var contract = JsonDocument.Parse(Contract("response"));

        using var defaults = JsonDocument.Parse(await client.GetStringAsync(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken));
        _ = await api.UseAsync(db => Policies.SetAsync(db, tenantId, retentionDays: 3, localOnly: true, localOnlyLocked: true, captureAllWindows: true, new Policies.UpdateSettings("pilot", ChannelLocked: true, CheckHours: 6, UnderLocalOnly: true), new Policies.TimeEntrySettings(6, 12), 45, new Policies.MaskingSettings(Ssn: false, Cards: false, ApiKeys: false, Passwords: false, Emails: true), true, TimeProvider.System));
        using var set = JsonDocument.Parse(await client.GetStringAsync(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken));

        Assert.Equal(Shape(contract.RootElement), Shape(defaults.RootElement));
        Assert.Equal(Shape(contract.RootElement), Shape(set.RootElement));
        foreach (var field in contract.RootElement.EnumerateObject().Where(p => p.Name != "version"))
        {
            Assert.Equal(field.Value.GetRawText(), set.RootElement.GetProperty(field.Name).GetRawText());
        }
    }

    [Fact]
    public async Task SettingOneFieldKeepsTheRestOfTheLatestPolicy()
    {
        // Security review D-02: the operator's flag sets what it names and nothing else. Retention on a
        // tenant whose policy locks local-only on must not lift the lock.
        var (tenantId, _, _) = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        _ = await api.UseAsync(db => Policies.SetAsync(db, tenantId, retentionDays: 7, localOnly: true, localOnlyLocked: true, captureAllWindows: false, new Policies.UpdateSettings("pilot", ChannelLocked: true, CheckHours: 6, UnderLocalOnly: true), new At(now.AddMinutes(-1))));

        var set = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["retention=30"], new At(now), TestContext.Current.CancellationToken));

        var policy = Assert.IsType<Policy>(set.Policy);
        Assert.Equal(30, policy.RetentionDays);
        Assert.True(policy.LocalOnly);
        Assert.True(policy.LocalOnlyLocked);
        Assert.Equal("pilot", policy.UpdateChannel);
        Assert.True(policy.UpdateChannelLocked);
        Assert.Equal(6, policy.UpdateCheckHours);
        Assert.True(policy.UpdateChecksUnderLocalOnly);
        Assert.Equal([new PolicyArguments.Change("retention", "7", "30")], set.Changes);
    }

    [Fact]
    public async Task EveryWriteCarriesTheColumnsItWasNotAskedToChange()
    {
        // ST-187. A new row starts from the latest one, the columns no answer carries yet included, so a
        // save of one setting never puts another back to its default.
        var (tenantId, _, _) = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        _ = await api.UseAsync(async db =>
        {
            db.Policies.Add(new Policy
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Version = "p1",
                UpdateChannel = "pilot",
                UpdateChannelLocked = true,
                UpdateCheckHours = 6,
                UpdateChecksUnderLocalOnly = true,
                RedactSsnRequired = false,
                RedactCardsRequired = false,
                RedactApiKeysRequired = false,
                RedactPasswordsRequired = false,
                RedactEmailsRequired = true,
                ReviewBeforeDrafting = true,
                SendHoldSeconds = 90,
                TimeIncrementMinutes = 6,
                TimeMinimumMinutes = 12,
                CreatedAt = now.AddMinutes(-3),
            });
            return await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var byCommand = (await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["retention=30"], new At(now.AddMinutes(-2)), TestContext.Current.CancellationToken))).Policy!;
        var byCode = await api.UseAsync(db => Policies.SetAsync(db, tenantId, 14, false, false, false, new At(now.AddMinutes(-1)), TestContext.Current.CancellationToken));
        var byTime = (await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["time-minimum=0"], new At(now), TestContext.Current.CancellationToken))).Policy!;

        Assert.All([byCommand, byCode, byTime], policy =>
        {
            Assert.Equal(("pilot", true, 6, true), (policy.UpdateChannel, policy.UpdateChannelLocked, policy.UpdateCheckHours, policy.UpdateChecksUnderLocalOnly));
            Assert.Equal((false, false, false, false, true), (policy.RedactSsnRequired, policy.RedactCardsRequired, policy.RedactApiKeysRequired, policy.RedactPasswordsRequired, policy.RedactEmailsRequired));
            Assert.Equal((true, 90, 6), (policy.ReviewBeforeDrafting, policy.SendHoldSeconds, policy.TimeIncrementMinutes));
        });
        Assert.Equal((30, 14, 14), (byCommand.RetentionDays, byCode.RetentionDays, byTime.RetentionDays));
        Assert.Equal((12, 12, 0), (byCommand.TimeMinimumMinutes, byCode.TimeMinimumMinutes, byTime.TimeMinimumMinutes));
    }

    [Theory]
    [InlineData("mask-ssn", true)]
    [InlineData("mask-cards", true)]
    [InlineData("mask-api-keys", true)]
    [InlineData("mask-passwords", true)]
    [InlineData("mask-emails", false)]
    public async Task TheOperatorSetsEachRequiredMaskingRuleAndOnlyThatOne(string key, bool byDefault)
    {
        // ST-192. PCs follow these from the first answer, saved policy or not, so the default is no change.
        var (tenantId, userId, deviceId) = await api.SeedTechnicianAsync();
        string[] keys = ["mask-ssn", "mask-cards", "mask-api-keys", "mask-passwords", "mask-emails"];
        var word = byDefault ? "false" : "true";

        var same = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, [$"{key}={(byDefault ? "true" : "false")}"], TimeProvider.System, TestContext.Current.CancellationToken));
        var set = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, [$"{key}={word}"], TimeProvider.System, TestContext.Current.CancellationToken));
        _ = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["retention=9"], TimeProvider.System, TestContext.Current.CancellationToken));
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        var answered = Masking((await client.GetFromJsonAsync<TenantPolicyResponse>(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken))!);

        Assert.Null(same.Policy);
        Assert.Equal([new PolicyArguments.Change(key, byDefault ? "true" : "false", word)], set.Changes);
        bool[] expected = [.. keys.Select(k => (k != "mask-emails") ^ (k == key))];
        Assert.Equal<IEnumerable<bool>>(expected, [answered.Ssn, answered.Cards, answered.ApiKeys, answered.Passwords, answered.Emails]);
    }

    [Fact]
    public async Task TheOperatorSetsReviewBeforeDraftingAndAnotherSettingKeepsIt()
    {
        // ST-193.
        var (tenantId, userId, deviceId) = await api.SeedTechnicianAsync();

        var same = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["review-before-drafting=false"], TimeProvider.System, TestContext.Current.CancellationToken));
        var set = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["review-before-drafting=true"], TimeProvider.System, TestContext.Current.CancellationToken));
        _ = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["retention=9"], TimeProvider.System, TestContext.Current.CancellationToken));
        using var client = Client(api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        var answered = await client.GetFromJsonAsync<TenantPolicyResponse>(new Uri("/v1/policy", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Null(same.Policy);
        Assert.Equal([new PolicyArguments.Change("review-before-drafting", "false", "true")], set.Changes);
        Assert.Equal((9, true), (answered!.RetentionDays, answered.ReviewBeforeDrafting));
    }

    private static (bool Ssn, bool Cards, bool ApiKeys, bool Passwords, bool Emails) Masking(TenantPolicyResponse policy) =>
        (policy.RedactSsnRequired, policy.RedactCardsRequired, policy.RedactApiKeysRequired, policy.RedactPasswordsRequired, policy.RedactEmailsRequired);

    [Fact]
    public async Task TheOperatorSetsHowTimeEntriesAreRounded()
    {
        // ST-187.
        var (tenantId, _, _) = await api.SeedTechnicianAsync();

        var set = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["time-increment=6", "time-minimum=12"], TimeProvider.System, TestContext.Current.CancellationToken));

        Assert.Equal((6, 12), (set.Policy!.TimeIncrementMinutes, set.Policy.TimeMinimumMinutes));
        Assert.Equal([new PolicyArguments.Change("time-increment", "15", "6"), new PolicyArguments.Change("time-minimum", "15", "12")], set.Changes);
    }

    [Theory]
    [InlineData("30", "none")] // A PC holds to a wait only from a saved policy, so the default is written too.
    [InlineData("0", "none")]
    [InlineData("120", "none")]
    public async Task TheOperatorSetsTheShortestWaitBeforeSending(string seconds, string before)
    {
        // ST-190.
        var (tenantId, _, _) = await api.SeedTechnicianAsync();

        var set = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, [$"send-wait={seconds}"], TimeProvider.System, TestContext.Current.CancellationToken));
        var again = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, [$"send-wait={seconds}"], TimeProvider.System, TestContext.Current.CancellationToken));

        Assert.Equal(seconds, set.Policy!.SendHoldSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal([new PolicyArguments.Change("send-wait", before, seconds)], set.Changes);
        Assert.Null(again.Policy);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 240)]
    [InlineData(6, 6)]
    [InlineData(15, 0)]
    [InlineData(60, 240)]
    public void ARoundingAShopUsesIsAccepted(int increment, int minimum) =>
        Assert.Null(new Policies.TimeEntrySettings(increment, minimum).Problem());

    [Theory]
    [InlineData(0, 0, "1 to 60")]
    [InlineData(-6, 0, "1 to 60")]
    [InlineData(61, 0, "1 to 60")]
    [InlineData(15, -1, "0 to 240")]
    [InlineData(15, 241, "0 to 240")]
    [InlineData(6, 15, "0, 12 or 18 minutes, not 15")]
    [InlineData(15, 5, "0 or 15 minutes, not 5")]
    [InlineData(7, 240, "0 or 238 minutes, not 240")]
    public void ARoundingThatCannotBeExplainedIsRefusedWithTheNearestThatCan(int increment, int minimum, string says) =>
        Assert.Contains(says, new Policies.TimeEntrySettings(increment, minimum).Problem(), StringComparison.Ordinal);

    [Theory]
    [InlineData("locked=false")]
    [InlineData("local-only=false")]
    public async Task LiftingALockedLocalOnlyNeedsTheOperatorToSaySo(string argument)
    {
        var (tenantId, _, _) = await api.SeedTechnicianAsync();
        var now = DateTimeOffset.UtcNow;
        var before = await api.UseAsync(db => Policies.SetAsync(db, tenantId, retentionDays: 7, localOnly: true, localOnlyLocked: true, captureAllWindows: false, new At(now.AddMinutes(-2))));

        _ = await Assert.ThrowsAsync<ArgumentException>(() => api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, [argument], new At(now.AddMinutes(-1)), TestContext.Current.CancellationToken)));
        Assert.Equal(before.Version, (await api.UseAsync(db => Policies.LatestAsync(db, tenantId)))!.Version);

        var lifted = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, [argument, "--confirm-unlock"], new At(now), TestContext.Current.CancellationToken));
        Assert.False(argument == "locked=false" ? lifted.Policy!.LocalOnlyLocked : lifted.Policy!.LocalOnly);
    }

    [Theory]
    [InlineData("retention-days=30")]
    [InlineData("retention=thirty")]
    [InlineData("locked=yes")]
    [InlineData("update-hours=")]
    [InlineData("retention")]
    [InlineData("retention=3", "retention=4")]
    [InlineData("mask-emails=yes")]
    [InlineData("review-before-drafting=yes")]
    [InlineData("review-before-drafting=")]
    [InlineData("mask-emails=")]
    [InlineData("mask-names=true")]
    [InlineData("send-wait=-1")]
    [InlineData("send-wait=121")]
    [InlineData("send-wait=")]
    [InlineData("time-increment=0")]
    [InlineData("time-increment=7.5")]
    [InlineData("time-minimum=241")]
    [InlineData("time-increment=6")] // The shortest entry is still 15, which is not a multiple of 6.
    public async Task AnArgumentTheFlagDoesNotKnowIsRefusedAndNothingIsWritten(params string[] arguments)
    {
        var (tenantId, _, _) = await api.SeedTechnicianAsync();

        _ = await Assert.ThrowsAsync<ArgumentException>(() => api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, arguments, TimeProvider.System, TestContext.Current.CancellationToken)));
        Assert.Null(await api.UseAsync(db => Policies.LatestAsync(db, tenantId)));
    }

    [Fact]
    public async Task AFirstPolicyStartsFromTheDefaults()
    {
        // Keep working: on a tenant with no policy the documented example sets what it names, and the
        // rest are the defaults a device already has.
        var (tenantId, _, _) = await api.SeedTechnicianAsync();

        var set = await api.UseAsync(db => PolicyArguments.SetAsync(db, tenantId, ["retention=3", "local-only=true", "locked=true"], TimeProvider.System, TestContext.Current.CancellationToken));

        var policy = Assert.IsType<Policy>(set.Policy);
        Assert.Equal(3, policy.RetentionDays);
        Assert.True(policy.LocalOnly);
        Assert.True(policy.LocalOnlyLocked);
        Assert.False(policy.CaptureAllWindows);
        Assert.Equal("stable", policy.UpdateChannel);
        Assert.Equal(24, policy.UpdateCheckHours);
    }

    private static string Contract(string property)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenTrail.Api.Tests.tenant-policy.v1.json")!;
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

    private HttpClient Client(string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
