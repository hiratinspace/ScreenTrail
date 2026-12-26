namespace ScreenTrail.Tests.Accessibility;

/// <summary>
/// ST-168: the one scanner error that is the scanner's own misreading, and nothing wider. The property
/// texts are the ones the scanner printed for the review timeline's third transcript row on the virtual
/// test machine.
/// </summary>
public sealed class ScanFindingsTests
{
    private static Dictionary<string, string> Row(string offscreen = "True", string? point = "{X=0,Y=0}", string? rectangle = "[l=273,t=692,r=959,b=728]")
    {
        var properties = new Dictionary<string, string> { ["ControlType"] = "ListItem(50007)", ["IsOffscreen"] = offscreen, ["IsKeyboardFocusable"] = "True" };
        if (point is not null)
        {
            properties["ClickablePoint"] = point;
        }

        if (rectangle is not null)
        {
            properties["BoundingRectangle"] = rectangle;
        }

        return properties;
    }

    [Fact]
    public void ARowOffScreenWithNoClickablePointReadAsTheCornerIsTheScannersMisreading() =>
        Assert.True(ScanFindings.IsNoClickablePointReadAsTheCorner(ScanFindings.ClickablePointOnScreenWpf, Row()));

    [Fact]
    public void AnElementOffScreenWithARealClickablePointIsStillAnError() =>
        Assert.False(ScanFindings.IsNoClickablePointReadAsTheCorner(ScanFindings.ClickablePointOnScreenWpf, Row(point: "{X=616,Y=710}")));

    [Fact]
    public void AnElementThatSaysItIsOnScreenIsNeverPassedOver() =>
        Assert.False(ScanFindings.IsNoClickablePointReadAsTheCorner(ScanFindings.ClickablePointOnScreenWpf, Row(offscreen: "False")));

    [Fact]
    public void AnElementReallyAtTheCornerIsStillAnError() =>
        Assert.False(ScanFindings.IsNoClickablePointReadAsTheCorner(ScanFindings.ClickablePointOnScreenWpf, Row(rectangle: "[l=0,t=0,r=40,b=28]")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[l=273,t=692]")]
    [InlineData("273,692,686,36")]
    public void ARectangleThatCannotBeReadLeavesTheErrorStanding(string? rectangle) =>
        Assert.False(ScanFindings.IsNoClickablePointReadAsTheCorner(ScanFindings.ClickablePointOnScreenWpf, Row(rectangle: rectangle)));

    [Theory]
    [InlineData("ClickablePointOffScreen")]
    [InlineData("ClickablePointOnScreen")]
    [InlineData("BoundingRectangleNotNull")]
    [InlineData("")]
    public void NoOtherRuleIsPassedOver(string rule) =>
        Assert.False(ScanFindings.IsNoClickablePointReadAsTheCorner(rule, Row()));

    [Fact]
    public void AnErrorWithNoElementStands() =>
        Assert.False(ScanFindings.IsNoClickablePointReadAsTheCorner(ScanFindings.ClickablePointOnScreenWpf, null));
}
