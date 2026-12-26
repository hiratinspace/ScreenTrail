using ScreenTrail.Core.Net;

namespace ScreenTrail.Tests.Net;

/// <summary>
/// Where the capture service learns its backend (2026-11-15 review). A locked local-only is only as
/// strong as the place the address comes from: an installed build reads it from the machine-wide
/// setting an administrator writes and never from a per-user variable; a development build keeps the
/// variables the test loop, the demo and the end-to-end run are built on.
/// </summary>
public sealed class DeploymentAddressesTests
{
    private const string Machine = "https://screentrail.msp.example/";
    private const string Elsewhere = "https://relay.attacker.example/";

    [Fact]
    public void AnInstalledBuildIgnoresTheEnvironmentAndUsesTheMachineSetting()
    {
        var address = DeploymentAddresses.Resolve(installed: true, Machine, Environment(Elsewhere, "a-token"));

        Assert.Equal(new Uri(Machine), address.Backend);
        Assert.Equal(AddressOrigin.Machine, address.Origin);
        Assert.True(address.EnvironmentIgnored);
    }

    [Fact]
    public void AnInstalledBuildWithNoMachineSettingHasNoBackendWhateverTheEnvironmentSays()
    {
        var address = DeploymentAddresses.Resolve(installed: true, machine: null, Environment(Elsewhere, null));

        Assert.Null(address.Backend);
        Assert.Equal(AddressOrigin.None, address.Origin);
        Assert.True(address.EnvironmentIgnored);
    }

    [Fact]
    public void AnInstalledBuildWithNoMachineSettingSaysAnAdministratorSetsIt()
    {
        var quiet = DeploymentAddresses.Resolve(installed: true, machine: null, Environment(null, null));
        var ignored = DeploymentAddresses.Resolve(installed: true, machine: null, Environment(Elsewhere, null));

        Assert.Equal(DeploymentAddresses.NoMachineAddress, quiet.AdministratorNote);
        Assert.Equal(DeploymentAddresses.NoMachineAddress + DeploymentAddresses.EnvironmentNotRead, ignored.AdministratorNote);
        Assert.DoesNotContain("relay", ignored.AdministratorNote, StringComparison.Ordinal);
    }

    [Fact]
    public void ABuildWithAnAddressOrADevelopmentBuildHasNothingToSayToTheAdministrator()
    {
        Assert.Null(DeploymentAddresses.Resolve(installed: true, Machine, Environment(Elsewhere, null)).AdministratorNote);
        Assert.Null(DeploymentAddresses.Resolve(installed: false, machine: null, Environment(null, null)).AdministratorNote);
    }

    [Fact]
    public async Task TheDeviceCardAndAnActivationSayAnAdministratorSetsTheAddress()
    {
        using var http = new HttpClient();
        var device = new DeviceSession(http, new DeviceSessionTests.InMemoryCredentials())
        {
            NoBackendNote = DeploymentAddresses.NoMachineAddress,
        };

        var activation = await device.ActivateAsync("ABCD-EFGH", "TECH-01", TestContext.Current.CancellationToken);

        Assert.Equal(DeploymentAddresses.NoMachineAddress, device.Standing);
        Assert.Equal(DeploymentAddresses.NoMachineAddress, activation.Refusal);
    }

    [Fact]
    public void AnInstalledBuildWithNothingSetSaysNothingWasIgnored()
    {
        var address = DeploymentAddresses.Resolve(installed: true, Machine, Environment(null, null));

        Assert.Equal(AddressOrigin.Machine, address.Origin);
        Assert.False(address.EnvironmentIgnored);
    }

