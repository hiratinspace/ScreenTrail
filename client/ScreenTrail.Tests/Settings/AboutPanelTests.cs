using ScreenTrail.Core.Net;
using ScreenTrail.Core.Settings;
using ScreenTrail.Core.Update;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Tests.Settings;

/// <summary>ST-167: what About says, from what the Activation and Updates cards were told.</summary>
public sealed class AboutPanelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ItSaysTheVersionTheChannelAndTheHost()
    {
        var about = await LoadedAsync(new DeviceStanding(true, "Acme IT", 0, false, false, "Activated.", "api.acme.example"), Update("0.1.1700", UpdateChannel.Pilot));

        Assert.Equal(("0.1.1700", "Pilot", "api.acme.example"), (about.Version, about.Channel, about.Backend));
        Assert.Equal(["ScreenTrail 0.1.1700", "Channel: Pilot", "Backend: api.acme.example"], about.ToClipboardText().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("Acme IT", about.ToClipboardText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoBackendAddressIsNotSetRatherThanBlank()
    {
        var about = await LoadedAsync(new DeviceStanding(false, null, 0, false, false, "Not activated."), Update("0.1.1700", UpdateChannel.Stable));

        Assert.Equal(("Stable", AboutPanel.NotSet), (about.Channel, about.Backend));
    }

    [Fact]
    public async Task WithTheServiceNotAnsweringTheWindowsOwnVersionShowsAndTheRestIsUnknown()
    {
        var about = await LoadedAsync(null, null);

        Assert.Equal(("0.1.9", AboutPanel.Unknown, AboutPanel.Unknown), (about.Version, about.Channel, about.Backend));
    }

    [Fact]
    public async Task TheServiceGivesTheHostNameAloneAndAsksNobodyForIt()
    {
        using var http = new HttpClient(new Refusing()) { BaseAddress = new Uri("https://user:secret@api.acme.example:8443/base/?q=1") };
        var commands = new DeviceCommands(new DeviceSession(http, new Net.DeviceSessionTests.InMemoryCredentials()));

        var reported = Assert.IsType<DeviceReported>(await commands.ReplyToAsync(new GetDeviceCommand { RequestId = 1 }, Ct));

        Assert.Equal("api.acme.example", reported.BackendHost);
    }

    [Fact]
    public void ALinkIsListedOnlyWithAPlainHttpsAddress()
    {
        var listed = AboutPanel.Listed(
            ("Unset", null),
            ("Blank", string.Empty),
            ("Plain http", "http://example.com/security"),
            ("A program", "file:///C:/Windows/notepad.exe"),
            ("Another site's name", "https://example.com@elsewhere.example/"),
            ("Good", "https://example.com/security"));

        Assert.Equal(new TrustLink("Good", new Uri("https://example.com/security")), Assert.Single(listed));
    }

    [Fact]
    public void NoPageIsPublishedYetSoNoneIsListed() => Assert.Empty(AboutPanel.Links);

    private static UpdateSnapshot Update(string version, UpdateChannel channel) => new("idle", version, null, channel, false, "Up to date.", false);

    private static async Task<AboutPanel> LoadedAsync(DeviceStanding? standing, UpdateSnapshot? update)
    {
        var device = new ActivationPanel(new Device(standing), "PC");
        var updates = new UpdatesPanel(new Updates(update));
        await device.LoadAsync(Ct);
        await updates.LoadAsync(Ct);
        return new AboutPanel(device, updates, "0.1.9");
    }

    private sealed class Device(DeviceStanding? standing) : IDeviceGateway
    {
        public Task<DeviceStanding?> StandingAsync(CancellationToken ct = default) => Task.FromResult(standing);

        public Task<ActivationAnswer> ActivateAsync(string code, string deviceName, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private sealed class Updates(UpdateSnapshot? snapshot) : IUpdateGateway
    {
        public Task<UpdateSnapshot?> LoadAsync(CancellationToken ct = default) => Task.FromResult(snapshot);

        public Task<string?> SetChannelAsync(UpdateChannel channel, CancellationToken ct = default) => throw new InvalidOperationException();

        public Task<string?> InstallAsync(CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("About asks nobody.");
    }
}
