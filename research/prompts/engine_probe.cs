#:project ../../backend/src/ScreenTail.Api/ScreenTail.Api.csproj
#:property PublishAot=false
#:property TreatWarningsAsErrors=false
#:property NoWarn=$(NoWarn);CA1707;MSB3277

// What .NET reads and finds, for research/prompts/differential.py --check to compare with Python's re.
//
// dotnet run research/prompts/engine_probe.cs -- request.json answer.json
//
// The request holds texts and the shared patterns (name, pattern, ignore_case). The answer holds, for each
// text, DraftValidator.AsRead of it and whether DraftValidator refuses a draft whose result is the text;
// and for each pattern, compiled as the validator compiles it, every match in each text as read: its value
// and whether the first group took part. With "classes", it also answers, for each single-character
// pattern, which of the given characters it matches. For each of "read_only", it answers only AsRead.
using System.Text.Json;
using System.Text.RegularExpressions;
using ScreenTail.Api.Summarize;

var request = JsonDocument.Parse(File.ReadAllText(args[0])).RootElement;
var texts = request.GetProperty("texts").EnumerateArray().Select(t => t.GetString()!).ToList();
var read = texts.Select(DraftValidator.AsRead).ToList();
var bundle = new SummarizeBundle { SessionId = "s1", Frames = [], Transcript = [] };
var refused = texts.Select(text => DraftValidator.Check(Draft(text), bundle).Count > 0).ToList();

var matches = new Dictionary<string, List<List<object[]>>>();
var classes = new Dictionary<string, List<int>>();
var characters = request.TryGetProperty("characters", out var given)
    ? given.EnumerateArray().Select(c => c.GetString()!).ToList()
    : [];
foreach (var p in request.GetProperty("patterns").EnumerateArray())
{
    var name = p.GetProperty("name").GetString()!;
    var options = RegexOptions.CultureInvariant | (p.GetProperty("ignore_case").GetBoolean() ? RegexOptions.IgnoreCase : RegexOptions.None);
    var regex = new Regex(p.GetProperty("pattern").GetString()!, options);
    matches[name] = [.. read.Select(text => regex.Matches(text)
        .Select(m => new object[] { m.Value, m.Groups.Count > 1 && m.Groups[1].Success })
        .ToList())];
    if (characters.Count > 0)
    {
        var whole = new Regex("^(?:" + p.GetProperty("pattern").GetString()! + ")$", options);
        classes[name] = [.. characters.Select((c, i) => (c, i)).Where(x => whole.IsMatch(x.c)).Select(x => x.i)];
    }
}

var readOnly = request.TryGetProperty("read_only", out var only)
    ? only.EnumerateArray().Select(t => DraftValidator.AsRead(t.GetString()!)).ToList()
    : [];

File.WriteAllText(args[1], JsonSerializer.Serialize(new { as_read = read, refused, matches, classes, read_only = readOnly }));

static DraftJson Draft(string result) => new()
{
    Problem = "Nothing would print from the reception workstation.",
    Steps = [],
    Result = result,
    FollowUps = [],
    SuggestedTitle = "Printer offline",
    SuggestedTimeMinutes = 10,
    KbCandidate = false,
    KbReason = "A one-off.",
    Source = "cloud",
    PromptVersion = DraftValidator.PromptVersion,
};
