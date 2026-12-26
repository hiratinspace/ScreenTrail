using ScreenTrail.Shared.Ipc;

namespace ScreenTrail.Core.Shell;

/// <summary>The views the shell navigates between (Spec §5 S3, S4, S5–S7).</summary>
public enum ShellView
{
    Review,
    History,
    Settings,
}

/// <summary>How the shell stands in relation to the capture service.</summary>
public enum ServiceConnection
{
    /// <summary>Trying, or about to. The UI shows nothing alarming yet; a service starting is normal.</summary>
    Connecting,

    Connected,

    /// <summary>
    /// The service is not answering. Spec §5 S1 shows a banner offering to start it, because a technician
    /// whose UI silently shows an old state will not find out until a session was never recorded.
    /// </summary>
    Unavailable,
}

/// <param name="Banner">What to show across the top, or null when there is nothing wrong.</param>
/// <param name="Reviewing">
/// The session the Review pane shows, or null when there is nothing to review yet. Set by a draft
/// becoming ready or failing, by a finished session that waits for its review (ST-193), and by the technician opening a row in History.
/// </param>
public sealed record ShellSnapshot(
    ServiceConnection Connection,
    CaptureStateSnapshot? Capture,
    ShellView View,
    string? Banner,
    string? Reviewing = null)
{
    /// <summary>How often the session under review was asked to be read afresh (ST-174). A new number is a new read.</summary>
    public int ReviewReads { get; init; }

    /// <summary>Whether the banner is about the activation, and its button opens Settings there (ST-175); otherwise it starts the service.</summary>
    public bool BannerActivates { get; init; }

    /// <summary>Whether the banner has a button at all: none where only the admin can act.</summary>
    public bool BannerActs { get; init; }

    /// <summary>
    /// What capture is doing <i>now</i>, or null when nobody is answering.
    ///
    /// <see cref="Capture"/> is the past tense: the last thing the service said, kept across a dropped
    /// pipe so the UI can say "it was recording, and may still be". Reading it as the present is the
    /// mistake this property exists to make hard. Idle, then a lost pipe, then a session the service
    /// starts by itself: every indicator that read <see cref="Capture"/> went on saying "Not recording",
    /// and a pill the technician had hidden stayed hidden through a live session (INV-4; found in the
    /// 2026-09-19 review, and the unfinished half of weaknesses P0-3).
    ///
    /// <b>Anything that tells a technician whether they are being recorded reads this one.</b> Null
    /// already means "unknown, and may still be recording" to every one of them.
    /// </summary>
    public CaptureStateSnapshot? KnownCapture => Connection == ServiceConnection.Connected ? Capture : null;
}

/// <summary>
/// What every view in the UI reads from (ST-070).
///
/// One store rather than each window holding its own copy. The alternative (Review, History and the HUD
/// each listening to the pipe) gives three views that disagree after a dropped event, and a technician
/// who sees "recording" in one window and "idle" in another has no way to know which is true.
///
/// It holds no capture state of its own: the service owns that (ADR-0003), and this is the last thing the
/// service said. That is why <see cref="ShellSnapshot.Capture"/> keeps its last value when the connection drops rather
/// than resetting: the session did not stop because the UI lost the pipe, and showing "idle" would be a
/// lie about someone's recording.
///
/// Platform-neutral so it can be argued about without WPF and without a Windows machine. The shell binds
/// to it; it binds to nothing.
/// </summary>
public sealed class ShellState
{
    private readonly Lock _gate = new();
    private ServiceConnection _connection = ServiceConnection.Connecting;
    private CaptureStateSnapshot? _capture;
    private ShellView _view = ShellView.Review;
    private int _reviewReads;
    private string? _reviewing;
    private string? _settingsSection;

    /// <summary>Raised after every change, with everything a view needs. Handlers must not block.</summary>
    public event Action<ShellSnapshot>? Changed;

