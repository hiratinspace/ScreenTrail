using System.Net;
using System.Text;
using ScreenTrail.Core.Capture;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Outbox;
using ScreenTrail.Tests.Sessions;

namespace ScreenTrail.Tests.Net;

/// <summary>
/// ST-162: the client says its version on the calls it already makes, and when the backend no longer
/// serves it the technician reads one sentence, keeps the enrolment and loses no draft.
/// </summary>
public sealed class ClientTooOldTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly Uri Backend = new("https://api.screentrail.example/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryCallCarriesTheVersion()
    {
        var handler = new Scripted(TooOld(), TooOld());
        using var http = BackendHttp.Create(handler, Backend, "0.1.1700");
        var device = new DeviceSession(http, new DeviceSessionTests.InMemoryCredentials(), time: new ManualTime(T0));

        _ = await device.ActivateAsync("code", "PC", Ct);
        _ = await new PolicySync(http, () => "token", new NoCache()).FetchAsync(Ct);

        Assert.Equal(["0.1.1700", "0.1.1700"], handler.Versions);
    }

    [Fact]
    public async Task ASignInRefusedForTheVersionKeepsTheEnrolmentAndSaysWhy()
    {
        var credential = new DeviceCredential("refresh-1", "Acme IT", Guid.NewGuid(), T0);
        var credentials = new DeviceSessionTests.InMemoryCredentials(credential);
        var time = new ManualTime(T0);
        var handler = new Scripted(TooOld(), Token());
        using var http = BackendHttp.Create(handler, Backend, "0.1.1");
        var device = new DeviceSession(http, credentials, time: time);

        var refused = await device.SignInAsync(EgressPurpose.Publish, Ct);
        time.Advance(TimeSpan.FromDays(9));

        Assert.Equal(ClientTooOld.Sentence, refused.Refusal);
        Assert.Equal(ClientTooOld.Sentence, device.Standing);
        Assert.False(device.Revoked);
        Assert.Equal(credential, credentials.Load());

        // The floor moved back, or this is the updated client: the same enrolment works.
        Assert.True(await device.RefreshAsync(Ct));
        Assert.Equal("access-2", device.CurrentToken);
        Assert.Equal("Activated with Acme IT.", device.Standing);
    }

    [Fact]
    public async Task AnActivationRefusedForTheVersionSaysTheSameSentence()
    {
        using var http = BackendHttp.Create(new Scripted(TooOld()), Backend, "0.1.1");
        var device = new DeviceSession(http, new DeviceSessionTests.InMemoryCredentials(), time: new ManualTime(T0));

        Assert.Equal(ClientTooOld.Sentence, (await device.ActivateAsync("code", "PC", Ct)).Refusal);
    }

    [Fact]
    public async Task ATicketSearchSaysTheSameSentence()
    {
        using var http = BackendHttp.Create(new Scripted(TooOld()), Backend, "0.1.1");

        Assert.Equal(ClientTooOld.Sentence, (await new PsaGateway(http, () => "token").SearchTicketsAsync("printer", Ct)).Refusal);
    }

    [Fact]
    public async Task AWaitingMetricIsKept()
    {
        using var http = BackendHttp.Create(new Scripted(TooOld()), Backend, "0.1.1");
        var item = new OutboxItem("o1", "s1", OutboxKind.Metric, "metric:s1", "{}", OutboxState.Pending, 0, T0, T0, null, null, null);

        var outcome = await new MetricsSender(http, () => "token").SendAsync(item, Ct);

        Assert.Equal(OutboxState.Pending, outcome.State);
        Assert.True(outcome.NothingSent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Upgrade Required</html>")]
    [InlineData("""{"error":"something_else"}""")]
    [InlineData("""{"error":426}""")]
    [InlineData("[]")]
    public async Task AProxysOwn426IsNotReadAsAnOldVersion(string body)
    {
        using var response = Answer(HttpStatusCode.UpgradeRequired, body);

        Assert.False(await ClientTooOld.IsAsync(response, Ct));
    }

    [Fact]
    public void TheBackendWritesTheHeaderTheCodeAndTheSentenceThisClientReads()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "client", "ScreenTrail.sln")))
        {
            directory = directory.Parent;
        }

        var backend = File.ReadAllText(Path.Combine(directory!.FullName, "backend", "src", "ScreenTrail.Api", "Auth", "ClientVersionFloor.cs"));

        Assert.Contains($"Header = \"{BackendHttp.VersionHeader}\"", backend, StringComparison.Ordinal);
        Assert.Contains($"Code = \"{ClientTooOld.Code}\"", backend, StringComparison.Ordinal);
        Assert.Contains($"Message = \"{ClientTooOld.Sentence}\"", backend, StringComparison.Ordinal);
    }

    internal static HttpResponseMessage TooOld() =>
        Answer(HttpStatusCode.UpgradeRequired, """{"error":"client_too_old","message":"text from the backend","minimum":"0.1.1700"}""");

    private static HttpResponseMessage Token() =>
        Answer(HttpStatusCode.OK, """{"accessToken":"access-2","expiresAt":"2027-01-02T10:00:00Z"}""");

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Scripted(params HttpResponseMessage[] replies) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _replies = new(replies);

        public List<string> Versions { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Versions.Add(string.Join(',', request.Headers.GetValues(BackendHttp.VersionHeader)));
            return Task.FromResult(_replies.Dequeue());
        }
    }

    private sealed class NoCache : IPolicyCache
    {
        public TenantPolicy? Load() => null;

        public void Save(TenantPolicy policy)
        {
        }
    }
}
