using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.ViewBase;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Terminal;

public static class TerminalApp
{
    public static void Run(DirectoryNavigation navigation, ReadDirectory read)
    {
        using var app = GuiApplication.Create();

        app.AnsiStartupGate = new();
        app.Init();
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(navigation);
        // Safe: loader disposes before window/app, and callbacks only run while app.Run is active.
        // ReSharper disable AccessToDisposedClosure
        using var loader = new DirectoryLoader(read, app.Invoke, window.SetNeedsDraw);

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
            if (navigation.Execute(command, window.Rows) is { } request)
                _ = loader.LoadAsync(request);

            window.SetNeedsDraw();
        };

        window.DrawComplete += OnFirstDraw;
        app.Run(window);
        
        return;

        void OnFirstDraw(object? sender, DrawEventArgs args)
        {
            window.DrawComplete -= OnFirstDraw;
            _ = loader.LoadAsync(navigation.InitialRead);
        }
        // ReSharper restore AccessToDisposedClosure
    }
}
