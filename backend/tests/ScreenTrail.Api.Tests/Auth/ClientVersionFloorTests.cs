using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ScreenTrail.Api.Auth;

namespace ScreenTrail.Api.Tests.Auth;

/// <summary>
/// ST-162: a deployment can name the oldest Windows client it serves. Older ones are told to update, on
/// every route a device calls and on no other, and nothing about their enrolment changes.
/// </summary>
public sealed class ClientVersionFloorTests(ClientVersionFloorTests.WithFloor api) : IClassFixture<ClientVersionFloorTests.WithFloor>
{
    private const string Floor = "0.1.1700";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed class WithFloor : ApiFixture
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Clients:MinimumVersion", Floor);
        }
    }

    [Theory]
    [InlineData("0.1.1699")]
    [InlineData("0.1.999")] // above the floor as text, below it as numbers
    [InlineData("0.0.9999")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.1")]
    [InlineData("0.1.1700.1")]
    [InlineData("latest")]
    public async Task AVersionBelowTheFloorIsToldToUpdate(string? version)
    {
        using var client = await DeviceAsync(version);

        using var response = await client.GetAsync(new Uri("/v1/me", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("client_too_old", body.GetProperty("error").GetString());
        Assert.Equal(Floor, body.GetProperty("minimum").GetString());
        Assert.Equal(ClientVersionFloor.Message, body.GetProperty("message").GetString());
        Assert.Equal(ClientVersionFloor.Message, body.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("0.1.1700")]
    [InlineData("0.1.10000")]
    [InlineData("0.2.0")]
    [InlineData("1.0.0")]
    public async Task TheFloorItselfAndAnythingAboveItIsServed(string version)
    {
        using var client = await DeviceAsync(version);

        using var response = await client.GetAsync(new Uri("/v1/me", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task EveryRouteADeviceCallsIsCoveredAndNoOther()
    {
        using var client = await DeviceAsync("0.1.1");
        var wrong = new List<string>();
        var covered = 0;
        foreach (var endpoint in api.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>())
        {
            var path = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            var device = path.StartsWith("/v1/", StringComparison.Ordinal) && !path.StartsWith("/v1/admin", StringComparison.Ordinal);
            var filled = string.Join('/', path.Split('/').Select(p => p.StartsWith('{') ? (p.Contains("guid", StringComparison.Ordinal) ? Guid.NewGuid().ToString() : "1") : p));
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(filled, UriKind.Relative));
                if (method is "POST" or "PUT")
                {
                    request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                }

                using var response = await client.SendAsync(request, Ct);
                covered += device ? 1 : 0;
                if (device != (response.StatusCode == HttpStatusCode.UpgradeRequired))
                {
                    wrong.Add($"{method} {path} answered {(int)response.StatusCode}");
                }
            }
        }

        Assert.Empty(wrong);
        Assert.True(covered > 10, $"only {covered} device routes were found");
    }

    [Fact]
    public async Task ARevokedDeviceIsStillToldNothing()
    {
        var (tenant, user, device) = await api.SeedTechnicianAsync();
        _ = await api.UseAsync(db => db.Devices.Where(d => d.Id == device).ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, DateTimeOffset.UtcNow)));
        using var client = Client(api.Issuer.ForDevice(tenant, user, device).Token, "0.1.1");

        using var response = await client.GetAsync(new Uri("/v1/me", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("1")]
    [InlineData("0.1")]
    [InlineData("0.1.2.3")]
    [InlineData("v0.1.2")]
    [InlineData("-1.0.0")]
    [InlineData("0.1.99999999999")]
    public void AFloorThatIsNotAVersionStopsTheServiceAndNamesTheSetting(string value)
    {
        var refused = Assert.Throws<InvalidOperationException>(new ClientOptions { MinimumVersion = value }.Validate);

        Assert.Contains("Clients:MinimumVersion", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0.1.1700")]
    public void NoFloorAndAGoodFloorBothStart(string value) => new ClientOptions { MinimumVersion = value }.Validate();

    private async Task<HttpClient> DeviceAsync(string? version)
    {
        var (tenant, user, device) = await api.SeedTechnicianAsync();
        return Client(api.Issuer.ForDevice(tenant, user, device).Token, version);
    }

    private HttpClient Client(string token, string? version)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (version is not null)
        {
            _ = client.DefaultRequestHeaders.TryAddWithoutValidation(ClientVersionFloor.Header, version);
        }

        return client;
    }
}
