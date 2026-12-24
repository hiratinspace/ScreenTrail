using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ScreenTrail.Tests.Windows.Performance;

/// <summary>ST-168 probe, temporary: which ways of giving up the processor this machine counts as a switch.</summary>
public sealed class YieldProbeTests
{
    [Fact]
    public void WhatThisMachineCountsAsASwitch()
    {
        var lines = new List<string>();
        void Measure(string what, int threads, Action<int> body)
        {
            var counted = new long[threads];
            var clock = Stopwatch.StartNew();
            var all = Enumerable.Range(0, threads).Select(index => new Thread(() =>
            {
                var self = GetCurrentThreadId();
                var before = ThreadSwitches.Read(Environment.ProcessId).GetValueOrDefault(self);
                body(index);
                counted[index] = unchecked(ThreadSwitches.Read(Environment.ProcessId).GetValueOrDefault(self) - before);
            })
            { IsBackground = true }).ToList();
            all.ForEach(thread => thread.Start());
            all.ForEach(thread => thread.Join());
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{what}: {string.Join(" and ", counted)} switches in {clock.ElapsedMilliseconds} ms"));
        }

        Measure("1000 Thread.Sleep(0), one thread", 1, unused => { for (var i = 0; i < 1000; i++) { Thread.Sleep(0); } });
        Measure("1000 Thread.Sleep(0) each, two threads at once", 2, unused => { for (var i = 0; i < 1000; i++) { Thread.Sleep(0); } });
        Measure("1000 Thread.Sleep(0) each, four threads at once", 4, unused => { for (var i = 0; i < 1000; i++) { Thread.Sleep(0); } });
        Measure("1000 Thread.Yield(), one thread", 1, unused => { for (var i = 0; i < 1000; i++) { _ = Thread.Yield(); } });
        Measure("1000 Thread.Yield() each, two threads at once", 2, unused => { for (var i = 0; i < 1000; i++) { _ = Thread.Yield(); } });
        Measure("1000 Thread.SpinWait(20), one thread", 1, unused => { for (var i = 0; i < 1000; i++) { Thread.SpinWait(20); } });
        Measure("100 Thread.Sleep(1), one thread", 1, unused => { for (var i = 0; i < 100; i++) { Thread.Sleep(1); } });
        using (var gate = new SemaphoreSlim(0))
        {
            Measure("100 waits on a semaphore released every 10 ms (the waiter, then the releaser)", 2, index =>
            {
                for (var i = 0; i < 100; i++)
                {
                    if (index == 0)
                    {
                        gate.Wait();
                    }
                    else
                    {
                        Thread.Sleep(10);
                        _ = gate.Release();
                    }
                }
            });
        }

        using (var wake = new AutoResetEvent(false))
        {
            Measure("100 waits on an event set every 10 ms (the waiter, then the setter)", 2, index =>
            {
                for (var i = 0; i < 100; i++)
                {
                    if (index == 0)
                    {
                        _ = wake.WaitOne();
                    }
                    else
                    {
                        Thread.Sleep(10);
                        _ = wake.Set();
                    }
                }
            });
        }

        ThreadPool.GetMinThreads(out var minWorkers, out _);
        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"pool: {ThreadPool.ThreadCount} threads, minimum {minWorkers}, processors {Environment.ProcessorCount}, spin limit setting '{AppContext.GetData("System.Threading.ThreadPool.UnfairSemaphoreSpinLimit")}', env '{Environment.GetEnvironmentVariable("DOTNET_ThreadPool_UnfairSemaphoreSpinLimit")}', Windows pool setting '{AppContext.GetData("System.Threading.ThreadPool.UseWindowsThreadPool")}'"));
        Measurements.Record("Probe, switches: " + string.Join(" | ", lines));
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
