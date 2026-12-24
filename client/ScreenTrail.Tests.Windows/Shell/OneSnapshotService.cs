using ScreenTrail.Core.Ipc;
using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Tests.Windows.Shell;

/// <summary>A service that said "recording, one second in" once, at the handshake, and nothing since.</summary>
internal sealed class OneSnapshotService : ICaptureChannel
{
    private volatile bool _disposed;

    public CaptureStateSnapshot State { get; } = new() { State = CaptureStates.Recording, SessionId = "s1", RemoteTool = "screenconnect", ElapsedMs = 1_000 };

    public bool IsConnected => !_disposed;

    public event Action<CaptureStateSnapshot>? StateChanged
    {
        add { }
        remove { }
    }

    public event Action? Disconnected
    {
        add { }
        remove { }
    }

    public Task<CommandResult> SendAsync(Func<int, IpcCommand> build, CancellationToken ct = default) =>
        Task.FromResult(new CommandResult { RequestId = 1, Ok = true });

    public Task<TReply> RequestAsync<TReply>(Func<int, IpcCommand> build, CancellationToken ct = default)
        where TReply : IpcEvent =>
        Task.FromException<TReply>(new IOException("Not under test."));

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return ValueTask.CompletedTask;
    }
}
