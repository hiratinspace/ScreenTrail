using System.Runtime.CompilerServices;

namespace ScreenTrail.Api.Tests;

/// <summary>
/// What every host in this test process starts with. A host watches its settings files for changes
/// unless told not to, one watcher per host, and this suite builds many hundreds of hosts in one process:
/// on macOS a host then waits minutes for a watcher, and the factory gives up on it. No test changes a
/// settings file under a running host, so no host here watches for it.
/// </summary>
internal static class TestProcess
{
    [ModuleInitializer]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255:The 'ModuleInitializer' attribute should not be used in libraries", Justification = "A test assembly: this is the one place that runs before any host is built.")]
    internal static void BeforeAnyHost() => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
