using Microsoft.AspNetCore.Mvc.Testing;

namespace ScreenTrail.Api.Tests;

/// <summary>Owns the derived factory so each test's handler is disposed with it.</summary>
internal sealed class WebApplicationFactoryHost(WebApplicationFactory<Program> factory) : IDisposable
{
    public WebApplicationFactory<Program> Factory { get; } = factory;

    public void Dispose() => Factory.Dispose();
}
