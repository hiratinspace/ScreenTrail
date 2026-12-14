using System.IO.Pipes;
using ScreenTrail.Core.Ipc;

namespace ScreenTrail.Tests;

/// <summary>A client verifier that lets every pipe client in, for pipe tests that are not about who may connect.</summary>
internal sealed class AnyClient : IClientVerifier
{
    public ValueTask<string?> VerifyAsync(PipeStream connection, CancellationToken ct = default) => ValueTask.FromResult<string?>(null);
}
