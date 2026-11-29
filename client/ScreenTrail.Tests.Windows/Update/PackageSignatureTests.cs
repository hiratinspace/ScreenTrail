using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using ScreenTrail.Core.Net;
using ScreenTrail.Core.Update;
using ScreenTrail.Platform.Ipc;
using ScreenTrail.Service.Update;

namespace ScreenTrail.Tests.Windows.Update;

/// <summary>
/// ST-113 on Windows: the publisher read by WinVerifyTrust through an open handle, on files Windows
/// really signs; the package write-locked while the setup program would run; the setup program by its
/// full path; an update reached through a junction refused; and
/// the download folder's own permissions. No ScreenTrail build is signed yet, so the signed sample is the
/// SDK's own dotnet.exe, which Microsoft signs with a timestamp the way ScreenTrail's release will be.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PackageSignatureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "screentrail-tests", Guid.NewGuid().ToString("N"));

    public static bool OnWindows => OperatingSystem.IsWindows();

    private static string Dotnet => Path.Combine(
        Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
        "dotnet.exe");

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public void ASignedTimestampedFileHasAPublisherReadThroughItsHandle()
    {
        Assert.True(File.Exists(Dotnet), "dotnet.exe is where the SDK puts it");
        using var file = new FileStream(Dotnet, FileMode.Open, FileAccess.Read, FileShare.Read);

        var publisher = new PackageSignature().Read(Dotnet, file.SafeFileHandle);

        Assert.NotNull(publisher);
        Assert.Contains("O=Microsoft Corporation", publisher.Subject, StringComparison.Ordinal);
        Assert.True(publisher.Timestamped, "Microsoft timestamps its signatures; the reader must see that");
        Assert.Matches("^[0-9A-F]{40}$", publisher.Thumbprint);
        Assert.Null(PublisherIdentity.Mismatch(publisher, publisher));
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public void WithoutAnIdentityValidationTwoFilesAreOnePublisherOnlyUnderOneKey()
    {
        // The host resolver and the muxer are signed separately, sometimes on different days. Microsoft's
        // certificates carry no Artifact Signing identity-validation usage, so the subject alone does not
        // decide: they compare as one publisher exactly when the same key signed both. (A ScreenTrail
        // release carries that usage, and its rotating leaves compare by it; the Mac suite holds that.)
        var fxr = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Dotnet)!, "host", "fxr"), "hostfxr.dll", SearchOption.AllDirectories).First();
        var muxer = Authenticode.Publisher(Dotnet);
        var resolver = Authenticode.Publisher(fxr);

        Assert.NotNull(muxer);
        Assert.NotNull(resolver);
        Assert.Matches("^[0-9a-f]{64}$", muxer.PublicKeySha256);
        Assert.Matches("^[0-9a-f]{64}$", resolver.PublicKeySha256);
        var expected = muxer.Subject == resolver.Subject
            && (muxer.ValidationOids.Count > 0
                ? muxer.ValidationOids.SetEquals(resolver.ValidationOids)
                : muxer.PublicKeySha256 == resolver.PublicKeySha256);
        Assert.Equal(expected, PublisherIdentity.Mismatch(muxer, resolver) is null);
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public void ATamperedCopyAndAnUnsignedFileHaveNoPublisher()
    {
        Directory.CreateDirectory(_dir);
        var tampered = Path.Combine(_dir, "dotnet-tampered.exe");
        var bytes = File.ReadAllBytes(Dotnet);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(tampered, bytes);
        var unsigned = typeof(PackageSignatureTests).Assembly.Location;

        Assert.Null(Authenticode.Publisher(tampered));
        Assert.Null(Authenticode.Publisher(unsigned));
        Assert.NotNull(PublisherIdentity.Mismatch(Authenticode.Publisher(Dotnet), Authenticode.Publisher(tampered)));
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public void TheRunningProcessIsReadTheSameWay()
    {
        // Run as `dotnet <dll>`, the process is Microsoft's signed dotnet.exe; run through the test's own
        // unsigned apphost, it is a build nobody signed, which reads as no publisher at all.
        var running = PackageSignature.Running();

        if (string.Equals(Path.GetFileName(Environment.ProcessPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            Assert.NotNull(running);
            Assert.Contains("O=Microsoft Corporation", running.Subject, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(running);
        }
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public async Task TheVerifiedSetupProgramIsStartedByItsFullPathWithTheReviewedSwitches()
    {
        // DEC-05: the update is the setup program itself, started by its full path with an argument list
        // and no shell; a path that is not fully qualified is never handed to Windows to resolve.
        Assert.Equal(["/passive", "/norestart"], SetupLauncher.Arguments);
        await Assert.ThrowsAsync<ArgumentException>(() => new SetupLauncher().RunAsync(@"ScreenTrail-Setup-0.1.20.exe", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => new SetupLauncher().RunAsync(@"x\ScreenTrail-Setup-0.1.20.exe", TestContext.Current.CancellationToken));
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public void TheDownloadFolderIsTheTechniciansSystemsAndAdministratorsOnly()
    {
        var folder = new WindowsUpdateFolder(Path.Combine(_dir, "Updates"));

        folder.Prepare();
        folder.Prepare();

        var security = new DirectoryInfo(folder.Path).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "inheritance from the profile is cut");
        var who = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(r => r.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            new[] { WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18", "S-1-5-32-544" }.Order(StringComparer.Ordinal),
            who);
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public void AFolderThatAlreadyExistsIsGivenTheSamePermissions()
    {
        // 2026-10-29 review: a folder made by anything else first (an older build, a plain
        // CreateDirectory) kept the profile's inherited permissions. Prepare applies them either way.
        var path = Path.Combine(_dir, "Updates");
        Directory.CreateDirectory(path);
        Assert.False(new DirectoryInfo(path).GetAccessControl().AreAccessRulesProtected);

        new WindowsUpdateFolder(path).Prepare();

        AssertOwnersOnly(path);
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public async Task WhileWindowsInstallerRunsThePackageCannotBeChangedMovedOrDeleted()
    {
        // The claim the installer rests on: the file it checked is the file Windows Installer opens. The
        // launcher here tries what anything running as the technician could try, while the real installer
        // holds its handle.
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var package = Encoding.ASCII.GetBytes(new string('m', 8192));
        var trust = new UpdateTrust(new Uri("https://updates.screentrail.example/feed/"), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "downloads.screentrail.example" }, [new UpdateKey("k", UpdateChannel.Stable, signer.ExportSubjectPublicKeyInfo())]);
        var feed = new Feed(Manifest(signer, package), package);
        var updatesFolder = Path.Combine(_dir, "Updates");
        using var updates = new UpdateService(
            new HttpClient(new EgressGuard(new EgressPolicy(ClientEgress.Settings(null, trust)), feed)),
            trust,
            new Version(0, 1, 10),
            new WindowsUpdateFolder(updatesFolder),
            () => new UpdatePolicy(UpdateChannel.Stable, false, TimeSpan.FromHours(24), false),
            () => false,
            signedBuild: true);
        Assert.Equal(UpdateState.Ready, (await updates.CheckAsync(TestContext.Current.CancellationToken)).State);
        AssertOwnersOnly(updatesFolder);
        var dotnet = Authenticode.Publisher(Dotnet);
        var launcher = new Probing(updatesFolder);
        var installer = new UpdateInstaller(updates, new SamePublisher(dotnet), launcher, new WindowsPackagePlace(), dotnet, _ => Task.FromResult<IDisposable?>(new Nothing()));

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);
        await installer.Finished;

        Assert.True(answer.Ok, answer.Refusal);
        Assert.Equal(["write refused", "rename refused", "delete refused", "folder rename refused", "read allowed"], launcher.Seen);
    }

    [Fact(SkipUnless = nameof(OnWindows), Skip = "Needs Windows")]
    public async Task AnUpdateReachedThroughAJunctionIsNotStarted()
    {
        // Review finding C-03: the data folder replaced by a junction, so the package's path could be
        // re-pointed between the check and the start. Install refuses and starts nothing.
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var package = Encoding.ASCII.GetBytes(new string('m', 8192));
        var trust = new UpdateTrust(new Uri("https://updates.screentrail.example/feed/"), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "downloads.screentrail.example" }, [new UpdateKey("k", UpdateChannel.Stable, signer.ExportSubjectPublicKeyInfo())]);
        var real = Path.Combine(_dir, "real");
        Directory.CreateDirectory(real);
        var data = Path.Combine(_dir, "data");
        await JunctionAsync(data, real);
        Assert.True(new DirectoryInfo(data).Attributes.HasFlag(FileAttributes.ReparsePoint), "the data folder is a junction");
        using var updates = new UpdateService(
            new HttpClient(new EgressGuard(new EgressPolicy(ClientEgress.Settings(null, trust)), new Feed(Manifest(signer, package), package))),
            trust,
            new Version(0, 1, 10),
            new WindowsUpdateFolder(Path.Combine(data, "Updates")),
            () => new UpdatePolicy(UpdateChannel.Stable, false, TimeSpan.FromHours(24), false),
            () => false,
            signedBuild: true);
        Assert.Equal(UpdateState.Ready, (await updates.CheckAsync(TestContext.Current.CancellationToken)).State);
        var dotnet = Authenticode.Publisher(Dotnet);
        var launcher = new Counting();
        var installer = new UpdateInstaller(updates, new SamePublisher(dotnet), launcher, new WindowsPackagePlace(), dotnet, _ => Task.FromResult<IDisposable?>(new Nothing()));

        var answer = await installer.InstallAsync(TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Equal(0, launcher.Starts);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            // A junction is removed on its own first, never through it. .NET's recursive delete unmounts a
            // junction it meets with DeleteVolumeMountPoint, which a junction to a plain folder refuses
            // ("The parameter is incorrect" as an administrator, "Access denied" as a standard user), so it
            // threw here although the junction test had passed. What the product made is then deleted with
            // the test user's own rights and nothing else: the update folder's owners-only permissions give
            // the technician full control, and a folder they could not delete would fail here, not be hidden.
            RemoveLinks(new DirectoryInfo(_dir));
            Directory.Delete(_dir, recursive: true);
        }
    }

    /// <summary>Deletes every junction or link below the folder as the link itself (RemoveDirectory), without entering it.</summary>
    private static void RemoveLinks(DirectoryInfo folder)
    {
        foreach (var child in folder.EnumerateDirectories())
        {
            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                child.Delete();
            }
            else
            {
                RemoveLinks(child);
            }
        }
    }

    private static void AssertOwnersOnly(string path)
    {
        var security = new DirectoryInfo(path).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "inheritance from the profile is cut");
        var who = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(r => r.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            new[] { WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18", "S-1-5-32-544" }.Order(StringComparer.Ordinal),
            who);
    }

    private static byte[] Manifest(ECDsa signer, byte[] package)
    {
        var payload = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = UpdateManifestReader.PayloadFormat,
            ["channel"] = "stable",
            ["architecture"] = "x64",
            ["version"] = "0.1.20",
            ["minimumVersion"] = "0.1.0",
            ["package"] = new JsonObject
            {
                ["url"] = "https://downloads.screentrail.example/0.1.20/ScreenTrail.msi",
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(package)),
                ["size"] = package.Length,
            },
            ["published"] = "2026-10-28T12:00:00Z",
        }.ToJsonString());
        return Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = UpdateManifestReader.EnvelopeFormat,
            ["key"] = "k",
            ["payload"] = Convert.ToBase64String(payload),
            ["signature"] = Convert.ToBase64String(signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        }.ToJsonString());
    }

    private sealed class Feed(byte[] manifest, byte[] package) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(request.RequestUri!.Host.StartsWith("updates", StringComparison.Ordinal) ? manifest : package),
            });
    }

    private sealed class SamePublisher(PublisherIdentity? identity) : IPackagePublisher
    {
        public PublisherIdentity? Read(string path, SafeFileHandle file) => identity;
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private static async Task JunctionAsync(string link, string target)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in (string[])["/c", "mklink", "/J", link, target])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(0, process.ExitCode);
    }

    private sealed class Counting : IInstallerLauncher
    {
        public int Starts { get; private set; }

        public Task<int> RunAsync(string package, CancellationToken ct = default)
        {
            Starts++;
            return Task.FromResult(1602);
        }
    }

    private sealed class Probing(string folder) : IInstallerLauncher
    {
        public List<string> Seen { get; } = [];

        public Task<int> RunAsync(string package, CancellationToken ct = default)
        {
            Seen.Add(Try(() => new FileStream(package, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose(), "write"));
            Seen.Add(Try(() => File.Move(package, package + ".moved"), "rename"));
            Seen.Add(Try(() => File.Delete(package), "delete"));
            Seen.Add(Try(() => Directory.Move(folder, folder + "-moved"), "folder rename"));
            using (var read = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                Seen.Add(read.ReadByte() >= 0 ? "read allowed" : "read empty");
            }

            return Task.FromResult(1602);
        }

        private static string Try(Action action, string what)
        {
            try
            {
                action();
                return what + " allowed";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return what + " refused";
            }
        }
    }
}
