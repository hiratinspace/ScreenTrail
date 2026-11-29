using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ScreenTrail.Core.Update;

namespace ScreenTrail.Tests.Update;

/// <summary>
/// A signing key made for one test run, never stored anywhere: the stand-in for the release key in Azure
/// Key Vault, with the same algorithm (ECDSA P-256, SHA-256, r then s).
/// </summary>
internal sealed class TestSigner : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public TestSigner(string id = "test-key", UpdateChannel channel = UpdateChannel.Stable)
    {
        Id = id;
        Channel = channel;
    }

    public string Id { get; }

    /// <summary>The channel the trust file trusts this key for. Stable, like the test payload, unless a test says otherwise.</summary>
    public UpdateChannel Channel { get; }

    public UpdateKey Public => new(Id, Channel, _key.ExportSubjectPublicKeyInfo());

    public byte[] Sign(byte[] message) =>
        _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>The same signature in its other common encoding: an ASN.1 SEQUENCE of r and s.</summary>
    public byte[] SignDer(byte[] message) =>
        _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    public void Dispose() => _key.Dispose();
}

/// <summary>Manifests and packages built the way CI's signing job builds them, for the Mac suite.</summary>
internal static class TestManifests
{
    public static readonly Uri Feed = new("https://updates.screentrail.example/feed/");

    public const string PackageHost = "downloads.screentrail.example";

    public static readonly Version Installed = new(0, 1, 10);

    /// <summary>The bytes the test package is made of: not a setup program, which only Windows runs.</summary>
    public static readonly byte[] Package = Encoding.ASCII.GetBytes("not really a setup program, but exactly these bytes " + new string('x', 4000));

    public static string PackageSha256 => Convert.ToHexStringLower(SHA256.HashData(Package));

    public static Uri PackageUrl(string version = "0.1.20") => new($"https://{PackageHost}/screentrail/{version}/ScreenTrail-Setup.exe");

    public static UpdateTrust Trust(params UpdateKey[] keys) =>
        new(Feed, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PackageHost }, keys);

    /// <summary>The signed part, as CI writes it. Change one field with <paramref name="edit"/>.</summary>
    public static JsonObject Payload(string version = "0.1.20", Action<JsonObject>? edit = null)
    {
        var payload = new JsonObject
        {
            ["format"] = UpdateManifestReader.PayloadFormat,
            ["channel"] = "stable",
            ["architecture"] = "x64",
            ["version"] = version,
            ["minimumVersion"] = "0.1.0",
            ["package"] = new JsonObject
            {
                ["url"] = PackageUrl(version).AbsoluteUri,
                ["sha256"] = PackageSha256,
                ["size"] = Package.Length,
            },
            ["published"] = "2026-10-28T12:00:00Z",
        };
        edit?.Invoke(payload);
        return payload;
    }

    /// <summary>The envelope: format, key id, the signed bytes and the signature over exactly them.</summary>
    public static byte[] Envelope(TestSigner signer, JsonObject payload, string? keyId = null, Func<byte[], byte[]>? sign = null, string format = UpdateManifestReader.EnvelopeFormat)
    {
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(payload);
        var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
        return Envelope(bytes, (sign ?? signer.Sign)(bytes), keyId ?? signer.Id, format);
    }

    public static byte[] Envelope(byte[] signedBytes, byte[] signature, string keyId, string format = UpdateManifestReader.EnvelopeFormat) =>
        Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = format,
            ["key"] = keyId,
            ["payload"] = Convert.ToBase64String(signedBytes),
            ["signature"] = Convert.ToBase64String(signature),
        }.ToJsonString());

    public static ManifestVerdict Read(byte[] envelope, UpdateKey key, UpdateChannel channel = UpdateChannel.Stable, Version? installed = null, Version? newestSeen = null) =>
        UpdateManifestReader.Read(envelope, Trust(key), channel, "x64", installed ?? Installed, newestSeen);
}

/// <summary>
/// The far side of the egress guard: the feed and the package host, answering what each test scripts and
/// recording every request that reached it, headers, purpose and all.
/// </summary>
internal sealed class FakeFeed : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);

    /// <summary>What reached the far side, copied as it arrived (the sender disposes its request).</summary>
    public List<Seen> Requests { get; } = [];

    public List<string> Urls => [.. Requests.Select(r => r.Url)];

    public FakeFeed Answer(Uri url, byte[] body, HttpStatusCode status = HttpStatusCode.OK)
    {
        ArgumentNullException.ThrowIfNull(url);
        _answers[url.AbsoluteUri] = () => new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
        return this;
    }

    public FakeFeed Answer(Uri url, Func<HttpResponseMessage> answer)
    {
        ArgumentNullException.ThrowIfNull(url);
        _answers[url.AbsoluteUri] = answer ?? throw new ArgumentNullException(nameof(answer));
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _ = request.Options.TryGetValue(Core.Net.EgressGuard.PurposeKey, out var purpose);
        Requests.Add(new Seen(
            request.Method,
            request.RequestUri!.AbsoluteUri,
            [.. request.Headers.Select(h => h.Key)],
            request.Content is not null,
            purpose));
        return Task.FromResult(_answers.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer)
            ? answer()
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    internal sealed record Seen(HttpMethod Method, string Url, IReadOnlyList<string> Headers, bool HasBody, Core.Net.EgressPurpose Purpose);
}

/// <summary>A body that sends its first bytes and then nothing more, until the reader gives up.</summary>
internal sealed class StallingStream(byte[] first) : Stream
{
    private int _sent;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_sent < first.Length)
        {
            var n = Math.Min(buffer.Length, first.Length - _sent);
            first.AsMemory(_sent, n).CopyTo(buffer);
            _sent += n;
            return n;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
