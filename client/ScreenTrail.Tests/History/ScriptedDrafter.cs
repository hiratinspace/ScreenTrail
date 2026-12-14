using ScreenTrail.Core.Sessions;

namespace ScreenTrail.Tests.History;

/// <summary>Drafts as told, and can do something to the store while it is drafting.</summary>
internal sealed class ScriptedDrafter : IDrafter
{
    public DraftOutcome Outcome { get; set; } = DraftOutcome.Failure("not drafted");

    public Func<string, Task<bool>>? Drafting { get; set; }

    public async Task<DraftOutcome> DraftAsync(string sessionId, CancellationToken ct = default)
    {
        if (Drafting is { } drafting)
        {
            _ = await drafting(sessionId);
        }

        return Outcome;
    }
}
