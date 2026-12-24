using System.Net;
using System.Text;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Outbox;
using ScreenTrail.Tests.Sessions;

namespace ScreenTrail.Tests.Net;

/// <summary>ST-171: a paused organization is said in one sentence, and the PC keeps its enrolment and its drafts.</summary>
public sealed class TenantPausedTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly Uri Backend = new("https://api.screentrail.example/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APausedSignInKeepsTheEnrolmentAndTheNextOneItAcceptsCarriesOn()
    {
        var credential = new DeviceCredential("refresh-1", "Acme IT", Guid.NewGuid(), T0);
        var credentials = new DeviceSessionTests.InMemoryCredentials(credential);
        var time = new ManualTime(T0);
        using var http = Http(Paused(), Answer(HttpStatusCode.OK, """{"accessToken":"access-2","expiresAt":"2027-01-02T10:00:00Z"}"""));
        var device = new DeviceSession(http, credentials, time: time);

        var refused = await device.SignInAsync(EgressPurpose.Publish, Ct);
        time.Advance(TimeSpan.FromDays(9));

        Assert.Equal((TenantPaused.Sentence, TenantPaused.Sentence, false), (refused.Refusal, device.Standing, device.Revoked));
        Assert.Equal(credential, credentials.Load());

        Assert.True(await device.RefreshAsync(Ct));
        Assert.Equal("Activated with Acme IT.", device.Standing);
    }

    [Fact]
    public async Task APlain403IsStillARevocation()
    {
        var credentials = new DeviceSessionTests.InMemoryCredentials(new DeviceCredential("refresh-1", "Acme IT", Guid.NewGuid(), T0));
        using var http = Http(Answer(HttpStatusCode.Forbidden, "{}"));
        var device = new DeviceSession(http, credentials, time: new ManualTime(T0));

        _ = await device.RefreshAsync(Ct);

        Assert.True(device.Revoked);
        Assert.Equal(DeviceSession.RevokedStanding, device.Standing);
    }

    [Fact]
    public async Task ATicketSearchSaysItAndAWaitingMetricIsKept()
    {
        using var search = Http(Paused());
        using var metric = Http(Paused());
        var item = new OutboxItem("o1", "s1", OutboxKind.Metric, "metric:s1", "{}", OutboxState.Pending, 0, T0, T0, null, null, null);

        Assert.Equal(TenantPaused.Sentence, (await new PsaGateway(search, () => "token").SearchTicketsAsync("printer", Ct)).Refusal);
        var outcome = await new MetricsSender(metric, () => "token").SendAsync(item, Ct);
        Assert.Equal((OutboxState.Pending, true), (outcome.State, outcome.NothingSent));
    }

    [Fact]
    public void TheBackendWritesTheCodeAndTheSentenceThisClientReads()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "client", "ScreenTrail.sln")))
        {
            directory = directory.Parent;
        }

        var backend = File.ReadAllText(Path.Combine(directory!.FullName, "backend", "src", "ScreenTrail.Api", "Auth", "TenantPaused.cs"));

        Assert.Contains($"Code = \"{TenantPaused.Code}\"", backend, StringComparison.Ordinal);
        Assert.Contains($"Message = \"{TenantPaused.Sentence}\"", backend, StringComparison.Ordinal);
    }

    internal static HttpResponseMessage Paused() =>
        Answer(HttpStatusCode.Forbidden, """{"error":"tenant_suspended","message":"text from the backend","status":"tenant_suspended","reason":"text from the backend"}""");

    private static HttpClient Http(params HttpResponseMessage[] replies) => BackendHttp.Create(new Scripted(replies), Backend, "0.1.1");

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Scripted(HttpResponseMessage[] replies) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _replies = new(replies);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(_replies.Dequeue());
    }
}
