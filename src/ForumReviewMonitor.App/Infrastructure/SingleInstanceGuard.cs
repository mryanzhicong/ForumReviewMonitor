using System;
using System.Threading;
using System.Windows.Threading;

namespace ForumReviewMonitor.App.Infrastructure;

internal sealed class SingleInstanceGuard : IDisposable
{
    private readonly string mutexName;
    private readonly string activationEventName;
    private Mutex? mutex;
    private EventWaitHandle? activation;
    private DispatcherTimer? activationTimer;

    public SingleInstanceGuard(string mutexName, string activationEventName)
    {
        this.mutexName = mutexName;
        this.activationEventName = activationEventName;
    }

    public bool TryAcquire()
    {
        mutex = new Mutex(true, mutexName, out bool isFirst);
        return isFirst;
    }

    public void SignalExistingInstance()
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(activationEventName);
            signal.Set();
        }
        catch
        {
            // Existing instance may not have registered the event yet or has just exited.
        }
    }

    public void StartListening(Action onActivate)
    {
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, activationEventName);
        activationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        activationTimer.Tick += (_, _) =>
        {
            if (activation.WaitOne(0)) onActivate();
        };
        activationTimer.Start();
    }

    public void Dispose()
    {
        activationTimer?.Stop();
        activation?.Dispose();
        mutex?.Dispose();
    }
}
