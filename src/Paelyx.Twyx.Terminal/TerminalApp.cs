using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Terminal;

public static class TerminalApp
{
    public static void Run(NavigationSession session)
    {
        using var wakeup = new UiWakeup();
        var useConsole = OperatingSystem.IsWindows() && !Console.IsInputRedirected;
        using var app = useConsole
            ? TerminalGuiFactory.Create(new AnsiComponentFactory(new ConsoleInput(wakeup.Signal), new PaneOutput()))
            : GuiApplication.Create();

        app.AnsiStartupGate = new();
        app.Init();
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(session, TerminalTheme.Default);
        // The session stops posting callbacks before the window and app are disposed.
        // ReSharper disable AccessToDisposedClosure

        app.Keyboard.KeyBindings.Clear();
        app.Keyboard.KeyDown += (o, key) =>
        {
            if (KeyboardInput.IsQuit(key))
            {
                key.Handled = true;
                app.RequestStop();
                return;
            }

            if (KeyboardInput.GetNavigationCommand(key) is not { } command)
                return;

            key.Handled = true;
            _ = session.ExecuteAsync(command);
        };

        window.DrawComplete += OnFirstDraw;
        using (session)
        {
            if (useConsole)
                wakeup.Run(app, window);
            else
                app.Run(window);
        }

        return;

        void OnFirstDraw(object? sender, DrawEventArgs args)
        {
            window.DrawComplete -= OnFirstDraw;
            _ = session.StartAsync(action => wakeup.Post(app, action), window.NavigationChanged);
        }
        // ReSharper restore AccessToDisposedClosure
    }
}
