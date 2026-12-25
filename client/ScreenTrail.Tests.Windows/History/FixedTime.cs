namespace ScreenTrail.Tests.Windows.History;

/// <summary>A clock that always reads the same moment, for the History view-model tests.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
