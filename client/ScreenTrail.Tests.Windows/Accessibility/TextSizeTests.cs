using System.Runtime.Versioning;
using System.Windows;
using ScreenTrail.UI.Theme;

namespace ScreenTrail.Tests.Windows.Accessibility;

/// <summary>Review finding D-14: Windows' Text size reaches the type tokens, and 100% takes the overrides away.</summary>
[SupportedOSPlatform("windows")]
[Collection(WpfApplicationOwner.Name)]
public sealed class TextSizeTests(TheApplication app)
{
    [Fact]
    public async Task TheTokensFollowTextSize()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await app.RunAsync(Check);
    }

    /// <summary>ST-193: at Windows' largest text in the smallest shell, both buttons of the session to review are reached.</summary>
    [Fact]
    public async Task TheReviewFirstButtonsAreReachedAtTheLargestText()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await app.RunAsync(async () =>
        {
            Window? shell = null;
            try
            {
                shell = await Screens.OpenAsync("review-first-look");
                (shell.Width, shell.Height) = (shell.MinWidth, shell.MinHeight);
                ThemeManager.ApplyTextSize(app.Resources, 225);
                await Audit.Settle();
                var pane = Audit.Descendants(shell).OfType<UI.Review.ReviewPane>().Single();
                var note = Audit.Descendants(shell).OfType<UI.Review.NoteEditorView>().Single();
                foreach (var button in new[] { note.LookAtScreenshots, note.SendForDrafting })
                {
                    Assert.True(button.Focus(), $"{button.Name} did not take focus.");
                    await Audit.Settle();
                    foreach (var view in new[] { note.ReviewFirstScroll, pane.FormScroll })
                    {
                        var box = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
                        Assert.True(box.Top >= -1 && box.Bottom <= view.ViewportHeight + 1, $"{button.Name} at {box} is outside {view.Name}, {view.ViewportHeight} high.");
                    }
                }
            }
            finally
            {
                ThemeManager.ApplyTextSize(app.Resources, null);
                if (shell is not null)
                {
                    await Screens.CloseAsync(shell);
                }
            }
        });
    }

    private static void Check()
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ScreenTrail.UI;component/Theme/Tokens.Common.g.xaml") });

        ThemeManager.ApplyTextSize(resources, 150);
        Assert.Equal(21d, resources["Size.md"]);
        Assert.Equal(30d, resources["Leading.body"]);
        Assert.Equal(54d, resources["Layout.row-height"]);

        ThemeManager.ApplyTextSize(resources, null);
        // Its own keys only: Contains also looks in the merged token dictionary, which always has it.
        Assert.DoesNotContain("Size.md", resources.Keys.Cast<object>());
        Assert.Equal(14d, resources["Size.md"]);
    }
}
