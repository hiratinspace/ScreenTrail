using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ScreenTrail.Tests.Windows.Detection;

/// <summary>
/// A foreground hook of the test's own, installed as the foreground watcher installs its own (out of
/// context, every thread, on a thread that pumps messages), which keeps what each event said and what
/// Windows named as the window in front when the event was handed over.
///
/// It is the control for a watcher that did not follow the window in front: whether Windows raised the
/// foreground event at all, about which window, and whether that window was still in front by the time a
/// hook like the watcher's was told. Window classes and thread ids only, never a title (INV-10).
/// </summary>
internal sealed class ForegroundWitness : IDisposable
{
    private readonly Thread _thread;
    private readonly WinEventProc _callback;
    private readonly TaskCompletionSource<bool> _installed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> _seen = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly IntPtr _tracked;
    private uint _threadId;

    private readonly uint _eventMin;
    private readonly uint _eventMax;
    private readonly int _cap;

    private ForegroundWitness(IntPtr tracked, uint eventMin, uint eventMax, int cap)
    {
        _eventMin = eventMin;
        _eventMax = eventMax;
        _cap = cap;
        _tracked = tracked;
        _callback = OnWinEvent;
        _thread = new Thread(Run) { IsBackground = true, Name = "foreground witness" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Starts listening, and fails the test when Windows will not install the hook.</summary>
    /// <param name="tracked">The window the test is about, named "the window" in what is kept.</param>
    public static ForegroundWitness Start(IntPtr tracked, uint eventMin = EVENT_SYSTEM_FOREGROUND, uint eventMax = EVENT_SYSTEM_FOREGROUND, int cap = 40)
    {
        var witness = new ForegroundWitness(tracked, eventMin, eventMax, cap);
        if (!witness._installed.Task.Wait(TimeSpan.FromSeconds(5)) || !witness._installed.Task.Result)
        {
            witness.Dispose();
            Assert.Fail("The test's own foreground hook could not be installed.");
        }

        return witness;
    }

    /// <summary>Milliseconds since the witness started, the clock every entry is on.</summary>
    public long Now => _clock.ElapsedMilliseconds;

    /// <summary>A window as an entry names it: "the window", or its class and owner thread.</summary>
    public string Describe(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            return "nothing";
        }

        if (window == _tracked)
        {
            return "the window";
        }

        var buffer = new char[256];
        var length = GetClassName(window, buffer, buffer.Length);
        var thread = GetWindowThreadProcessId(window, out _);
        return string.Create(CultureInfo.InvariantCulture, $"{(length > 0 ? new string(buffer, 0, length) : "?")} (thread {thread})");
    }

    /// <summary>Every foreground event so far, oldest first: "at 412 ms about the window, in front then: the window".</summary>
    public string Events()
    {
        lock (_seen)
        {
            return _seen.Count == 0 ? "none" : string.Join("; ", _seen);
        }
    }

    public void Reset()
    {
        lock (_seen)
        {
            _seen.Clear();
        }
    }

    public void Dispose()
    {
        if (_threadId != 0)
        {
            _ = PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var hook = SetWinEventHook(_eventMin, _eventMax, IntPtr.Zero, _callback, 0, 0, WINEVENT_OUTOFCONTEXT);
        _installed.TrySetResult(hook != IntPtr.Zero);
        if (hook == IntPtr.Zero)
        {
            return;
        }

        try
        {
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
            }
        }
        finally
        {
            _ = UnhookWinEvent(hook);
        }
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        var entry = string.Create(
            CultureInfo.InvariantCulture,
            $"{(_eventMin == _eventMax ? string.Empty : $"0x{eventType:X4} ")}at {Now} ms about {Describe(window)}{(objectId == 0 ? string.Empty : $" (object {objectId})")}, in front then: {Describe(GetForegroundWindow())}");
        lock (_seen)
        {
            if (_seen.Count < _cap)
            {
                _seen.Add(entry);
            }
        }
    }

    private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WM_QUIT = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg lpMsg);
}
