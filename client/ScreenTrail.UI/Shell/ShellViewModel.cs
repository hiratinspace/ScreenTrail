using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenTrail.Core.Shell;

namespace ScreenTrail.UI.Shell;

/// <summary>
/// The shell's window, bound to <see cref="ShellState"/> (ST-070).
///
/// It holds no state of its own beyond what WPF needs to bind to: every property here is derived from the
/// last snapshot the store handed out. That is the point of the store: Review, History and the tray all
/// read one thing, so a technician can never see "recording" in one window and "idle" in another.
///
/// It lives as long as its window, not as long as the store. The tray opens a new window after each close,
/// so a model that kept listening to the store after its window closed would go on loading every new
/// draft and reloading Settings for nobody, once per window ever opened. <see cref="Dispose"/> stops it
/// listening and cancels what it was loading; <see cref="ShellWindow"/> calls it when it closes.
///
/// A Review pane it stops showing for good (another session's replaces it, its session goes away, or the
/// window closes) is disposed, which writes the last of the note and commits a pending delete (T-169).
/// <see cref="Released"/> finishes when all of that has, for Quit to wait on.
///
/// Everything the view binds to is a string or a visibility, computed here rather than in a converter,
/// because the wording is Spec §5's and belongs somewhere it can be read and changed without opening XAML.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private const string SettingsLater = "Settings arrive when the capture service answers.";
    private const string Loading = "Asking the capture service for the session…";

    private readonly ShellState _state;
    private readonly RecordingClock _clock;
    private readonly bool _ownsClock;
    private readonly Func<string, CancellationToken, Task<object?>>? _loadReview;
    private readonly Func<object>? _history;
    private readonly Func<object>? _settings;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _closing;
    private volatile bool _disposed;
    private object? _historyPane;
    private readonly ShellPanes _panes = new();
    private object? _settingsPane;
    private readonly HeldPane _review = new();
    private readonly Action? _diagnostics;
    private readonly Action? _startService;
    private int _loads;

    /// <summary>What the rail last read the list for, so a snapshot that changes nothing it shows does not read it again.</summary>
    private (ServiceConnection, string?, string?, ShellView, string?, string)? _railRead;

    public ShellViewModel()
        : this(new ShellState())
    {
    }

    /// <param name="loadReview">
    /// Builds the Review pane for a session id, over the pipe, or returns null when the service would
    /// not hand it over. Injected because this view model must not know about the pipe.
    /// </param>
    /// <param name="history">Builds the History pane, once.</param>
    /// <param name="settings">Builds the Settings pane, once (ST-082).</param>
    /// <param name="clock">
    /// The shell's recording clock, shared with the tray and the pill so the status line says the same
    /// time they do (ST-072). One of this window's own when none is given, let go of with the window.
    /// </param>
    /// <param name="sessions">The rail's rows, the same <c>list_sessions</c> History reads. None given, the rail says the service did not answer.</param>
    /// <param name="diagnostics">Opens the diagnostics panel from the rail's foot (Spec §5 S4). None given, the button is off.</param>
    /// <param name="time">The rail's clock, for its ages and Published today. The system's when none is given.</param>
    /// <param name="startService">The banner's Start: runs the capture service again (review finding E-13). None given, Start does nothing.</param>
    public ShellViewModel(
        ShellState state,
        Func<string, CancellationToken, Task<object?>>? loadReview = null,
        Func<object>? history = null,
        Func<object>? settings = null,
        RecordingClock? clock = null,
        Func<CancellationToken, Task<IReadOnlyList<Shared.Ipc.SessionRow>?>>? sessions = null,
        Action? diagnostics = null,
        TimeProvider? time = null,
        Action? startService = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _loadReview = loadReview;
        _history = history;
        _settings = settings;
        _diagnostics = diagnostics;
        _startService = startService;
        _closing = _lifetime.Token;
        Rail = new History.InboxRailViewModel(state, sessions ?? (_ => Task.FromResult<IReadOnlyList<Shared.Ipc.SessionRow>?>(null)), time);

        // The clock first, so it has taken a new snapshot as its base before this model draws it.
        _ownsClock = clock is null;
        _clock = clock ?? new RecordingClock(state);
        _state.Changed += OnStateChanged;
        _clock.Ticked += OnClockTicked;

        Apply(_state.Snapshot);
    }

    [ObservableProperty]
    public partial string Status { get; set; } = "Connecting to the capture service…";

    /// <summary>The chip's words without the time, trimmed if they must be: "Recording · ScreenConnect" (<see cref="ShellStatus.ChipWords"/>).</summary>
    [ObservableProperty]
    public partial string StatusWords { get; set; } = "Connecting to the capture service…";

    /// <summary>The chip's time in tabular figures, never trimmed, or nothing.</summary>
    [ObservableProperty]
    public partial string StatusTime { get; set; } = string.Empty;

    /// <summary>The chip in full, for its tooltip and name: "Recording · ScreenConnect · 12:27".</summary>
    [ObservableProperty]
    public partial string StatusLine { get; set; } = "Connecting to the capture service…";

    /// <summary>The status chip's dot colour, as the pill would show the state (<see cref="ShellStatus.Tone"/>).</summary>
    [ObservableProperty]
    public partial Core.Hud.HudTone StatusTone { get; set; } = Core.Hud.HudTone.Idle;

    /// <summary>
    /// <see cref="Status"/> without the clock: what the status line's live region is announced on, so a
    /// screen reader hears the state change and not every second of a recording (ST-084, ST-072).
    /// </summary>
    [ObservableProperty]
    public partial string StatusAnnouncement { get; set; } = "Connecting to the capture service…";

    [ObservableProperty]
    public partial string Banner { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Visibility BannerVisibility { get; set; } = Visibility.Collapsed;

    /// <summary>
    /// The view the store says is showing, so the header can mark its tab. Read off the snapshot like
    /// everything else here; the window does not keep its own idea of where it is.
    /// </summary>
    [ObservableProperty]
    public partial ShellView View { get; set; } = ShellView.Review;

    /// <summary>
    /// What the content area shows: a <see cref="Review.ReviewViewModel"/>, a
    /// <see cref="History.HistoryViewModel"/>, or a sentence saying why neither. The window picks a
    /// template by type.
    /// </summary>
    [ObservableProperty]
    public partial object? Content { get; set; } = ShellStatus.NothingToReviewYet;

    /// <summary>The workspace's left rail: History grouped by what each session needs (Spec §5 S4).</summary>
    public History.InboxRailViewModel Rail { get; }

    /// <summary>The rail's foot: the diagnostics panel, "What's being captured?" (ST-071).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenDiagnostics))]
    private void OpenDiagnostics() => _diagnostics?.Invoke();

    private bool CanOpenDiagnostics() => _diagnostics is not null;

    [RelayCommand]
    private void Navigate(string? view)
    {
        if (Enum.TryParse<ShellView>(view, out var parsed))
        {
            _state.Navigate(parsed);
        }
    }

    /// <summary>
    /// The banner's Start (Spec §5 S1 puts the offer where the problem is reported): the capture service
    /// run again, as the tray's "Start the capture service" does (review finding E-13). While the banner is about
    /// the activation it opens Settings there instead (ST-175).
    /// </summary>
    [RelayCommand]
    private void ActOnBanner()
    {
        if (_state.Snapshot.BannerActivates)
        {
            _state.NavigateToSettings(DraftsWaitWords.Section);
            return;
        }

        _startService?.Invoke();
    }

    [ObservableProperty]
    public partial string BannerButton { get; set; } = "Start";

    [ObservableProperty]
    public partial Visibility BannerButtonVisibility { get; set; } = Visibility.Visible;

    /// <summary>What a screen reader calls it.</summary>
    [ObservableProperty]
    public partial string BannerButtonName { get; set; } = "Start the capture service";

    /// <summary>
    /// Finishes once every Review pane this model let go of has finished going: the last of the note
    /// written and a pending delete committed and answered (T-169). Complete until the window closes.
    /// </summary>
    public Task Released { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Stops listening to the store, cancels anything still loading, and lets go of the Review pane, whose
    /// last writes <see cref="Released"/> then waits for. Idempotent, and called on the dispatcher when the
    /// window closes. A change the store raised just before, and already queued for the dispatcher, finds
    /// the model disposed and does nothing.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _state.Changed -= OnStateChanged;
        _clock.Ticked -= OnClockTicked;
        if (_ownsClock)
        {
            _clock.Dispose();
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
        Released = _review.ReleaseAsync();
    }

    private void OnStateChanged(ShellSnapshot snapshot)
    {
        // The store raises on whatever thread the IPC client is reading on; WPF bindings are the
        // dispatcher's. Marshalling here rather than at the store keeps the store free of WPF.
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(() => Apply(snapshot));
            return;
        }

        Apply(snapshot);
    }

    private void Apply(ShellSnapshot snapshot)
    {
        // The store copies its handler list before it raises, so a raise already under way on the IPC
        // thread can still reach a model whose window has closed, directly or through the dispatcher.
        if (_disposed)
        {
            return;
        }

        BannerButtonVisibility = snapshot.BannerActs ? Visibility.Visible : Visibility.Collapsed;
        BannerButton = snapshot.BannerActivates ? DraftsWaitWords.ButtonText : "Start";
        BannerButtonName = snapshot.BannerActivates ? "Activate this PC" : "Start the capture service";
        Banner = snapshot.Banner ?? string.Empty;
        BannerVisibility = snapshot.Banner is null ? Visibility.Collapsed : Visibility.Visible;
        ShowStatus(snapshot);
        View = snapshot.View;
        Show(snapshot);
        ShowRail(snapshot);

        // Review's Discard is off while its session is being captured, with the reason beside it, and
        // comes back when capture stops: asked again on every change of state.
        (_review.Current as Review.ReviewViewModel)?.Note.RefreshDiscard();
    }

    /// <summary>
    /// The clock's tick while recording: the status line again, and nothing else. The panes are the
    /// store's business and a tick is not a change to it. The store is read here, on the dispatcher, so a
    /// tick queued before a pause cannot draw the state from before it.
    /// </summary>
    private void OnClockTicked()
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(OnClockTicked);
            return;
        }

        if (!_disposed)
        {
            ShowStatus(_state.Snapshot);
        }
    }

    /// <summary>
    /// The rail's tab follows the session the pane shows, and the list is read again when something it
    /// shows may have moved: the service answering or going, capture changing state or session, a session
    /// opened, another view, or a session that starts or stops waiting for a review. Not on a snapshot that changes none of those.
    /// </summary>
    private void ShowRail(ShellSnapshot snapshot)
    {
        Rail.Sync(snapshot.View == ShellView.Review ? snapshot.Reviewing : null);
        var read = (snapshot.Connection, snapshot.Capture?.State, snapshot.Capture?.SessionId, snapshot.View, snapshot.Reviewing, ShellPanes.WaitingForReview(snapshot));
        if (_railRead == read)
        {
            return;
        }

        _railRead = read;
        _ = Rail.RefreshAsync(_closing);
    }

    /// <summary>The words first and the announcement's key after, so the region is announced with the new words.</summary>
    private void ShowStatus(ShellSnapshot snapshot)
    {
        var shown = _clock.Show(snapshot);
        Status = ShellStatus.Describe(shown);
        StatusWords = ShellStatus.ChipWords(shown);
        StatusTime = ShellStatus.ChipTime(shown);
        StatusLine = ShellStatus.ChipLine(shown);
        StatusTone = ShellStatus.Tone(snapshot);
        StatusAnnouncement = ShellStatus.Announcement(snapshot);
        TaskbarMark = TaskbarOverlay.For(snapshot);
    }

    /// <summary>The mark on the shell's taskbar button: recording, paused or none (review finding D-15).</summary>
    [ObservableProperty]
    public partial TaskbarMark TaskbarMark { get; set; }

    /// <summary>
    /// Shows what <see cref="ShellPanes"/> decided. The decisions (when Settings is read, when Review is
    /// loaded or shown again) live there, where they are tested without WPF; this only does them.
    /// </summary>
    private void Show(ShellSnapshot snapshot)
    {
        var step = _panes.Next(snapshot);

        // The session under review was discarded (Spec §5 S3, S4). Its pane is let go of now, and a load
        // still under way for it shows nothing when it lands.
        if (step.ReleaseReview)
        {
            _loads++;
            _review.Hold(null);
        }

        switch (step.Action)
        {
            case PaneAction.NothingToReview:
                // A load still under way is for a session no longer to be shown, and the pane already
                // shown is finished with: off the screen first, then let go of, which writes its last.
                _loads++;
                Content = ShellStatus.NothingToReview(snapshot);
                _review.Hold(null);
                break;
            case PaneAction.LoadReview:
                _ = LoadReviewAsync(step.SessionId!);
                break;
            case PaneAction.ShowReview:
                // Back to the session it already had, from another view: its pane again, edits and all,
                // rather than the other view's pane left on screen (T-159). Still loading, it says so.
                // A load under way may still hold the pane it replaces (D-20); that one is not this session's.
                Content = IsLoadingReview ? Loading : _review.Current ?? Loading;
                break;
            case PaneAction.History:
                _historyPane ??= _history?.Invoke();
                Content = _historyPane ?? "All sessions appear when the capture service answers.";
                if (_historyPane is History.HistoryViewModel list && step.RefreshHistory)
                {
                    _ = list.RefreshAsync(_closing);
                }

                break;
            case PaneAction.Settings:
                _settingsPane ??= _settings?.Invoke();
                Content = _settingsPane ?? SettingsLater;
                if (_settingsPane is Settings.SettingsViewModel opened && _state.TakeSettingsSection() is { } section)
                {
                    opened.Show(section);
                }

                // Read when the view becomes Settings, and not again on each state change while it is
                // open: that overwrote unsaved edits, and Save then stored the old values (S-144, T-161).
                // Read again when the service comes back, but never a panel holding an unsaved change.
                if (step.LoadSettings && _settingsPane is Settings.SettingsViewModel settings)
                {
                    if (!step.KeepEdits || !settings.Activation.HasUnsavedEdits)
                    {
                        _ = settings.Activation.LoadAsync(_closing);
                    }

                    if (!step.KeepEdits || !settings.Capture.HasUnsavedEdits)
                    {
                        _ = settings.Capture.LoadAsync(_closing);
                    }

                    if (!step.KeepEdits || !settings.Privacy.HasUnsavedEdits)
                    {
                        _ = settings.Privacy.LoadAsync(_closing);
                    }

                    // Nothing on the Integrations cards (read only, the owner manages them) or the Updates
                    // card is typed, so they are always read again.
                    _ = settings.Integrations.LoadAsync(_closing);
                    _ = settings.Updates.LoadAsync(_closing);
                }

                break;
        }
    }

    /// <summary>
    /// Asks for the session and shows the pane when it arrives. A second snapshot for the same session
    /// while it loads does not ask twice (<see cref="ShellPanes"/> remembers it); a snapshot for a
    /// different session wins, because the last thing asked for is the thing to show. Closing the window
    /// cancels the load, and a pane that arrives after the close is not shown. A pane that arrives while
    /// the technician is looking at another view is kept for when they come back, not put over that view.
    /// The pane this one replaces is let go of as the load begins, and one that arrives to be shown nowhere
    /// is let go of as it arrives.
    /// </summary>
    private async Task LoadReviewAsync(string sessionId)
    {
        var load = ++_loads;

        // Review finding D-20: what is on screen stays there while the next pane loads, rather than the
        // loading card replacing it for at least a frame on every switch, however quick. Only a load still
        // going after 300 ms swaps to the card, and the pane it replaces is let go of then.
        _loadingLoad = load;
        _ = ShowLoadingIfSlowAsync(load);

        // A load the close cancelled ends this task as cancelled, which nothing observes and nothing reports.
        object? pane;
        try
        {
            pane = _loadReview is null ? null : await _loadReview(sessionId, _closing).ConfigureAwait(true);
        }
        finally
        {
            if (_loadingLoad == load)
            {
                _loadingLoad = 0;
            }
        }

        // Only the latest load shows anything: one for another session, or for this one again once its
        // draft arrived, may have finished first.
        if (_disposed || load != _loads)
        {
            _review.LetGo(pane);
            return;
        }

        if (pane is null or Core.Review.ReviewNotOpened)
        {
            _review.Hold(null);
            _panes.Failed(sessionId);
            if (_panes.View == ShellView.Review)
            {
                Content = (pane as Core.Review.ReviewNotOpened)?.Words ?? "The capture service could not hand over that session. Open it again from All sessions.";
            }

            return;
        }

        _review.Hold(pane);
        if (_panes.View == ShellView.Review)
        {
            Content = pane;
        }
    }

    /// <summary>The Review pane the shell holds, shown or not, whose host the window keeps (review finding D-26).</summary>
    public object? HeldReview => _review.Current;

    /// <summary>The Review load under way, or 0 (review finding D-20).</summary>
    private int _loadingLoad;

    /// <summary>Whether the latest Review load is still under way: any other step (a new load, nothing to review) ends it.</summary>
    private bool IsLoadingReview => _loadingLoad != 0 && _loadingLoad == _loads;

    /// <summary>
    /// The loading card, once a load has taken longer than <see cref="Theme.Waiting.Delay"/> (300 ms; at once
    /// in a render), and the pane it replaces let go of; nothing when the load has finished or another began.
    /// </summary>
    private async Task ShowLoadingIfSlowAsync(int load)
    {
        if (!Theme.Waiting.AtOnce)
        {
            await Task.Delay(Theme.Waiting.Delay).ConfigureAwait(true);
        }

        if (_disposed || load != _loads || !IsLoadingReview)
        {
            return;
        }

        if (_panes.View == ShellView.Review)
        {
            Content = Loading;
        }

        _review.Hold(null);
    }
}
