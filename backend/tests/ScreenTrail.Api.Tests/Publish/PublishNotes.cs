using ScreenTrail.Api.Summarize;

namespace ScreenTrail.Api.Tests.Publish;

/// <summary>Drafted notes for the dental printer ticket that more than one test class publishes or formats; each call makes a new one.</summary>
internal static class PublishNotes
{
    /// <summary>The spooler was found stopped; a knowledge base candidate because it recurs.</summary>
    public static DraftJson Recurring() => new()
    {
        Problem = "Printer offline in reception.",
        Steps = [new DraftStepJson { Text = "Checked the spooler service; it was stopped.", Confidence = "high" }],
        Result = "Printing works again.",
        FollowUps = [],
        SuggestedTitle = "Printer offline: Acme Dental",
        SuggestedTimeMinutes = 23,
        KbCandidate = true,
        KbReason = "Recurring",
        Source = "cloud",
        PromptVersion = "note_v2",
    };

    /// <summary>The spooler was restarted; not a knowledge base candidate.</summary>
    public static DraftJson OneOff() => new()
    {
        Problem = "Printer offline in reception.",
        Steps = [new DraftStepJson { Text = "Restarted the spooler.", Confidence = "high", FrameRefs = [] }],
        Result = "Printing works again.",
        FollowUps = [],
        SuggestedTitle = "Printer offline",
        SuggestedTimeMinutes = 23,
        KbCandidate = false,
        KbReason = "One-off fix",
        Source = "cloud",
        PromptVersion = "note_v2",
    };
}
