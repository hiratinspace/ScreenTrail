using System.Globalization;
using System.Text.RegularExpressions;

namespace ScreenTrail.Tests.Accessibility;

/// <summary>
/// Which of the accessibility scanner's errors are about the screen, and which are the scanner misreading
/// what the screen told it (ST-168, ST-084). Linked into the scanner's runner, which asks this before it
/// prints an error.
///
/// One misreading is known. A row scrolled out of view says two true things to UI Automation: it is off
/// screen, and it has no clickable point, which WPF says with a point that is not a number. The scanner
/// turns that point into whole numbers, which makes it (0, 0), the top left corner of the desktop, and
/// then reports the row for being off screen with a clickable point on screen (its rule
/// ClickablePointOnScreenWPF). Whether a row is scrolled out of view when the scan runs depends on how
/// tall the text is on that machine, so the same screen passed on one machine and failed on another.
///
/// Only that exact reading is passed over: that rule, an element that says it is off screen, a clickable
/// point of exactly (0, 0), and a bounding rectangle that does not hold (0, 0), so an element really at
/// the corner is still reported. Everything else the scanner calls an error stays one.
/// </summary>
internal static partial class ScanFindings
{
    /// <summary>The scanner's rule: an element that is off screen must not have a clickable point on screen.</summary>
    public const string ClickablePointOnScreenWpf = "ClickablePointOnScreenWPF";

    /// <param name="rule">The rule's id, as the scanner names it.</param>
    /// <param name="properties">The element's properties as the scanner read them, by UI Automation name.</param>
    public static bool IsNoClickablePointReadAsTheCorner(string rule, IReadOnlyDictionary<string, string>? properties)
    {
        if (rule != ClickablePointOnScreenWpf || properties is null)
        {
            return false;
        }

        return properties.TryGetValue("IsOffscreen", out var offscreen) && offscreen == "True"
            && properties.TryGetValue("ClickablePoint", out var point) && point == "{X=0,Y=0}"
            && properties.TryGetValue("BoundingRectangle", out var rectangle) && Rectangle().Match(rectangle) is { Success: true } edges
            && !(Edge(edges, "l") <= 0 && Edge(edges, "r") > 0 && Edge(edges, "t") <= 0 && Edge(edges, "b") > 0);
    }

    private static int Edge(Match edges, string name) => int.Parse(edges.Groups[name].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\[l=(?<l>-?\d+),t=(?<t>-?\d+),r=(?<r>-?\d+),b=(?<b>-?\d+)\]$")]
    private static partial Regex Rectangle();
}