    public ShellSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return Build();
            }
        }
    }

    public void Connecting() => Set(() => _connection = ServiceConnection.Connecting);

    /// <param name="state">The state the handshake returned, so the first paint is the real one.</param>
    public void Connected(CaptureStateSnapshot state) => Observe(state);

    public void Observe(CaptureStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Set(() =>
        {
            // An event arriving while the UI thought it was disconnected means it was wrong, and the
            // service is the authority. Reconnecting on evidence beats waiting for a retry timer.
            _connection = ServiceConnection.Connected;
            var before = _capture;
            _capture = state;
            NoticeDraft(state, before);
        });
    }

    /// <summary>
    /// A History row opened. One call does both the id and the view, because changing the id without
    /// switching would leave the technician looking at the list wondering whether anything happened.
    /// </summary>
    public void OpenSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        Set(() =>
        {
            _reviewing = sessionId;
            _view = ShellView.Review;
        });
    }

    /// <summary>The session under review changed under its pane (a failed draft tried again, ST-174): read it afresh.</summary>
    public void ReadReviewAgain() => Set(() => _reviewReads++);

    /// <summary>
    /// A draft that is ready, or failed, is the session to review, over whatever was open before. The
    /// notification says "Draft ready" and opens the window, and it has to open on that draft.
    /// </summary>
    /// <remarks>
    /// Once each: a state said again, with a count that moved, takes the place of nothing opened meanwhile.
    ///
    /// A session that has just finished and waits for its review (ST-193) is the one to review too. One that
    /// capture was resting on already is not news when it starts to wait, because a policy arrived: the
    /// session the technician has open stays.
    /// </remarks>
    private void NoticeDraft(CaptureStateSnapshot state, CaptureStateSnapshot? before)
    {
        if (state.SessionId is not { } id)
        {
            return;
        }

        var restedOnIt = before?.SessionId == id && before.State is CaptureStates.DraftPending or CaptureStates.DraftReady or CaptureStates.DraftFailed;
        var arrived = state.State is CaptureStates.DraftReady or CaptureStates.DraftFailed && !(restedOnIt && before!.State == state.State);
        if (arrived || (ReviewFirstWords.Rests(state) && !restedOnIt))
        {
            _reviewing = id;
        }
    }

    /// <summary>
    /// Sessions the technician just discarded from Review or History (Spec §5 S3, S4). The one under
    /// review, when it is among them, is no longer the session to review: its pane would show a note that
    /// no longer exists. With <paramref name="showHistory"/>, from Review, the shell goes to History,
    /// where the list says what happened (owner decision, fail closed: the spec does not say).
    /// </summary>
    public void Discarded(IReadOnlyCollection<string> sessionIds, bool showHistory)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        Set(() =>
        {
            if (_reviewing is { } reviewing && sessionIds.Contains(reviewing, StringComparer.Ordinal))
            {
                _reviewing = null;
            }

            if (showHistory)
            {
                _view = ShellView.History;
            }
        });
    }

    /// <summary>The pipe dropped, or the service never answered. What it last said is kept.</summary>
    public void Lost() => Set(() => _connection = ServiceConnection.Unavailable);

    public void Navigate(ShellView view) => Set(() => _view = view);

    /// <summary>Settings, opened at one of its sections (Review's "See integrations" opens Integrations, not the first section).</summary>
    public void NavigateToSettings(string section) => Set(() =>
    {
        _settingsSection = section;
        _view = ShellView.Settings;
    });

    /// <summary>The section <see cref="NavigateToSettings"/> asked for, once: the next call answers null.</summary>
    public string? TakeSettingsSection()
    {
        lock (_gate)
        {
            var section = _settingsSection;
            _settingsSection = null;
            return section;
        }
    }

    private void Set(Action change)
    {
        ShellSnapshot snapshot;
        lock (_gate)
        {
            change();
            snapshot = Build();
        }

        // Raised outside the lock: a handler that navigates, or that reads Snapshot, would otherwise
        // deadlock against a non-reentrant lock, and it would do it only under a race.
        Changed?.Invoke(snapshot);
    }

    private ShellSnapshot Build() => new(_connection, _capture, _view, BannerFor(_connection, _capture), _reviewing)
    {
        ReviewReads = _reviewReads,
        BannerActivates = _connection == ServiceConnection.Connected && DraftsWaitWords.Activates(_capture?.DraftsWait),
        BannerActs = _connection == ServiceConnection.Unavailable || (_connection == ServiceConnection.Connected && DraftsWaitWords.Activates(_capture?.DraftsWait)),
    };

    /// <summary>
    /// Spec §5 S1's wording, and no banner at all when nothing is wrong: a bar that is always there is a
    /// bar nobody reads, including on the day it says something that matters.
    /// </summary>
    private static string? BannerFor(ServiceConnection connection, CaptureStateSnapshot? capture) => connection switch
    {
        ServiceConnection.Connected when capture?.DraftsWait is { } reason => DraftsWaitWords.Banner(reason),
        ServiceConnection.Unavailable => "Capture service not running. Start it to capture sessions.",
        _ => null,
    };
}
