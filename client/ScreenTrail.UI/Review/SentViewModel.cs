using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenTrail.Core.Review;
using ScreenTrail.Shared.Ipc;
using ScreenTrail.Shared.Schema;

namespace ScreenTrail.UI.Review;

/// <summary>
/// "What left this PC" (ST-166), one line that opens, under the timeline and on the receipt. Every word is
/// <see cref="SentLine"/>'s.
/// </summary>
public sealed partial class SentViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<CancellationToken, Task<SentReported?>>? _read;
    private bool _published;

    /// <param name="read">Asks the service again, after a publish. Null keeps the first answer.</param>
    public SentViewModel(Session session, SentReported? sent, bool published = false, Func<CancellationToken, Task<SentReported?>>? read = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _read = read;
        _published = published;
        Show(sent);
    }

    /// <summary>The answer the line was written from, for the discard dialog (ST-173).</summary>
    public SentReported? Sent { get; private set; }

    [ObservableProperty]
    public partial string Line { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<string> Details { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsVisibility))]
    public partial bool Expanded { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleCommand))]
    public partial bool HasDetails { get; private set; }

    public Visibility DetailsVisibility => Expanded ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>After a publish or a retry: the rows it wrote are in the service's log, not in the first answer.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (_read is null)
        {
            return;
        }

        _published = true;
        try
        {
            Show(await _read(ct).ConfigureAwait(true));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Said as unreadable, never as nothing sent.
            Show(null);
        }
    }

    [RelayCommand(CanExecute = nameof(HasDetails))]
    private void Toggle() => Expanded = !Expanded;

    private void Show(SentReported? sent)
    {
        Sent = sent;
        var summary = SentLine.Describe(sent, _session, _published);
        Line = summary.Line;
        Details = summary.Details;
        HasDetails = summary.Details.Count > 0;
        Expanded = Expanded && HasDetails;
    }
}
