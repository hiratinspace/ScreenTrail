namespace ScreenTrail.Tests.Ipc;

/// <summary>
/// How long a test waits to connect to a pipe server it has just started. The client's own two seconds is
/// a promise to a technician looking at a window; a busy build machine can take longer to run the server's
/// first accept, and that says nothing about the code under test.
/// </summary>
internal static class PipeWait
{
    public static readonly TimeSpan ForAServerJustStarted = TimeSpan.FromSeconds(60);
}
