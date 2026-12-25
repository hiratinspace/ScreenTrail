using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Providers.Llm;
using ScreenTrail.Api.Publish;
using ScreenTrail.Api.Summarize;

namespace ScreenTrail.Api.Tests.Endpoints;

/// <summary>
/// What the publish and drafting in-flight limits answer, word for word, and that they count apart.
///
/// <see cref="PublishConcurrency"/> and <see cref="DraftingConcurrency"/> each have their own tests for
/// their limits. These pin the rest of what a client sees: each refusal sentence exactly, that a drafting
/// refusal names no Retry-After (the outbox has its own backoff), that a publish in flight takes nothing
/// from drafting and the reverse, and that a draft whose model call failed or whose client gave up gives
/// its place back.
/// </summary>
public sealed class InFlightLimitsTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string PublishDevice = "This device is already publishing as much as it may at once. Nothing was sent; publish again in a moment.";
    private const string PublishTenant = "Your team is already publishing as much as it may at once. Nothing was sent; publish again in a moment.";
    private const string DraftingDevice = "This device is already drafting as many sessions as it may at once. The session is queued and will be drafted shortly.";
    private const string DraftingTenant = "This tenant is already drafting as many sessions as it may at once. The session is queued and will be drafted shortly.";

    [Fact]
    public void EachPublishRefusalIsItsOwnSentence()
    {
        var gate = new PublishConcurrency();
        var tenant = Guid.NewGuid();
        var device = Guid.NewGuid();
        var held = Enumerable.Range(0, PublishConcurrency.PerDevice).Select(i => gate.TryEnter(tenant, device, out _)).ToList();

        Assert.Null(gate.TryEnter(tenant, device, out var byDevice));
        held.AddRange(Enumerable.Range(0, PublishConcurrency.PerTenant - PublishConcurrency.PerDevice).Select(i => gate.TryEnter(tenant, Guid.NewGuid(), out _)));
        Assert.Null(gate.TryEnter(tenant, Guid.NewGuid(), out var byTenant));

        Assert.All(held, Assert.NotNull);
        Assert.Equal(PublishDevice, byDevice);
        Assert.Equal(PublishTenant, byTenant);
        Assert.Equal(5, PublishConcurrency.RetryAfterSeconds);
        held.ForEach(lease => lease!.Dispose());
        Assert.Equal(0, gate.Tracked);
    }

    [Fact]
    public void EachDraftingRefusalIsItsOwnSentence()
    {
        var gate = new DraftingConcurrency();
        var tenant = Guid.NewGuid();
        var device = Guid.NewGuid();
        var held = Enumerable.Range(0, DraftingConcurrency.PerDevice).Select(i => gate.TryEnter(tenant, device, out _)).ToList();

        Assert.Null(gate.TryEnter(tenant, device, out var byDevice));
        held.AddRange(Enumerable.Range(0, DraftingConcurrency.PerTenant - DraftingConcurrency.PerDevice).Select(i => gate.TryEnter(tenant, Guid.NewGuid(), out _)));
        Assert.Null(gate.TryEnter(tenant, Guid.NewGuid(), out var byTenant));

        Assert.All(held, Assert.NotNull);
        Assert.Equal(DraftingDevice, byDevice);
        Assert.Equal(DraftingTenant, byTenant);
        held.ForEach(lease => lease!.Dispose());
        Assert.Equal(0, gate.Tracked);
    }

    [Fact]
    public void TheLimitsAreTwoPerDeviceAndTenPerTenant()
    {
        Assert.Equal((2, 10), (PublishConcurrency.PerDevice, PublishConcurrency.PerTenant));
        Assert.Equal((2, 10), (DraftingConcurrency.PerDevice, DraftingConcurrency.PerTenant));
    }

    [Fact]
    public void APublishInFlightTakesNothingFromDraftingAndTheReverse()
    {
        var tenant = Guid.NewGuid();
        var device = Guid.NewGuid();
        var publish = new PublishConcurrency();
        var drafting = new DraftingConcurrency();

        // The tenant full of publishes, its device among them: drafting still has every place.
        var publishes = Enumerable.Range(0, PublishConcurrency.PerDevice).Select(i => publish.TryEnter(tenant, device, out _))
            .Concat(Enumerable.Range(0, PublishConcurrency.PerTenant - PublishConcurrency.PerDevice).Select(i => publish.TryEnter(tenant, Guid.NewGuid(), out _)))
            .ToList();
        Assert.Null(publish.TryEnter(tenant, device, out _));
        var drafts = Enumerable.Range(0, DraftingConcurrency.PerDevice).Select(i => drafting.TryEnter(tenant, device, out _))
            .Concat(Enumerable.Range(0, DraftingConcurrency.PerTenant - DraftingConcurrency.PerDevice).Select(i => drafting.TryEnter(tenant, Guid.NewGuid(), out _)))
            .ToList();
        Assert.All(publishes, Assert.NotNull);
        Assert.All(drafts, Assert.NotNull);
        Assert.Null(drafting.TryEnter(tenant, device, out _));

        // Giving the drafts back frees nothing for publishing, and the reverse.
        drafts.ForEach(lease => lease!.Dispose());
        Assert.Equal(0, drafting.Tracked);
        Assert.Null(publish.TryEnter(tenant, device, out _));
        publishes.ForEach(lease => lease!.Dispose());
        Assert.Equal(0, publish.Tracked);

        // And the two gates mark their endpoints apart.
        Assert.NotSame(PublishConcurrency.Gated, DraftingConcurrency.Gated);
        Assert.NotEqual(PublishConcurrency.Gated.GetType(), DraftingConcurrency.Gated.GetType());
    }

    [Fact]
    public async Task ADraftingRefusalSaysWhyAndNamesNoRetryAfter()
    {
        var model = new Model();
        using var host = Host(model);
        using var client = await ClientAsync(host);

        var held = Enumerable.Range(0, DraftingConcurrency.PerDevice).Select(_ => PostAsync(client, Request())).ToList();
        await model.WaitForAsync(DraftingConcurrency.PerDevice, TestContext.Current.CancellationToken);
        using var refused = await PostAsync(client, Request());

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Null(refused.Headers.RetryAfter);
        Assert.Equal("application/json; charset=utf-8", refused.Content.Headers.ContentType?.ToString());
        var body = JsonNode.Parse(await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        Assert.Equal("busy", body["status"]!.GetValue<string>());
        Assert.Equal(DraftingDevice, body["reason"]!.GetValue<string>());

        model.Release();
        foreach (var response in await Task.WhenAll(held))
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task ADraftWhoseModelCallThrowsGivesItsPlaceBack()
    {
        var model = new Model { Throws = true };
        using var host = Host(model);
        using var client = await ClientAsync(host);

        var broken = Enumerable.Range(0, DraftingConcurrency.PerDevice).Select(_ => PostAsync(client, Request())).ToList();
        await model.WaitForAsync(DraftingConcurrency.PerDevice, TestContext.Current.CancellationToken);
        model.Release();
        foreach (var response in await Task.WhenAll(broken))
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            }
        }

        await BothPlacesAreFreeAsync(client, model);
    }

    [Fact]
    public async Task ADraftTheClientGaveUpOnGivesItsPlaceBack()
    {
        var model = new Model();
        using var host = Host(model);
        using var client = await ClientAsync(host);

        using (var giveUp = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
        {
            var abandoned = client.PostAsync(Route, new StringContent(Request(), Encoding.UTF8, "application/json"), giveUp.Token);
            await model.WaitForAsync(1, TestContext.Current.CancellationToken);
            await giveUp.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        }

        await BothPlacesAreFreeAsync(client, model);
    }

    private static readonly Uri Route = new("/v1/sessions/summarize", UriKind.Relative);

    /// <summary>
    /// Both of the device's places come free: two drafts from it are held by the model at once, then
    /// released, and both are drafted. A place still on its way back shows as a refusal, and is asked
    /// again after a moment; one never given back fails the test after half a minute.
    /// </summary>
    private static async Task BothPlacesAreFreeAsync(HttpClient client, Model model)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            model.Rearm();
            var before = model.Calls;
            var two = Enumerable.Range(0, DraftingConcurrency.PerDevice).Select(_ => PostAsync(client, Request())).ToList();
            var arrived = model.WaitForAsync(before + DraftingConcurrency.PerDevice, patience.Token);
            _ = await Task.WhenAny(arrived, Task.WhenAny(two));
            model.Release();
            var responses = await Task.WhenAll(two);
            var statuses = responses.Select(response => response.StatusCode).ToList();
            responses.ToList().ForEach(response => response.Dispose());
            if (arrived.IsCompletedSuccessfully && statuses.All(status => status == HttpStatusCode.OK))
            {
                return;
            }

            Assert.All(statuses, status => Assert.Contains(status, new[] { HttpStatusCode.OK, HttpStatusCode.TooManyRequests }));
            await Task.Delay(20, patience.Token);
        }
    }

    private WebApplicationFactory<Program> Host(Model model) => api.WithWebHostBuilder(builder =>
    {
        _ = builder.UseSetting("Summarization:ApiKey", "not-a-real-key");
        _ = builder.ConfigureTestServices(services => services.Configure<HttpClientFactoryOptions>(
            nameof(GeminiProvider),
            options => options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = model)));
    });

    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> host)
    {
        var (tenantId, userId, deviceId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "In flight", Seats = 1, CreatedAt = DateTimeOffset.UtcNow });
            db.Users.Add(new User { Id = userId, TenantId = tenantId, Email = $"{userId}@example.com", DisplayName = "T", CreatedAt = DateTimeOffset.UtcNow });
            db.Devices.Add(new Device { Id = deviceId, TenantId = tenantId, UserId = userId, Name = "LAPTOP", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        return client;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string body) =>
        client.PostAsync(Route, new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

    private static string Request()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenTrail.Api.Tests.summarize-request.v1.json")
            ?? throw new InvalidOperationException("The shared request contract is not embedded in this assembly.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("request").GetRawText();
    }

    private static string OkDraft()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenTrail.Api.Tests.summarize-response.v1.json")
            ?? throw new InvalidOperationException("The shared response contract is not embedded in this assembly.");
        var document = JsonNode.Parse(stream)!;
        return document["outcomes"]!.AsArray().Single(outcome => outcome!["name"]!.GetValue<string>() == "ok")!["body"]!["draft"]!.ToJsonString();
    }

    /// <summary>
    /// The drafting model, holding each call until <see cref="Release"/>. With <see cref="Throws"/> set, a
    /// released call throws instead of answering, which nothing between it and the endpoint catches.
    /// </summary>
    private sealed class Model : HttpMessageHandler
    {
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public bool Throws { get; set; }

        public int Calls => Volatile.Read(ref _calls);

        public void Release() => Volatile.Read(ref _release).TrySetResult();

        /// <summary>Holds the calls that arrive from now on, answering them, until the next <see cref="Release"/>.</summary>
        public void Rearm()
        {
            Throws = false;
            Volatile.Write(ref _release, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        public async Task WaitForAsync(int calls, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while (Calls < calls)
            {
                await Task.Delay(10, timeout.Token);
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var release = Volatile.Read(ref _release);
            _ = Interlocked.Increment(ref _calls);
            await release.Task.WaitAsync(ct);
            return Throws
                ? throw new InvalidOperationException("The model's client broke.")
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""
                        {
                          "candidates": [ { "content": { "parts": [ { "text": {{JsonSerializer.Serialize(OkDraft())}} } ] } } ],
                          "usageMetadata": { "promptTokenCount": 10, "candidatesTokenCount": 10 }
                        }
                        """,
                        Encoding.UTF8,
                        "application/json"),
                };
        }
    }
}