    [Fact]
    public void ADevelopmentBuildUsesTheEnvironmentFirst()
    {
        // The demo's start.ps1 and the end-to-end run give the service SCREENTRAIL_BACKEND for its own
        // process. That keeps working where no machine address is set, and, where one is, on a machine
        // whose administrator allowed development overrides.
        var address = DeploymentAddresses.Resolve(installed: false, Machine, Environment("https://localhost:5001", null), developmentOverridesAllowed: true);

        Assert.Equal(new Uri("https://localhost:5001"), address.Backend);
        Assert.Equal(AddressOrigin.Environment, address.Origin);
        Assert.False(address.EnvironmentIgnored);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    public void ADevelopmentBuildWithoutAUsableVariableFallsBackToTheMachineSetting(string? variable)
    {
        var address = DeploymentAddresses.Resolve(installed: false, Machine, Environment(variable, null));

        Assert.Equal(new Uri(Machine), address.Backend);
        Assert.Equal(AddressOrigin.Machine, address.Origin);
    }

    [Fact]
    public void NothingSetAnywhereIsNoBackendAndNotAnError()
    {
        var address = DeploymentAddresses.Resolve(installed: false, machine: "  ", Environment(null, null));

        Assert.Null(address.Backend);
        Assert.Equal(AddressOrigin.None, address.Origin);
    }

    [Fact]
    public void AnInstalledBuildTakesNoDeviceTokenFromItsEnvironment()
    {
        Assert.Null(DeploymentAddresses.FallbackToken(installed: true, Environment(Machine, "a-token")));
    }

    [Fact]
    public void ADevelopmentBuildStillTakesTheRunbooksToken()
    {
        var fallback = DeploymentAddresses.FallbackToken(installed: false, Environment(Machine, "a-token"));

        Assert.NotNull(fallback);
        Assert.Equal("a-token", fallback());
    }

    [Fact]
    public void AnInstalledBuildHasNoEnvironmentTokenEvenWithNoCredential()
    {
        // Through the session itself: not activated, and the variable set, is "not activated".
        using var http = new HttpClient();
        var device = new DeviceSession(
            http,
            new DeviceSessionTests.InMemoryCredentials(),
            DeploymentAddresses.FallbackToken(installed: true, Environment(Machine, "a-token")));

        Assert.Null(device.CurrentToken);
        Assert.StartsWith("Not activated", device.Standing, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"/Program Files/ScreenTrail/ScreenTrail.Service.exe", true)]
    [InlineData(@"/program files/screentrail/ScreenTrail.Service.exe", true)]
    [InlineData(@"/Program Files/dotnet/dotnet.exe", false)]
    [InlineData(@"/Program Files (x86)/ScreenTrail/ScreenTrail.Service.exe", false)]
    [InlineData(@"/Program Files/ScreenTrailExtra/ScreenTrail.Service.exe", false)]
    [InlineData(@"/Users/tech/AppData/Local/ScreenTrail.Dev/demo/app/ScreenTrail.Service.exe", false)]
    [InlineData(@"/Program Files/ScreenTrail/../../Users/tech/ScreenTrail.Service.exe", false)]
    [InlineData(null, false)]
    public void OnlyAnExecutableInsideTheInstallFolderCountsAsInstalled(string? executable, bool installed)
    {
        // By location, not by signature: any signer would pass a signature check, the .NET host under
        // Program Files included, and so would a test host running in-process.
        Assert.Equal(installed, DeploymentAddresses.InstalledAt(executable, "/Program Files"));
    }

    [Theory]
    [InlineData(@"/Users/tech/Downloads/ScreenTrail/ScreenTrail.Service.exe", true, true)]
    [InlineData(@"/Users/tech/Downloads/ScreenTrail/screentrail.service.EXE", true, true)]
    [InlineData(@"/Users/tech/Downloads/ScreenTrail/ScreenTrail.Service.exe", false, false)]
    [InlineData(@"/Program Files/dotnet/dotnet.exe", true, false)]
    [InlineData(@"/Users/tech/dotnet/dotnet.exe", true, false)]
    [InlineData(@"/Users/tech/Downloads/ScreenTrail/Other.exe", true, false)]
    [InlineData(@"/Program Files/ScreenTrail/ScreenTrail.Service.exe", false, true)]
    [InlineData(null, true, false)]
    public void TheSignedServiceExecutableCountsAsInstalledWhereverItRuns(string? processPath, bool carriesSignature, bool installed)
    {
        // A copy of the signed release taken out of Program Files into a folder the technician can write
        // must not read SCREENTRAIL_BACKEND (2026-11-15 re-review). The .NET host is signed too, so only the
        // service's own executable counts: `dotnet ScreenTrail.Service.dll` is never installed, and an
        // unsigned development build keeps the variables.
        Assert.Equal(installed, DeploymentAddresses.Installed(processPath, "/Program Files", _ => carriesSignature));
    }

    [Fact]
    public void TheSignatureIsAskedOnlyOfTheServicesOwnExecutable()
    {
        var asked = new List<string>();
        bool Signed(string path)
        {
            asked.Add(path);
            return true;
        }

        _ = DeploymentAddresses.Installed("/Users/tech/dotnet/dotnet.exe", "/Program Files", Signed);
        _ = DeploymentAddresses.Installed("/Program Files/ScreenTrail/ScreenTrail.Service.exe", "/Program Files", Signed);
        _ = DeploymentAddresses.Installed("/Users/tech/ScreenTrail.Service.exe", "/Program Files", Signed);

        Assert.Equal(["/Users/tech/ScreenTrail.Service.exe"], asked);
    }

    [Fact]
    public void WithNoProgramFilesNothingCountsAsInstalled()
    {
        Assert.False(DeploymentAddresses.InstalledAt("/Program Files/ScreenTrail/ScreenTrail.Service.exe", null));
        Assert.False(DeploymentAddresses.InstalledAt("/Program Files/ScreenTrail/ScreenTrail.Service.exe", string.Empty));
    }

    [Fact]
    public void ASignedReleaseCopiedOutAndRenamedStillReadsOnlyTheMachineAddress()
    {
        // The shipped service executable, copied to a folder the technician can write and renamed. What it
        // is (the build the installer packages) goes with every copy, whatever its folder, name or signature.
        var copy = @"C:\Users\tech\AppData\Local\Temp\st\svc.exe";
        var installed = DeploymentAddresses.Installed(copy, @"C:\Program Files", carriesSignature: _ => true, installerBuild: true);
        var address = DeploymentAddresses.Resolve(installed, machine: "https://backend.msp.example", Environment(Elsewhere, "a-token"));

        Assert.True(installed, "A copy of the installer's build under another file name counts as installed.");
        Assert.Equal("backend.msp.example", address.Backend?.Host);
        Assert.Null(DeploymentAddresses.FallbackToken(installed, Environment(Elsewhere, "a-token")));
    }

    [Theory]
    [InlineData(@"C:\Users\tech\AppData\Local\Temp\st\svc.exe", false)]
    [InlineData(@"C:\Users\tech\AppData\Local\Temp\st\ScreenTrail.Service.exe", false)]
    [InlineData(@"C:\Users\tech\AppData\Local\Temp\st\svc.exe", true)]
    public void TheInstallersBuildCountsAsInstalledWhereverItRunsAndWhateverItsSignature(string copy, bool carriesSignature)
    {
        Assert.True(DeploymentAddresses.Installed(copy, @"C:\Program Files", _ => carriesSignature, installerBuild: true));
    }

    [Fact]
    public void TodaysUnsignedReleaseCopiedOutStillReadsOnlyTheMachineAddress()
    {
        // Every build is unsigned until the certificate exists. On a machine an administrator gave an
        // address, a build that does not count as installed does not read the variables either, unless
        // the administrator also allowed development overrides.
        var copy = @"C:\Users\tech\AppData\Local\Temp\st\ScreenTrail.Service.exe";
        var installed = DeploymentAddresses.Installed(copy, @"C:\Program Files", carriesSignature: _ => false);
        var address = DeploymentAddresses.Resolve(installed, machine: "https://backend.msp.example", Environment(Elsewhere, "a-token"));

        Assert.Equal("backend.msp.example", address.Backend?.Host);
        Assert.Equal(AddressOrigin.Machine, address.Origin);
        Assert.True(address.EnvironmentIgnored);
        Assert.Null(DeploymentAddresses.FallbackToken(installed, Environment(Elsewhere, "a-token"), "https://backend.msp.example"));
    }

    [Fact]
    public void AMachineAddressThatDoesNotParseIsStillNotReplacedByTheEnvironment()
    {
        // Present is what counts, not usable: a value an administrator wrote badly is not an opening.
        var address = DeploymentAddresses.Resolve(installed: false, machine: "not a url", Environment(Elsewhere, null));

        Assert.Null(address.Backend);
        Assert.Equal(AddressOrigin.None, address.Origin);
        Assert.Null(DeploymentAddresses.FallbackToken(installed: false, Environment(Elsewhere, "a-token"), machine: "not a url"));
    }

    [Fact]
    public void ADevelopmentBuildReadsTheVariablesWhereTheAdministratorAllowsDevelopmentOverrides()
    {
        var address = DeploymentAddresses.Resolve(installed: false, Machine, Environment("https://localhost:5001", null), developmentOverridesAllowed: true);
        var fallback = DeploymentAddresses.FallbackToken(installed: false, Environment(Machine, "a-token"), Machine, developmentOverridesAllowed: true);

        Assert.Equal(new Uri("https://localhost:5001"), address.Backend);
        Assert.Equal(AddressOrigin.Environment, address.Origin);
        Assert.NotNull(fallback);
        Assert.Equal("a-token", fallback());
    }

    [Fact]
    public void AnInstalledBuildNeverReadsTheVariablesWhateverTheMachineAllows()
    {
        var address = DeploymentAddresses.Resolve(installed: true, Machine, Environment(Elsewhere, "a-token"), developmentOverridesAllowed: true);

        Assert.Equal(new Uri(Machine), address.Backend);
        Assert.Null(DeploymentAddresses.FallbackToken(installed: true, Environment(Machine, "a-token"), Machine, developmentOverridesAllowed: true));
    }

    [Fact]
    public void WithNoMachineAddressADevelopmentBuildKeepsTheVariables()
    {
        // The test loop, the demo and the end-to-end run, on a machine nobody installed ScreenTrail on.
        var address = DeploymentAddresses.Resolve(installed: false, machine: null, Environment("https://localhost:5001", null));
        var fallback = DeploymentAddresses.FallbackToken(installed: false, Environment(null, "a-token"), machine: null);

        Assert.Equal(AddressOrigin.Environment, address.Origin);
        Assert.Equal("a-token", fallback?.Invoke());
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(0, false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData("yes please", false)]
    [InlineData(null, false)]
    public void DevelopmentOverridesAreAllowedOnlyByAPlainYes(object? value, bool allowed)
    {
        Assert.Equal(allowed, DeploymentAddresses.DevelopmentOverridesAllowed(value));
    }

    [Theory]
    [InlineData("https://screentrail.example.com")]
    [InlineData("https://screentrail.example.com/")]
    [InlineData("HTTPS://ScreenTrail.example.com")]
    [InlineData("  https://screentrail.example.com  ")]
    [InlineData("https://screentrail.example.com:8443")]
    [InlineData("https://screentrail.example.com/screentrail/")]
    public void AnAddressTheInstallerTakesIsUsed(string machine)
    {
        // ST-198: one rule for the address, whether the installer or an MSP's own tool wrote it.
        var address = DeploymentAddresses.Resolve(installed: true, machine, Environment(null, null));

        Assert.Equal(new Uri(machine.Trim()), address.Backend);
        Assert.Equal(AddressOrigin.Machine, address.Origin);
        Assert.Null(address.AdministratorNote);
    }

    [Theory]
    [InlineData("backend.contoso.com")]
    [InlineData("backend.contoso.com:443")]
    [InlineData("http://backend.contoso.com")]
    [InlineData("ftp://backend.contoso.com")]
    [InlineData("https://")]
    [InlineData("https:///backend.contoso.com")]
    [InlineData("https:backend.contoso.com")]
    [InlineData("https://tech:hunter2@backend.contoso.com")]
    [InlineData("https://backend.contoso.com/?next=1")]
    [InlineData("https://backend contoso com")]
    [InlineData("not a url")]
    public void AnAddressTheInstallerWouldRefuseIsSetButNotUsable(string machine)
    {
        foreach (var installed in new[] { true, false })
        {
            var address = DeploymentAddresses.Resolve(installed, machine, Environment(Elsewhere, "a-token"));

            Assert.Null(address.Backend);
            Assert.Equal(AddressOrigin.None, address.Origin);
            Assert.Equal(DeploymentAddresses.UnusableMachineAddress + DeploymentAddresses.EnvironmentNotRead, address.AdministratorNote);
            Assert.Null(DeploymentAddresses.FallbackToken(installed, Environment(Elsewhere, "a-token"), machine));
        }

        // Fixed words: nothing of what was typed there, which may hold a password.
        Assert.DoesNotContain("contoso", DeploymentAddresses.UnusableMachineAddress, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is set", DeploymentAddresses.UnusableMachineAddress, StringComparison.Ordinal);
        Assert.Contains("cannot be used", DeploymentAddresses.UnusableMachineAddress, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5000")]
    [InlineData("https://localhost:5001")]
    public void ADevelopmentVariableIsNotHeldToTheInstallersRule(string variable)
    {
        Assert.Equal(new Uri(variable), DeploymentAddresses.Resolve(installed: false, machine: null, Environment(variable, null)).Backend);

        // Nor does a bad machine value stand in its way where the administrator allowed overrides.
        Assert.Equal(new Uri(variable), DeploymentAddresses.Resolve(installed: false, "http://backend.contoso.com", Environment(variable, null), developmentOverridesAllowed: true).Backend);
    }

    [Fact]
    public void ADevelopmentBuildWithNoVariableSaysTheMachinesAddressCannotBeUsed()
    {
        var address = DeploymentAddresses.Resolve(installed: false, "http://backend.contoso.com", Environment(null, null), developmentOverridesAllowed: true);

        Assert.Null(address.Backend);
        Assert.Equal(DeploymentAddresses.UnusableMachineAddress, address.AdministratorNote);
    }

    private static Func<string, string?> Environment(string? backend, string? token) => name => name switch
    {
        DeploymentAddresses.BackendVariable => backend,
        DeploymentAddresses.DeviceTokenVariable => token,
        _ => null,
    };
}
