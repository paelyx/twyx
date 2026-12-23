using Terminal.Gui.App;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Terminal;

internal sealed class UiWakeup : IDisposable
{
    // A signal sent between processing the queue and waiting must survive.
    private readonly AutoResetEvent _signal = new(true);

    public void Signal() => _signal.Set();

    public void Run(IApplication app, MainWindow window)
    {
        var limit = GuiApplication.MaximumIterationsPerSecond;
        var timers = app.TimedEvents!;
        try
        {
            // Terminal.Gui raises Iteration before processing input and throttles
            // after drawing. Let the interruptible wait below set the idle rate.
            GuiApplication.MaximumIterationsPerSecond = 1000;
            app.Iteration += OnIteration;
            timers.Added += OnTimerAdded;
            app.Run(window);
        }
        finally
        {
            timers.Added -= OnTimerAdded;
            app.Iteration -= OnIteration;
            GuiApplication.MaximumIterationsPerSecond = limit;
        }

        return;

        void OnIteration(object? sender, EventArgs args) => Wait(timers);
    }

    // Invoke from a worker adds a zero-delay timer. Timers run after drawing,
    // so request another iteration once the directory result is applied.
    public void Post(IApplication app, Action action) => app.Invoke(() =>
    {
        action();
        Signal();
    });

    internal void OnTimerAdded(object? sender, TimeoutEventArgs args) => Signal();

    internal bool Wait(ITimedEvents timers)
    {
        // Keep polling terminal size and protocol deadlines even with no key presses.
        const int pollMilliseconds = 40;
        var delay = timers is TimedEvents events && events.CheckTimers(out var due)
            ? Math.Clamp(due, 1, pollMilliseconds)
            : pollMilliseconds;
        
        return _signal.WaitOne(delay);
    }

    public void Dispose() => _signal.Dispose();
}
