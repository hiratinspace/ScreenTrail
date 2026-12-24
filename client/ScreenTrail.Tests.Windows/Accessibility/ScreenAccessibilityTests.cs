using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenTrail.UI.Hud;
using ScreenTrail.UI.Theme;
using ScreenTrail.UI.Tray;

namespace ScreenTrail.Tests.Windows.Accessibility;

/// <summary>
/// ST-084's automated pass: Spec §7 on every screen a technician reaches, on a real shown window, on every
/// run of the hosted Windows job (and the laptop's).
///
/// Per screen, with the screenshot harness's sample data: every element a screen reader reads has a name
/// that is words, and every control has the role and pattern its kind needs, with its visible label in
/// its name; every control is at least 28 x 28; no button is mouse-only; Tab reaches every control in
/// reading order with no trap, focus never lands on something covered, Shift+Tab retraces it, and the
/// focused control visibly changes with 3:1 contrast, in the dark, light and high-contrast palettes; no
/// scroll bar is covered; with Windows' animations off (simulated) nothing moves and no storyboard is
/// declared; under the high-contrast palette every colour drawn is a system colour; and Accessibility
/// Insights' automated rules (axe-windows) report no error (AC2).
///
/// Each screen is opened once for all of it: the palettes are switched on the open window, the second and
/// third only for the focus visuals (what Tab reaches does not change with the colours), and the scan goes
/// to the one runner process the suite shares. The suite's cost on the laptop is the reason.
///
/// What still needs a person is in docs/ux/a11y-audit.md: listening to Narrator read each screen.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection(WpfApplicationOwner.Name)]
public sealed class ScreenAccessibilityTests(TheApplication app)
{
    public static TheoryData<string> AllScreens => [.. Screens.All];

    /// <summary>The pill's variants, as HudPreview renders them; the test checks the list is complete.</summary>
    private static readonly string[] PillStateNames =
    [
        "recording", "paused-user", "suppressed-password", "suppressed-excluded", "suppressed-elevated",
        "out-of-scope", "no-mic", "offline", "unknown", "redacting",
    ];

    public static TheoryData<string> PillStates => [.. PillStateNames];

    [Theory]
    [MemberData(nameof(AllScreens))]
    public async Task EachScreenMeetsSpecSection7(string screen)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var findings = new List<string>();
        Window? window = null;
        var animations = ThemeManager.ClientAreaAnimation;
        ThemeManager.ClientAreaAnimation = () => false;
        try
        {
            var handle = await app.RunAsync(async () =>
            {
                window = await Screens.OpenAsync(screen);
                findings.AddRange(Audit.Names(window).Select(f => "name: " + f));
                findings.AddRange(Audit.HitTargets(window).Select(f => "hit target: " + f));
                findings.AddRange(Audit.MouseOnly(window).Select(f => "keyboard: " + f));
                findings.AddRange(Audit.CoveredScrollBars(window).Select(f => "scroll bar: " + f));
                findings.AddRange(Audit.Moving(window).Select(f => "reduce motion: " + f));
                findings.AddRange(Audit.Storyboards(app.Resources, window).Select(f => "reduce motion: " + f));
                findings.AddRange((await Audit.TabAsync(window)).Findings.Select(f => $"keyboard ({AppTheme.Dark}): {f}"));
                foreach (var theme in new[] { AppTheme.Light, AppTheme.HighContrast })
                {
                    ThemeManager.Apply(theme, app.Resources);
                    await Audit.Settle();
                    if (theme == AppTheme.HighContrast)
                    {
                        findings.AddRange(Audit.OffPalette(window).Select(f => "high contrast: " + f));
                    }

                    findings.AddRange((await Audit.TabAsync(window, focusVisualsOnly: true)).Findings.Select(f => $"keyboard ({theme}): {f}"));
                }

                ThemeManager.Apply(AppTheme.Dark, app.Resources);
                await Audit.Settle();
                if (screen == "review-timeline")
                {
                    ProbeTranscript(window);
                }

                return new WindowInteropHelper(window).Handle;
            });

            findings.AddRange((await AxeScan.ErrorsAsync(handle)).Select(f => "Accessibility Insights: " + f));
        }
        finally
        {
            ThemeManager.ClientAreaAnimation = animations;
            await app.RunAsync(async () =>
            {
                ThemeManager.Apply(AppTheme.Dark, app.Resources);
                if (window is not null)
                {
                    await Screens.CloseAsync(window);
                }
            });
        }

