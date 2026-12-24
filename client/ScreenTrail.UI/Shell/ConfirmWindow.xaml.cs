using System.Windows;
using ScreenTrail.Core.Review;
using ScreenTrail.Core.Shell;

namespace ScreenTrail.UI.Shell;

/// <summary>
/// The app's one dialog (Spec §3 Modal, v0.6.11): every question the client asks, and the one notice it
/// cannot say beside a button, goes through it, so they all look the same and follow the same rules. The
/// words are <see cref="ConfirmCopy"/>'s, which is where the copy is tested.
///
/// With a <see cref="TypedConfirmation"/> it is the typed gate in front of anything irreversible (the
/// tray's and Review's Discard, bulk discard, Delete everything). "Discard session" sat one item below
/// "Stop and draft" in the tray menu and threw the session away on a single click; a misclick cost a
/// technician the whole job (2026-09-19 review). Typing is the point: agreeing should take an act rather
/// than a reflex. Whether the typing is right is <see cref="TypedConfirmation"/>'s job.
///
/// <b>This is the courtesy, not the control.</b> The service refuses a destructive command that does not
/// carry a token it issued moments ago, because a dialog the UI is trusted to have shown is one a process
/// that is not the UI does not have to show. What this adds is that the person meant it.
///
/// Modal, and only ever shown when no session is recording (Spec §4), but for the question Quit asks
/// about the session itself.
/// </summary>
public partial class ConfirmWindow : Window
{
    private readonly ConfirmWords _words;
    private readonly TypedConfirmation? _typed;

    /// <param name="words">What it asks and what its buttons say.</param>
    /// <param name="typed">What must be typed before the action is offered, or null for a plain question.</param>
    public ConfirmWindow(ConfirmWords words, TypedConfirmation? typed = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        _words = words;
        _typed = typed;
        InitializeComponent();
        DataContext = words;

        // Review finding E-20: each button has an access key, unique in the dialog ("_Keep it", "_Discard
        // session"); the accessible names stay the plain words, bound in the XAML.
        var keyed = AccessKeys.Assign(words.Action is null ? [words.Cancel] : [words.Cancel, words.Action]);
        Cancel.Content = keyed[0];
        if (words.Action is not null)
        {
            Confirm.Content = keyed[1];
        }

        // A destructive confirm is the solid danger button, never weaker than the safe one (review finding B-05).
        if (FindResource(words.Tone == ConfirmTone.Danger ? "Button.DangerSolid" : "Button.Primary") is Style style)
        {
            Confirm.Style = style;
        }

        // Warning (E7BA) for danger and for a notice, info (E946) for any other question.
        Mark.Text = words.Action is null || words.Tone == ConfirmTone.Danger ? "" : "";
        Mark.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            words.Action is null ? "Brush.state.paused" : words.Tone == ConfirmTone.Danger ? "Brush.state.danger" : "Brush.text.secondary");

        if (words.Action is null)
        {
            // A notice: one button, which Enter and Esc both press, filled since it is the only way on.
            Confirm.Visibility = Visibility.Collapsed;
            Cancel.IsDefault = true;
            if (FindResource("Button.Primary") is Style primary)
            {
                Cancel.Style = primary;
            }

            // Review finding B-52: the reason is said under the heading in Secondary like a question's
            // consequence; the state.paused glyph carries the kind. On a warning banner as well it said
            // "warning" twice.
        }
        else if (typed is not null)
        {
            TypedPart.Visibility = Visibility.Visible;
            Instruction.Text = typed.Prompt;
            Confirm.IsEnabled = false;

            // Enter acts once the phrase is right: a disabled default button does nothing before then.
            Confirm.IsDefault = true;
        }
        else
        {
            Cancel.IsDefault = words.CancelIsDefault;
            Confirm.IsDefault = !words.CancelIsDefault;
        }

        Loaded += (_, _) => FocusStart();
    }

    /// <summary>The typed gate with the service's phrase (the tray's Discard, Delete everything).</summary>
    public ConfirmWindow(ConfirmWords words, string phrase)
        : this(words, new TypedConfirmation(phrase))
    {
    }

    /// <summary>Shows a question and says whether the technician chose its action.</summary>
    public static bool Asks(Window? owner, ConfirmWords words, TypedConfirmation? typed = null) => Show(owner, new ConfirmWindow(words, typed));

    /// <summary>Shows a notice with its one button.</summary>
    public static void Tells(Window? owner, ConfirmWords words) => _ = Show(owner, new ConfirmWindow(words));

    /// <summary>Spec §5 S3's Discard, typed with DISCARD: the raw data goes now, and the audit row records that it did.</summary>
    public static bool AskToDiscard(Window? owner, TypedConfirmation confirmation, Shared.Ipc.SentReported? sent = null) =>
        Asks(owner, ConfirmCopy.DiscardAfter(sent), confirmation);

    /// <summary>
    /// Spec §5 S4's bulk discard: the technician types how many sessions go (v0.4.1 Q6). The number is the
    /// service's, which counted the ids it bound the token to.
    /// </summary>
    public static bool AskToDiscardSessions(Window? owner, TypedConfirmation confirmation, int count) =>
        Asks(owner, ConfirmCopy.DiscardSessions(count), confirmation);

    private static bool Show(Window? owner, ConfirmWindow dialog)
    {
        if (owner is { IsLoaded: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            // Review finding D-08: asked from the tray with the shell closed, the dialog had no owner and no
            // taskbar button, and one click elsewhere lost it behind other windows with the question still
            // open. Alone, it has a taskbar button, stays on top for its short life, and opens in the middle
            // of the monitor under the pointer, where the tray menu was, rather than the primary one.
            dialog.ShowInTaskbar = true;
            dialog.Topmost = true;
            Theme.Placement.CentreUnderThePointer(dialog);
        }

        return dialog.ShowDialog() == true;
    }


    private void FocusStart()
    {
        if (_typed is not null)
        {
            _ = Typed.Focus();
        }
        else if (_words.Action is null || _words.CancelIsDefault)
        {
            _ = Cancel.Focus();
        }
        else
        {
            _ = Confirm.Focus();
        }
    }

    private void OnTyped(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        Confirm.IsEnabled = _typed?.Accepts(Typed.Text) ?? true;

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        // Checked again rather than trusting the button: the button's enabled state is a view of the rule,
        // and a rule enforced only by what is clickable is enforced only until something else clicks it.
        if (_typed is null || _typed.Accepts(Typed.Text))
        {
            DialogResult = true;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
