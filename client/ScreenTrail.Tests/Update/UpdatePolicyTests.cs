using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Update;

namespace ScreenTrail.Tests.Update;

/// <summary>
/// The update fields of the tenant's policy (ST-113, INV-11): the channel and whether it is locked, the
/// interval, and whether update checks may pass local-only. The admin's where set, enforced here.
/// </summary>
public sealed class UpdatePolicyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void WithNoPolicyTheDefaultsAreStableADayAndNothingUnderLocalOnly()
    {
        var resolved = UpdatePolicies.Resolve(TenantPolicy.Default, UpdateChannel.Stable);

        Assert.Equal(new UpdatePolicy(UpdateChannel.Stable, false, TimeSpan.FromHours(24), false), resolved);
    }

    public static TheoryData<string, Func<TenantPolicy, TenantPolicy>> UpdateChanges() => new()
    {
        { "the channel", p => p with { UpdateChannel = "pilot" } },
        { "the channel's lock", p => p with { UpdateChannelLocked = true } },
        { "the interval", p => p with { UpdateCheckHours = 0 } },
        { "checks under local-only", p => p with { UpdateChecksUnderLocalOnly = true } },
        { "local-only", p => p with { LocalOnly = true } },
        { "local-only's lock", p => p with { LocalOnlyLocked = true } },
    };

    [Theory]
    [MemberData(nameof(UpdateChanges))]
    public void AChangeToAnythingAboutUpdatesIsAChangeForUpdates(string what, Func<TenantPolicy, TenantPolicy> change)
    {
        // Review finding C-12: each of these wakes the update loop at once.
        var before = TenantPolicy.Default with { Version = "p1" };

        Assert.False(UpdatePolicies.SameForUpdates(before, change(before)), what);
    }

    [Fact]
    public void BeforeAnyPolicyTheChannelIsStableWhateverTheTechnicianChose()
    {
        // DEC-03: no cached policy at all, so the built-in defaults: stable, a day, no exception.
        var policy = UpdatePolicies.Now(TenantPolicy.Default, fetched: false, UpdateChannel.Pilot, localOnly: false);

        Assert.Equal(new UpdatePolicy(UpdateChannel.Stable, false, TimeSpan.FromHours(24), false), policy);
    }

    [Fact]
    public void OnceFetchedThePolicyIsTheTenantsResolvedAsAlways()
    {
        var tenant = TenantPolicy.Default with { Version = "p1", UpdateCheckHours = 2, UpdateChecksUnderLocalOnly = true };

        Assert.Equal(UpdatePolicies.Resolve(tenant, UpdateChannel.Pilot), UpdatePolicies.Now(tenant, fetched: true, UpdateChannel.Pilot, localOnly: false));
    }

    public static TheoryData<string, TenantPolicy, UpdatePolicy> CachedPoliciesBeforeTheFetch() => new()
    {
        { "a cached off stays off", TenantPolicy.Default with { Version = "c", UpdateCheckHours = 0 }, new UpdatePolicy(UpdateChannel.Pilot, false, null, false) },
        { "a cached lock stays", TenantPolicy.Default with { Version = "c", UpdateChannel = "stable", UpdateChannelLocked = true }, new UpdatePolicy(UpdateChannel.Stable, true, TimeSpan.FromHours(24), false) },
        { "a cached unknown locked channel checks nothing", TenantPolicy.Default with { Version = "c", UpdateChannel = "beta", UpdateChannelLocked = true }, new UpdatePolicy(null, true, TimeSpan.FromHours(24), false, UpdatePolicies.UnknownChannel) },
        { "an unlocked cache leaves the technician's channel", TenantPolicy.Default with { Version = "c", UpdateChannel = "stable" }, new UpdatePolicy(UpdateChannel.Pilot, false, TimeSpan.FromHours(24), false) },
        { "a shorter cached interval is not used", TenantPolicy.Default with { Version = "c", UpdateCheckHours = 1 }, new UpdatePolicy(UpdateChannel.Pilot, false, TimeSpan.FromHours(24), false) },
        { "a longer cached interval holds", TenantPolicy.Default with { Version = "c", UpdateCheckHours = 100 }, new UpdatePolicy(UpdateChannel.Pilot, false, TimeSpan.FromHours(100), false) },
        { "the cached exception for local-only is not used", TenantPolicy.Default with { Version = "c", UpdateChecksUnderLocalOnly = true }, new UpdatePolicy(UpdateChannel.Pilot, false, TimeSpan.FromHours(24), false) },
        { "a cached local-only holds every check", TenantPolicy.Default with { Version = "c", LocalOnly = true, LocalOnlyLocked = true, UpdateChecksUnderLocalOnly = true }, new UpdatePolicy(UpdateChannel.Pilot, false, TimeSpan.FromHours(24), false, HeldByLocalOnly: true) },
    };

    [Theory]
    [MemberData(nameof(CachedPoliciesBeforeTheFetch))]
    public void BeforeTheFetchTheStricterOfTheCacheAndTheDefaultsWins(string what, TenantPolicy cached, UpdatePolicy expected)
    {
        // Review finding C-13, DEC-03: the cache is a file the technician can edit, so it can only make a
        // check less likely, never more.
        Assert.True(expected == UpdatePolicies.Now(cached, fetched: false, UpdateChannel.Pilot, localOnly: false), what);
    }

    [Fact]
    public void BeforeTheFetchLocalOnlyAnywhereHoldsEveryCheck()
    {
        // The technician's own local-only, or the guard's, holds checks with no cache and with one.
        Assert.True(UpdatePolicies.Now(TenantPolicy.Default, fetched: false, UpdateChannel.Stable, localOnly: true).HeldByLocalOnly);
        Assert.True(UpdatePolicies.Now(TenantPolicy.Default with { Version = "c" }, fetched: false, UpdateChannel.Stable, localOnly: true).HeldByLocalOnly);
        Assert.False(UpdatePolicies.Now(TenantPolicy.Default with { Version = "c", LocalOnly = true }, fetched: true, UpdateChannel.Stable, localOnly: true).HeldByLocalOnly);
    }

    [Fact]
    public void AChangeElsewhereInThePolicyIsNotAChangeForUpdates()
    {
        var before = TenantPolicy.Default with { Version = "p1" };

        Assert.True(UpdatePolicies.SameForUpdates(before, before with { Version = "p2", RetentionDays = before.RetentionDays + 1 }));
    }

    [Fact]
    public void TheTechniciansChannelAppliesWhileTheAdminHasNotChosenOne()
    {
        var policy = TenantPolicy.Default with { Version = "p1", UpdateChannel = "stable", UpdateChannelLocked = false };

        Assert.Equal(UpdateChannel.Pilot, UpdatePolicies.Resolve(policy, UpdateChannel.Pilot).Channel);
        Assert.False(UpdatePolicies.Resolve(policy, UpdateChannel.Pilot).ChannelLocked);
    }

    [Fact]
    public void TheAdminsChannelWinsWhenLocked()
    {
        var policy = TenantPolicy.Default with { Version = "p1", UpdateChannel = "stable", UpdateChannelLocked = true };

        var resolved = UpdatePolicies.Resolve(policy, UpdateChannel.Pilot);

        Assert.Equal(UpdateChannel.Stable, resolved.Channel);
        Assert.True(resolved.ChannelLocked);
    }

    [Fact]
    public void ALockedChannelThisVersionDoesNotKnowMeansNoChecksRatherThanAGuess()
    {
        var policy = TenantPolicy.Default with { Version = "p1", UpdateChannel = "nightly", UpdateChannelLocked = true };

        var resolved = UpdatePolicies.Resolve(policy, UpdateChannel.Pilot);

        Assert.Null(resolved.Channel);
        Assert.True(resolved.ChannelLocked);
        Assert.Equal(UpdatePolicies.UnknownChannel, resolved.Problem);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-5, null)]
    [InlineData(1, 1)]
    [InlineData(6, 6)]
    [InlineData(24, 24)]
    [InlineData(500, 168)]
    public void TheIntervalIsTheAdminsWithZeroMeaningOff(int hours, int? expected)
    {
        var policy = TenantPolicy.Default with { Version = "p1", UpdateCheckHours = hours };

        Assert.Equal(expected is { } h ? TimeSpan.FromHours(h) : null, UpdatePolicies.Resolve(policy, UpdateChannel.Stable).Every);
    }

    [Fact]
    public void OnlyTheAdminCanLetUpdateChecksThroughLocalOnly()
    {
        Assert.False(UpdatePolicies.Resolve(TenantPolicy.Default, UpdateChannel.Stable).UnderLocalOnly);
        Assert.True(UpdatePolicies.Resolve(TenantPolicy.Default with { Version = "p1", UpdateChecksUnderLocalOnly = true }, UpdateChannel.Stable).UnderLocalOnly);
    }

    [Fact]
    public async Task APolicyFromABackendBeforeTheUpdateFieldsStillSyncsWithTheDefaults()
    {
        // The four fields are optional on the client, so a backend that does not send them yet is not
        // refused (sync would stop, and with it every lock the admin set).
        var older = """{"version":"p20260925140200000","retentionDays":3,"localOnly":true,"localOnlyLocked":true,"captureAllWindows":true}""";
        var sync = Sync(older);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        Assert.Equal("stable", sync.Current.UpdateChannel);
        Assert.False(sync.Current.UpdateChannelLocked);
        Assert.Equal(24, sync.Current.UpdateCheckHours);
        Assert.False(sync.Current.UpdateChecksUnderLocalOnly);
    }

    [Fact]
    public async Task TheSharedContractCarriesTheUpdateFields()
    {
        using var stream = typeof(UpdatePolicyTests).Assembly.GetManifestResourceStream("ScreenTrail.Tests.tenant-policy.v1.json")!;
        var body = JsonNode.Parse(stream)!["response"]!.ToJsonString();
        var sync = Sync(body);

        Assert.True(await sync.FetchAsync(TestContext.Current.CancellationToken));

        // Every value in the contract differs from the defaults, so a field this side stopped reading
        // shows up as a default.
        Assert.Equal("pilot", sync.Current.UpdateChannel);
        Assert.True(sync.Current.UpdateChannelLocked);
        Assert.Equal(6, sync.Current.UpdateCheckHours);
        Assert.True(sync.Current.UpdateChecksUnderLocalOnly);
    }

    [Fact]
    public void TheTechniciansChannelIsKeptInAFileOfItsOwn()
    {
        var path = Path.Combine(_dir, "updates.json");
        var preferences = new UpdatePreferences(path);

        Assert.Equal(UpdateChannel.Stable, preferences.Load());
        Assert.True(preferences.Save(UpdateChannel.Pilot));
        Assert.Equal(UpdateChannel.Pilot, new UpdatePreferences(path).Load());

        File.WriteAllText(path, "{\"channel\":\"nightly\"}");
        Assert.Equal(UpdateChannel.Stable, preferences.Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private PolicySync Sync(string body)
    {
        var http = new HttpClient(new OneAnswer(body)) { BaseAddress = new Uri("https://api.screentrail.example/") };
        return new PolicySync(http, () => "token", new FilePolicyCache(Path.Combine(_dir, "policy.json")));
    }

    private sealed class OneAnswer(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
