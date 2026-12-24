using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ScreenTrail.Tests.Windows.Performance;

/// <summary>
/// ST-168, a measurement and no check: what wakes this process's pool threads on the test machine, part by
/// part of the idle service, with who queued each piece of pool work.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WakeupProbeTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(8);

    [Fact]
    public async Task WhatWakesThePoolThreads()
    {
        Hardware.RequireDesktop();
        var ct = TestContext.Current.CancellationToken;

        ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
        ThreadPool.GetMaxThreads(out var maxWorkers, out _);
        _ = NtQueryTimerResolution(out var coarsest, out var finest, out var current);
        var knobs = string.Join(", ", Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(name => name.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)).Order());
        Measurements.Record(string.Create(
            CultureInfo.InvariantCulture,
            $"Probe facts: {RuntimeInformation.ProcessArchitecture} process on {RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} processors, {RuntimeInformation.FrameworkDescription}, "
            + $"pool workers {minWorkers} to {maxWorkers} (io min {minIo}), clock interrupt every {current / 10000.0:F3} ms (range {finest / 10000.0:F3} to {coarsest / 10000.0:F3}), "
            + $"stopwatch {Stopwatch.Frequency} Hz, server GC {System.Runtime.GCSettings.IsServerGC}, runtime knobs set: {(knobs.Length == 0 ? "none" : knobs)}"));

        using (var bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
        {
            var microphones = new ScreenTrail.Service.Speech.WindowsMicrophone().Devices().Count;
            Measurements.Record(string.Create(
                CultureInfo.InvariantCulture,
                $"Probe machine: maker '{bios?.GetValue("SystemManufacturer")}', product '{bios?.GetValue("SystemProductName")}', family '{bios?.GetValue("SystemFamily")}', firmware by '{bios?.GetValue("BIOSVendor")}', board '{bios?.GetValue("BaseBoardManufacturer")}'; capture endpoints {microphones}"));
        }

        await StageAsync("host alone", ct);

        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var loop = Task.Run(
                async () =>
                {
                    try
                    {
                        while (true)
                        {
                            await Task.Delay(200, stop.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                },
                CancellationToken.None);
            await StageAsync("one timer loop, 5 a second", ct);
            await stop.CancelAsync();
            await loop;
        }

        foreach (var (label, sleep) in new[] { ("pool work queued 5 a second from a thread of its own", 200), ("pool work queued about 60 a second from a thread of its own", 15) })
        {
            var stopping = false;
            var queued = 0;
            var thread = new Thread(() =>
            {
                while (!Volatile.Read(ref stopping))
                {
                    _ = ThreadPool.UnsafeQueueUserWorkItem(static _ => { }, null);
                    _ = Interlocked.Increment(ref queued);
                    Thread.Sleep(sleep);
                }
            })
            {
                IsBackground = true,
                Name = "probe queuer",
            };
            thread.Start();
            await StageAsync(label, ct);
            Volatile.Write(ref stopping, true);
            _ = thread.Join(TimeSpan.FromSeconds(2));
        }

        string[] parts =
        [
            "store and machine", "+ foreground watcher and coordinator", "+ hook lifetime", "+ capturer and click loop", "+ throttle",
            "+ scene loop", "+ redaction worker made, indicator and sensitive guards", "+ focus watcher and password guard", "+ redaction loop", "+ microphone and narration (whole rig)",
        ];
        for (var part = 1; part <= parts.Length; part++)
        {
            await using var rig = await ServiceRig.StartAsync(scope: null, new ServiceRigOptions(Parts: part), ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await StageAsync(string.Create(CultureInfo.InvariantCulture, $"rig part {part}: {parts[part - 1]}"), ct);
        }

        await using (var rig = await ServiceRig.StartAsync(scope: null, ct))
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            using var listener = new PoolListener();
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            listener.Reset();
            var seconds = await StageAsync("whole rig, pool events heard", ct);
            Measurements.Record("Probe, whole rig, " + listener.Describe(seconds));
        }

        using (var listener = new PoolListener())
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            listener.Reset();
            var seconds = await StageAsync("host alone, pool events heard", ct);
            Measurements.Record("Probe, host alone, " + listener.Describe(seconds));
        }
    }

    private static async Task<double> StageAsync(string label, CancellationToken ct)
    {
        var before = ProcessCost.Sample();
        var completedBefore = ThreadPool.CompletedWorkItemCount;
        await Task.Delay(Window, ct);
        var after = ProcessCost.Sample();
        var completed = ThreadPool.CompletedWorkItemCount - completedBefore;
        var seconds = Stopwatch.GetElapsedTime(before.Timestamp, after.Timestamp).TotalSeconds;
        var culture = CultureInfo.InvariantCulture;

        var rates = after.Switches
            .Select(thread => (Id: thread.Key, Wakes: unchecked(thread.Value - before.Switches.GetValueOrDefault(thread.Key)) / seconds, Cpu: (after.ThreadCpu.GetValueOrDefault(thread.Key) - before.ThreadCpu.GetValueOrDefault(thread.Key)) / 1e4 / seconds))
            .Where(thread => thread.Wakes > 0)
            .OrderByDescending(thread => thread.Wakes)
            .ToList();
        var byName = rates
            .GroupBy(thread => ThreadNames.Of(thread.Id))
            .Select(group => (Name: group.Key, Threads: group.Count(), Wakes: group.Sum(thread => thread.Wakes), Cpu: group.Sum(thread => thread.Cpu)))
            .OrderByDescending(group => group.Wakes)
            .Take(8)
            .Select(group => string.Create(culture, $"{group.Name} x{group.Threads} {group.Wakes:F1}/s {group.Cpu:F2} ms/s"));
        var workers = rates.Where(thread => ThreadNames.Of(thread.Id) == ".NET TP Worker").Select(thread => thread.Wakes.ToString("F1", culture));
        Measurements.Record(string.Create(
            culture,
            $"Probe, {label}, {seconds:F1} s: {rates.Sum(thread => thread.Wakes):F1} wakeups/s in all; pool work items completed {completed / seconds:F1}/s; "
            + $"pool threads {ThreadPool.ThreadCount}, timers {Timer.ActiveCount}; cycles {(after.Cycles - before.Cycles) / CycleCounter.PerSecond / seconds * 100:F3}% of a core; "
            + $"by thread name: {string.Join("; ", byName)}; each pool worker: {string.Join(", ", workers)}"));
        return seconds;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryTimerResolution(out uint coarsest, out uint finest, out uint current);

    /// <summary>Counts the pool's own events, and who queued each piece of work, by the top of the queuing stack.</summary>
    private sealed class PoolListener : EventListener
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, int> _events = [];
        private readonly Dictionary<string, int> _queuers = [];

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "System.Diagnostics.Eventing.FrameworkEventSource")
            {
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x12);
            }
            else if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x10000);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            var name = data.EventName ?? data.EventId.ToString(CultureInfo.InvariantCulture);
            string? queuer = null;
            if (name.StartsWith("ThreadPoolEnqueueWork", StringComparison.Ordinal))
            {
                queuer = Queuer();
            }

            lock (_gate)
            {
                _events[name] = _events.GetValueOrDefault(name) + 1;
                if (queuer is not null)
                {
                    _queuers[queuer] = _queuers.GetValueOrDefault(queuer) + 1;
                }
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _events.Clear();
                _queuers.Clear();
            }
        }

        public string Describe(double seconds)
        {
            var culture = CultureInfo.InvariantCulture;
            lock (_gate)
            {
                var events = string.Join("; ", _events.OrderByDescending(e => e.Value).Take(12).Select(e => string.Create(culture, $"{e.Key} {e.Value / seconds:F1}/s")));
                var queuers = string.Join(" || ", _queuers.OrderByDescending(e => e.Value).Take(10).Select(e => string.Create(culture, $"{e.Value / seconds:F1}/s from {e.Key}")));
                return $"pool events: {(events.Length == 0 ? "none heard" : events)}. Work queued by: {(queuers.Length == 0 ? "nothing heard" : queuers)}";
            }
        }

        /// <summary>The frames that queued the work: type and method names only, the pool's and the listener's own left out.</summary>
        private static string Queuer()
        {
            var text = new StringBuilder();
            var kept = 0;
            foreach (var frame in new StackTrace(2, false).GetFrames())
            {
                var method = frame.GetMethod();
                var type = method?.DeclaringType?.FullName ?? "?";
                if (type.StartsWith("System.Diagnostics.Tracing", StringComparison.Ordinal)
                    || type.StartsWith("System.Threading.ThreadPool", StringComparison.Ordinal)
                    || type.Contains("FrameworkEventSource", StringComparison.Ordinal)
                    || type.Contains("PoolListener", StringComparison.Ordinal))
                {
                    continue;
                }

                _ = text.Append(kept == 0 ? string.Empty : " < ").Append(type).Append('.').Append(method?.Name);
                if (++kept == 7)
                {
                    break;
                }
            }

            return kept == 0 ? "(the pool itself)" : text.ToString();
        }
    }
}
