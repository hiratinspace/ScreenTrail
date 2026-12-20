using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using ScreenTrail.Api.Auth;
using ScreenTrail.Api.Data;
using ScreenTrail.Api.Endpoints;
using ScreenTrail.Api.Providers.Hudu;
using ScreenTrail.Api.Tests.Providers.Hudu;
using ScreenTrail.Api.Vault;

namespace ScreenTrail.Api.Tests.Publish;

/// <summary>
/// Listing the documentation platform's companies and mapping one refuse in the same words when there is
/// no platform to ask, or when it will not answer: the two routes give the same status and the same body,
/// byte for byte, so the client shows one sentence for both.
/// </summary>
public sealed class CompanyMappingRefusalTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static readonly Uri Companies = new("/v1/integrations/hudu/companies", UriKind.Relative);

    [Fact]
    public async Task WithNoDocumentationPlatformBothRoutesSayToConnectOne()
    {
        using var host = Host(new ScriptedHudu());
        using var client = await DeviceClientAsync(host, connectHudu: false);

        using var list = await client.GetAsync(Companies, TestContext.Current.CancellationToken);
        using var map = await client.PutAsJsonAsync(Companies, new MapCompanyRequest("Acme Dental", "7"), TestContext.Current.CancellationToken);

        const string Expected = "{\"error\":\"no_docs\",\"message\":\"Connect a documentation platform first.\"}";
        Assert.Equal(HttpStatusCode.NotImplemented, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, map.StatusCode);
        Assert.Equal(Expected, await list.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Expected, await map.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WhenThePlatformRefusesBothRoutesPassOnItsRefusal()
    {
        var hudu = new ScriptedHudu();
        using var host = Host(hudu);
        using var client = await DeviceClientAsync(host, connectHudu: true);
        hudu.Failing = HttpStatusCode.Unauthorized;

        using var list = await client.GetAsync(Companies, TestContext.Current.CancellationToken);
        using var map = await client.PutAsJsonAsync(Companies, new MapCompanyRequest("Acme Dental", "7"), TestContext.Current.CancellationToken);

        var listed = await list.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadGateway, list.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, map.StatusCode);
        Assert.Equal(listed, await map.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var body = JsonDocument.Parse(listed);
        Assert.Equal("psa_unauthenticated", body.RootElement.GetProperty("error").GetString());
        Assert.Equal(["error", "message", "retryable", "retry_after_seconds"], body.RootElement.EnumerateObject().Select(p => p.Name));
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(ScriptedHudu hudu) => api.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
            services.Configure<HttpClientFactoryOptions>(nameof(HuduProvider), options => options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = hudu))));

    private async Task<HttpClient> DeviceClientAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, bool connectHudu)
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        _ = await api.UseAsync(async db =>
        {
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Acme IT", Seats = 5, CreatedAt = DateTimeOffset.UtcNow });
            db.Users.Add(new User { Id = userId, TenantId = tenantId, Email = $"{userId:N}@acme.example", DisplayName = "A Technician", CreatedAt = DateTimeOffset.UtcNow });
            db.Devices.Add(new Device { Id = deviceId, TenantId = tenantId, UserId = userId, Name = "TECH-LAPTOP", TokenHash = DeviceTokens.Hash(DeviceTokens.Create()), ActivatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", api.Issuer.ForDevice(tenantId, userId, deviceId).Token);
        if (connectHudu)
        {
            using var stored = await client.StoreIntegrationAsOwnerAsync(api, "hudu", new StoreIntegrationRequest("https://acme.huducloud.com", "hudu-api-key-5678"));
            _ = stored.EnsureSuccessStatusCode();
        }

        return client;
    }
}