        Assert.True(findings.Count == 0, $"{screen}: {findings.Count} findings\n" + string.Join('\n', findings.Distinct()));
    }

    /// <summary>ST-168, a measurement: where the transcript's rows are, and what each says of itself to UI Automation.</summary>
    private static void ProbeTranscript(Window window)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var dpi = VisualTreeHelper.GetDpi(window);
        var lines = new List<string>
        {
            string.Create(culture, $"window {window.Left:F0},{window.Top:F0} {window.ActualWidth:F0}x{window.ActualHeight:F0}, dpi scale {dpi.DpiScaleX:F2}, primary screen {SystemParameters.PrimaryScreenWidth:F0}x{SystemParameters.PrimaryScreenHeight:F0}, work area {SystemParameters.WorkArea}, caption {SystemParameters.CaptionHeight:F0}, font {SystemFonts.MessageFontFamily.Source} {SystemFonts.MessageFontSize:F1}"),
        };
        foreach (var list in Audit.Descendants(window).OfType<System.Windows.Controls.ListBox>())
        {
            var scroll = Audit.Descendants(list).OfType<System.Windows.Controls.ScrollViewer>().FirstOrDefault();
            var origin = list.PointToScreen(new Point(0, 0));
            lines.Add(string.Create(culture, $"list \"{System.Windows.Automation.AutomationProperties.GetName(list)}\" {list.Items.Count} items, at screen {origin.X:F0},{origin.Y:F0}, {list.ActualWidth:F1}x{list.ActualHeight:F1}, font {list.FontFamily.Source} {list.FontSize:F1}, scroll offset {scroll?.VerticalOffset:F2} viewport {scroll?.ViewportHeight:F2} extent {scroll?.ExtentHeight:F2} content scroll {scroll?.CanContentScroll}, virtualizing {System.Windows.Controls.VirtualizingPanel.GetIsVirtualizing(list)}"));
            var listPeer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(list);
            var children = listPeer?.GetChildren() ?? [];
            for (var i = 0; i < list.Items.Count; i++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is not System.Windows.Controls.ListBoxItem row)
                {
                    lines.Add(string.Create(culture, $"row {i}: not realised"));
                    continue;
                }

                var bounds = row.TransformToAncestor(list).TransformBounds(new Rect(row.RenderSize));
                var wrapper = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(row);
                var point = wrapper.GetClickablePoint();
                var rectangle = wrapper.GetBoundingRectangle();
                lines.Add(string.Create(culture, $"row {i}: in the list at y {bounds.Top:F2} to {bounds.Bottom:F2}, focusable {row.Focusable}, focused {row.IsKeyboardFocused}, selected {row.IsSelected}, visible {row.IsVisible}; its peer: offscreen {wrapper.IsOffscreen()}, clickable point {point.X:F1},{point.Y:F1}, rectangle {rectangle}"));
            }

            foreach (var (peer, index) in children.Select((peer, index) => (peer, index)))
            {
                var point = peer.GetClickablePoint();
                lines.Add(string.Create(culture, $"item peer {index} ({peer.GetType().Name}, {peer.GetAutomationControlType()}): offscreen {peer.IsOffscreen()}, focusable {peer.IsKeyboardFocusable()}, clickable point {point.X:F1},{point.Y:F1}, rectangle {peer.GetBoundingRectangle()}"));
            }
        }

        Measurements.Record("Probe, review-timeline transcript: " + string.Join(" | ", lines));
    }

    /// <summary>
    /// Nothing takes the drag meant for the note's scroll bar (ST-084 review): the first 28 px splitters
    /// reached over the panes' edges and lay on top of the note's and the screenshots' scroll bars. Since
    /// the note carries each step's frame (Spec v0.6.0 §5 S3, as built v0.6.5) there is one pane and no
    /// splitter, and the strip opens over the note; both are held, at the smallest window, where the note
    /// scrolls.
    /// </summary>
    [Fact]
    public async Task NothingLiesOverTheNotesScrollBarOrTheStrips()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        await app.RunAsync(async () =>
        {
            var shell = await Screens.OpenAsync("review");
            try
            {
                // At 1024 x 680 the note is longer than its pane. While the whole form scrolls the note's own
                // bar is hidden and the form's is the one shown (review finding A-20: never two side by
                // side), so one of the two is there to check, and only one.
                var note = Audit.Descendants(shell).OfType<UI.Review.NoteEditorView>().Single();
                var form = Audit.Descendants(shell).OfType<UI.Review.ReviewPane>().Single().FormScroll;
                var vertical = Audit.ScrollBars(shell).Where(b => b.Orientation == System.Windows.Controls.Orientation.Vertical).ToList();
                var noteBar = vertical.Any(b => b.IsDescendantOf(note));
                var formBar = vertical.Any(b => b.IsDescendantOf(form) && !b.IsDescendantOf(note) && b.TemplatedParent == form);
                Assert.True(noteBar || formBar, "Neither the note nor the form shows a scroll bar at 1024 x 680, so this would check nothing.");
                Assert.False(noteBar && formBar, "The note's scroll bar and the form's show side by side (review finding A-20).");
                Assert.DoesNotContain(Audit.Descendants(shell).OfType<System.Windows.Controls.GridSplitter>(), s => s.IsVisible);
                Assert.Empty(Audit.CoveredScrollBars(shell));

                // The strip over the note: the note's bar is hidden with it, and nothing covers the strip's.
                _ = await Screens.FocusFirstFrameAsync(shell);
                Assert.DoesNotContain(Audit.ScrollBars(shell), b => b.IsDescendantOf(note));
                Assert.Empty(Audit.CoveredScrollBars(shell));
            }
            finally
            {
                await Screens.CloseAsync(shell);
            }
        });
    }

    /// <summary>
    /// Spec §5 S2 and §7 for the pill, expanded so Mark moment shows: named, its control 32 x 32, nothing
    /// mouse-only, no Accessibility Insights error, and it never takes focus from the remote session
    /// (its keyboard path is the global hotkeys, which the shortcut sheet lists).
    /// </summary>
    [Theory]
    [MemberData(nameof(PillStates))]
    public async Task ThePillInEachStateMeetsSpecSection7(string state)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var findings = new List<string>();
        HudWindow? pill = null;
        try
        {
            var handle = await app.RunAsync(async () =>
            {
                Assert.Equal<string>(PillStateNames, [.. HudPreview.Variants().Select(v => v.Name)]);
                var model = HudPreview.Variants().Single(v => v.Name == state).Model;
                model.Expanded = true;
                pill = new HudWindow { DataContext = model, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                pill.Show();
                for (var i = 0; i < 5; i++)
                {
                    await Audit.Settle();
                }

                findings.AddRange(Audit.Names(pill).Select(f => "name: " + f));
                findings.AddRange(Audit.HitTargets(pill, Audit.HudHitTarget).Select(f => "hit target: " + f));
                findings.AddRange(Audit.MouseOnly(pill).Select(f => "keyboard: " + f));
                // Spec §7: the state pill is read as the state ("Recording, 12 minutes 41 seconds, ..."),
                // not as a label for it.
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(pill);
                if (!Audit.Peers(peer).Any(p => p.GetName() == model.SpokenState))
                {
                    findings.Add($"name: nothing in the pill is read as \"{model.SpokenState}\"");
                }

                if (pill.IsActive || pill.IsKeyboardFocusWithin)
                {
                    findings.Add("focus: the pill took focus when it appeared");
                }

                return new WindowInteropHelper(pill).Handle;
            });

            findings.AddRange((await AxeScan.ErrorsAsync(handle)).Select(f => "Accessibility Insights: " + f));
        }
        finally
        {
            await app.RunAsync(() => pill?.Close());
        }

        Assert.True(findings.Count == 0, $"pill {state}: {findings.Count} findings\n" + string.Join('\n', findings.Distinct()));
    }

    /// <summary>
    /// The tray items' 28 px holds at a scaled screen too (ST-084: 25.6 px on the laptop at its scale, when
    /// the padding was worked out once at 96 dpi). The hosted runner's screen is 100%, so the menu is
    /// fitted for 150% and 200% and each item must then be 28 px at that scale in device pixels.
    /// </summary>
    [Theory]
    [InlineData(144)]
    [InlineData(192)]
    public async Task TrayItemsAre28PixelsAtAScaledScreen(int dpi)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var findings = await app.RunAsync(() =>
        {
            var found = new List<string>();
            using var tray = new TrayIconHost();
            var menu = tray.Menu;
            _ = menu.Handle;
            tray.FitItems(menu, dpi);
            var floor = (int)Math.Ceiling(Audit.HitTarget * dpi / 96.0);
            foreach (var item in menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Where(i => i.Enabled))
            {
                if (item.Height < floor)
                {
                    found.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"\"{item.Text}\" is {item.Height} px at {dpi} dpi, under {floor}"));
                }
            }

            return Task.FromResult(found);
        });

        Assert.True(findings.Count == 0, string.Join('\n', findings));
    }

    /// <summary>
    /// Spec §5 S1's quick menu: every item is named for a screen reader, is a menu item, and is at least
    /// 28 px tall. It is a Windows menu, so the arrows, Enter and Esc work in it the way they do in every
    /// other tray menu; opening it from the keyboard (Win+B, then the menu key) is on the manual list.
    /// </summary>
    [Fact]
    public async Task TheTrayMenuMeetsSpecSection7()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        var findings = await app.RunAsync(() =>
        {
            var found = new List<string>();
            using var tray = new TrayIconHost();
            var menu = tray.Menu;
            _ = menu.Handle;
            menu.PerformLayout();
            var scale = menu.DeviceDpi / 96.0;
            foreach (var item in menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>())
            {
                var accessible = item.AccessibilityObject;
                if (string.IsNullOrWhiteSpace(accessible.Name))
                {
                    found.Add($"a menu item has no name");
                }

                if (accessible.Role != System.Windows.Forms.AccessibleRole.MenuItem)
                {
                    found.Add($"\"{accessible.Name}\" is exposed as {accessible.Role}, not a menu item");
                }

                var height = item.Height / scale;
                if (item.Enabled && height + 0.5 < Audit.HitTarget)
                {
                    found.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"\"{accessible.Name}\" is {height:0.#} px tall, under {Audit.HitTarget}"));
                }
            }

            return Task.FromResult(found);
        });

        Assert.True(findings.Count == 0, string.Join('\n', findings));
    }
}
